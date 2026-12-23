using System;
using System.IO;
using System.Text;
using System.Threading;
using System.Threading.Channels;
using System.Threading.Tasks;
using HighMetroServer.ClassLib;

namespace HighMetroServer.Services;

public class LogWriter
{
private readonly Channel<(string msg, string type)> _logChannel;
    private readonly Task _processorTask;
    private readonly CancellationTokenSource _cts;
    private readonly int _capacity = 5000;
    
    public LogWriter()
    {
        var options = new BoundedChannelOptions(_capacity)
        {
            FullMode = BoundedChannelFullMode.Wait,
            SingleReader = true,   // 单消费者，保证顺序
            SingleWriter = false
        };
        _logChannel = Channel.CreateBounded<(string msg, string type)>(options);
        _cts = new CancellationTokenSource();
        _processorTask = ProcessLogAsync(_cts.Token);
    }
    
    private async Task ProcessLogAsync(CancellationToken token)
    {
        var reader = _logChannel.Reader;
        while (await reader.WaitToReadAsync(token))
        {
            while (reader.TryRead(out var item))
            {
                await WriteAscAsync(item.msg, item.type);
            }
        }
    }    

    public void Enqueue(string message,string type)
    {
        _logChannel.Writer.TryWrite((message,type));
    }

    private async Task WriteAscAsync(string message,string extend)
    {
        var logDirectory = SystemInfo.LogErrorDir;
        try
        {
            var dateFolder = DateTime.Now.ToString("yyyy");
            logDirectory = Path.Combine(logDirectory, dateFolder);
            if (!Directory.Exists(logDirectory))
                Directory.CreateDirectory(logDirectory);
            // 获取当前日期并生成文件名，例如：2026-10-03.log
            var fileName = $"{DateTime.Now:yyyy-MM-dd}-{extend}.log";
            var filePath = Path.Combine(logDirectory, fileName);
            // 格式化日志内容（添加时间戳）
            var logEntry = $"[{DateTime.Now:yyyy-MM-dd HH:mm:ss.fff}] {message}{Environment.NewLine}";
            // 异步追加写入文件
            await File.AppendAllTextAsync(filePath, logEntry, Encoding.UTF8);
        }
        catch (Exception)
        {
            //忽略;
        }
    }

    public void Stop()
    {
        _logChannel.Writer.Complete();
        try
        {
            _cts.Cancel();
        }
        catch
        {
            //忽略
        }
        try
        {
            _processorTask.Wait(5);
        }
        catch
        {
            //忽略
        }
        try
        {
            _cts.Dispose();
        }
        catch
        {
            //忽略
        }
    }    
}