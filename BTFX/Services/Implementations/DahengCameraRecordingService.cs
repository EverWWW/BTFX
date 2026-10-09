using System.Buffers;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Threading.Channels;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using BTFX.Models.Camera;
using BTFX.Services.Interfaces;
using GxIAPINET;

namespace BTFX.Services.Implementations;

public sealed class DahengCameraRecordingService : ICameraRecordingService
{
    private enum RecordingEncoderMode
    {
        CpuLibx264,
        NvidiaNvenc
    }

    private readonly DahengCameraRuntime _runtime;
    private readonly ICameraCaptureSettingsService _settingsService;
    private readonly IDameTriggerService _dameTriggerService;

    public DahengCameraRecordingService(
        DahengCameraRuntime runtime,
        ICameraCaptureSettingsService settingsService,
        IDameTriggerService dameTriggerService)
    {
        _runtime = runtime;
        _settingsService = settingsService;
        _dameTriggerService = dameTriggerService;
    }

    public async Task<IReadOnlyList<CameraRecordingResult>> RecordAsync(
        CameraRecordingOptions options,
        IProgress<string>? logProgress = null,
        CancellationToken cancellationToken = default)
    {
        ValidateOptions(options);
        logProgress = new RecordingDiagnosticProgress(logProgress);

        var saveDirectory = Path.GetFullPath(options.SaveDirectory);
        Directory.CreateDirectory(saveDirectory);

        var slots = new List<DahengRecordingSlot>();
        IDameTriggerSession? triggerSession = null;

        try
        {
            var settings = _settingsService.Load();
            var usesHardwareTrigger = settings.ResolveDahengSyncMode() == DahengCameraSyncMode.DameE3014Nh;
            var timestamp = DateTime.Now.ToString("yyyyMMdd_HHmmss");
            var targetFrameRate = Math.Min(90, Math.Max(1, options.FrameRate));
            var targetFrameCount = Math.Max(1, targetFrameRate * Math.Max(1, options.DurationSeconds));
            var encoderMode = await Task.Run(
                () => ResolveRecordingEncoder(options.FfmpegPath),
                cancellationToken).ConfigureAwait(false);

            Report(logProgress, "STAGE:PREPARING");
            Report(logProgress, "准备大恒相机录制");
            Report(logProgress, $"规格: {options.VideoSize} @ {targetFrameRate}fps, {options.DurationSeconds}s");
            Report(logProgress, usesHardwareTrigger ? "同步方式: DAM-E3014NH 硬件触发" : "同步方式: 软件同步");
            Report(logProgress, $"录制编码器: {GetRecordingEncoderName(encoderMode)}");
            Report(logProgress, options.PreviewFrameReceived is null
                ? "录制预览：已禁用，仅录制视频。"
                : "录制预览：已启用。");

            if (usesHardwareTrigger)
            {
                triggerSession = await Task.Run(
                    () => _dameTriggerService.PrepareFinitePulse(
                        settings.DameTrigger,
                        targetFrameRate,
                        targetFrameCount),
                    cancellationToken).ConfigureAwait(false);
                Report(logProgress, $"同步触发器已连接：{triggerSession.DeviceModel}");
            }

            var preparationWatch = Stopwatch.StartNew();
            await Task.Run(() =>
            {
                _runtime.Execute(factory =>
                {
                    foreach (var serialNumber in options.CameraNames)
                    {
                        cancellationToken.ThrowIfCancellationRequested();
                        options.TransformOptionsByCameraName.TryGetValue(serialNumber, out var transformOptions);

                        var slot = new DahengRecordingSlot(
                            factory,
                            serialNumber,
                            options.FfmpegPath,
                            saveDirectory,
                            timestamp,
                            options.VideoSize,
                            targetFrameRate,
                            targetFrameCount,
                            encoderMode,
                            usesHardwareTrigger,
                            settings.DameTrigger.TriggerSource,
                            settings.DameTrigger.TriggerActivation,
                            transformOptions ?? new CameraTransformOptions(),
                            options.PreviewFrameReceived,
                            line => Report(logProgress, line));
                        slots.Add(slot);
                        slot.OpenAndPrepare();
                    }
                });
            }, cancellationToken).ConfigureAwait(false);
            preparationWatch.Stop();

            var startAt = DahengRecordingSchedule.StartStreamsThenResolveStartAt(
                slots.Select(slot => (Action)slot.StartAcquisition).ToList(),
                options.ScheduledStartAtUtc ?? DateTimeOffset.UtcNow,
                () => DateTimeOffset.UtcNow,
                TimeSpan.FromMilliseconds(500));
            var endAt = startAt.AddSeconds(options.DurationSeconds);
            Report(logProgress, $"STAGE:COUNTDOWN:{startAt:O}");
            Report(logProgress, $"大恒录制准备完成，耗时 {preparationWatch.Elapsed.TotalSeconds:0.000}s");
            foreach (var slot in slots)
            {
                slot.BeginRecording(startAt, endAt);
            }

            var startDelay = startAt - DateTimeOffset.UtcNow;
            if (startDelay > TimeSpan.Zero)
            {
                await Task.Delay(startDelay, cancellationToken).ConfigureAwait(false);
            }

            Report(logProgress, "STAGE:RECORD_START");

            var recordingEndAt = endAt;
            if (usesHardwareTrigger)
            {
                triggerSession!.Start();
                recordingEndAt = DateTimeOffset.UtcNow.AddSeconds(options.DurationSeconds);
                Report(logProgress, $"同步触发器开始输出 {targetFrameCount} 个脉冲");
            }

            await TrackRecordingAsync(
                slots,
                targetFrameCount,
                recordingEndAt,
                usesHardwareTrigger,
                triggerSession,
                logProgress,
                cancellationToken).ConfigureAwait(false);

            triggerSession?.Stop();
            await Task.WhenAll(slots.Select(slot => slot.StopRecordingAsync(fillRemaining: !usesHardwareTrigger))).ConfigureAwait(false);

            if (usesHardwareTrigger)
            {
                var incompleteSlots = slots
                    .Where(slot => slot.QueuedFrameCount != targetFrameCount || slot.WrittenFrameCount != targetFrameCount)
                    .ToList();
                if (incompleteSlots.Count > 0)
                {
                    var frameCounts = string.Join(
                        "，",
                        incompleteSlots.Select(slot =>
                            $"{slot.SerialNumber}:入队{slot.QueuedFrameCount}/写入{slot.WrittenFrameCount}/目标{targetFrameCount}"));
                    throw new InvalidOperationException(
                        $"硬件同步录制帧数不完整：{frameCounts}。请检查触发线、触发边沿和主机写入性能。");
                }
            }

            Report(logProgress, "STAGE:RECORD_DONE");
            Report(logProgress, "大恒录制阶段完成");
            Report(logProgress, "STAGE:TRANSCODE_START");
            for (var index = 0; index < slots.Count; index++)
            {
                var completedSlots = index;
                await slots[index].FinalizeVideoAsync(
                    percent => Report(logProgress, $"STAGE:TRANSCODE_PROGRESS:{(completedSlots * 100 + percent) / slots.Count}"),
                    cancellationToken).ConfigureAwait(false);
            }
            Report(logProgress, "STAGE:DONE");

            return slots
                .Select(slot => new CameraRecordingResult(slot.SerialNumber, string.Empty, slot.OutputPath))
                .ToList();
        }
        catch (Exception ex)
        {
            Report(logProgress, $"ERROR:{ex.GetType().Name}:{FlattenExceptionMessage(ex)}");
            triggerSession?.Stop();
            await Task.WhenAll(slots.Select(slot => slot.StopRecordingAsync(fillRemaining: false))).ConfigureAwait(false);

            throw;
        }
        finally
        {
            triggerSession?.Dispose();
            foreach (var slot in slots)
            {
                slot.Dispose();
            }
        }
    }

