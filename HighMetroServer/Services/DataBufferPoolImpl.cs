using System;
using System.Threading;
using System.Threading.Channels;
using System.Threading.Tasks;
using HighMetroServer.BaseModel;
using HighMetroServer.Models;

namespace HighMetroServer.Services;

public class DataBufferPoolImpl : IDataBufferPool
{
    #region 私有数据；
    private readonly Channel<SocketDataBlock> _channel=
        Channel.CreateBounded<SocketDataBlock>(
        new BoundedChannelOptions(PublicConst.DataBufferPoolMaxLength)
        {
            SingleReader = true,                          // 单消费者 → 保序
            SingleWriter = false,                         // 多接收线程可入队
            FullMode = BoundedChannelFullMode.DropWrite  
        });
    #endregion

    #region 数据进入队列；
    public void DataEnqueue(SocketDataBlock sockData)
    {
        if (!_channel.Writer.TryWrite(sockData))
        {
            ParaSetupModules.RaiseAscDataProdEvent($"数据缓冲区发生堆积（DataEnqueue）,discard");
        }
    }
    #endregion

    #region 数据离开队列；
    public async ValueTask<SocketDataBlock?> DataDequeueAsync(CancellationToken token)
    {
        try
        {
            return await _channel.Reader.ReadAsync(token);
        }
        catch (Exception ex)
        {
            ParaSetupModules.RaiseAscDataProdEvent($"消费数据异常：DataDequeueAsync:{ex.Message}");
            return null;
        }
    }
    #endregion
    
    #region 关闭队列；
    public void Complete()
    {
        _channel.Writer.TryComplete();
    }
    #endregion
}