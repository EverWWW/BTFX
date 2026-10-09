using System.IO.Ports;
using System.IO;
using System.Management;
using System.Text.RegularExpressions;

namespace Sunnyou.Interconnection;

public sealed class FourGClient : IFourGClient
{
    private static readonly Regex ComPortRegex = new(@"\((COM\d+)\)", RegexOptions.IgnoreCase | RegexOptions.Compiled);

    private readonly FourGOptions _options;
    private readonly IFourGLog? _logHelper;
    private readonly object _serialLock = new();
    private readonly object _bufferLock = new();
    private readonly List<byte> _receiveBuffer = [];
    private readonly object _stateLock = new();
    private readonly FourGAuthorizationStore _authorizationStore;
    private FourGOptions _authorization = new();
    private bool _stateUnavailable;
    private bool _enabled;
    private bool _initialized;
    private long _lastPlatformContact;
    private const long PlatformContactValidityMs = 90_000;
    private readonly Action<byte[]>? _frameWriter;

    private CancellationTokenSource? _cancellation;
    private Task? _worker;
    private SerialPort? _serialPort;
    private TaskCompletionSource<bool>? _heartbeatReply;
    private bool _disposed;
    private volatile bool _analysisRunning;
    private volatile bool _isModuleConnected;

    public FourGClient(FourGOptions options, string statePath, IFourGLog? log = null)
        : this(options, new FourGAuthorizationStore(statePath), log)
    {
    }

    internal FourGClient(FourGOptions options, FourGAuthorizationStore store,
        IFourGLog? logHelper = null, Action<byte[]>? frameWriter = null)
    {
        ArgumentNullException.ThrowIfNull(options);
        _options = options.Snapshot();
        _logHelper = logHelper;
        _authorizationStore = store;
        _frameWriter = frameWriter;
    }

    private FourGOptions Settings => _options;

    public bool IsEnabled => _enabled;

    public bool IsModuleConnected => _isModuleConnected;

    public bool IsPlatformOnline
    {
        get
        {
            var last = Interlocked.Read(ref _lastPlatformContact);
            return IsModuleConnected && last != 0 && Environment.TickCount64 - last <= PlatformContactValidityMs;
        }
    }

    public bool IsAuthorizationControlEnabled { get { lock (_stateLock) return _authorization.AuthorizationControlEnabled; } }

    public bool IsLocked { get { lock (_stateLock) return _stateUnavailable || _authorization.IsLocked; } }

    public void Start()
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (_worker is not null)
        {
            return;
        }