    private static async Task TrackRecordingAsync(
        IReadOnlyList<DahengRecordingSlot> slots,
        int targetFrameCount,
        DateTimeOffset endAt,
        bool waitForHardwareFrames,
        IDameTriggerSession? triggerSession,
        IProgress<string>? logProgress,
        CancellationToken cancellationToken)
    {
        var timeoutAt = endAt.AddSeconds(waitForHardwareFrames ? 2 : 8);
        var nextTriggerDiagnosticAt = DateTimeOffset.MinValue;
        while (!cancellationToken.IsCancellationRequested)
        {
            var status = string.Join("，", slots.Select(slot => $"{slot.SerialNumber}:{slot.QueuedFrameCount}/{targetFrameCount}"));
            Report(logProgress, $"大恒录制中 {status}");

            if (triggerSession is not null && DateTimeOffset.UtcNow >= nextTriggerDiagnosticAt)
            {
                try
                {
                    Report(logProgress, $"同步触发器剩余脉冲：{triggerSession.GetRemainingPulseCount()}/{targetFrameCount}");
                }
                catch (Exception ex)
                {
                    Report(logProgress, $"读取同步触发器剩余脉冲失败：{ex.Message}");
                }

                nextTriggerDiagnosticAt = DateTimeOffset.UtcNow.AddSeconds(1);
            }

            if (slots.All(slot => slot.QueuedFrameCount >= targetFrameCount))
            {
                break;
            }

            if (!waitForHardwareFrames && DateTimeOffset.UtcNow >= endAt.AddMilliseconds(300))
            {
                break;
            }

            if (DateTimeOffset.UtcNow >= timeoutAt)
            {
                Report(logProgress, $"大恒录制超时：{status}");
                break;
            }

            await Task.Delay(100, cancellationToken);
        }
    }

    private static void ValidateOptions(CameraRecordingOptions options)
    {
        if (string.IsNullOrWhiteSpace(options.FfmpegPath) || !File.Exists(options.FfmpegPath))
        {
            throw new FileNotFoundException("找不到 ffmpeg.exe，请检查路径。", options.FfmpegPath);
        }

        if (options.CameraNames.Count == 0 || options.CameraNames.Any(string.IsNullOrWhiteSpace))
        {
            throw new ArgumentException("至少需要配置一个有效的大恒相机 SN。", nameof(options));
        }

        if (options.CameraNames.Distinct(StringComparer.OrdinalIgnoreCase).Count() != options.CameraNames.Count)
        {
            throw new ArgumentException("侧面相机和正面相机不能使用同一个大恒相机 SN。", nameof(options));
        }
    }

    private static void Report(IProgress<string>? progress, string message) => progress?.Report(message);

    private static string FlattenExceptionMessage(Exception exception)
    {
        var messages = new List<string>();
        for (var current = exception; current is not null; current = current.InnerException)
        {
            if (!string.IsNullOrWhiteSpace(current.Message)
                && !messages.Contains(current.Message, StringComparer.Ordinal))
            {
                messages.Add(current.Message.Trim());
            }
        }

        return string.Join(" | ", messages);
    }

    private sealed class DahengRecordingSlot : IDisposable
    {
        private const int RecordingQueueCapacity = 24;
        private const ulong AcquisitionBufferCount = 48;
        private static readonly TimeSpan RecordingPreviewInterval = TimeSpan.FromMilliseconds(100);
        private readonly object _convertLock = new();
        private readonly object _lastFrameLock = new();
        private readonly object _previewUiLock = new();
        private readonly IGXFactory _factory;
        private readonly string _ffmpegPath;
        private readonly string _saveDirectory;
        private readonly string _timestamp;
        private readonly string _resolution;
        private readonly int _frameRate;
        private readonly int _targetFrameCount;
        private readonly RecordingEncoderMode _encoderMode;
        private readonly bool _usesHardwareTrigger;
        private readonly string _triggerSource;
        private readonly string _triggerActivation;
        private readonly CameraTransformOptions _transformOptions;
        private readonly Action<string, ImageSource>? _previewFrameReceived;
        private readonly Action<string> _log;
        private IGXDevice? _device;
        private IGXStream? _stream;
        private IGXFeatureControl? _featureControl;
        private IGXImageFormatConvert? _formatConvert;
        private IntPtr _convertBuffer = IntPtr.Zero;
        private ulong _convertBufferSize;
        private ArrayPool<byte>? _recordingBufferPool;
        private Channel<DahengFramePacket>? _recordingChannel;
        private Task? _writerTask;
        private Process? _process;
        private string _capturePath = string.Empty;
        private DateTimeOffset _recordingStartAt;
        private int _nextFrameIndex;
        private PooledFrameLease? _lastFrameLease;
        private int _lastFrameLength;
        private byte[]? _previewUiBuffer;
        private bool _previewUiFramePending;
        private bool _previewDisposed;
        private PooledBgrFrame? _latestPreviewFrame;
        private long _previewRenderedFrameCount;
        private WriteableBitmap? _previewBitmap;
        private int _previewBitmapWidth;
        private int _previewBitmapHeight;
        private bool _previewBitmapAssigned;
        private DateTimeOffset _lastPreviewFrameAt = DateTimeOffset.MinValue;
        private DateTimeOffset? _firstRecordingFrameAt;
        private long _timestampTickFrequency;
        private ulong _firstFrameId;
        private ulong _lastFrameId;
        private ulong _firstDeviceTimestamp;
        private ulong _lastDeviceTimestamp;
        private long _missingFrameIdCount;
        private long _capturedFrameCount;
        private long _queuedFrameCount;
        private long _writtenFrameCount;
        private long _duplicatedFrameCount;
        private long _queuePressureCount;
        private long _queueDepth;
        private long _queuePeakDepth;
        private bool _isRecording;

