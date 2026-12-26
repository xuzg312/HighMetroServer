using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Net.Sockets;
using System.Threading;
using System.Threading.Channels;
using System.Threading.Tasks;
using HighMetroServer.BaseModel;
using HighMetroServer.Models;

namespace HighMetroServer.Services;

public class TcpServerChatImpl : IChildCommunication
{
    #region 私有数据；
    private readonly HostInfo _hostInfo;
    private readonly IDataBufferPool _iDataBufferPool;
    private readonly Queue<byte> _receiveBuffer;
    private TcpClient _client;
    private readonly string _key;
    private readonly ConcurrentDictionary<string, IChildCommunication> _dictionary;
    private byte _clientType;
    private const int MaxPacket = 128; 
    private readonly CancellationTokenSource _clientCts;
    private volatile bool _start;
    private Task? _readTask;
    private Task? _runTask;
    private DateTime _heartTime;
    private const byte PacketHead1 = 0xEB;
    private const byte PacketHead2 = 0xAA;
    private const byte PacketTail = 0xED;
    private readonly SemaphoreSlim _sem = new (1,1);
    private readonly SemaphoreSlim _sendMessage = new (1,1);
    private const int QueueMax = 50;
    private readonly Channel<byte[]> _receiveChannel;
    #endregion

    #region 构造函数；
    public TcpServerChatImpl(TcpClient client, HostInfo hostInfo, IDataBufferPool iDataBufferPool, 
        ConcurrentDictionary<string, IChildCommunication> dictionary,
        string key,CancellationToken serverToken)
    {
        _client = client;
        _client.SendBufferSize = MaxPacket;
        _client.NoDelay = true;
        _hostInfo = hostInfo;
        _iDataBufferPool = iDataBufferPool;
        _dictionary = dictionary;
        _clientCts = CancellationTokenSource.CreateLinkedTokenSource(serverToken);
        _start = true;
        _heartTime=DateTime.Now;
        
        var currDateTime = DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss");
        _key = key;
        _receiveBuffer = [];

        _receiveChannel = 
            Channel.CreateBounded<byte[]>(new BoundedChannelOptions(QueueMax)
            {
                FullMode = BoundedChannelFullMode.DropWrite, 
                SingleReader = true,   
                SingleWriter = true  
            });
        
        _clientType = PublicConst.IdentifyNone;//未验证；
        ParaSetupModules.RaiseTcpClientConnEvent($"{_key}：客户端上线！【{currDateTime}】");
        _readTask = SafeHandleClientLoop(_clientCts.Token);
        _runTask = RunClientLoop(_clientCts.Token);
    }
    #endregion
    private async Task SafeHandleClientLoop(CancellationToken token)
    {
        try
        {
            await HandleClientAsync(token);
        }
        catch (Exception ex)
        {
            var currDateTime = DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss");
            ParaSetupModules.RaiseAscDataProdEvent($"{_key}：接收循环顶层异常：{ex.Message}【{currDateTime}】");
        }
        finally
        {
            CloseClient();
        }
    }
    #region 单个客户端接收数据

    private async Task HandleClientAsync(CancellationToken token)
    {
        var stream = _client.GetStream();
        var data = new byte[PublicConst.ClientMaxLength];
        while (!token.IsCancellationRequested)
        {
            try
            {
                var bytesRead = await stream.ReadAsync(data, token);
                _heartTime=DateTime.Now;
                var currDateTime = _heartTime.ToString("yyyy-MM-dd HH:mm:ss");
                if (bytesRead == 0)
                {
                    //client left;
                    ParaSetupModules.RaiseTcpClientConnEvent($"{_key}：主动下线！【{currDateTime}】");
                    break;
                }
                var data00 = new byte[bytesRead];
                Array.Copy(data, data00, bytesRead);
                if (!_receiveChannel.Writer.TryWrite(data00))
                {
                    ParaSetupModules.RaiseAscDataProdEvent($"TCP消息发生堆积（HandleClientAsync）,discard");
                    return;
                }
                ParaSetupModules.RaiseTcpClientConnEvent($"{_key}：收到客户端数据！【{currDateTime}】");
            }
            catch (Exception ex)
            {
                if (token.IsCancellationRequested)
                    break;
                var currDateTime = DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss");
                ParaSetupModules.RaiseAscDataProdEvent($"{_key}：异步接收异常 {ex.Message}，强制下线！【{currDateTime}】");                
                break;
            }
        }
    }
    #endregion
    