        InitializeAuthorization();
        if (!IsEnabled) return;
        _cancellation = new CancellationTokenSource();
        _worker = Task.Run(() => RunAsync(_cancellation.Token));
        _logHelper?.Information("4G互联互通服务已启动");
    }

    internal void InitializeAuthorization()
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        _enabled = _options.Enabled;
        _initialized = true;
        if (!IsEnabled) return;
        lock (_stateLock)
        {
            try
            {
                _authorization = _authorizationStore.Load(Settings);
                FourGAuthorizationPolicy.ResetForApplicationStart(_authorization);
                _authorizationStore.Save(_authorization);
            }
            catch (Exception ex)
            {
                _stateUnavailable = true;
                FourGAuthorizationPolicy.Lock(_authorization);
                _logHelper?.Error("4G本地授权状态无法恢复或保存，已禁止开始新评估", ex);
            }
        }
    }

    public FourGAccessDecision CanStartOperation()
    {
        lock (_stateLock) return CheckAccess();
    }

    private FourGAccessDecision CheckAccess()
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (!_initialized) throw new InvalidOperationException("Call Start before checking access.");
        if (!IsEnabled)
        {
            return FourGAccessDecision.Allowed;
        }

        if (_stateUnavailable)
            return new(false, FourGAccessDenialReason.AuthorizationStateUnavailable);

        if (_authorization.AuthorizationControlEnabled && (_authorization.IsLocked
            || (!_authorization.IsUnlimitedAuthorization && _authorization.RemainingAuthorizationCount == 0)))
            return new(false, FourGAccessDenialReason.DeviceLocked);

        if (!IsModuleConnected)
        {
            return new FourGAccessDecision(false, FourGAccessDenialReason.ModuleOffline);
        }

        if (!IsPlatformOnline)
        {
            return new FourGAccessDecision(false, FourGAccessDenialReason.PlatformOffline);
        }

        return FourGAccessDecision.Allowed;
    }

    public FourGAccessDecision TryBeginOperation()
    {
        lock (_stateLock)
        {
            var decision = CheckAccess();
            if (decision.IsAllowed) _analysisRunning = true;
            return decision;
        }
    }

    public void CompleteOperation(bool completedNormally)
    {
        lock (_stateLock)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            if (!_analysisRunning) return;
            _analysisRunning = false;
            if (completedNormally && IsEnabled && _authorization.AuthorizationControlEnabled)
                PersistAuthorization(FourGAuthorizationPolicy.CompleteSuccessfulAssessment);
        }
    }

    private async Task RunAsync(CancellationToken cancellationToken)
    {
        while (!cancellationToken.IsCancellationRequested)
        {
            try
            {
                if (!TryConnect())
                {
                    await DelayReconnectAsync(cancellationToken);
                    continue;
                }

                SendCurrentStatus();
                while (!cancellationToken.IsCancellationRequested && IsModuleConnected)
                {
                    var reply = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
                    Interlocked.Exchange(ref _heartbeatReply, reply)?.TrySetCanceled();
                    WriteFrame(0, 0x11, []);

                    try
                    {
                        await reply.Task.WaitAsync(TimeSpan.FromSeconds(5), cancellationToken);
                        // Calendar replies confirm module response, not a cloud connection.
                    }
                    catch (TimeoutException)
                    {
                        Interlocked.Exchange(ref _lastPlatformContact, 0);
                        _logHelper?.Warning("4G模组授时响应超时，不能确认平台连接");
                    }

                    await Task.Delay(TimeSpan.FromSeconds(Math.Clamp(Settings.HeartbeatSeconds, 5, 300)), cancellationToken);
                }
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                break;
            }
            catch (Exception ex)
            {
                _logHelper?.Error("4G互联互通服务运行异常", ex);
            }
            finally
            {
                Disconnect();
            }

            await DelayReconnectAsync(cancellationToken);
        }
    }

    private async Task DelayReconnectAsync(CancellationToken cancellationToken)
    {
        await Task.Delay(TimeSpan.FromSeconds(Math.Clamp(Settings.ReconnectSeconds, 1, 60)), cancellationToken);
    }

    private bool TryConnect()
    {
        if (_serialPort?.IsOpen == true)
        {
            return true;
        }

        var portName = ResolvePortName();
        if (string.IsNullOrWhiteSpace(portName))
        {
            _isModuleConnected = false;
            Interlocked.Exchange(ref _lastPlatformContact, 0);
            return false;
        }

        try
        {
            var serialPort = new SerialPort(portName, Settings.BaudRate, Parity.None, 8, StopBits.One)
            {
                DtrEnable = true,
                RtsEnable = true,
                ReadTimeout = 1000,
                WriteTimeout = 1000,
                ReceivedBytesThreshold = 1
            };
            serialPort.DataReceived += OnDataReceived;
            serialPort.Open();
            _serialPort = serialPort;
            _isModuleConnected = true;
            Interlocked.Exchange(ref _lastPlatformContact, 0);
            _logHelper?.Information($"4G模组串口已连接: {portName}");
            return true;
        }
        catch (Exception ex)
        {
            _isModuleConnected = false;
            Interlocked.Exchange(ref _lastPlatformContact, 0);
            _logHelper?.Warning($"4G模组串口连接失败: {portName}, {ex.Message}");
            return false;
        }
    }

    private string? ResolvePortName()
    {
        if (!Settings.AutoDetectPort && !string.IsNullOrWhiteSpace(Settings.PortName))
        {
            return Settings.PortName.Trim();
        }

        try
        {
            using var searcher = new ManagementObjectSearcher("SELECT Name FROM Win32_PnPEntity WHERE Name LIKE '%(COM%'");
            foreach (var item in searcher.Get().Cast<ManagementObject>())
            {
                var name = item["Name"]?.ToString();
                if (string.IsNullOrWhiteSpace(name)
                    || !name.Contains(Settings.DeviceNameContains, StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }

                var match = ComPortRegex.Match(name);
                if (match.Success)
                {
                    return match.Groups[1].Value;
                }
            }
        }
        catch (Exception ex)
        {
            _logHelper?.Warning($"自动识别4G模组串口失败: {ex.Message}");
        }

        return string.IsNullOrWhiteSpace(Settings.PortName) ? null : Settings.PortName.Trim();
    }

    private void OnDataReceived(object sender, SerialDataReceivedEventArgs e)
    {
        try
        {
            if (sender is not SerialPort serialPort || !serialPort.IsOpen)
            {
                return;
            }

            var bytesToRead = serialPort.BytesToRead;
            if (bytesToRead <= 0)
            {
                return;
            }

            var incoming = new byte[bytesToRead];
            var received = serialPort.Read(incoming, 0, incoming.Length);

            var frames = new List<FourGProtocolFrame>();
            lock (_bufferLock)
            {
                _receiveBuffer.AddRange(incoming.AsSpan(0, received).ToArray());
                while (FourGProtocolCodec.TryReadFrame(_receiveBuffer, out var frame))
                {
                    frames.Add(frame);
                }
            }

            foreach (var frame in frames)
            {
                HandleFrame(frame);
            }
        }
        catch (Exception ex)
        {
            _logHelper?.Warning($"读取4G模组数据失败: {ex.Message}");
            Disconnect();
        }
    }

    internal void HandleFrame(FourGProtocolFrame frame)
    {
        if (!IsEnabled) return;
        if (!FourGDownlinkValidation.IsValid(frame, Settings.Channel))
        {
            _logHelper?.Warning($"忽略4G异常或非本机指令: command={frame.Command:X2}, channel={frame.Channel}, length={frame.Data.Length}");
            return;
        }
        if (FourGDownlinkValidation.IsPlatformCommand(frame.Command))
            Interlocked.Exchange(ref _lastPlatformContact, Environment.TickCount64);
        lock (_stateLock)
        {
            switch (frame.Command)
            {
                case 0x88:
                    SendSoftwareVersion(frame.Channel);
                    break;
                case 0x91:
                    Interlocked.Exchange(ref _heartbeatReply, null)?.TrySetResult(true);
                    break;
                case 0x92:
                    ApplyAuthorization(frame);
                    break;
                case 0x94:
                    ApplyRemoteLock(frame.Channel);
                    break;
                case 0x95:
                    DisableAuthorizationControl(frame.Channel);
                    break;
                case 0x96:
                    SendCurrentStatus();
                    break;
            }
        }
    }

    private void ApplyAuthorization(FourGProtocolFrame frame)
    {
        var count = (ushort)((frame.Data[0] << 8) | frame.Data[1]);

        if (_stateUnavailable || !PersistAuthorization(state => FourGAuthorizationPolicy.ApplyAuthorization(state, count)))
            return; // 0x12 has no failure field; never acknowledge a grant we could not store.

        var responseData = new byte[6];
        frame.Data.AsSpan(0, Math.Min(frame.Data.Length, responseData.Length)).CopyTo(responseData);
        WriteFrame(frame.Channel, 0x12, responseData);
        _logHelper?.Information($"收到4G平台授权，授权次数: {(count == 0 ? "不限次数" : count)}");
    }

    private void ApplyRemoteLock(byte channel)
    {
        if (_analysisRunning)
        {
            WriteFrame(channel, 0x14, [0x01, 0x00, 0x00]);
            _logHelper?.Warning("分析进行中，已拒绝4G平台锁机指令");
            return;
        }

        var saved = PersistAuthorization(FourGAuthorizationPolicy.Lock);
        WriteFrame(channel, 0x14, [saved ? (byte)0 : (byte)1, 0, 0]);
    }

    private void DisableAuthorizationControl(byte channel)
    {
        var saved = !_stateUnavailable && PersistAuthorization(FourGAuthorizationPolicy.Disable);
        WriteFrame(channel, 0x15, [saved ? (byte)0 : (byte)1, 0, 0]);
    }

    private bool PersistAuthorization(Action<FourGOptions> change)
    {
        var candidate = FourGAuthorizationStore.Copy(_authorization);
        change(candidate);
        try
        {
            _authorizationStore.Save(candidate);
            _authorization = candidate;
            _stateUnavailable = false;
            return true;
        }
        catch (Exception ex)
        {
            _stateUnavailable = true;
            FourGAuthorizationPolicy.Lock(_authorization);
            _logHelper?.Error("4G授权状态保存失败，未回复成功，已禁止开始新评估", ex);
            return false;
        }
    }

    private void SendCurrentStatus()
    {
        lock (_stateLock)
        {
            var authorizationState = _authorization.AuthorizationControlEnabled ? (byte)0x01 : (byte)0x02;
            var lockState = !_authorization.AuthorizationControlEnabled
                ? (byte)0x00
                : IsLocked ? (byte)0x01 : (byte)0x02;
            WriteFrame(0, 0x16, [authorizationState, lockState]);
        }
    }

    private void SendSoftwareVersion(byte channel)
    {
        var parts = Regex.Matches(_options.SoftwareVersion, @"\d+")
            .Select(match => byte.TryParse(match.Value, out var value) ? value : (byte)0)
            .Take(4)
            .ToList();
        while (parts.Count < 4)
        {
            parts.Add(0);
        }

        WriteFrame(channel, 0x08, parts.ToArray());
    }

    private void WriteFrame(byte channel, byte command, ReadOnlySpan<byte> data)
    {
        var frame = FourGProtocolCodec.BuildFrame(channel, command, data);
        if (_frameWriter is not null)
        {
            _frameWriter(frame);
            return;
        }
        lock (_serialLock)
        {
            if (_serialPort?.IsOpen != true)
            {
                return;
            }

            _serialPort.Write(frame, 0, frame.Length);
        }
    }

    private void Disconnect()
    {
        lock (_serialLock)
        {
            var serialPort = _serialPort;
            _serialPort = null;
            if (serialPort is not null)
            {
                try
                {
                    serialPort.DataReceived -= OnDataReceived;
                    if (serialPort.IsOpen)
                    {
                        serialPort.Close();
                    }
                }
                catch
                {
                }
                finally
                {
                    serialPort.Dispose();
                }
            }
        }

        _isModuleConnected = false;
        Interlocked.Exchange(ref _lastPlatformContact, 0);
        Interlocked.Exchange(ref _heartbeatReply, null)?.TrySetCanceled();
        lock (_bufferLock)
        {
            _receiveBuffer.Clear();
        }
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        _cancellation?.Cancel();
        Disconnect();
        _cancellation?.Dispose();
    }
}