        public DahengRecordingSlot(
            IGXFactory factory,
            string serialNumber,
            string ffmpegPath,
            string saveDirectory,
            string timestamp,
            string resolution,
            int frameRate,
            int targetFrameCount,
            RecordingEncoderMode encoderMode,
            bool usesHardwareTrigger,
            string triggerSource,
            string triggerActivation,
            CameraTransformOptions transformOptions,
            Action<string, ImageSource>? previewFrameReceived,
            Action<string> log)
        {
            _factory = factory;
            SerialNumber = serialNumber;
            _ffmpegPath = ffmpegPath;
            _saveDirectory = saveDirectory;
            _timestamp = timestamp;
            _resolution = resolution;
            _frameRate = frameRate;
            _targetFrameCount = targetFrameCount;
            _encoderMode = encoderMode;
            _usesHardwareTrigger = usesHardwareTrigger;
            _triggerSource = triggerSource;
            _triggerActivation = triggerActivation;
            _transformOptions = transformOptions;
            _previewFrameReceived = previewFrameReceived;
            _log = log;
        }

        public string SerialNumber { get; }

        public string OutputPath { get; private set; } = string.Empty;

        public long QueuedFrameCount => Interlocked.Read(ref _queuedFrameCount);

        public long WrittenFrameCount => Interlocked.Read(ref _writtenFrameCount);

        public void OpenAndPrepare()
        {
            try
            {
                DahengRecordingRetry.Execute(
                    maxAttempts: 3,
                    action: OpenDeviceAndStream,
                    waitBeforeRetry: attempt =>
                    {
                        CloseDeviceAndStream();
                        Thread.Sleep(250 * attempt);
                    });
            }
            catch (Exception ex)
            {
                CloseDeviceAndStream();
                throw new InvalidOperationException(
                    $"大恒相机 {SerialNumber} 的采集流打开失败，请稍候重试或重新连接相机。",
                    ex);
            }

            ConfigureDevice();

            var sourceWidth = (int)TryReadInt(_featureControl, "Width", 2048);
            var sourceHeight = (int)TryReadInt(_featureControl, "Height", 1536);
            _timestampTickFrequency = TryReadInt(_featureControl, "TimestampTickFrequency", 0);
            var frameLength = checked(sourceWidth * sourceHeight * 3);
            _recordingBufferPool = ArrayPool<byte>.Create(frameLength, RecordingQueueCapacity + 4);
            OutputPath = Path.Combine(_saveDirectory, $"{_timestamp}_Daheng_{SafeFileName(SerialNumber)}.mp4");
            _capturePath = string.IsNullOrEmpty(BuildVideoFilter(_transformOptions))
                ? OutputPath
                : Path.ChangeExtension(OutputPath, ".capture.mp4");

            _recordingChannel = Channel.CreateBounded<DahengFramePacket>(new BoundedChannelOptions(RecordingQueueCapacity)
            {
                SingleReader = true,
                SingleWriter = true,
                FullMode = BoundedChannelFullMode.Wait
            });
            var process = StartFfmpegProcess(
                _ffmpegPath,
                _capturePath,
                sourceWidth,
                sourceHeight,
                _frameRate,
                _encoderMode,
                _log);
            _process = process;
            var recordingChannel = _recordingChannel;
            _writerTask = Task.Run(() => WriteFramesAsync(process, recordingChannel));
            _log($"大恒相机 {SerialNumber} 录制管道已准备：{OutputPath}");
            _log($"大恒录制优化 v2：原方向采集，录制格式 {(_encoderMode == RecordingEncoderMode.NvidiaNvenc ? "bgr0/NVENC" : "yuv420p/CPU")}，旋转翻转延后处理={_capturePath != OutputPath}。");
        }

        public async Task FinalizeVideoAsync(Action<int> progress, CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (_capturePath == OutputPath)
            {
                progress(100);
                return;
            }

            var temporaryPath = Path.ChangeExtension(OutputPath, ".partial.mp4");
            using var process = new Process
            {
                StartInfo = new ProcessStartInfo(_ffmpegPath)
                {
                    UseShellExecute = false, CreateNoWindow = true,
                    RedirectStandardOutput = true, RedirectStandardError = true
                }
            };
            foreach (var argument in BuildFinalizeArguments(_capturePath, temporaryPath, _transformOptions,
                         _encoderMode == RecordingEncoderMode.NvidiaNvenc))
            {
                process.StartInfo.ArgumentList.Add(argument);
            }

            _log($"大恒相机 {SerialNumber} 开始整理视频方向：{_capturePath}");
            process.Start();
            using var registration = cancellationToken.Register(() => TryKill(process));
            var errorTask = process.StandardError.ReadToEndAsync();
            try
            {
                while (await process.StandardOutput.ReadLineAsync(cancellationToken).ConfigureAwait(false) is { } line)
                {
                    if (line.StartsWith("frame=", StringComparison.Ordinal)
                        && int.TryParse(line[6..].Trim(), out var frame))
                    {
                        progress((int)Math.Clamp(frame * 100L / _targetFrameCount, 0, 99));
                    }
                }

                await process.WaitForExitAsync(cancellationToken).ConfigureAwait(false);
                var error = await errorTask.ConfigureAwait(false);
                cancellationToken.ThrowIfCancellationRequested();
                if (process.ExitCode != 0 || !File.Exists(temporaryPath) || new FileInfo(temporaryPath).Length == 0)
                {
                    throw new IOException($"大恒相机 {SerialNumber} 视频方向整理失败：{error}");
                }

                File.Move(temporaryPath, OutputPath, overwrite: true);
                File.Delete(_capturePath);
                progress(100);
                _log($"大恒相机 {SerialNumber} 视频方向整理完成：{OutputPath}");
            }
            finally
            {
                TryKill(process);
                await process.WaitForExitAsync().ConfigureAwait(false);
                await errorTask.ConfigureAwait(false);
                // Preserve the complete capture if cancellation or transformation fails.
                if (File.Exists(temporaryPath))
                {
                    File.Delete(temporaryPath);
                }
            }
        }

