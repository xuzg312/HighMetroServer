using System;
using System.Buffers;
using System.Collections.Generic;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Media.Imaging;
using Avalonia.Platform;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using CommunityToolkit.Mvvm.Messaging;
using FFmpeg.AutoGen;
using HighMetroServer.Message;

namespace HighMetroServer.ViewModels;

public partial class FfmpegPlayerViewModel : ObservableObject
{
    [ObservableProperty]
    public partial string MessageText { get; set; } = string.Empty;

    [ObservableProperty]
    public partial WriteableBitmap? PreviewSource { get; set; }

    private WriteableBitmap? _wbA;
    private WriteableBitmap? _wbB;
    private WriteableBitmap? _stopSource;

    private const int SwsFastBilinear = 1;
    private string _filePath=string.Empty;
    
    private unsafe AVFormatContext* _formatContext;
    private unsafe AVCodecContext* _codecContext;
    private unsafe SwsContext* _swsContext;
    private int _videoStreamIndex = -1;
    private CancellationTokenSource? _cts;
    private Task? _decodeTask;
    private int _width;
    private int _height;
    private unsafe byte* _buffer;
    private byte[]? _backBuffer;
    private readonly SemaphoreSlim _playLock = new(1, 1);
    private readonly List<WriteableBitmap> _pendingDispose = [];
    private int _ffmpegLinesize;