    private async Task RunClientLoop(CancellationToken token)
    {
        try
        {
            await ParseData(token);
        }
        catch (Exception ex)
        {
            if (token.IsCancellationRequested)
                return;
            ParaSetupModules.RaiseAscDataProdEvent(
                $"RunClientLoop:接收循环顶层异常：{ex.Message}");
        }
        finally
        {
            while (_receiveChannel.Reader.TryRead(out _));
            _receiveBuffer.Clear();
        }
    }
    private async Task ParseData(CancellationToken token)
    {
        var reader = _receiveChannel.Reader;
        while (!token.IsCancellationRequested)
        {
            if (!_start)
                break;
            if (!await reader.WaitToReadAsync(token))
                break;
            if (!_start)
                break;
            if(!reader.TryRead(out var data))
                continue;
            foreach (var b in data)
            {
                _receiveBuffer.Enqueue(b);
            }
            while (_start && !token.IsCancellationRequested && ParsePacket());
        }
    }
    private bool ParsePacket()
    {
        // 至少需要：包头2 + 长度1 + 包尾1 = 4字节
        if (_receiveBuffer.Count < 4)
            return false;
        if (_receiveBuffer.Count > PublicConst.ClientMaxLength)
        {
            _receiveBuffer.Clear();
            return false;
        }
        var byteCopy = _receiveBuffer.ToArray();
        // 1. 查找包头
        var startPosition = 0;
        var headIndex = FindPacketHeaderIndex(byteCopy);
        // 没找到包头，丢弃无用数据
        if (headIndex == -1)
        {
            _receiveBuffer.Clear();
            return false;
        }
        startPosition += headIndex;
        // 包头前的脏数据丢弃
        for (var i = 0; i < headIndex; i++)
        {
            _receiveBuffer.Dequeue();
        }
        // 再次判断最小长度
        if (_receiveBuffer.Count < 4)
            return false;
        startPosition += 2;
        // 2. 获取数据长度（第3字节）[2]
        var dataLen = byteCopy[startPosition];
        if (dataLen > PublicConst.ClientMaxLength)
        {
            //每包数据长度，超过最大，则丢弃这个包头，继续找下一个
            _receiveBuffer.Dequeue();
            _receiveBuffer.Dequeue();
            return false;
        }
        var totalFrameLen = 2 + 1 + dataLen + 1; // 总帧长
        // 缓存不足一帧，等待下次数据
        if (_receiveBuffer.Count < totalFrameLen)
            return false;
        startPosition += (totalFrameLen - 3);
        var tailByte = byteCopy[startPosition];
        // 3. 校验包尾
        if (tailByte != PacketTail)
        {
            // 包尾不对，丢弃这个包，继续找下一个
            _receiveBuffer.Dequeue();
            _receiveBuffer.Dequeue();
            return false;
        }
        // 4. 提取完整一帧
        var frame = new byte[totalFrameLen];
        for (var i = 0; i < totalFrameLen; i++)
        {
            frame[i] = _receiveBuffer.Dequeue();
        }
        // 6. 抛出完整包事件
        var socketDataBlock00 = new SocketDataBlock
        {
            Content = frame,
            Length = totalFrameLen,
            Key = _key,
            MessageType = PublicConst.TcpMessage,
        };
        //放入数据队列中；
        _iDataBufferPool.DataEnqueue(socketDataBlock00);
        return true;
    }

    #region 发送消息；
    public async Task<bool> SendMessage(byte[] content,int length)
    {
        if (length <= 0 || length > content.Length) 
            return false;
        if (_client is not { Connected: true })
        {
            CloseClient();
            var currDateTime = DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss");
            ParaSetupModules.RaiseTcpClientConnEvent($"{_key}：发送消息，客户端连接已断开！【{currDateTime}】");
            return false;
        }
        var currTime = DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss");
        bool acquired = false;
        try
        {
            await _sendMessage.WaitAsync(_clientCts.Token);
            acquired = true; 
            var ns = _client.GetStream();
            var offset = 0;
            var remaining = length;
            while (remaining > 0)
            {
                _clientCts.Token.ThrowIfCancellationRequested();
                var sendSize = Math.Min(MaxPacket, remaining);
                // 使用Memory<T> 高性能异步写入
                var mem = content.AsMemory(offset, sendSize);
                await ns.WriteAsync(mem, _clientCts.Token);
                // 推进指针
                offset += sendSize;
                remaining -= sendSize;
            }
            return true;
        }
        catch (Exception ex)
        {
            CloseClient();
            ParaSetupModules.RaiseAscDataProdEvent($"{_key}：发送消息异常，强制下线：{ex.Message}！【{currTime}】");
            return false;
        }
        finally
        {
            if (acquired)
            {
                _sendMessage.Release();
            }
        }
    }
    #endregion

    private int FindPacketHeaderIndex(byte[] buffer)
    {
        for (var i = 0; i < buffer.Length - 1; i++)
        {
            if (buffer[i] == PacketHead1 && buffer[i + 1] == PacketHead2)
            {
                return i;
            }
        }
        return -1;
    }
    #region 断开连接；
    public void CloseClient()
    {
        _sem.Wait();
        try
        {
            if (!_start)
                return;
            _start = false;
        }
        finally
        {
            _sem.Release();
        }
        _receiveChannel.Writer.Complete();
        try
        {
            _clientCts.Cancel();
        }
        catch
        {
            //忽略；
        }
        try
        {
            _readTask?.Wait(5);
        }
        catch (Exception)
        {
            //忽略;
        }
        _readTask = null;
        try
        {
            _runTask?.Wait(5);
        }
        catch (Exception)
        {
            //忽略;
        }
        _runTask = null;
        try
        {
            _clientCts.Dispose();
        }
        catch
        {
            //忽略；
        }
        _dictionary.TryRemove(_key, out _);
        try
        {
            _client.Dispose();
        }
        catch
        {
            //忽略；
        }
        _client = null!;
    }
    #endregion
    public bool IsStart() { return _start;  }
    public byte GetClientType() { return _clientType; }
    public int GetHostBh() { return _hostInfo.Bh; }
    public void SetClientType(byte clientType) { _clientType = clientType; }
    public DateTime GetHeartTime() { return _heartTime; }
}