        private void OpenDeviceAndStream()
        {
            _device = _factory.OpenDeviceBySN(SerialNumber, GX_ACCESS_MODE.GX_ACCESS_EXCLUSIVE)
                      ?? throw new InvalidOperationException($"未能打开大恒相机 {SerialNumber}。");
            _featureControl = _device.GetRemoteFeatureControl()
                              ?? throw new InvalidOperationException($"未能读取大恒相机 {SerialNumber} 的功能控制器。");
            _stream = _device.OpenStream(0)
                      ?? throw new InvalidOperationException($"未能打开大恒相机 {SerialNumber} 的采集流。");
            ConfigureStreamBuffers(_stream);
            _formatConvert = _factory.CreateImageFormatConvert()
                             ?? throw new InvalidOperationException("未能创建大恒图像格式转换器。");
        }

        private void ConfigureStreamBuffers(IGXStream stream)
        {
            try
            {
                stream.SetAcqusitionBufferNumber(AcquisitionBufferCount);
                _log($"大恒相机 {SerialNumber} 采集缓冲数已设置为 {AcquisitionBufferCount}。");
            }
            catch (Exception ex)
            {
                _log($"大恒相机 {SerialNumber} 采集缓冲数设置失败：{ex.Message}");
            }

            try
            {
                var streamFeatures = stream.GetFeatureControl();
                if (streamFeatures.IsImplemented("StreamBufferHandlingMode")
                    && streamFeatures.IsWritable("StreamBufferHandlingMode"))
                {
                    streamFeatures.GetEnumFeature("StreamBufferHandlingMode").SetValue("OldestFirst");
                }
            }
            catch (Exception ex)
            {
                _log($"大恒相机 {SerialNumber} 流缓冲策略设置失败：{ex.Message}");
            }
        }

        private void CloseDeviceAndStream()
        {
            try
            {
                _stream?.Close();
            }
            catch
            {
            }

            try
            {
                _device?.Close();
            }
            catch
            {
            }

            _stream = null;
            _device = null;
            _featureControl = null;
            _formatConvert = null;
        }

        public void BeginRecording(DateTimeOffset startAt, DateTimeOffset endAt)
        {
            _recordingStartAt = startAt;
            _nextFrameIndex = 0;
            ReleaseLastFrame();
            _lastFrameLength = 0;
            _firstRecordingFrameAt = null;
            _firstFrameId = 0;
            _lastFrameId = 0;
            _firstDeviceTimestamp = 0;
            _lastDeviceTimestamp = 0;
            Interlocked.Exchange(ref _capturedFrameCount, 0);
            Interlocked.Exchange(ref _missingFrameIdCount, 0);
            Interlocked.Exchange(ref _queuedFrameCount, 0);
            Interlocked.Exchange(ref _writtenFrameCount, 0);
            Interlocked.Exchange(ref _duplicatedFrameCount, 0);
            Interlocked.Exchange(ref _queuePressureCount, 0);
            Interlocked.Exchange(ref _queueDepth, 0);
            Interlocked.Exchange(ref _queuePeakDepth, 0);
            _isRecording = true;
        }

        public void StartAcquisition()
        {
            if (_stream is null || _featureControl is null)
            {
                return;
            }

            _stream.RegisterCaptureCallback(this, OnFrameCallback);
            _stream.StartGrab();
            _featureControl.GetCommandFeature("AcquisitionStart").Execute();
        }

        public async Task StopRecordingAsync(bool fillRemaining)
        {
            _isRecording = false;
            lock (_previewUiLock)
            {
                _latestPreviewFrame?.Lease.Release();
                _latestPreviewFrame = null;
            }
            try
            {
                _featureControl?.GetCommandFeature("AcquisitionStop").Execute();
            }
            catch
            {
            }

            try
            {
                _stream?.StopGrab();
                _stream?.UnregisterCaptureCallback();
            }
            catch
            {
            }

            if (fillRemaining)
            {
                await QueueRemainingFramesAsync().ConfigureAwait(false);
            }

            var channel = _recordingChannel;
            var process = _process;
            var writerTask = _writerTask;
            Exception? finishFailure = null;
            _recordingChannel = null;
            _process = null;
            _writerTask = null;

            try
            {
                channel?.Writer.TryComplete();
                if (writerTask is not null)
                {
                    await writerTask.WaitAsync(TimeSpan.FromSeconds(20));
                }
            }
            catch (Exception ex)
            {
                finishFailure = ex;
                TryKill(process);
            }

            try
            {
                if (process is not null && !process.HasExited)
                {
                    await process.StandardInput.BaseStream.FlushAsync();
                    process.StandardInput.Close();
                    await process.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(20));
                }

                if (process is not null && process.HasExited && process.ExitCode != 0)
                {
                    finishFailure ??= new IOException($"FFmpeg 退出码：{process.ExitCode}");
                }
            }
            catch (Exception ex)
            {
                finishFailure ??= ex;
                TryKill(process);
            }
            finally
            {
                process?.Dispose();
            }

            ReleaseLastFrame();
            _log(
                $"大恒相机 {SerialNumber} 录制统计：采集 {Interlocked.Read(ref _capturedFrameCount)} 帧，" +
                $"入队 {QueuedFrameCount} 帧，写入 {Interlocked.Read(ref _writtenFrameCount)} 帧，" +
                $"补帧 {Interlocked.Read(ref _duplicatedFrameCount)} 帧，队列压力 {Interlocked.Read(ref _queuePressureCount)} 次，" +
                $"队列峰值 {Interlocked.Read(ref _queuePeakDepth)}/{RecordingQueueCapacity}，" +
                $"首个录制帧 {_firstRecordingFrameAt?.ToString("O") ?? "--"}，采集文件 {_capturePath}。");
            _log(
                $"大恒相机 {SerialNumber} 帧标识：FrameID {_firstFrameId}->{_lastFrameId}，" +
                $"缺失 {Interlocked.Read(ref _missingFrameIdCount)} 帧，Timestamp {_firstDeviceTimestamp}->{_lastDeviceTimestamp}，" +
                $"TickFrequency {_timestampTickFrequency}。");
            _log(_previewFrameReceived is null
                ? $"大恒相机 {SerialNumber} 录制预览：已禁用，刷新 0 次。"
                : $"大恒相机 {SerialNumber} 录制预览：刷新 {Interlocked.Read(ref _previewRenderedFrameCount)} 次，上限 10fps，最新帧覆盖模式。");
            if (finishFailure is not null)
            {
                throw new IOException($"大恒相机 {SerialNumber} 录制文件写入失败。", finishFailure);
            }
        }