    public async Task LoadVideo(string filePath)
    {
        await Dispatcher.UIThread.InvokeAsync(() => { MessageText = "整理完毕，启动录像播放......";});
        _filePath = filePath;
        await StartPlayAsync();
    }
    [RelayCommand]
    private async Task Play()
    {
        await StartPlayAsync();
    }
    [RelayCommand]
    private async Task Stop()
    {
        await _playLock.WaitAsync();
        try
        {
            unsafe
            {
                if (_decodeTask == null && _formatContext == null)
                    return;
            }
            await CaptureStopFrameAsync();
            
            await InternalStopAsync(false);
            
            await Dispatcher.UIThread.InvokeAsync(() =>
            {
                PreviewSource = null;
                PreviewSource = _stopSource;
            }, DispatcherPriority.Render);
        }
        finally
        {
            _playLock.Release();
        }
    }
    [RelayCommand]
    private async Task Exit()
    {
        await ShutdownAsync();
        WeakReferenceMessenger.Default.Send(new ClosePlayVideoViewMessage());
    }
    private async Task StartPlayAsync()
    {
        await _playLock.WaitAsync();
        try
        {
            await InternalStopAsync(true);
            _cts = new CancellationTokenSource();
            OpenAndPlay();
            _decodeTask =  Task.Run(() => DecodeLoop(_cts.Token), _cts.Token);
        }
        catch (Exception ex)
        {
            await Dispatcher.UIThread.InvokeAsync(() =>
            {
                MessageText = $"播放异常: {ex.Message}";
            });
            await InternalStopAsync(close: true);
        }
        finally
        {
            _playLock.Release();
        }
    }
    private async Task CaptureStopFrameAsync()
    {
        WriteableBitmap? bitmap = null;
        await Dispatcher.UIThread.InvokeAsync(() =>
        {
            var currentSource = PreviewSource;
            if (currentSource == null)
                return;
            try
            {
                var stopBitmap = new WriteableBitmap(
                    currentSource.PixelSize,
                    currentSource.Dpi,
                    PixelFormat.Bgra8888,
                    AlphaFormat.Opaque);

                using (var srcFb = currentSource.Lock())
                using (var dstFb = stopBitmap.Lock())
                {
                    unsafe
                    {
                        Buffer.MemoryCopy(
                            (void*)srcFb.Address,
                            (void*)dstFb.Address,
                            dstFb.Size.Height * dstFb.RowBytes,
                            srcFb.Size.Height * srcFb.RowBytes);
                    }
                }
                bitmap = stopBitmap;
            }
            catch
            {
                // 拷贝失败就放弃定格，不影响停止流程
            }
        }, DispatcherPriority.Render);

        // 替换旧的定格图，旧的延迟销毁
        var old = _stopSource;
        _stopSource = bitmap;
        if (old != null)
            _pendingDispose.Add(old);
    }
    private unsafe void OpenAndPlay()
    {
        // 1. 打开视频文件
        fixed (AVFormatContext** pFormatContext = &_formatContext)
        {
            if (ffmpeg.avformat_open_input(pFormatContext, _filePath, null, null) < 0)
            {
                throw new Exception($"无法打开视频文件: {_filePath}");
            }
        }
        if (ffmpeg.avformat_find_stream_info(_formatContext, null) < 0)
        {
            throw new Exception("无法获取流信息");
        }
        // 2. 寻找视频流
        for (var i = 0; i < _formatContext->nb_streams; i++)
        {
            if (_formatContext->streams[i]->codecpar->codec_type == AVMediaType.AVMEDIA_TYPE_VIDEO)
            {
                _videoStreamIndex = i;
                break;
            }
        }
        if (_videoStreamIndex < 0)
        {
            throw new Exception("未找到视频流");
        }
        var codecPar = _formatContext->streams[_videoStreamIndex]->codecpar;
        var codec = ffmpeg.avcodec_find_decoder(codecPar->codec_id);
        if (codec == null)
        {
            throw new Exception("解码器未发现！");
        }
        _codecContext = ffmpeg.avcodec_alloc_context3(codec);
        ffmpeg.avcodec_parameters_to_context(_codecContext, codecPar);

        if (ffmpeg.avcodec_open2(_codecContext, codec, null) < 0)
        {
            throw new Exception("无法打开解码器");
        }
        _width = _codecContext->width;
        _height = _codecContext->height;

        // 4. 初始化图像格式转换上下文 (将 YUV420P 转换为 BGRA)
        _swsContext = ffmpeg.sws_getContext(
            _width, _height, _codecContext->pix_fmt,
            _width, _height, AVPixelFormat.AV_PIX_FMT_BGRA,
            SwsFastBilinear, null, null, null);
        
        // 分配内存缓冲区
        int bufferSize = ffmpeg.av_image_get_buffer_size(AVPixelFormat.AV_PIX_FMT_BGRA, _width, _height, 1);
        _buffer = (byte*)ffmpeg.av_malloc((ulong)bufferSize);
        
        var dstData = new byte_ptrArray4();
        var dstLinesize = new int_array4();
        ffmpeg.av_image_fill_arrays(
            ref dstData, 
            ref dstLinesize, 
            _buffer, 
            AVPixelFormat.AV_PIX_FMT_BGRA, 
            _width, 
            _height, 
            1);
        _ffmpegLinesize = dstLinesize[0];
    }
    private unsafe void DecodeLoop(CancellationToken token)
    {
        var packet = ffmpeg.av_packet_alloc();
        var frame = ffmpeg.av_frame_alloc();
        var convertedFrame = ffmpeg.av_frame_alloc();
        try
        {
            convertedFrame->data[0] = _buffer;
            convertedFrame->linesize[0] = _ffmpegLinesize; // BGRA 每像素 4 字节
            convertedFrame->format = (int)AVPixelFormat.AV_PIX_FMT_BGRA;
            convertedFrame->width = _width;
            convertedFrame->height = _height;
            _backBuffer = new byte[_width * _height * 4];
            
            var timeBase = _formatContext->streams[_videoStreamIndex]->time_base;
            var sw = Stopwatch.StartNew();
            long firstPts = -1;
            double firstPtsTimeSeconds = 0;

            while (!token.IsCancellationRequested)
            {
                if (ffmpeg.av_read_frame(_formatContext, packet) < 0)
                    break;
                if (packet->stream_index == _videoStreamIndex)
                {
                    if (packet->pts != ffmpeg.AV_NOPTS_VALUE)
                    {
                        var ptsSeconds = packet->pts * (double)timeBase.num / timeBase.den;
            
                        if (firstPts < 0)
                        {
                            firstPts = packet->pts;
                            firstPtsTimeSeconds = ptsSeconds;
                            sw.Restart();
                        }
                        else
                        {
                            var targetElapsed = ptsSeconds - firstPtsTimeSeconds;
                            var actualElapsed = sw.Elapsed.TotalSeconds;
                
                            // 如果解码速度比实际播放速度快，就让线程睡一会儿
                            var delayMs = (int)((targetElapsed - actualElapsed) * 1000);
                            if (delayMs > 0 && delayMs < 1000)
                            {
                                // 使用等待信号，既能控速，又能响应取消按钮
                                if (_cts != null && _cts.Token.WaitHandle.WaitOne(delayMs))
                                {
                                    break; // 收到取消信号，立即退出
                                }
                            }
                        }
                    }
                    if (ffmpeg.avcodec_send_packet(_codecContext, packet) == 0)
                    {
                        while (true)
                        {
                            var receiveRet = ffmpeg.avcodec_receive_frame(_codecContext, frame);
                            if (receiveRet == ffmpeg.AVERROR(ffmpeg.EAGAIN) || receiveRet == ffmpeg.AVERROR_EOF)
                                break;
                            if (receiveRet < 0)
                                break;
                            ffmpeg.sws_scale(
                                _swsContext,
                                frame->data, 
                                frame->linesize, 
                                0, 
                                _height,
                                convertedFrame->data, 
                                convertedFrame->linesize);
                            var useA = ReferenceEquals(PreviewSource, _wbA);
                            var useSource = useA ? _wbB : _wbA;
                            if (useSource == null || useSource.PixelSize.Width != _width)
                            {
                                if (useSource != null)
                                    _pendingDispose.Add(useSource);
                                useSource = new WriteableBitmap(
                                    new PixelSize(_width, _height),
                                    new Vector(96, 96),
                                    PixelFormat.Bgra8888,
                                    AlphaFormat.Opaque);
                                if (useA)
                                    _wbB = useSource;
                                else
                                    _wbA = useSource;
                            }
                            var targetBytesPerLine = _width * 4;
                            fixed (byte* destPtr = _backBuffer)
                            {
                                for (var y = 0; y < _height; y++)
                                {
                                    var srcRow = convertedFrame->data[0] + y * _ffmpegLinesize;
                                    var dstRow = destPtr + y * targetBytesPerLine;
                                    Buffer.MemoryCopy(srcRow, dstRow, targetBytesPerLine, targetBytesPerLine);
                                }
                            }
                            var frameBufferCopy = ArrayPool<byte>.Shared.Rent(_backBuffer.Length);
                            Buffer.BlockCopy(_backBuffer, 0, frameBufferCopy, 0, _backBuffer.Length);
                            var capturedSource = useSource;
                            Dispatcher.UIThread.Post(() =>
                            {
                                try
                                {
                                    if (token.IsCancellationRequested)
                                    {
                                        return;
                                    }
                                    using (var fb = capturedSource.Lock())
                                    {
                                        for (var y = 0; y < _height; y++)
                                        {
                                            Marshal.Copy(frameBufferCopy, 
                                                y * _width * 4, 
                                                fb.Address + y * fb.RowBytes, 
                                                _width * 4);
                                        }
                                    }
                                    PreviewSource = capturedSource;
                                }
                                catch
                                {
                                    //位图被销毁等异常，忽略，避免崩溃
                                }
                                finally
                                {
                                    ArrayPool<byte>.Shared.Return(frameBufferCopy);
                                }
                            }, DispatcherPriority.Render);                            
                            ffmpeg.av_frame_unref(frame);
                        }
                    }
                }
                ffmpeg.av_packet_unref(packet);
            }
        }
        catch (Exception ex)
        {
            Dispatcher.UIThread.Post(() =>
            {
                MessageText = $"[DecodeLoop] 异常: {ex.Message} ";
            });
        }
        finally
        {
            ffmpeg.av_frame_free(&convertedFrame);
            ffmpeg.av_frame_free(&frame);
            ffmpeg.av_packet_free(&packet);
        }
    }
    private async Task InternalStopAsync(bool close)
    {
        var cts = _cts;
        var task = _decodeTask;
        _cts = null;
        _decodeTask = null;
        if (cts != null)
        {
            await cts.CancelAsync();
        }
        if (task != null)
        {
            try { await task; }
            catch { /* 忽略 */ }
        }
        cts?.Dispose();
        unsafe
        {
            if (_swsContext != null)
            {
                ffmpeg.sws_freeContext(_swsContext);
                _swsContext = null;
            }

            if (_codecContext != null)
            {
                fixed (AVCodecContext** pCodecCtx = &_codecContext)
                {
                    ffmpeg.avcodec_free_context(pCodecCtx);
                }
                _codecContext = null;
            }

            if (_formatContext != null)
            {
                fixed (AVFormatContext** pFmtCtx = &_formatContext)
                {
                    ffmpeg.avformat_close_input(pFmtCtx);
                }
                _formatContext = null;
            }

            if (_buffer != null)
            {
                ffmpeg.av_free(_buffer);
                _buffer = null;
            }
        }
        _backBuffer = null;
        if (close)
        {
            // 窗口关闭 / 全新播放前，清空所有
            var oldA = _wbA; _wbA = null;
            var oldB = _wbB; _wbB = null;
            var oldStop = _stopSource; _stopSource = null;

            // UI 上不再持有引用后再销毁
            await Dispatcher.UIThread.InvokeAsync(() =>
            {
                PreviewSource = null;
                oldA?.Dispose();
                oldB?.Dispose();
                oldStop?.Dispose();
                foreach (var b in _pendingDispose)
                    b.Dispose();
                _pendingDispose.Clear();
            }, DispatcherPriority.Render);
        }
        else
        {
            // 停止播放时，旧的 _wbA/_wbB 可能仍被渲染管线引用，延迟销毁
            if (_wbA != null) { _pendingDispose.Add(_wbA); _wbA = null; }
            if (_wbB != null) { _pendingDispose.Add(_wbB); _wbB = null; }
        }
    }
    public void ReleaseResource()
    {
        _= ShutdownAsync();
        Console.WriteLine("释放:FfmpegPlayerViewModel->ReleaseResource！");
    }
    private async Task ShutdownAsync()
    {
        await _playLock.WaitAsync();
        try
        {
            await InternalStopAsync(close: true);
        }
        finally
        {
            _playLock.Release();
        }
    }
}