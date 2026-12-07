using System;
using System.Diagnostics;
using System.Threading;
using System.Threading.Tasks;
using Avalonia.Media.Imaging;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using CommunityToolkit.Mvvm.Messaging;
using HighMetroServer.BaseModel;
using HighMetroServer.Message;

namespace HighMetroServer.ViewModels;

public partial class FFPlayPlayerViewNewModel : ObservableObject
{
[ObservableProperty]
    public partial string MessageText { get; set; } = string.Empty;

    [ObservableProperty]
    public partial WriteableBitmap? PreviewSource { get; set; }

    private bool _isValid;
    private string _filePath = string.Empty;// 文件路径
    private Process? _ffplay;
    private bool _playState;

    public async Task LoadVideo(string filePath)
    {
        await Dispatcher.UIThread.InvokeAsync(() => { MessageText = "整理完毕，启动录像播放......";});
        _filePath = filePath;
        _isValid = true;
        NotifyCanExecuteChanged();
        Play();
    }
    // ========== 命令状态 ==========
    private bool CanPlay() => _isValid && !_playState;
    private bool CanStop() => _isValid && _playState;

    // ========== 命令 ==========
    [RelayCommand(CanExecute = nameof(CanPlay))]
    private void Play()
    {
        if (!_isValid)
        {
            MessageText = "文件下载失败，请检查对应的工控机是否正常运行。";
            return;
        }
        StopPlay();

        var args = $"-alwaysontop \"{_filePath}\"";

        _ffplay = new Process
        {
            StartInfo = new ProcessStartInfo
            {
                FileName = "ffplay",
                Arguments = args,
                UseShellExecute = false,
                RedirectStandardError = false,
                RedirectStandardOutput = false
            }
        };
        _playState = true;
        NotifyCanExecuteChanged();
        _ffplay.Start();
    }

    [RelayCommand(CanExecute = nameof(CanStop))]
    private void Stop()
    {
        StopPlay();
    }

    [RelayCommand]
    private void Exit()
    {
        StopPlay();
        WeakReferenceMessenger.Default.Send(new ClosePlayVideoViewMessage());
    }
    private void StopPlay()
    {
        if (_ffplay != null && !_ffplay.HasExited)
        {
            _ffplay.Kill(true);
            _ffplay.WaitForExit(500);
        }
        _ffplay?.Dispose();
        _ffplay = null;
        _playState = false;
        NotifyCanExecuteChanged();
    }
    // ========== 辅助方法 ==========
    private void NotifyCanExecuteChanged()
    {
        Dispatcher.UIThread.Post(() =>
        {
            PlayCommand.NotifyCanExecuteChanged();
            StopCommand.NotifyCanExecuteChanged();
        });
    }

    public void ReleaseResource()
    {
        StopPlay();
        Console.WriteLine("释放:FFPlayPlayerViewNewModel->ReleaseResource！");
    }
}