        private void ConfigureDevice()
        {
            if (_featureControl is null)
            {
                return;
            }

            TryLoadUserSet0(_featureControl);
            TrySetEnum(_featureControl, "AcquisitionMode", "Continuous");
            TrySetEnum(_featureControl, "TriggerMode", "Off");

            var (width, height) = ParseResolution(_resolution);
            TrySetInt(_featureControl, "Width", width);
            TrySetInt(_featureControl, "Height", height);
            if (_usesHardwareTrigger)
            {
                TrySetBool(_featureControl, "AcquisitionFrameRateEnable", false);
                TrySetEnum(_featureControl, "AcquisitionFrameRateMode", "Off");
                SetRequiredEnum(_featureControl, "TriggerSelector", "FrameStart");
                SetRequiredEnum(_featureControl, "TriggerSource", _triggerSource);
                SetRequiredEnum(_featureControl, "TriggerActivation", _triggerActivation);
                SetRequiredEnum(_featureControl, "TriggerMode", "On");
            }
            else
            {
                TrySetBool(_featureControl, "AcquisitionFrameRateEnable", true);
                TrySetEnum(_featureControl, "AcquisitionFrameRateMode", "On");
                TrySetFloat(_featureControl, "AcquisitionFrameRate", _frameRate);
            }
        }

        private void OnFrameCallback(object userParam, IFrameData frameData)
        {
            if (!_isRecording || _recordingChannel is null || _frameRate <= 0)
            {
                return;
            }

            if (frameData.GetStatus() != GX_FRAME_STATUS_LIST.GX_FRAME_STATUS_SUCCESS)
            {
                return;
            }

            var now = DateTimeOffset.UtcNow;
            PooledBgrFrame? frame = null;
            try
            {
                frame = ConvertFrameToPooledBgrFrame(frameData);
                if (now < _recordingStartAt)
                {
                    return;
                }

                Interlocked.Increment(ref _capturedFrameCount);
                UpdateFrameTiming(frameData);
                RememberLastFrame(frame.Lease, frame.Length);
                _firstRecordingFrameAt ??= now;
                if (_usesHardwareTrigger)
                {
                    if (_nextFrameIndex < _targetFrameCount && TryQueueFrame(frame.Lease, frame.Length, 1))
                    {
                        _nextFrameIndex++;
                    }

                    return;
                }

                var desiredFrameIndex = (int)Math.Floor((now - _recordingStartAt).TotalSeconds * _frameRate);
                desiredFrameIndex = Math.Clamp(desiredFrameIndex, 0, _targetFrameCount - 1);
                var repeatCount = Math.Min(
                    desiredFrameIndex - _nextFrameIndex + 1,
                    _targetFrameCount - _nextFrameIndex);
                if (repeatCount > 0 && TryQueueFrame(frame.Lease, frame.Length, repeatCount))
                {
                    _nextFrameIndex += repeatCount;
                }
            }
            catch (Exception ex)
            {
                _log($"大恒相机 {SerialNumber} 帧处理失败：{ex.Message}");
            }
            finally
            {
                if (frame is not null)
                {
                    try
                    {
                        PublishPreviewFrame(frame, now);
                    }
                    finally
                    {
                        frame.Lease.Release();
                    }
                }
            }
        }

        private void UpdateFrameTiming(IFrameData frameData)
        {
            ulong frameId = 0;
            ulong timestamp = 0;
            try
            {
                frameId = frameData.GetFrameID();
            }
            catch
            {
            }

            try
            {
                timestamp = frameData.GetTimeStamp();
            }
            catch
            {
            }

            if (_firstFrameId == 0)
            {
                _firstFrameId = frameId;
                _firstDeviceTimestamp = timestamp;
            }
            else if (frameId > _lastFrameId + 1)
            {
                Interlocked.Add(ref _missingFrameIdCount, checked((long)(frameId - _lastFrameId - 1)));
            }

            _lastFrameId = frameId;
            _lastDeviceTimestamp = timestamp;
        }

        private void PublishPreviewFrame(PooledBgrFrame frame, DateTimeOffset now)
        {
            var dispatcher = Application.Current?.Dispatcher;
            if (_previewFrameReceived is null || dispatcher is null || dispatcher.HasShutdownStarted)
            {
                return;
            }

            lock (_previewUiLock)
            {
                if (_previewDisposed || !_isRecording)
                {
                    return;
                }

                frame.Lease.AddReference();
                _latestPreviewFrame?.Lease.Release();
                _latestPreviewFrame = frame;
                if (_previewUiFramePending || now - _lastPreviewFrameAt < RecordingPreviewInterval)
                {
                    return;
                }

                _previewUiFramePending = true;
                _lastPreviewFrameAt = now;
            }

            // One active preview plus one replaceable latest frame: never queue old previews.
            // Recording owns separate references and is not affected by preview replacement.
            _ = Task.Run(async () =>
            {
                PooledBgrFrame? previewFrame = null;
                try
                {
                    lock (_previewUiLock)
                    {
                        if (_previewDisposed || !_isRecording)
                        {
                            return;
                        }

                        previewFrame = _latestPreviewFrame;
                        _latestPreviewFrame = null;
                    }

                    if (previewFrame is null)
                    {
                        return;
                    }
                    var rotated = _transformOptions.Orientation == CameraOrientation.PortraitClockwise;
                    var (outputWidth, outputHeight) = DahengRecordingPreviewPixels.GetSize(previewFrame.Width, previewFrame.Height, rotated);
                    var outputStride = checked(outputWidth * 3);
                    byte[] buffer;
                    lock (_previewUiLock)
                    {
                        if (_previewDisposed || !_isRecording)
                        {
                            return;
                        }

                        buffer = _previewUiBuffer = EnsureManagedBuffer(_previewUiBuffer, outputStride * outputHeight);
                    }

                    DahengRecordingPreviewPixels.Copy(previewFrame.Lease.Buffer, previewFrame.Width, previewFrame.Height, previewFrame.Stride,
                        buffer, outputWidth, outputHeight, rotated, _transformOptions.FlipHorizontal);
                    await dispatcher.InvokeAsync(() =>
                    {
                        lock (_previewUiLock)
                        {
                            if (!_previewDisposed && _isRecording)
                            {
                                UpdatePreviewBitmap(buffer, outputWidth, outputHeight, outputStride);
                                Interlocked.Increment(ref _previewRenderedFrameCount);
                            }
                        }
                    }, DispatcherPriority.Render);
                }
                catch (OperationCanceledException)
                {
                }
                catch (Exception ex)
                {
                    _log($"大恒相机 {SerialNumber} 录制预览更新失败：{ex.Message}");
                }
                finally
                {
                    previewFrame?.Lease.Release();
                    lock (_previewUiLock)
                    {
                        _previewUiFramePending = false;
                    }
                }
            });
        }

