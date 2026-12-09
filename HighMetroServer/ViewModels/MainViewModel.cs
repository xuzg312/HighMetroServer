using System;
using System.Threading.Tasks;
using Avalonia.Controls;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using CommunityToolkit.Mvvm.Messaging;
using HighMetroServer.BaseModel;
using HighMetroServer.Message;
using HighMetroServer.Models;
using HighMetroServer.Parameters;
using HighMetroServer.Services;

namespace HighMetroServer.ViewModels;
public partial class MainViewModel : ViewModelBase
{
    private readonly IConfigService _configService;
    private readonly IDbService _dbService;
    private readonly Window _mainWindow;

    private DbSetting? _dbSetting;
    
    [ObservableProperty]
    public partial bool ShowOverlay { get; set; }
    
    [ObservableProperty]
    public partial object? ActivePopupVm { get; set; }

    [ObservableProperty]
    public partial MainPageViewModel? MainPageVm { get; set; }
    
    private readonly HostInfo _hostInfo;
    public MainViewModel(Window mainWindow)
    {
        _mainWindow = mainWindow;
        _configService = new ConfigService();
        _dbService = new DbService();
        IsMenuEnabled = false;
        ShowOverlay = false;
        _hostInfo = new HostInfo
        {
            Bh = -1,
        };
        _= InitializeStartup();
    }
    private async Task InitializeStartup()
    {
        // 读取本地数据库配置
        _dbSetting = _configService.LoadDbConfig();
        ResultInfo resultInfo;
        if (_dbSetting.IsValid())
        {
            //数据库参数已配置，校验是否正确？
            resultInfo = await _dbService.TestConnection(_dbSetting);
        }
        else
        {
            //数据库参数未配置，或者配置无效；
            resultInfo = new ResultInfo
            {
                Code = PublicConst.FlagNo,
                Message = ""
            };
        }
        if (resultInfo.Code.Equals(PublicConst.FlagYes))
        {
            var loginSetting = _configService.LoadLoginConfig();
            if (PublicConst.SelfStart == 1 && loginSetting.IsValid())
            {
                //开机自启动；确认用户名、密码是否正确？
                resultInfo = await _dbService.VerifyUser(loginSetting,_dbSetting!);
                if (resultInfo.Code.Equals(PublicConst.FlagYes))
                {
                    var hostSetting = _configService.LoadHostConfig();
                    if (hostSetting.IsValid())
                    {
                        //确认工控机是否正确？
                        resultInfo = await _dbService.VerifyHost(hostSetting,_dbSetting!);
                        if (resultInfo.Code.Equals(PublicConst.FlagYes))
                        {
                            //一路正确，直接启动；
                            _hostInfo.Bh=hostSetting.Bh;
                            OnHostSuccess();
                            return;
                        }
                    }
                }
            }
            var vm = new LoginViewModel(_configService,_dbService,loginSetting,_dbSetting);
            vm.OnLoginSuccess += OnLoginSuccess;
            vm.OnLoginCancel += ExitApplication;            
            ShowOverlay = true;
            ActivePopupVm = vm;
        }
        else
        {
            //未设置，或者异常，需要重新配置数据库参数；
            var vm = new DbConfigViewModel(_configService, _dbService,_dbSetting,resultInfo);
            // 注册回调：数据库配置确认成功后打开登录窗口
            vm.OnDbConfigSuccess += OnDbConfigSuccess;
            vm.OnDbConfigCancel += ExitApplication;
            ShowOverlay = true;
            ActivePopupVm = vm;
        }
    }
    private void OnDbConfigSuccess(DbSetting setting)
    {
        _dbSetting = setting;
        var loginSetting = _configService.LoadLoginConfig();
        Dispatcher.UIThread.Post(() =>
        {
            var vm = new LoginViewModel(_configService, _dbService, loginSetting, _dbSetting);
            vm.OnLoginSuccess += OnLoginSuccess;
            vm.OnLoginCancel += ExitApplication;
            if (ActivePopupVm is DbConfigViewModel oldDbConfigVm)
            {
                oldDbConfigVm.OnDbConfigSuccess -= OnDbConfigSuccess;
                oldDbConfigVm.OnDbConfigCancel -= ExitApplication;
            }
            ActivePopupVm = vm;
        });
    }
    private async void OnLoginSuccess(LoginSetting setting)
    {
        try
        {
            var userInfo = new UserInfo
            {
                Username = setting.LoginUser,
                Password = setting.LoginPassword
            };
            ParaSetupModules.UserInfo = userInfo;
            var hostSetting = _configService.LoadHostConfig();
            ResultInfo resultInfo;
            if (hostSetting.IsValid())
            {
                //选择了工控机，确认是否正确？
                resultInfo = await _dbService.VerifyHost(hostSetting, _dbSetting!);
            }
            else
            {
                //工控机参数未配置，或者配置无效；
                resultInfo = new ResultInfo
                {
                    Code = PublicConst.FlagNo,
                    Message = ""
                };
            }

            if (resultInfo.Code.Equals(PublicConst.FlagYes))
            {
                _hostInfo.Bh = hostSetting.Bh;
                OnHostSuccess();
            }
            else
            {
                //未设置，或者异常，需要重新选择工控机；
                var resultHostInfo = await _dbService.GetHostList(_dbSetting!);
                Dispatcher.UIThread.Post(() =>
                {
                    var vm = new HostSelectViewModel(_configService, resultHostInfo, true);
                    vm.OnConfirm += OnHostSelectSuccess;
                    vm.OnCancel += ExitApplication;
                    vm.OnAdd += OnHostAdd;
                    if (ActivePopupVm is LoginViewModel oldLoginVm)
                    {
                        oldLoginVm.OnLoginSuccess -= OnLoginSuccess;
                        oldLoginVm.OnLoginCancel -= ExitApplication;
                    }
                    ActivePopupVm = vm;
                });
            }
        }
        catch (Exception ex)
        {
            //展示错误信息；
            Dispatcher.UIThread.Post(() =>
            {
                var resultInfo = new ResultInfo
                {
                    Code = PublicConst.FlagNo,
                    Message = ex.Message,
                };
                var vm = new LoadParaViewModel(resultInfo);
                vm.OnCancel += ExitApplication;
                ActivePopupVm = vm;
            });
        }
    }
    private void OnHostSelectSuccess(HostSetting setting)
    {
        Dispatcher.UIThread.Post(() =>
        {
            if (ActivePopupVm is HostSelectViewModel oldHostVm)
            {
                oldHostVm.OnConfirm -= OnHostSelectSuccess;
                oldHostVm.OnCancel -= ExitApplication;
                oldHostVm.OnAdd -= OnHostAdd;
            }
            _hostInfo.Bh = setting.Bh;
            OnHostSuccess();
        });
    }
    private void OnHostAdd()
    {
        _hostInfo.Bh = -1;
        var resultInfo = new ResultInfo
        {
            Code = PublicConst.FlagYes
        };
        Dispatcher.UIThread.Post(() =>
        {
            var vm = new EditHostViewModel(_configService,_dbService,_dbSetting!,_hostInfo, resultInfo);
            vm.OnSuccess += OnHostSuccess;
            vm.OnCancel += ExitApplication;
            if (ActivePopupVm is HostSelectViewModel oldHostSelectVm)
            {
                oldHostSelectVm.OnConfirm -= OnHostSelectSuccess;
                oldHostSelectVm.OnCancel -= ExitApplication;
                oldHostSelectVm.OnAdd -= OnHostAdd;
            }
            ActivePopupVm = vm;
        }); 
    }
    private async void OnHostSuccess()
    {
        try
        {
            //保存数据库连接；
            var dataBaseConnect = DataBaseConnect.Instance;
            dataBaseConnect.SetDataBaseConn(_dbSetting!.GetConnectionString());
            //获取工控机；、主板1、主板2、硬盘摄像机；
            var hostInfo = new HostInfo
            {
                Bh = _hostInfo.Bh
            };
            var resultInfo = await _dbService.GetHostInfo(hostInfo);
            if (resultInfo.Code.Equals(PublicConst.FlagYes))
            {
                //获取摄像机；
                var hardInfo = new HardInfo
                {
                    HostBh = hostInfo.Bh,
                    Type = PublicConst.PhotoCamera
                };
                resultInfo = await _dbService.GetHardCamera(hardInfo);
                if (resultInfo.Code.Equals(PublicConst.FlagYes))
                {
                    //获取主板，最多2个主板；
                    var resultSerialCommInfo = await _dbService.GetCommInfoList(hostInfo, PublicConst.Mainboard);
                    resultInfo = resultSerialCommInfo.ReturnInfo;
                    if (resultInfo.Code.Equals(PublicConst.FlagYes))
                    {
                        var paraBean=new ParaBean();
                        resultInfo = await _dbService.GetPara(paraBean);
                        if (resultInfo.Code.Equals(PublicConst.FlagYes))
                        {
                            Dispatcher.UIThread.Post(() =>
                            {
                                if (ActivePopupVm is EditHostViewModel oldEditHostVm)
                                {
                                    oldEditHostVm.OnSuccess -= OnHostSuccess;
                                    oldEditHostVm.OnCancel -= ExitApplication;
                                }

                                //所有参数都正常，打开主页面；
                                ParaSetupModules.HostInfo = hostInfo;
                                ParaSetupModules.CamInfo = hardInfo;
                                ParaSetupModules.SerialCommList = resultSerialCommInfo.SerialCommList;
                                ParaSetupModules.DbService = _dbService;
                                ParaSetupModules.ParaBean = paraBean;
                                MainPageVm = new MainPageViewModel();
                                ActivePopupVm = null;
                                ShowOverlay = false;
                                IsMenuEnabled = true;
                            });
                            return;
                        }
                    }
                }
            }
            //展示错误信息；
            Dispatcher.UIThread.Post(() =>
            {
                if (ActivePopupVm is EditHostViewModel oldEditHostVm)
                {
                    oldEditHostVm.OnSuccess -= OnHostSuccess;
                    oldEditHostVm.OnCancel -= ExitApplication;
                }

                var vm = new LoadParaViewModel(resultInfo);
                vm.OnCancel += ExitApplication;
                ActivePopupVm = vm;
            });
        }
        catch (Exception ex)
        {
            Dispatcher.UIThread.Post(() =>
            {
                var resultInfo = new ResultInfo
                {
                    Code = PublicConst.FlagNo,
                    Message = ex.Message,
                };
                var vm = new LoadParaViewModel(resultInfo);
                vm.OnCancel += ExitApplication;
                ActivePopupVm = vm;
            });
        }
    }
    private bool _isMenuEnabled;
    public bool IsMenuEnabled
    {
        get => _isMenuEnabled;
        set => SetProperty(ref _isMenuEnabled, value);
    }
    [RelayCommand]
    private async Task CameraMaintain()
    {
        //获取摄像机；
        var hardInfo = new HardInfo
        {
            HostBh = ParaSetupModules.HostInfo!.Bh,
            Type = PublicConst.PhotoCamera
        };
        var resultInfo = await _dbService.GetHardCamera(hardInfo);
        var vm = new EditCamConfigViewModel(_dbService, hardInfo,resultInfo);
        vm.OnHardConfigSuccess += OnHardEnd;
        vm.OnHardConfigCancel += OnHardEnd;
        IsMenuEnabled = false;
        ActivePopupVm = vm;
        ShowOverlay = true;
    }
    private void OnHardEnd()
    {
        Dispatcher.UIThread.Post(() =>
        {
            if (ActivePopupVm is EditCamConfigViewModel oldCamConfigVm)
            {
                oldCamConfigVm.OnHardConfigSuccess -= OnHardEnd;
                oldCamConfigVm.OnHardConfigCancel -= OnHardEnd;
            }
            ActivePopupVm = null;
            ShowOverlay = false;
            IsMenuEnabled = true;
        });
    }
    [RelayCommand]
    private async Task BoardMaintain()
    {
        //主板维护;
        var hostInfo = new HostInfo
        {
            Bh = ParaSetupModules.HostInfo!.Bh
        };
        var resultSerialCommInfo = await _dbService.GetCommInfoList(hostInfo,PublicConst.Mainboard);
        var vm = new EditSerialConfigViewModel(_dbService, resultSerialCommInfo);
        vm.OnExit += OnBoardCancel;
        IsMenuEnabled = false;
        ActivePopupVm = vm;
        ShowOverlay = true;
    }
    private void OnBoardCancel()
    {
        Dispatcher.UIThread.Post(() =>
        {
            if (ActivePopupVm is EditSerialConfigViewModel oldBoardVm)
            {
                oldBoardVm.OnExit -= OnBoardCancel;
            }
            ActivePopupVm = null;
            ShowOverlay = false;
            IsMenuEnabled = true;
        });
    }
    [RelayCommand]
    private async Task Para()
    {
        //参数维护;
        var vm = new DbParaSetupViewModel(_dbService, ParaSetupModules.ParaBean!);
        vm.OnParaSuccess += OnParaSuccess;
        vm.OnParaCancel += OnParaCancel;
        IsMenuEnabled = false;
        ActivePopupVm = vm;
        ShowOverlay = true;
    }
    private void OnParaSuccess()
    {
        OnParaCancel();
    }
    private void OnParaCancel()
    {
        Dispatcher.UIThread.Post(() =>
        {
            if (ActivePopupVm is DbParaSetupViewModel oldParaVm)
            {
                oldParaVm.OnParaSuccess -= OnParaSuccess;
                oldParaVm.OnParaCancel -= OnParaCancel;
            }
            ActivePopupVm = null;
            ShowOverlay = false;
            IsMenuEnabled = true;
        });
    }
    [RelayCommand]
    private void DataBase()
    {
        // 读取本地数据库配置
        var resultInfo = new ResultInfo
        {
            Code = PublicConst.FlagYes,
        };
        var dbSetting = _configService.LoadDbConfig();
        var vm = new DbConfigViewModel(_configService, _dbService,dbSetting,resultInfo);
        // 注册回调：数据库配置确认成功后打开登录窗口
        vm.OnDbConfigSuccess += OnDataBaseSuccess;
        vm.OnDbConfigCancel += OnDataBaseCancel;
        IsMenuEnabled = false;
        ActivePopupVm = vm;
        ShowOverlay = true;
    }
    private void OnDataBaseSuccess(DbSetting dbSetting)
    {
        OnDataBaseClose();
    }
    private void OnDataBaseCancel()
    {
        OnDataBaseClose();
    }

