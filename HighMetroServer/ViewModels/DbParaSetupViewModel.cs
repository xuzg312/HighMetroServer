using System;
using System.Threading.Tasks;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using HighMetroServer.BaseModel;
using HighMetroServer.Models;
using HighMetroServer.Parameters;
using HighMetroServer.Services;

namespace HighMetroServer.ViewModels;

public partial class DbParaSetupViewModel : ViewModelBase
{
    private readonly IDbService _dbService;
    public event Action? OnParaSuccess;
    public event Action? OnParaCancel;

    [ObservableProperty]
    public partial string VideoLengthText { get; set; }
    
    [ObservableProperty]
    public partial string MessageText { get; set; } = string.Empty;

    private readonly ParaBean _paraBean;
    
    public DbParaSetupViewModel(
        IDbService dbService,
        ParaBean paraBean)
    {
        _dbService = dbService;
        _paraBean = paraBean;
        VideoLengthText = paraBean.VideoLength.ToString();
    }
    [RelayCommand]
    private async Task Confirm()
    {
        if (!ValidateProperty())
        {
            return; 
        }
        var resultInfo = await _dbService.SavePara(_paraBean);
        if (!resultInfo.Code.Equals(PublicConst.FlagYes))
        {
            MessageText = "保存参数失败:"+resultInfo.Message;
            return;    
        }
        ParaSetupModules.ParaBean!.VideoLength= _paraBean.VideoLength;
        OnParaSuccess?.Invoke();
    }
    [RelayCommand]
    private void Cancel()
    {
        OnParaCancel?.Invoke();
    }
    private bool ValidateProperty()
    {
        if (string.IsNullOrWhiteSpace(VideoLengthText))
        {
            MessageText = "录像时长无效！";
            return false;
        }
        if (!int.TryParse(VideoLengthText, out int portNumber))
        {
            MessageText = "录像时长格式不正确";
            return false;
        }
        if (portNumber < 30 || portNumber > 600)
        {
            MessageText = $"录像时长 {portNumber} 【30-600】";
            return false;
        }
        _paraBean.VideoLength= portNumber;
        return true;
    }
}