        private PooledBgrFrame ConvertFrameToPooledBgrFrame(IFrameData frameData)
        {
            lock (_convertLock)
            {
                if (_formatConvert is null)
                {
                    throw new InvalidOperationException("图像格式转换器未初始化。");
                }

                _formatConvert.SetDstFormat(GX_PIXEL_FORMAT_ENTRY.GX_PIXEL_FORMAT_BGR8);
                _formatConvert.SetValidBits(GX_VALID_BIT_LIST.GX_BIT_0_7);
                var requiredSize = _formatConvert.GetBufferSizeForConversion(frameData);
                EnsureConvertBuffer(requiredSize);
                _formatConvert.Convert(frameData, _convertBuffer, requiredSize, false);

                var width = checked((int)frameData.GetWidth());
                var height = checked((int)frameData.GetHeight());
                var stride = checked(width * 3);
                var length = checked(stride * height);
                var lease = new PooledFrameLease(_recordingBufferPool ?? ArrayPool<byte>.Shared, length);
                try
                {
                    Marshal.Copy(_convertBuffer, lease.Buffer, 0, length);
                    return new PooledBgrFrame(lease, length, width, height, stride);
                }
                catch
                {
                    lease.Release();
                    throw;
                }
            }
        }

        private void UpdatePreviewBitmap(byte[] buffer, int width, int height, int stride)
        {
            if (_previewBitmap is null || _previewBitmapWidth != width || _previewBitmapHeight != height)
            {
                _previewBitmap = new WriteableBitmap(width, height, 96, 96, PixelFormats.Bgr24, null);
                _previewBitmapWidth = width;
                _previewBitmapHeight = height;
                _previewBitmapAssigned = false;
            }

            _previewBitmap.WritePixels(new Int32Rect(0, 0, width, height), buffer, stride, 0);
            if (!_previewBitmapAssigned)
            {
                _previewFrameReceived?.Invoke(SerialNumber, _previewBitmap);
                _previewBitmapAssigned = true;
            }
        }

        private static byte[] EnsureManagedBuffer(byte[]? buffer, int requiredLength)
        {
            return buffer is not null && buffer.Length >= requiredLength
                ? buffer
                : new byte[requiredLength];
        }

        private void RememberLastFrame(PooledFrameLease lease, int length)
        {
            lease.AddReference();
            PooledFrameLease? previous;
            lock (_lastFrameLock)
            {
                previous = _lastFrameLease;
                _lastFrameLease = lease;
                _lastFrameLength = length;
            }

            previous?.Release();
        }

        private bool TryQueueFrame(PooledFrameLease lease, int length, int repeatCount)
        {
            var channel = _recordingChannel;
            if (channel is null || repeatCount <= 0)
            {
                return false;
            }

            lease.AddReference();
            var packet = new DahengFramePacket(lease, length, repeatCount);
            if (!channel.Writer.TryWrite(packet))
            {
                Interlocked.Increment(ref _queuePressureCount);
                try
                {
                    // Do not discard a camera frame when the encoder has a
                    // short scheduling stall. The SDK acquisition buffers
                    // absorb the callback wait while the writer drains.
                    channel.Writer.WriteAsync(packet).AsTask().GetAwaiter().GetResult();
                }
                catch
                {
                    lease.Release();
                    return false;
                }
            }

            var depth = Interlocked.Increment(ref _queueDepth);
            UpdateQueuePeak(depth);
            Interlocked.Add(ref _queuedFrameCount, repeatCount);
            if (repeatCount > 1)
            {
                Interlocked.Add(ref _duplicatedFrameCount, repeatCount - 1);
            }

            return true;
        }

        private async Task QueueRemainingFramesAsync()
        {
            var remaining = _targetFrameCount - _nextFrameIndex;
            if (remaining <= 0 || _recordingChannel is null)
            {
                return;
            }

            PooledFrameLease? lease;
            int length;
            lock (_lastFrameLock)
            {
                lease = _lastFrameLease;
                length = _lastFrameLength;
                lease?.AddReference();
            }

            if (lease is null)
            {
                return;
            }

            try
            {
                await _recordingChannel.Writer.WriteAsync(new DahengFramePacket(lease, length, remaining)).ConfigureAwait(false);
                lease = null;
                var depth = Interlocked.Increment(ref _queueDepth);
                UpdateQueuePeak(depth);
                Interlocked.Add(ref _queuedFrameCount, remaining);
                Interlocked.Add(ref _duplicatedFrameCount, remaining);
                _nextFrameIndex += remaining;
            }
            finally
            {
                lease?.Release();
            }
        }

        private async Task WriteFramesAsync(Process process, Channel<DahengFramePacket> channel)
        {
            try
            {
                await foreach (var packet in channel.Reader.ReadAllAsync())
                {
                    Interlocked.Decrement(ref _queueDepth);
                    try
                    {
                        if (process.HasExited)
                        {
                            throw new IOException($"FFmpeg 提前退出：{process.ExitCode}");
                        }

                        for (var index = 0; index < packet.RepeatCount; index++)
                        {
                            await process.StandardInput.BaseStream.WriteAsync(packet.Lease.Buffer.AsMemory(0, packet.Length)).ConfigureAwait(false);
                            Interlocked.Increment(ref _writtenFrameCount);
                        }
                    }
                    finally
                    {
                        packet.Lease.Release();
                    }
                }
            }
            catch (Exception ex)
            {
                // Unblock a producer waiting on a full channel if the encoder fails.
                channel.Writer.TryComplete(ex);
                while (channel.Reader.TryRead(out var packet))
                {
                    Interlocked.Decrement(ref _queueDepth);
                    packet.Lease.Release();
                }
                throw;
            }
        }

        private void UpdateQueuePeak(long depth)
        {
            while (true)
            {
                var currentPeak = Interlocked.Read(ref _queuePeakDepth);
                if (depth <= currentPeak
                    || Interlocked.CompareExchange(ref _queuePeakDepth, depth, currentPeak) == currentPeak)
                {
                    return;
                }
            }
        }

        private void ReleaseLastFrame()
        {
            PooledFrameLease? lease;
            lock (_lastFrameLock)
            {
                lease = _lastFrameLease;
                _lastFrameLease = null;
                _lastFrameLength = 0;
            }

            lease?.Release();
        }