    private void OnDataBaseClose()
    {
        Dispatcher.UIThread.Post(() =>
        {
            if (ActivePopupVm is DbConfigViewModel oldDataBaseVm)
            {
                oldDataBaseVm.OnDbConfigSuccess -= OnDataBaseSuccess;
                oldDataBaseVm.OnDbConfigCancel -= OnDataBaseCancel;
            }
            ActivePopupVm = null;
            ShowOverlay = false;
            IsMenuEnabled = true;
        });
    }
    [RelayCommand]
    private async Task CameraDebug()
    {
        var hardInfo = new HardInfo
        {
            HostBh = ParaSetupModules.HostInfo!.Bh,
            Type = PublicConst.PhotoCamera
        };
        var resultInfo = await _dbService.GetHardCamera(hardInfo);
        var vm = new CameraPreviewViewModel(hardInfo,resultInfo);
        vm.OnClose += OnCamDebugClose;
        IsMenuEnabled = false;
        ActivePopupVm = vm;
        ShowOverlay = true;
    }
    private void OnCamDebugClose()
    {
        Dispatcher.UIThread.Post(() =>
        {
            if (ActivePopupVm is CameraPreviewViewModel oldCamDebugVm)
            {
                oldCamDebugVm.OnClose -= OnCamDebugClose;
            }
            ActivePopupVm = null;
            ShowOverlay = false;
            IsMenuEnabled = true;
        });
    }
    [RelayCommand]
    private void OpenPhotoQuery()
    {
        var vm = new CamAlarmRecordViewModel(_dbService);
        vm.OnClose += OnCamAlarmClose;
        IsMenuEnabled = false;
        ActivePopupVm = vm;
        ShowOverlay = true;
    }
    private void OnCamAlarmClose()
    {
        Dispatcher.UIThread.Post(() =>
        {
            if (ActivePopupVm is CamAlarmRecordViewModel oldCamAlarmVm)
            {
                oldCamAlarmVm.OnClose -= OnCamAlarmClose;
            }
            ActivePopupVm = null;
            ShowOverlay = false;
            IsMenuEnabled = true;
        });
    }
    [RelayCommand]
    private async Task HostChange()
    {
        //切换工控机；
        var resultHostInfo = await _dbService.GetHostList(_dbSetting!);
        var vm = new HostSelectViewModel(_configService, resultHostInfo,false);
        vm.OnConfirm += OnHostChangeSuccess;
        vm.OnCancel += OnHostChangeCancel;
        IsMenuEnabled = false;
        ActivePopupVm = vm;
        ShowOverlay = true;
    }
    private void OnHostChangeSuccess(HostSetting setting)
    {
        Dispatcher.UIThread.Post(() =>
        {
            if (ActivePopupVm is HostSelectViewModel vm)
            {
                vm.OnConfirm -= OnHostChangeSuccess;
                vm.OnCancel -= OnHostChangeCancel;
            }
            ActivePopupVm = null;
            ShowOverlay = false;
            IsMenuEnabled = true;
        });
    }
    private void OnHostChangeCancel()
    {
        Dispatcher.UIThread.Post(() =>
        {
            if (ActivePopupVm is HostSelectViewModel vm)
            {
                vm.OnConfirm -= OnHostChangeSuccess;
                vm.OnCancel -= OnHostChangeCancel;
            }
            ActivePopupVm = null;
            ShowOverlay = false;
            IsMenuEnabled = true;
        });
    }
    [RelayCommand]
    private async Task HostEdit()
    {
        //切换工控机；
        var hostInfo = new HostInfo
        {
            Bh = ParaSetupModules.HostInfo!.Bh,
        };
        var resultInfo = await _dbService.GetHostInfo(hostInfo);
        var vm = new EditHostViewModel(_configService,_dbService,_dbSetting!,hostInfo, resultInfo);
        vm.OnSuccess += OnHostEditSuccess;
        vm.OnCancel += OnHostEditSuccess;
        IsMenuEnabled = false;
        ActivePopupVm = vm;
        ShowOverlay = true;
    }
    private void OnHostEditSuccess()
    {
        Dispatcher.UIThread.Post(() =>
        {
            if (ActivePopupVm is EditHostViewModel vm)
            {
                vm.OnSuccess -= OnHostEditSuccess;
                vm.OnCancel -= OnHostEditSuccess;
            }
            ActivePopupVm = null;
            ShowOverlay = false;
            IsMenuEnabled = true;
        });
    }
    [RelayCommand]
    private void Exit()
    {
        var vm = new ExitConfirmViewModel();
        vm.OnConfirm += OnConfirmExit;
        vm.OnCancel += OnCancelExit;
        IsMenuEnabled = false;
        ActivePopupVm = vm;
        ShowOverlay = true;
    }
    private void OnConfirmExit()
    {
        _= OnExit(true);
    }
    private void OnCancelExit()
    {
        _= OnExit(false);
    }
    private async Task OnExit(bool exit)
    {
        await Dispatcher.UIThread.InvokeAsync(() =>
        {
            if (ActivePopupVm is ExitConfirmViewModel vm)
            {
                vm.OnConfirm -= OnConfirmExit;
                vm.OnCancel -= OnCancelExit;
            }
            ActivePopupVm = null;
            ShowOverlay = false;
            IsMenuEnabled = true;
        });
        if(!exit)
            return;
        ExitApplication();
    }
    private void ExitApplication()
    {
        _mainWindow.Close();
    }
    public void CleanResources()
    {
        WeakReferenceMessenger.Default.Send(new AppCleanupMessage());
        Console.WriteLine("程序结束，释放资源！");
    }
}