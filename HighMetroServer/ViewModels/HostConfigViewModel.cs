using System;
using System.Threading;
using System.Threading.Tasks;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using CommunityToolkit.Mvvm.Messaging;
using HighMetroServer.BaseModel;
using HighMetroServer.ClassLib;
using HighMetroServer.Event;
using HighMetroServer.Message;
using HighMetroServer.Models;
using HighMetroServer.Services;

namespace HighMetroServer.ViewModels;

public partial class HostConfigViewModel : ObservableObject, 
    IRecipient<AppCleanupMessage>,
    IRecipient<TcpMessage>
{
    [ObservableProperty]
    public partial HostOptions? Config { get; set; }

    [ObservableProperty]
    public partial string HostState { get; set; }

    [ObservableProperty]
    public partial string Ip { get; set; } = string.Empty;

    [ObservableProperty]
    public partial int Port { get; set; } = 3000;

    [ObservableProperty]
    public partial string Code { get; set; } = string.Empty;

    [ObservableProperty]
    public partial string Name { get; set; } = string.Empty;

    [ObservableProperty]
    public partial string MessageText { get; set; } = string.Empty;
    
    private bool _start;
    private readonly HostInfo _hostInfo;
    private TcpServerListenerImpl? _tcpServer;
    private bool _buildServer;

    private Task? _heartTask;
    private CancellationTokenSource? _ctsHeart;
    private readonly SemaphoreSlim _sem = new (1,1);
    private bool _manClose;
    public HostConfigViewModel()
    {
        _start = false;
        _buildServer = false;
        _manClose = false;
        _hostInfo = ParaSetupModules.HostInfo!;
        HostState = "【 TCP端口监听状态：✘ 】";
        WeakReferenceMessenger.Default.Register<AppCleanupMessage>(this);
        WeakReferenceMessenger.Default.Register<TcpMessage>(this);
        _ctsHeart = new CancellationTokenSource();
        _heartTask = Task.Run(() => HeartLoop(_ctsHeart.Token), _ctsHeart.Token);
    }
    private async Task HeartLoop(CancellationToken token)
    {
        try
        {
            await HeartLoopAsync(token);
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception ex)
        {
            var currDateTime = DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss");
            ParaSetupModules.RaiseAscDataProdEvent($"摄像头在线监听顶层异常：{ex.Message}【{currDateTime}】");
        }
    }
    private async Task HeartLoopAsync(CancellationToken token)
    {
        while (!token.IsCancellationRequested)
        {
            await Task.Delay(PublicConst.HeartTcp, token);
            try
            {
                if (_manClose)
                    continue;
                if (_start)
                {
                    _tcpServer!.CheckHeart();
                }
            }
            catch (OperationCanceledException)
            {
                break;
            }
            catch (Exception ex)
            {
                var currDateTime = DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss");
                ParaSetupModules.RaiseAscDataProdEvent($"客户端在线监听异常：{ex.Message}【{currDateTime}】");
            }
        }
    }
    private async Task OnOpen()
    {
        if (!_buildServer)
        {
            ParaSetupModules.TcpServerBufferDataProdEvent += OnShowTcpServerDataProdEvent;
            ParaSetupModules.TcpClientConnEvent += OnClientConnEvent;
            _tcpServer = new TcpServerListenerImpl(_hostInfo, PublicConst.TcpDataParseTask); 
            _buildServer = true;
            _hostInfo.TcpServer = _tcpServer;
        }
        if (_tcpServer!.Start())
        {
            await Dispatcher.UIThread.InvokeAsync(() =>
            {
                _start = true;
                HostState = "【 TCP端口监听状态：✔ 】";
                OpenCommand.NotifyCanExecuteChanged();
                CloseCommand.NotifyCanExecuteChanged();
            });
        }
        else
        {
            await Dispatcher.UIThread.InvokeAsync(() =>
            {
                _start = false;
                OpenCommand.NotifyCanExecuteChanged();
                CloseCommand.NotifyCanExecuteChanged();
            });
        }
    }
    private async Task OnClose()
    {
        _tcpServer!.CloseServer();
        _start = false;
        await Dispatcher.UIThread.InvokeAsync(() =>
        {
            HostState = "【 TCP端口监听状态：✘ 】";
            OpenCommand.NotifyCanExecuteChanged();
            CloseCommand.NotifyCanExecuteChanged();
        });
    }
    partial void OnConfigChanged(HostOptions? value)
    {
        if (value is null)
            return;
        Ip = value.Ip;
        Port = value.Port;
        Code = value.Code;
        Name = value.Name;
    }
    public void Start()
    {
        if (PublicConst.SelfStart != 1 || _start)
            return;
        _= StartOpen();
    }
    private async Task StartOpen()
    {
        await Task.Delay(1000).ConfigureAwait(false); 
        await Open();
    }
    private async Task SendCommDataMessage(SocketDataBlock socketDataBlock)
    {
        //收到串口数据，
        if (!_buildServer || !_start)
        {
            var currDate = DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss");
            ParaSetupModules.RaiseAscDataProdEvent($"Tcp-Server未启动！{currDate}");
            return;
        }
        await Task.Delay(10).ConfigureAwait(false); 
        try
        {
            _tcpServer!.SendCommDataMessage(socketDataBlock);
        }
        catch (Exception ex)
        {
            await Dispatcher.UIThread.InvokeAsync(() =>
            {
                var currDate = DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss");
                MessageText = $"转发串口消息失败：{ex.Message}，【{currDate}】";
            });
        }
    }
    [RelayCommand(CanExecute = nameof(CanOpen))]
    private async Task Open()
    {
        await _sem.WaitAsync(_ctsHeart!.Token);
        try
        {
            _manClose = false;
            await OnOpen();
        }
        finally
        {
            _sem.Release();
        }
    }
    [RelayCommand(CanExecute= nameof(CanClose))]
    private async Task Close()
    {
        await _sem.WaitAsync(_ctsHeart!.Token);
        try
        {
            _manClose = true;
            await OnClose();
        }        
        finally
        {
            _sem.Release();
        }
    }
    private bool CanOpen()
    {
        return !_start; 
    }
    private bool CanClose()
    {
        return _start; 
    }
    //收到客户端连接；
    private void OnShowTcpServerDataProdEvent(object? obj, EventArgs arg)
    {
        if (arg is not SocketDataEventArgs socketDataEventArgs)
            return;
        var socketDataBlock = socketDataEventArgs.Data;
        _ = ReceiveTcpData(socketDataBlock);
    }
    private async Task ReceiveTcpData(SocketDataBlock socketDataBlock)
    {
        try
        {
            await ParseData(socketDataBlock);
        }
        catch (Exception ex)
        {
            var currentTime = DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss");
            ParaSetupModules.RaiseAscDataProdEvent($"解析TCP数据异常：{ex.Message}，【{currentTime}】");
        }
    }
    private async Task ParseData(SocketDataBlock socketDataBlock)
    {
        await Task.Delay(5).ConfigureAwait(false); 
        //解析tcp-client消息，转发到对应的串口；
        var currentTime = DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss");
        var tcpDataBean = ParseClientData.ParseTcpClientData(socketDataBlock);
        if (tcpDataBean == null)
        {
            //数据无效，显示到错误日志框；
            ParaSetupModules.RaiseHexDataProdEvent(socketDataBlock);
            return;
        }
        if (!tcpDataBean.TurnComm)
        {
            //无需发送到串口；
            switch (tcpDataBean.Type)
            {
                case PublicConst.IdentifyAll:
                case PublicConst.IdentifyHeart:
                    //检测摄像机是否在线？
                    var camInfo = ParaSetupModules.CamInfo!;
                    var onLine = false;
                    var camRemoteLinkImpl = camInfo.CamRemoteLinkImpl;
                    if (camRemoteLinkImpl != null && camRemoteLinkImpl.GetUserId()>=0)
                    {
                        onLine = await camRemoteLinkImpl.CheckOnLine();
                    }
                    //转发到TcpClient;
                    var iPosition = 7;
                    socketDataBlock.Content![iPosition] = (byte)(onLine ? 0XCE : 0XDE);
                    //发送摄像机状态到客户端；
                    _tcpServer!.IdentifyCarmStateInfo(socketDataBlock, tcpDataBean);
                    ParaSetupModules.RaiseTcpClientConnEvent($"发送摄像机连接状态到客户端！【{currentTime}】");
                    break;
                case PublicConst.IdentifyPhoto:
                    var fileData = ParseClientData.GetPhotoFile(tcpDataBean);
                    if (fileData != null)
                    {
                        _tcpServer!.SendPhotoFile(socketDataBlock, tcpDataBean, fileData);
                        ParaSetupModules.RaiseTcpClientConnEvent($"发送拍照图片到客户端！【{currentTime}】");
                    }
                    else
                    {
                        var value01 = $"文件【{{tcpDataBean.FileName}}】不存在！【{currentTime}】";
                        ParaSetupModules.RaiseTcpClientConnEvent(value01);
                    }
                    break;
                default:
                    var value00 = $"工控机HostBh【{tcpDataBean.HostBh}】,请求功能码无效！【{currentTime}】";
                    ParaSetupModules.RaiseTcpClientConnEvent(value00);
                    break;
            }
            return;
        }
        //需要发送到串口；
        //协议中去掉hostId
        //接收到有效信息，转发到串口；
        var bFind = false;
        foreach (var item in ParaSetupModules.SerialCommList!)
        {
            if (item.CommSerialImpl == null)
            {
                continue;
            }
            if (item.HostBh == tcpDataBean.HostBh && item.Id == tcpDataBean.Id)
            {
                //找到主板，向对应的串口发送数据；
                item.CommSerialImpl.SendMessage(socketDataBlock.Content!, 0, socketDataBlock.Length);
                ParaSetupModules.RaiseTcpClientConnEvent($"主板ID【{tcpDataBean.Id}】：向对应的串口发送数据！【{currentTime}】");
                bFind = true;
            }
        }
        if (!bFind)
        {
            //主板未找到，说明客户端关联的主板有误！
            var value00 = $"工控机HostBh【{tcpDataBean.HostBh}】,主板ID【{tcpDataBean.Id}】未找到！【{currentTime}】";
            ParaSetupModules.RaiseTcpClientConnEvent(value00);
        }
    }
    private void OnClientConnEvent(object? obj, EventArgs arg)
    {
        if (arg is not StringEventArgs stringEventArgs)
        {
            return;
        }
        var message = stringEventArgs.Message;
        Dispatcher.UIThread.Post(() => { MessageText = message; });
    }
    private async Task ClearResource()
    {
        await _sem.WaitAsync(_ctsHeart!.Token);
        try
        {
            if (_start)
            {
                _tcpServer?.CloseServer();
            }
            try
            {
                await _ctsHeart.CancelAsync();
            }
            catch
            {
                //忽略；
            }
            try
            {
                _ctsHeart.Dispose();
            }
            catch
            {
                //忽略；
            }
            try
            {
                await _heartTask!;
            }
            catch
            {
                //忽略；
            }
            _ctsHeart = null;
            _heartTask = null;
            _start = false;
        }
        finally
        {
            _sem.Release();
        }
    }
    public void Receive(TcpMessage message)
    {
        _ = SendCommDataMessage(message.SocketDataBlock);
    }
    public void Receive(AppCleanupMessage message)
    {
        WeakReferenceMessenger.Default.UnregisterAll(this);
        ParaSetupModules.TcpServerBufferDataProdEvent -= OnShowTcpServerDataProdEvent;
        ParaSetupModules.TcpClientConnEvent -= OnClientConnEvent;
        Console.WriteLine("释放TCP资源！");
        _= ClearResource();
    }
}