        private void EnsureConvertBuffer(ulong requiredSize)
        {
            if (_convertBuffer != IntPtr.Zero && _convertBufferSize >= requiredSize)
            {
                return;
            }

            ReleaseConvertBuffer();
            _convertBuffer = Marshal.AllocCoTaskMem(checked((int)requiredSize));
            _convertBufferSize = requiredSize;
        }

        private void ReleaseConvertBuffer()
        {
            if (_convertBuffer == IntPtr.Zero)
            {
                return;
            }

            Marshal.FreeCoTaskMem(_convertBuffer);
            _convertBuffer = IntPtr.Zero;
            _convertBufferSize = 0;
        }

        public void Dispose()
        {
            lock (_previewUiLock)
            {
                _previewDisposed = true;
                _latestPreviewFrame?.Lease.Release();
                _latestPreviewFrame = null;
                _previewUiBuffer = null;
                _previewBitmap = null;
            }

            try
            {
                StopRecordingAsync(fillRemaining: false).GetAwaiter().GetResult();
            }
            catch
            {
            }

            try
            {
                _stream?.Close();
            }
            catch
            {
            }

            try
            {
                _device?.Close();
            }
            catch
            {
            }

            ReleaseConvertBuffer();
            ReleaseLastFrame();
            _recordingBufferPool = null;
        }
    }

    private sealed record PooledBgrFrame(
        PooledFrameLease Lease,
        int Length,
        int Width,
        int Height,
        int Stride);

    private static Process StartFfmpegProcess(
        string ffmpegPath,
        string outputPath,
        int width,
        int height,
        int frameRate,
        RecordingEncoderMode encoderMode,
        Action<string> log)
    {
        var process = new Process
        {
            StartInfo = new ProcessStartInfo
            {
                FileName = ffmpegPath,
                UseShellExecute = false,
                RedirectStandardInput = true,
                RedirectStandardError = true,
                RedirectStandardOutput = true,
                CreateNoWindow = true
            },
            EnableRaisingEvents = true
        };

        process.StartInfo.ArgumentList.Add("-y");
        process.StartInfo.ArgumentList.Add("-filter_threads");
        process.StartInfo.ArgumentList.Add("2");
        process.StartInfo.ArgumentList.Add("-f");
        process.StartInfo.ArgumentList.Add("rawvideo");
        process.StartInfo.ArgumentList.Add("-pix_fmt");
        process.StartInfo.ArgumentList.Add("bgr24");
        process.StartInfo.ArgumentList.Add("-video_size");
        process.StartInfo.ArgumentList.Add($"{width}x{height}");
        process.StartInfo.ArgumentList.Add("-framerate");
        process.StartInfo.ArgumentList.Add(frameRate.ToString());
        process.StartInfo.ArgumentList.Add("-i");
        process.StartInfo.ArgumentList.Add("-");
        process.StartInfo.ArgumentList.Add("-an");
        process.StartInfo.ArgumentList.Add("-c:v");
        if (encoderMode == RecordingEncoderMode.NvidiaNvenc)
        {
            process.StartInfo.ArgumentList.Add("h264_nvenc");
            process.StartInfo.ArgumentList.Add("-preset");
            process.StartInfo.ArgumentList.Add("p1");
            process.StartInfo.ArgumentList.Add("-tune");
            process.StartInfo.ArgumentList.Add("ll");
            process.StartInfo.ArgumentList.Add("-rc");
            process.StartInfo.ArgumentList.Add("constqp");
            process.StartInfo.ArgumentList.Add("-qp");
            process.StartInfo.ArgumentList.Add("20");
        }
        else
        {
            process.StartInfo.ArgumentList.Add("libx264");
            process.StartInfo.ArgumentList.Add("-preset");
            process.StartInfo.ArgumentList.Add("ultrafast");
            process.StartInfo.ArgumentList.Add("-crf");
            process.StartInfo.ArgumentList.Add("20");
        }
        // NVENC accepts RGB input and performs color conversion on the GPU.
        // Do not rotate full-resolution frames on the live recording path.
        process.StartInfo.ArgumentList.Add("-pix_fmt");
        process.StartInfo.ArgumentList.Add(encoderMode == RecordingEncoderMode.NvidiaNvenc ? "bgr0" : "yuv420p");
        process.StartInfo.ArgumentList.Add("-movflags");
        process.StartInfo.ArgumentList.Add("+faststart");
        process.StartInfo.ArgumentList.Add(outputPath);
        process.Start();

        _ = Task.Run(async () =>
        {
            try
            {
                while (!process.HasExited)
                {
                    var line = await process.StandardError.ReadLineAsync();
                    if (!string.IsNullOrWhiteSpace(line)
                        && (line.Contains("error", StringComparison.OrdinalIgnoreCase)
                            || line.Contains("failed", StringComparison.OrdinalIgnoreCase)))
                    {
                        log($"FFmpeg: {line}");
                    }
                }
            }
            catch
            {
            }
        });

        return process;
    }

    private static RecordingEncoderMode ResolveRecordingEncoder(string ffmpegPath)
    {
        try
        {
            using var process = new Process
            {
                StartInfo = new ProcessStartInfo
                {
                    FileName = ffmpegPath,
                    UseShellExecute = false,
                    RedirectStandardError = true,
                    CreateNoWindow = true
                }
            };
            process.StartInfo.ArgumentList.Add("-hide_banner");
            process.StartInfo.ArgumentList.Add("-loglevel");
            process.StartInfo.ArgumentList.Add("error");
            process.StartInfo.ArgumentList.Add("-f");
            process.StartInfo.ArgumentList.Add("lavfi");
            process.StartInfo.ArgumentList.Add("-i");
            // Current NVIDIA drivers reject 64x64 H.264 NVENC input even
            // though the encoder is available. Probe with a supported size.
            process.StartInfo.ArgumentList.Add("color=c=black:s=256x256:d=0.05");
            process.StartInfo.ArgumentList.Add("-frames:v");
            process.StartInfo.ArgumentList.Add("1");
            process.StartInfo.ArgumentList.Add("-c:v");
            process.StartInfo.ArgumentList.Add("h264_nvenc");
            process.StartInfo.ArgumentList.Add("-pix_fmt");
            process.StartInfo.ArgumentList.Add("bgr0");
            process.StartInfo.ArgumentList.Add("-f");
            process.StartInfo.ArgumentList.Add("null");
            process.StartInfo.ArgumentList.Add("-");
            process.Start();
            var errorReadTask = process.StandardError.ReadToEndAsync();
            if (!process.WaitForExit(5000))
            {
                TryKill(process);
                return RecordingEncoderMode.CpuLibx264;
            }

            _ = errorReadTask.GetAwaiter().GetResult();
            return process.ExitCode == 0
                ? RecordingEncoderMode.NvidiaNvenc
                : RecordingEncoderMode.CpuLibx264;
        }
        catch
        {
            return RecordingEncoderMode.CpuLibx264;
        }
    }

    private static string GetRecordingEncoderName(RecordingEncoderMode encoderMode) =>
        encoderMode == RecordingEncoderMode.NvidiaNvenc ? "NVIDIA NVENC" : "CPU libx264";

    private sealed class RecordingDiagnosticProgress : IProgress<string>
    {
        private static readonly object FileLock = new();
        private readonly IProgress<string>? _inner;
        private readonly string _logPath;

        public RecordingDiagnosticProgress(IProgress<string>? inner)
        {
            _inner = inner;
            var logDirectory = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "Data", "Logs");
            Directory.CreateDirectory(logDirectory);
            _logPath = Path.Combine(logDirectory, $"camera-recording-{DateTime.Now:yyyyMMdd}.log");
        }

        public void Report(string value)
        {
            _inner?.Report(value);
            try
            {
                lock (FileLock)
                {
                    File.AppendAllText(
                        _logPath,
                        $"[{DateTime.Now:yyyy-MM-dd HH:mm:ss.fff}] {value}{Environment.NewLine}");
                }
            }
            catch
            {
                // Diagnostics must never interrupt recording.
            }
        }
    }

    internal static IReadOnlyList<string> BuildFinalizeArguments(string input, string output,
        CameraTransformOptions transformOptions, bool useNvenc)
    {
        var arguments = new List<string>
        {
            "-y", "-hide_banner", "-loglevel", "error", "-filter_threads", "2", "-i", input,
            "-an", "-vf", BuildVideoFilter(transformOptions), "-fps_mode", "passthrough",
            "-c:v", useNvenc ? "h264_nvenc" : "libx264", "-preset", useNvenc ? "p1" : "ultrafast"
        };
        arguments.AddRange(useNvenc
            ? new[] { "-rc", "constqp", "-qp", "18" }
            : new[] { "-crf", "18" });
        arguments.AddRange(new[] { "-pix_fmt", "yuv420p", "-movflags", "+faststart", "-progress", "pipe:1", output });
        return arguments;
    }

    private static string BuildVideoFilter(CameraTransformOptions transformOptions)
    {
        var filters = new List<string>();
        if (transformOptions.Orientation == CameraOrientation.PortraitClockwise)
        {
            filters.Add("transpose=1");
        }

        if (transformOptions.FlipHorizontal)
        {
            filters.Add("vflip");
        }

        return string.Join(",", filters);
    }

    private static void TryLoadUserSet0(IGXFeatureControl featureControl)
    {
        try
        {
            if (featureControl.IsImplemented("UserSetSelector")
                && featureControl.IsWritable("UserSetSelector")
                && featureControl.IsImplemented("UserSetLoad"))
            {
                featureControl.GetEnumFeature("UserSetSelector").SetValue("UserSet0");
                featureControl.GetCommandFeature("UserSetLoad").Execute();
            }
        }
        catch
        {
        }
    }

    private static void TrySetEnum(IGXFeatureControl featureControl, string featureName, string value)
    {
        try
        {
            if (featureControl.IsImplemented(featureName) && featureControl.IsWritable(featureName))
            {
                featureControl.GetEnumFeature(featureName).SetValue(value);
            }
        }
        catch
        {
        }
    }

    private static void SetRequiredEnum(IGXFeatureControl featureControl, string featureName, string value)
    {
        if (!featureControl.IsImplemented(featureName) || !featureControl.IsWritable(featureName))
        {
            throw new InvalidOperationException($"大恒相机不支持外部触发参数 {featureName}。");
        }

        try
        {
            featureControl.GetEnumFeature(featureName).SetValue(value);
        }
        catch (Exception ex)
        {
            throw new InvalidOperationException($"大恒相机外部触发参数 {featureName}={value} 设置失败。", ex);
        }
    }

    private static void TrySetInt(IGXFeatureControl featureControl, string featureName, long value)
    {
        try
        {
            if (!featureControl.IsImplemented(featureName) || !featureControl.IsWritable(featureName))
            {
                return;
            }

            var feature = featureControl.GetIntFeature(featureName);
            feature.SetValue(Math.Clamp(value, feature.GetMin(), feature.GetMax()));
        }
        catch
        {
        }
    }

    private static void TrySetFloat(IGXFeatureControl featureControl, string featureName, double value)
    {
        try
        {
            if (!featureControl.IsImplemented(featureName) || !featureControl.IsWritable(featureName))
            {
                return;
            }

            var feature = featureControl.GetFloatFeature(featureName);
            feature.SetValue(Math.Clamp(value, feature.GetMin(), feature.GetMax()));
        }
        catch
        {
        }
    }

    private static void TrySetBool(IGXFeatureControl featureControl, string featureName, bool value)
    {
        try
        {
            if (featureControl.IsImplemented(featureName) && featureControl.IsWritable(featureName))
            {
                featureControl.GetBoolFeature(featureName).SetValue(value);
            }
        }
        catch
        {
        }
    }

    private static long TryReadInt(IGXFeatureControl? featureControl, string featureName, long fallback)
    {
        try
        {
            return featureControl is not null
                   && featureControl.IsImplemented(featureName)
                   && featureControl.IsReadable(featureName)
                ? featureControl.GetIntFeature(featureName).GetValue()
                : fallback;
        }
        catch
        {
            return fallback;
        }
    }

    private static (long Width, long Height) ParseResolution(string value)
    {
        var parts = value.Split('x', 'X');
        if (parts.Length == 2
            && long.TryParse(parts[0], out var width)
            && long.TryParse(parts[1], out var height)
            && width > 0
            && height > 0)
        {
            return (width, height);
        }

        return (2048, 1536);
    }

    private static string SafeFileName(string value)
    {
        var invalid = Path.GetInvalidFileNameChars();
        return new string(value.Select(ch => invalid.Contains(ch) ? '_' : ch).ToArray());
    }

    private static void TryKill(Process? process)
    {
        try
        {
            if (process is not null && !process.HasExited)
            {
                process.Kill(entireProcessTree: true);
            }
        }
        catch
        {
        }
    }
}
