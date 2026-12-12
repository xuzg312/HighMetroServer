using System;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using HighMetroServer.BaseModel;
using HighMetroServer.HikVision;
using HighMetroServer.Models;

namespace HighMetroServer.Services;

public class CamRemoteLinkImpl
{
    private int _userId = -1;
    private int _playHandle = -1;
    private int _iPort = -1;
    private int _playPort = -1;
    private int _alarmHandle = -1;
    private RealDataCallBack? _realDataCallback;
    private PlayCtrl.DeccbFun? _decodeCallback;
    private PlayCtrl.DeccbFun? _playDecodeCallBack;
    private readonly SemaphoreSlim _asyncLock = new SemaphoreSlim(1, 1);
    public int GetUserId() => _userId;
    public async Task<LoadCamResult> Login(HardInfo hardInfo)
    {
        var initSdk= await CamRemoteManager.SdkInitialize();
        if (initSdk<0)
        {
            return new LoadCamResult
            {
                Code = PublicConst.FlagNo,
                Message = "Login:摄像头初始化失败！",
            };
        }
        if (_userId>=0 || _playHandle>=0)
        {
            return new LoadCamResult
            {
                Code = PublicConst.FlagNo,
                Message = "Login:已处于登录状态，拒绝重复登录！",
            };
        }
        await _asyncLock.WaitAsync();
        try
        {
            if (_userId >= 0 || _playHandle >= 0)
            {
                return new LoadCamResult
                {
                    Code = PublicConst.FlagNo,
                    Message = "Login:已处于登录状态，拒绝重复登录！",
                };
            }

            //登录设备；
            var loginInfo = new ChcNetSdk.NetDvrUserLoginInfo();

            //设备IP地址或者域名
            var byIp = Encoding.Default.GetBytes(hardInfo.Ip);
            loginInfo.sDeviceAddress = new byte[129];
            byIp.CopyTo(loginInfo.sDeviceAddress, 0);

            //设备用户名
            var byUserName = Encoding.Default.GetBytes(hardInfo.UserName);
            loginInfo.sUserName = new byte[64];
            byUserName.CopyTo(loginInfo.sUserName, 0);

            //设备密码
            var byPassword = Encoding.Default.GetBytes(hardInfo.PassWord);
            loginInfo.sPassword = new byte[64];
            byPassword.CopyTo(loginInfo.sPassword, 0);

            loginInfo.wPort = (ushort)hardInfo.Port; //设备服务端口号
            loginInfo.bUseAsynLogin = false; //是否异步登录：0- 否，1- 是 

            var deviceInfo = new ChcNetSdk.NetDvrDeviceinfoV40();

            //登录设备 Login the device
            _userId = HikSdk.NET_DVR_Login_V40(ref loginInfo, ref deviceInfo);
            if (_userId < 0)
                return HikSdkGetLastError("NET_DVR_Login_V40");
            var loadCamResult = new LoadCamResult
            {
                Code = PublicConst.FlagYes,
            };
            return loadCamResult;
        }
        catch (Exception ex)
        {
            return new LoadCamResult
            {
                Code = PublicConst.FlagNo,
                Message = $"Login:{ex.Message}",
            };
        }
        finally
        {
            _asyncLock.Release();
        }
    }
    public async Task<LoadCamResult> CaptureJpegPicture(CameraBean cameraBean,string baseDirectory)
    {
        if (_userId < 0)
        {
            return new LoadCamResult()
            {
                Code = PublicConst.FlagNo,
                Message = "CaptureJpegPicture:UserId无效！"
            };
        }
        var bufferPtr = IntPtr.Zero;
        var dateTime = DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss");
        if (! await _asyncLock.WaitAsync(5000))
        {
            return new LoadCamResult()
            {
                Code = PublicConst.FlagBusy,
                Message = "摄像头正在交互，本次拍照被放弃！"
            };
        }
        try
        {
            if (_userId < 0)
            {
                return new LoadCamResult()
                {
                    Code = PublicConst.FlagNo,
                    Message = "CaptureJpegPicture:UserId无效！"
                };
            }
            var dateFolder = DateTime.Now.ToString("yyyy-MM-dd");
            var camIdFolder = cameraBean.Id.ToString();
            var dayDir = Path.Combine(baseDirectory, dateFolder);
            if (!Directory.Exists(dayDir))
                Directory.CreateDirectory(dayDir);
            var targetDir = Path.Combine(dayDir, camIdFolder);
            if (!Directory.Exists(targetDir))
                Directory.CreateDirectory(targetDir);
            #region 3. 生成带毫秒唯一文件名，避免同秒覆盖
            var now = DateTime.Now;
            var timeStr = $"{now.Hour:D2}-{now.Minute:D2}-{now.Second:D2}-{now.Millisecond:D3}";
            var fileName = $"{cameraBean.Serial}-{timeStr}.jpg";
            var fullSavePath = Path.Combine(dayDir, camIdFolder, fileName);
            cameraBean.FilePath = fullSavePath;
            #endregion
            #region 4. SDK抓拍逻辑
            var lpJpegPara = new ChcNetSdk.NetDvrJpegpara
            {
                wPicQuality = 0,
                wPicSize = 0xff
            };
            bufferPtr = Marshal.AllocHGlobal(PublicConst.MaxImgBufferSize);
            uint actualSize = 0;
            var nativeRet = HikSdk.NET_DVR_CaptureJPEGPicture_NEW(
                _userId,
                1,
                ref lpJpegPara,
                bufferPtr,
                PublicConst.MaxImgBufferSize,
                ref actualSize);
            if (nativeRet < 0 || actualSize <= 0)
            {
                return HikSdkGetLastError("NET_DVR_CaptureJPEGPicture_NEW");
            }
            var jpegBytes = new byte[actualSize];
            Marshal.Copy(bufferPtr, jpegBytes, 0, (int)actualSize);
            SafeWriteFile(fullSavePath, jpegBytes);
            return new LoadCamResult
            {
                Code = PublicConst.FlagYes,
            };
            #endregion
        }
        catch (Exception ex)
        {
            return new LoadCamResult
            {
                Code = PublicConst.FlagNo,
                Message = $"CaptureJpegPicture:抓拍未知异常：{ex.Message}【{dateTime}】"
            };
        }
        finally
        {
            if (bufferPtr != IntPtr.Zero)
            {
                Marshal.FreeHGlobal(bufferPtr);
            }
            _asyncLock.Release();
        }
    }
    public async Task<LoadCamResult> PlayCam(CameraBean cameraBean,string baseDirectory)
    {
        if (_userId < 0)
        {
            return new LoadCamResult()
            {
                Code = PublicConst.FlagNo,
                Message = "PlayCam:UserId无效！"
            };
        }
        var dateTime = DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss");
        if (! await _asyncLock.WaitAsync(5000))
        {
            return new LoadCamResult()
            {
                Code = PublicConst.FlagBusy,
                Message = "摄像头正在交互，本次录像被放弃！"
            };
        }
        try
        {
            if (_userId < 0)
            {
                return new LoadCamResult()
                {
                    Code = PublicConst.FlagNo,
                    Message = "PlayCam:UserId无效！"
                };
            }
            if (_playHandle >= 0)
            {
                return new LoadCamResult()
                {
                    Code = PublicConst.FlagNo,
                    Message = "PlayCam:PlayHandle>=0，此次操作被拒绝！"
                };
            }
            var dateFolder = DateTime.Now.ToString("yyyy-MM-dd");
            var camIdFolder = cameraBean.Id.ToString();
            var dayDir = Path.Combine(baseDirectory, dateFolder);
            if (!Directory.Exists(dayDir))
                Directory.CreateDirectory(dayDir);

            var targetDir = Path.Combine(dayDir, camIdFolder);
            if (!Directory.Exists(targetDir))
                Directory.CreateDirectory(targetDir);
            #region 3. 生成带毫秒唯一文件名，避免同秒覆盖
            var now = DateTime.Now;
            var timeStr = $"{now.Hour:D2}-{now.Minute:D2}-{now.Second:D2}-{now.Millisecond:D3}";
            var fileName = $"{cameraBean.Serial}-{timeStr}.mp4";
            var fullSavePath = Path.Combine(dayDir, camIdFolder, fileName);
            cameraBean.FilePath = fullSavePath;
            #endregion
            var playInfo = new ChcNetSdk.NetDvrPreviewInfo
            {
                hPlayWnd = IntPtr.Zero,
                lChannel = 1,         
                dwStreamType = 1,     
                dwLinkMode = 0,        
                bBlocked = false,      
                dwDisplayBufNum = 1,  
                byProtoType = 0,       
                byPreviewMode = 0,     
            };
            // 开启预览
            _playHandle = -1;
            try
            {
                _playHandle = HikSdk.NET_DVR_RealPlay_V40(_userId, ref playInfo, null!, nint.Zero);
                if (_playHandle < 0)
                    return HikSdkGetLastError("NET_DVR_RealPlay_V40");
                var startRet = HikSdk.NET_DVR_SaveRealData(_playHandle, fullSavePath);
                if (startRet < 0)
                    return HikSdkGetLastError("NET_DVR_SaveRealData");
                // 等待n秒
                await Task.Delay(TimeSpan.FromSeconds(ParaSetupModules.ParaBean!.VideoLength));
                return new LoadCamResult
                {
                    Code = PublicConst.FlagYes,
                };
            }
            finally
            {
                if (_playHandle >= 0)
                {
                    HikSdk.NET_DVR_StopSaveRealData(_playHandle);
                    // 额外等待一小段时间，确保文件句柄完全释放
                    await Task.Delay(TimeSpan.FromMilliseconds(200));
                    HikSdk.NET_DVR_StopRealPlay(_playHandle);
                    _playHandle = -1;
                }
            }
        }
        catch (Exception ex)
        {
            return new LoadCamResult
            {
                Code = PublicConst.FlagNo,
                Message = $"PlayCam:抓拍未知异常：{ex.Message}【{dateTime}】"
            };
        }
        finally
        {
            _asyncLock.Release();
        }
    }
    public async Task<LoadCamResult> DebugCaptureJpegPicture()
    {
        if (_userId < 0)
        {
            return new LoadCamResult()
            {
                Code = PublicConst.FlagNo,
                Message = "DebugCaptureJpegPicture:UserId无效！"
            };
        }
        await _asyncLock.WaitAsync();
        try
        {
            if (_userId < 0)
            {
                return new LoadCamResult()
                {
                    Code = PublicConst.FlagNo,
                    Message = "DebugCaptureJpegPicture:UserId无效！"
                };
            }
            var lChannel = 1;
            var lpJpegPara = new ChcNetSdk.NetDvrJpegpara
            {
                wPicQuality = 0,
                wPicSize = 0xff
            };
            var bufferPtr = Marshal.AllocHGlobal(PublicConst.MaxImgBufferSize);
            uint actualSize = 0;
            var nativeRet = HikSdk.NET_DVR_CaptureJPEGPicture_NEW(
                _userId,
                lChannel,
                ref lpJpegPara,
                bufferPtr,
                PublicConst.MaxImgBufferSize,
                ref actualSize);
            // SDK调用失败校验
            if (nativeRet < 0 || actualSize <= 0)
            {
                return HikSdkGetLastError("NET_DVR_CaptureJPEGPicture_NEW");
            }

            // 拷贝非托管内存
            var jpegBytes = new byte[actualSize];
            Marshal.Copy(bufferPtr, jpegBytes, 0, (int)actualSize);
            return new LoadCamResult
            {
                Code = PublicConst.FlagYes,
                ImageData = jpegBytes,
            };
        }
        catch (Exception ex)
        {
            return new LoadCamResult
            {
                Code = PublicConst.FlagNo,
                Message = $"DebugCaptureJpegPicture:抓拍未知异常：{ex.Message}"
            };
        }
        finally
        {
            _asyncLock.Release();
        }
    }
    public async Task<LoadCamResult> StartPreview(
        RealDataCallBack realDataCallBack,PlayCtrl.DeccbFun decodeCallback)
    {
        if (_userId < 0)
        {
            return new LoadCamResult()
            {
                Code = PublicConst.FlagNo,
                Message = "StartPreview:UserId无效！"
            };
        }
        await _asyncLock.WaitAsync();
        try
        {
            if (_userId < 0)
            {
                return new LoadCamResult()
                {
                    Code = PublicConst.FlagNo,
                    Message = "StartPreview:UserId无效！"
                };
            }

            if (_playHandle >= 0)
            {
                return new LoadCamResult()
                {
                    Code = PublicConst.FlagNo,
                    Message = "StartPreview:PlayHandle>=0，此次操作被拒绝！"
                };
            }

            if (_iPort >= 0)
            {
                return new LoadCamResult()
                {
                    Code = PublicConst.FlagNo,
                    Message = "StartPreview:IPort>=0，此次操作被拒绝！"
                };
            }

            _realDataCallback = realDataCallBack;
            _decodeCallback = decodeCallback;
            //获取播放句柄 Get the port to play
            var value = PlayCtrl.PlayM4_GetPort(ref _iPort);
            if (value < 0)
                return PlayM4GetLastError("PlayM4_GetPort");
            //设置流播放模式 Set the stream mode: real-time stream mode
            value = PlayCtrl.PlayM4_SetStreamOpenMode(_iPort, 0);
            if (value < 0)
                return PlayM4GetLastError("PlayM4_SetStreamOpenMode");
            //打开码流，送入头数据 Open stream
            value = PlayCtrl.PlayM4_OpenStream(_iPort, IntPtr.Zero, 0, CamConst.BufPoolSize);
            if (value < 0)
                return PlayM4GetLastError("PlayM4_OpenStream");
            //设置显示缓冲区个数 Set the display buffer number
            value = PlayCtrl.PlayM4_SetDisplayBuf(_iPort, CamConst.DisplayBufNumber);
            if (value < 0)
                return PlayM4GetLastError("PlayM4_SetDisplayBuf");
            //设置解码回调函数，获取解码后音视频原始数据 Set callback function of decoded data
            value = PlayCtrl.PlayM4_SetDecCallBackExMend(_iPort, _decodeCallback, IntPtr.Zero, 0, IntPtr.Zero);
            if (value < 0)
                return PlayM4GetLastError("PlayM4_SetDecCallBackExMend");
            value = PlayCtrl.PlayM4_SetDecodeEngine(_iPort, 0);
            if (value < 0)
                return PlayM4GetLastError("PlayM4_SetDecodeEngine");
            var playInfo = new ChcNetSdk.NetDvrPreviewInfo
            {
                hPlayWnd = IntPtr.Zero,
                lChannel = 1,
                dwStreamType = 1,
                dwLinkMode = 0,
                bBlocked = false,
                dwDisplayBufNum = 1,
                byProtoType = 0,
                byPreviewMode = 0,
            };
            // 开启预览，传入码流回调
            _playHandle = HikSdk.NET_DVR_RealPlay_V40(_userId, ref playInfo, _realDataCallback, nint.Zero);
            if (_playHandle < 0)
                return HikSdkGetLastError("NET_DVR_RealPlay_V40");
            value = PlayCtrl.PlayM4_Play(_iPort, nint.Zero); //传 IntPtr.Zero 表示软解码，触发回调
            if (value < 0)
                return PlayM4GetLastError("PlayM4_Play");
            return new LoadCamResult
            {
                Code = PublicConst.FlagYes,
            };
        }
        catch (Exception ex)
        {
            return new LoadCamResult
            {
                Code = PublicConst.FlagNo,
                Message = $"StartPreview:{ex.Message}",
            };
        }
        finally
        {
            _asyncLock.Release();
        }
    }
    public async Task<LoadCamResult> PreviewInputData(nint pBuffer, uint dwBufSize)
    {
        if (_iPort < 0)
        {
            return new LoadCamResult()
            {
                Code = PublicConst.FlagNo,
                Message = "PreviewInputData:IPort<0，状态无效！"
            };
        }
        await _asyncLock.WaitAsync();
        try
        {
            if (_iPort < 0)
            {
                return new LoadCamResult()
                {
                    Code = PublicConst.FlagNo,
                    Message = "PreviewInputData:IPort<0，状态无效！"
                };
            }
            var value = PlayCtrl.PlayM4_InputData(_iPort, pBuffer, dwBufSize);
            if (value < 0)
                return PlayM4GetLastError("PlayM4_InputData");
            return new LoadCamResult
            {
                Code = PublicConst.FlagYes
            };
        }
        catch (Exception ex)
        {
            return new LoadCamResult
            {
                Code = PublicConst.FlagNo,
                Message = $"PreviewInputData:{ex.Message}",
            };
        }
        finally
        {
            _asyncLock.Release();
        }
    }
    public async Task<LoadCamResult> PlayOpenMp4(string fileName,
        PlayCtrl.DeccbFun decodeCallback,PlayCtrl.FileEndCallBack fileEndCallBack)
    {
        await _asyncLock.WaitAsync();
        try
        {
            if (_playPort < 0)
            {
                var value00 = PlayCtrl.PlayM4_GetPort(ref _playPort);
                if (value00 < 0)
                {
                    _playPort = -1;
                    return PlayM4GetLastError("PlayM4_GetPort");
                }
            }
            _playDecodeCallBack = decodeCallback;
            var value = PlayCtrl.PlayM4_SetDecCallBackExMend(_playPort, _playDecodeCallBack, IntPtr.Zero, 0,
                IntPtr.Zero);
            if (value < 0)
                return PlayM4GetLastError("PlayM4_SetDecCallBackExMend");
            value = PlayCtrl.PlayM4_SetFileEndCallback(_playPort, fileEndCallBack, IntPtr.Zero);
            if (value < 0)
                return PlayM4GetLastError("PlayM4_SetFileEndCallback");
            var ret = PlayCtrl.PlayM4_OpenFile(_playPort, fileName);
            if (!ret)
                return PlayM4GetLastError("PlayM4_OpenFile");
            return new LoadCamResult
            {
                Code = PublicConst.FlagYes,
            };
        }
        catch (Exception ex)
        {
            return new LoadCamResult
            {
                Code = PublicConst.FlagNo,
                Message = $"PlayOpenMp4:{ex.Message}",
            };
        }
        finally
        {
            _asyncLock.Release();
        }
    }
    public async Task<LoadCamResult> PlayPlayMp4()
    {
        await _asyncLock.WaitAsync();
        try
        {
            if (_playPort < 0)
            {
                return new LoadCamResult
                {
                    Code = PublicConst.FlagNo,
                    Message = "PlayPlayMp4:PlayPort无效！",
                };
            }

            var value = PlayCtrl.PlayM4_Play(_playPort, nint.Zero); //传 IntPtr.Zero 表示软解码，触发回调
            if (value < 0)
                return PlayM4GetLastError("PlayM4_Play");
            return new LoadCamResult
            {
                Code = PublicConst.FlagYes,
            };
        }
        catch (Exception ex)
        {
            return new LoadCamResult
            {
                Code = PublicConst.FlagNo,
                Message = $"PlayPlayMp4:{ex.Message}",
            };
        }
        finally
        {
            _asyncLock.Release();
        }
    }
    public async Task<LoadCamResult> PlayPauseMp4(uint nPause)
    {
        await _asyncLock.WaitAsync();
        try
        {
            if (_playPort < 0)
            {
                return new LoadCamResult
                {
                    Code = PublicConst.FlagNo,
                    Message = "PlayPauseMp4:PlayPort无效！",
                };
            }

            var value = PlayCtrl.PlayM4_Pause(_playPort, nPause);
            if (value < 0)
                return PlayM4GetLastError("PlayM4_Pause");
            return new LoadCamResult
            {
                Code = PublicConst.FlagYes,
            };
        }
        catch (Exception ex)
        {
            return new LoadCamResult
            {
                Code = PublicConst.FlagNo,
                Message = $"PlayPauseMp4:{ex.Message}",
            };
        }
        finally
        {
            _asyncLock.Release();
        }
    }
    public async Task<LoadCamResult> StopPlayMp4()
    {
        await _asyncLock.WaitAsync();
        try
        {
            if (_playPort < 0)
            {
                return new LoadCamResult
                {
                    Code = PublicConst.FlagNo,
                    Message = "StopPlayMp4:PlayPort无效！",
                };
            }

            var value = PlayCtrl.PlayM4_Stop(_playPort);
            if (value < 0)
                return PlayM4GetLastError("PlayM4_Stop");
            return new LoadCamResult
            {
                Code = PublicConst.FlagYes,
            };
        }
        catch (Exception ex)
        {
            return new LoadCamResult
            {
                Code = PublicConst.FlagNo,
                Message = $"StopPlayMp4:{ex.Message}",
            };
        }
        finally
        {
            _asyncLock.Release();
        }
    }
    public async Task<LoadCamResult> SetupAlarm(MsgCallBack msgCallBack)
    {
        if (_userId < 0)
        {
            return new LoadCamResult()
            {
                Code = PublicConst.FlagNo,
                Message = "CountPerson:UserId无效！"
            };
        }
        if (_alarmHandle >= 0)
        {
            return new LoadCamResult()
            {
                Code = PublicConst.FlagNo,
                Message = "CountPerson:_alarmHandle:{_alarmHandle}！"
            };
        }
        await _asyncLock.WaitAsync();
        try
        {
            if (_userId < 0)
            {
                return new LoadCamResult()
                {
                    Code = PublicConst.FlagNo,
                    Message = "CountPerson:UserId无效！"
                };
            }
            if (_alarmHandle >= 0)
            {
                return new LoadCamResult()
                {
                    Code = PublicConst.FlagNo,
                    Message = "CountPerson:_alarmHandle:{_alarmHandle}！"
                };
            }
            var value = HikSdk.NET_DVR_SetDVRMessageCallBack_V50(0,msgCallBack,IntPtr.Zero);
            if (!value)
                return HikSdkGetLastError("NET_DVR_SetDVRMessageCallBack_V50");
            var netDvrSetupAlarmParam = new ChcNetSdk.NetDvrSetupAlarmParam
            {
                dwSize = (uint)Marshal.SizeOf<ChcNetSdk.NetDvrSetupAlarmParam>(),
                byLevel = 1,//0- 一级布防,1- 二级布防
            };
            _alarmHandle = HikSdk.NET_DVR_SetupAlarmChan_V41(_userId,ref netDvrSetupAlarmParam);
            if (_alarmHandle < 0)
                return HikSdkGetLastError("NET_DVR_SetupAlarmChan_V41");
            return new LoadCamResult
            {
                Code = PublicConst.FlagYes,
            };
        }
        catch (Exception ex)
        {
            return new LoadCamResult
            {
                Code = PublicConst.FlagNo,
                Message = $"CountPerson:{ex.Message}",
            };
        }
        finally
        {
            _asyncLock.Release();
        }
    }
    private void SafeWriteFile(string filePath, byte[] data)
    {
        // FileOptions.None 常规写入；可加 FileOptions.WriteThrough 强制落盘
        using var fs = new FileStream(filePath, FileMode.Create, FileAccess.Write, FileShare.None);
        fs.Write(data, 0, data.Length);
        fs.Flush(true);
    }
    public LoadCamResult Logout()
    {
        _asyncLock.Wait();
        try
        {
            if (_iPort >= 0)
            {
                PlayCtrl.PlayM4_Stop(_iPort);
                PlayCtrl.PlayM4_CloseStream(_iPort);
                PlayCtrl.PlayM4_FreePort(_iPort);
                _iPort = -1;
            }

            if (_playPort >= 0)
            {
                PlayCtrl.PlayM4_Stop(_playPort);
                PlayCtrl.PlayM4_CloseFile(_playPort);
                PlayCtrl.PlayM4_FreePort(_playPort);
                _playPort = -1;
            }

            if (_playHandle >= 0)
            {
                HikSdk.NET_DVR_StopRealPlay(_playHandle);
                _playHandle = -1;
            }

            if (_alarmHandle >= 0)
            {
                HikSdk.NET_DVR_CloseAlarmChan_V30(_alarmHandle);
                _alarmHandle = -1;
            }
            
            if (_userId >= 0)
            {
                HikSdk.NET_DVR_Logout(_userId);
                _userId = -1;
            }

            _realDataCallback = null;
            _playDecodeCallBack = null;
            _decodeCallback = null;
            return new LoadCamResult
            {
                Code = PublicConst.FlagYes,
            };
        }
        finally
        {
            _asyncLock.Release();
        }
    }
    public async Task<bool> CheckOnLine()
    {
        if (_userId < 0)
        {
            return false;
        }
        await _asyncLock.WaitAsync();
        try
        {
            if (_userId < 0)
            {
                return false;
            }
            // 检测在线
            var value = HikSdk.NET_DVR_RemoteControl(_userId, 20005, IntPtr.Zero, 0);
            return value > 0;
        }
        finally
        {
            _asyncLock.Release();
        }
    }
    private LoadCamResult HikSdkGetLastError(string callFunction)
    {
        var iLastErr = HikSdk.NET_DVR_GetLastError();
        var loadCamResult = new LoadCamResult
        {
            Code = PublicConst.FlagNo,
            Message = $"登录失败，错误代码：{callFunction}:HikSdk【{iLastErr}】",
        };
        return loadCamResult;
    }
    private LoadCamResult PlayM4GetLastError(string callFunction)
    {
        var iLastErr = PlayCtrl.PlayM4_GetLastError(_iPort);
        var loadCamResult = new LoadCamResult
        {
            Code = PublicConst.FlagNo,
            Message = $"登录失败，错误代码：{callFunction}:PlayCtrl【{iLastErr}】",
        };
        return loadCamResult;
    }
}