using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Threading;
using System.Threading.Tasks;
using HighMetroServer.BaseModel;
using HighMetroServer.ClassLib;
using HighMetroServer.Models;

namespace HighMetroServer.Services;

public class TcpServerListenerImpl(HostInfo hostInfo, int threadCount)
{
    #region 私有数据;
    private TcpListener? _listener;
    private IDataBufferPool? _iDataBufferPool;
    private readonly List<IGetBufferData> _getBufferDataImplList=[];
    private readonly ConcurrentDictionary<string, IChildCommunication> _dictionary=[];
    private bool _start;
    private CancellationTokenSource? _ctsServer;
    private Task? _acceptLoopTask;
    private Task? _readTask;
    private SemaphoreSlim? _semaphoreSlim;
    private readonly SemaphoreSlim _sem = new (1,1);
    #endregion
    
    public bool Start()
    {
        _sem.Wait();
        try
        {
            if (_start)
            {
                return true;
            }
            try
            {
                _dictionary.Clear();
                _ctsServer = new CancellationTokenSource();
                _listener = new TcpListener(IPAddress.Any, hostInfo.Port);
                _listener.Start();
                _semaphoreSlim = new SemaphoreSlim(0);
                //接收生产者串口数据；
                _iDataBufferPool = new DataBufferPoolImpl();
                //数据消费者
                _getBufferDataImplList.Clear();
                for (var i = 0; i < threadCount; i++)
                {
                    _getBufferDataImplList.Add(new GetBufferDataImpl(_iDataBufferPool, PublicConst.TcpMessage));
                }
                // 后台循环接受客户端
                _acceptLoopTask = Task.Run(() => AcceptClientLoop(_ctsServer.Token), _ctsServer.Token);
                //启动1个线程，进行数据包的拆分或合并；
                _readTask = Task.Run(() => ParseClientDataLoop(_ctsServer.Token), _ctsServer.Token);
                _start = true;
                return true;
            }
            catch (Exception ex)
            {
                AsyncCloseServer();
                ParaSetupModules.RaiseTcpClientConnEvent($"启动Server失败:{ex.Message}");
                return false;
            }
        }finally
        {
            _sem.Release();
        }
    }
    private async Task AcceptClientLoop(CancellationToken token)
    {
        try
        {
            await AcceptClientLoopAsync(token);
        }
        catch (Exception ex)
        {
            var currDateTime = DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss");
            ParaSetupModules.RaiseAscDataProdEvent($"TCP监听顶层异常：{ex.Message}【{currDateTime}】");
        }
        finally
        {
            CloseServer();
        }
    }
    #region 接收客户端连接事件；
    private async Task AcceptClientLoopAsync(CancellationToken token)
    {
        while (!token.IsCancellationRequested)
        {
            var listener = _listener;
            if (listener is null) 
                break;
            TcpClient tcpClient;
            try
            {
                tcpClient = await listener.AcceptTcpClientAsync(token);
            }
            catch (Exception ex)
            {
                if (token.IsCancellationRequested)
                    break;
                var currDateTime = DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss");
                ParaSetupModules.RaiseAscDataProdEvent($"等待客户端连接异常：{ex.Message}【{currDateTime}】");
                try
                {
                    await Task.Delay(100, token);
                }
                catch (OperationCanceledException)
                {
                    break; 
                }
                continue;
            }
            IPEndPoint? endPoint = null;
            try
            {
                endPoint = tcpClient.Client.RemoteEndPoint as IPEndPoint;
            }
            catch
            {
                //忽略；
            }
            if (endPoint is null)
            {
                try
                {
                    tcpClient.Dispose();
                } 
                catch 
                { 
                    //忽略；
                }
                continue;
            }
            var key = $"{endPoint.Address}:{endPoint.Port}:{hostInfo.Bh}";
            var pool = _iDataBufferPool;
            var sem = _semaphoreSlim;
            if (pool is null || sem is null)
            {
                try
                {
                    tcpClient.Dispose();
                }
                catch
                {
                    //忽略；
                }
                break;
            }
            IChildCommunication newChild;
            try
            {
                newChild = new TcpServerChatImpl(
                    tcpClient,
                    hostInfo,
                    pool,
                    _dictionary,
                    key,
                    token,
                    sem);
            }
            catch (Exception ex)
            {
                try
                {
                    tcpClient.Dispose();
                } 
                catch 
                { 
                    //忽略；
                }
                var currDateTime = DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss");
                ParaSetupModules.RaiseAscDataProdEvent($"创建客户端会话失败：{ex.Message}【{currDateTime}】");
                continue;
            }
            var oldChild = _dictionary.AddOrUpdate(key, newChild, (_, _) => newChild);
            if (!ReferenceEquals(oldChild, newChild))
            {
                try
                {
                    oldChild.CloseClient();
                }
                catch
                {
                    //忽略；
                }
            }
        }
    }
    #endregion
    private async Task ParseClientDataLoop(CancellationToken token)
    {
        try
        {
            await ParseData(token);
        }
        catch (Exception ex)
        {
            var currDateTime = DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss");
            ParaSetupModules.RaiseAscDataProdEvent($"TCP解析循环顶层异常：{ex.Message}【{currDateTime}】");
        }
    }
    #region 解析tcp数据；
    private async Task ParseData(CancellationToken token)
    {
        while (!token.IsCancellationRequested)
        {
            await _semaphoreSlim!.WaitAsync(token);
            var childList = _dictionary.Values.ToList();
            var parseCount = 0;
            foreach (var child in childList)
            {
                if (token.IsCancellationRequested)
                    break;
                try
                {
                    if (!child.IsStart())
                        continue;
                    var hasProcessData = child.ParseDatas();
                    if (hasProcessData)
                    {
                        parseCount++;
                    }
                }
                catch (Exception ex)
                {
                    if (token.IsCancellationRequested)
                        break;
                    var currentTime = DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss");
                    ParaSetupModules.RaiseAscDataProdEvent($"解析客户端数据异常：{ex.Message}【{currentTime}】");
                }
            }
            for (var i = 1; i < parseCount; i++)
            {
                var acquired = await _semaphoreSlim.WaitAsync(0,token); 
                if (!acquired)
                    break;
            }
        }
    }
    #endregion
    public void CheckHeart(CancellationToken token)
    {
        var snapshotList = _dictionary.Values.ToList();
        foreach(var child in snapshotList)
        {
            if (token.IsCancellationRequested)
                break;
            try
            {
                if ((DateTime.Now - child.GetHeartTime()).TotalMinutes > PublicConst.HeartTcpInter)
                    child.CloseClient();
            }
            catch(Exception ex)
            {
                if (token.IsCancellationRequested)
                    break;
                var currDateTime = DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss");
                ParaSetupModules.RaiseAscDataProdEvent($"检测客户单心跳异常：{ex.Message}【{currDateTime}】");
            }
        }
    }
    public void SendCommDataMessage(SocketDataBlock socketDataBlock)
    {
        if (!_start)
            return;
        var snapshotList = _dictionary.Values.ToList();
        foreach (var child in snapshotList)
        {
            try
            {
                if (!child.IsStart())
                    continue;
                if (child.GetClientType() == PublicConst.IdentifyAll)
                {
                    child.SendMessage(socketDataBlock.Content!, socketDataBlock.Length);
                }
            }
            catch (OperationCanceledException)
            {
                break;
            }
            catch (Exception ex)
            {
                var currDateTime = DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss");
                ParaSetupModules.RaiseAscDataProdEvent($"发送串口数据异常：{ex.Message}【{currDateTime}】");
            }
        }
    }
    public void IdentifyCarmStateInfo(SocketDataBlock socketDataBlock, TcpDataBean tcpDataBean)
    {
        if (!_start)
            return;
        var currDateTime = DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss");
        var key = socketDataBlock.Key;
        if (string.IsNullOrEmpty(key))
        {
            ParaSetupModules.RaiseTcpClientConnEvent($"{key}，消息中的工控机编号为空！【{currDateTime}】");
            return;
        }
        try
        {
            var exist = _dictionary.TryGetValue(key, out var comm);
            if (!exist || comm == null || !comm.IsStart())
                return;
            var hostBh = comm.GetHostBh();
            if (hostBh == tcpDataBean.HostBh)
            {
                comm.SetClientType((byte)tcpDataBean.Type);
                comm.SendMessage(socketDataBlock.Content!, socketDataBlock.Length);
            }
            else
            {
                comm.CloseClient();
                ParaSetupModules.RaiseTcpClientConnEvent($"{socketDataBlock.Key}，工控机编号无效，强制下线！【{currDateTime}】");
            }
        }
        catch (Exception ex)
        {
            ParaSetupModules.RaiseAscDataProdEvent($"发送摄像头状态异常：{ex.Message}【{currDateTime}】");
        }
    }
    public void SendPhotoFile(SocketDataBlock socketDataBlock,TcpDataBean tcpDataBean, byte[] fileData)
    {
        if (!_start)
            return;
        var key = socketDataBlock.Key;
        if (string.IsNullOrEmpty(key))
            return;
        try
        {
            var exist = _dictionary.TryGetValue(key, out var comm);
            if (!exist || comm == null)
                return;
            var hostBh = comm.GetHostBh();
            if (hostBh == tcpDataBean.HostBh)
            {
                //循环发送，每次8*1024字节；
                var data = new byte[fileData.Length + 10];
                var iPosition = 0;
                data[iPosition++] = 0XEC;
                data[iPosition++] = 0XAB;
                //文件大小，占用4表字节；
                var publicUntil = new PublicUntil();
                publicUntil.GetInt(fileData.Length + 3, data, iPosition);
                iPosition += 4;
                //设备id
                publicUntil.GetUShort(tcpDataBean.Id, data, iPosition);
                iPosition += 2;
                //功能码；
                data[iPosition++] = 0XAC;
                //文件内容；
                Array.Copy(fileData, 0, data, iPosition, fileData.Length);
                iPosition += fileData.Length;
                //结尾；
                data[iPosition] = 0XED;
                socketDataBlock.Content = data;
                socketDataBlock.Length = data.Length;
                comm.SendMessage(socketDataBlock.Content, socketDataBlock.Length);
            }
            else
            {
                comm.CloseClient();
                var currDateTime = DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss");
                ParaSetupModules.RaiseTcpClientConnEvent($"{socketDataBlock.Key}，工控机编号无效，强制下线！【{currDateTime}】");
            }
        }
        catch (Exception ex)
        {
            var currDateTime = DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss");
            ParaSetupModules.RaiseAscDataProdEvent($"发送拍照文件异常：{ex.Message}【{currDateTime}】");
        }
    }
    #region 关闭服务；
    private void AsyncCloseServer()
    {
        _start = false;
        _= OnCloseServer();
    }
    public void CloseServer()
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
        _= OnCloseServer();
    }
    private async Task  OnCloseServer()
    {
        try
        {
            _listener?.Stop();
        }
        catch (Exception)
        {
            //忽略；
        }
        _listener = null;
        try
        {
            await _ctsServer!.CancelAsync();
        }
        catch
        {
            //忽略；
        }
        try
        {
            _ctsServer!.Dispose();
        }
        catch
        {
            //忽略；
        }
        _ctsServer = null;
        //断开与客户端的连接；
        var snapshotList = _dictionary.Values.ToList();
        foreach (var kv in snapshotList)
        {
            try
            {
                kv.CloseClient();
            }
            catch (Exception)
            {
                //忽略；
            }
        }
        _dictionary.Clear();
        foreach (var item in _getBufferDataImplList)
        {
            try
            {
                item.DisConnect();
            }
            catch (Exception)
            {
                //忽略；
            }
        }
        _getBufferDataImplList.Clear();
        try
        {
            await _readTask!;
        }
        catch (Exception)
        {
            //忽略；
        }
        _readTask = null;
        try
        {
            await _acceptLoopTask!;
        }
        catch (Exception)
        {
            //忽略；
        }
        _acceptLoopTask = null;
        try
        {
            _semaphoreSlim?.Dispose();
        }
        catch (Exception)
        {
            //忽略异常；
        }
        _semaphoreSlim = null;
    }
    #endregion
}