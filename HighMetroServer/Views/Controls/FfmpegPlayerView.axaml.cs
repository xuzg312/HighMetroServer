using System;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Markup.Xaml;
using CommunityToolkit.Mvvm.Messaging;
using HighMetroServer.Message;
using HighMetroServer.ViewModels;

namespace HighMetroServer.Views.Controls;

public partial class FfmpegPlayerView : Window,IRecipient<ClosePlayVideoViewMessage>
{
    private readonly FFPlayPlayerViewNewModel _ffmpegPlayerViewModel;
    public FfmpegPlayerView()
    {
        InitializeComponent();
        _ffmpegPlayerViewModel = new FFPlayPlayerViewNewModel();
        DataContext = _ffmpegPlayerViewModel;
        WeakReferenceMessenger.Default.Register(this);
    }
    public void LoadVideo(string filePath)
    {
        Title = filePath;
        _= _ffmpegPlayerViewModel.LoadVideo(filePath);
    }
    protected override void OnClosed(EventArgs e)
    {
        base.OnClosed(e);
        Console.WriteLine("释放：FfmpegPlayerView--OnClosed");
        _ffmpegPlayerViewModel.ReleaseResource();
        WeakReferenceMessenger.Default.UnregisterAll(this);
    }
    public void Receive(ClosePlayVideoViewMessage message)
    {
        Console.WriteLine("释放：FfmpegPlayerView--Receive");
        Close();
    }
}