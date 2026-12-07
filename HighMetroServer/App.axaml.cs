using System;
using System.IO;
using Avalonia;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Markup.Xaml;
using FFmpeg.AutoGen;
using HighMetroServer.HikVision;
using HighMetroServer.ViewModels;
using HighMetroServer.Views;

namespace HighMetroServer;

public partial class App : Application
{
    public override void Initialize()
    {
        AvaloniaXamlLoader.Load(this);
    }

    public override void OnFrameworkInitializationCompleted()
    {
        if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
        {
            //LoadFFmpeg();
            var mainWindow = new MainWindow();
            mainWindow.DataContext = new MainViewModel(mainWindow);
            desktop.MainWindow = mainWindow;
        }
        base.OnFrameworkInitializationCompleted();
    }
    private void LoadFFmpeg()
    {
        string libPath;
        if (HikPlatform.IsMac)
        {
            libPath = "/opt/homebrew/Cellar/ffmpeg@8/8.1.3/lib";
        }
        else if (HikPlatform.IsLinux)
        {
            libPath = Path.Combine(AppContext.BaseDirectory, "FFmpegLib");
        }
        else
        {
            libPath = Path.Combine(AppContext.BaseDirectory, "FFmpegLib");
        }
        Console.WriteLine($"[FFmpeg] 尝试加载动态库路径: {libPath}");
        try
        {
            //DynamicallyLoadedBindings.LibrariesPath = libPath;
            //DynamicallyLoadedBindings.Initialize();
            ffmpeg.RootPath = libPath;
            Console.WriteLine($"[FFmpeg] 初始化成功，版本: {ffmpeg.av_version_info()}");
        }
        catch (Exception ex)
        {
            Console.WriteLine($"[FFmpeg] 初始化失败: {ex.Message}");
        }
    }
}