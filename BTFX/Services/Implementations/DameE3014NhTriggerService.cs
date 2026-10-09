using System.Runtime.InteropServices;
using System.Text;
using BTFX.Models.Camera;
using BTFX.Services.Interfaces;

namespace BTFX.Services.Implementations;

public sealed class DameE3014NhTriggerService : IDameTriggerService
{
    private readonly IDame3000NNativeApi _nativeApi;

    public DameE3014NhTriggerService()
        : this(new Dame3000NNativeApi())
    {
    }

    internal DameE3014NhTriggerService(IDame3000NNativeApi nativeApi)
    {
        _nativeApi = nativeApi;
    }

    public IDameTriggerSession PrepareFinitePulse(
        DameTriggerSettings settings,
        int frameRate,
        int pulseCount)
    {
        ArgumentNullException.ThrowIfNull(settings);
        ValidateSettings(settings, frameRate, pulseCount);

        var handle = _nativeApi.CreateDevice(
            settings.IpAddress.Trim(),
            settings.Port,
            settings.ConnectTimeoutMs,
            settings.ConnectTimeoutMs);
        if (handle == IntPtr.Zero || handle == new IntPtr(-1))
        {
            throw new InvalidOperationException($"无法连接同步触发器 {settings.IpAddress}:{settings.Port}。");
        }

        try
        {
            var model = ReadDeviceModel(handle);
            if (!model.StartsWith("DAM-E3014N", StringComparison.OrdinalIgnoreCase))
            {
                throw new InvalidOperationException($"同步触发器型号不匹配，当前设备为 {model}，需要 DAM-E3014NH。");
            }

            var (lowWidth, highWidth) = CalculatePulseWidths(settings, frameRate);
            ConfigurePulseParameters(handle, settings.OutputChannel, lowWidth, highWidth);
            return new DameTriggerSession(
                _nativeApi,
                handle,
                settings.OutputChannel,
                checked((uint)pulseCount),
                model);
        }
        catch
        {
            _nativeApi.ReleaseDevice(handle);
            throw;
        }
    }

    internal static (uint LowWidth, uint HighWidth) CalculatePulseWidths(
        DameTriggerSettings settings,
        int frameRate)
    {
        var period = checked((uint)Math.Round(
            settings.PulseWidthUnitsPerSecond / (double)frameRate,
            MidpointRounding.AwayFromZero));
        if (settings.HighLevelWidthUnits == 0 || settings.HighLevelWidthUnits >= period)
        {
            throw new InvalidOperationException(
                $"同步触发脉宽配置无效：周期 {period}，高电平宽度 {settings.HighLevelWidthUnits}。");
        }

        return (period - settings.HighLevelWidthUnits, settings.HighLevelWidthUnits);
    }

    private static void ValidateSettings(DameTriggerSettings settings, int frameRate, int pulseCount)
    {
        if (!System.Net.IPAddress.TryParse(settings.IpAddress, out _))
        {
            throw new InvalidOperationException("同步触发器 IP 地址配置无效。");
        }

        if (settings.Port is <= 0 or > 65535)
        {
            throw new InvalidOperationException("同步触发器端口配置无效。");
        }

        if (settings.OutputChannel is < 0 or > 15)
        {
            throw new InvalidOperationException("同步触发器输出通道必须在 0 到 15 之间。");
        }

        if (settings.ConnectTimeoutMs <= 0 || frameRate <= 0 || pulseCount <= 0)
        {
            throw new InvalidOperationException("同步触发器录制参数无效。");
        }

        if (settings.PulseWidthUnitsPerSecond == 0)
        {
            throw new InvalidOperationException("同步触发器脉宽换算基数不能为 0。");
        }

        _ = CalculatePulseWidths(settings, frameRate);
    }

    private string ReadDeviceModel(IntPtr handle)
    {
        var buffer = new byte[256];
        if (!_nativeApi.GetDeviceVersion(handle, buffer))
        {
            throw new InvalidOperationException("无法读取同步触发器型号。");
        }

        var text = Encoding.Default.GetString(buffer).TrimEnd('\0', ' ', '\r', '\n');
        var model = text.Split(' ', StringSplitOptions.RemoveEmptyEntries).FirstOrDefault();
        return string.IsNullOrWhiteSpace(model) ? "UNKNOWN" : model;
    }

    private void ConfigurePulseParameters(
        IntPtr handle,
        int channel,
        uint lowWidth,
        uint highWidth)
    {
        // The E3014NH product manual defines mode 4 as pulse output. A zero
        // pulse count means continuous output; a non-zero count makes it finite.
        const int pulseMode = 4;
        var modes = new int[16];
        var lowWidths = new uint[16];
        var highWidths = new uint[16];
        modes[channel] = pulseMode;
        lowWidths[channel] = lowWidth;
        highWidths[channel] = highWidth;

        if (!_nativeApi.SetOutputMode(handle, modes, channel, channel))
        {
            throw new InvalidOperationException("同步触发器脉冲模式设置失败。");
        }

        if (!_nativeApi.SetPulseWidth(handle, lowWidths, highWidths, channel, channel))
        {
            throw new InvalidOperationException("同步触发器脉冲宽度设置失败。");
        }

    }

    private sealed class DameTriggerSession : IDameTriggerSession
    {
        private const int StartAttemptCount = 3;
        private const int DeviceSettleDelayMilliseconds = 120;
        private readonly IDame3000NNativeApi _nativeApi;
        private readonly int _channel;
        private readonly uint _pulseCount;
        private IntPtr _handle;
        private bool _started;

        public DameTriggerSession(
            IDame3000NNativeApi nativeApi,
            IntPtr handle,
            int channel,
            uint pulseCount,
            string deviceModel)
        {
            _nativeApi = nativeApi;
            _handle = handle;
            _channel = channel;
            _pulseCount = pulseCount;
            DeviceModel = deviceModel;
        }

        public string DeviceModel { get; }

        public void Start()
        {
            EnsureNotDisposed();
            if (_started)
            {
                return;
            }

            var pulseCounts = new uint[16];
            pulseCounts[_channel] = _pulseCount;
            uint? lastRemainingCount = null;

            _nativeApi.SetOutputValue(_handle, false, _channel);
            Thread.Sleep(DeviceSettleDelayMilliseconds);

            for (var attempt = 1; attempt <= StartAttemptCount; attempt++)
            {
                if (!_nativeApi.SetPulseOutputCount(_handle, pulseCounts, _channel, _channel))
                {
                    throw new InvalidOperationException("同步触发器启动固定脉冲输出失败。");
                }

                var commandAccepted = _nativeApi.SetOutputValue(_handle, true, _channel);
                if (!commandAccepted)
                {
                    continue;
                }

                Thread.Sleep(DeviceSettleDelayMilliseconds);
                var remainingCounts = new uint[16];
                var remainingCountRead = _nativeApi.GetRemainingPulseCount(
                    _handle,
                    remainingCounts,
                    _channel,
                    _channel);
                if (remainingCountRead)
                {
                    lastRemainingCount = remainingCounts[_channel];
                }

                if (lastRemainingCount < _pulseCount)
                {
                    _started = true;
                    return;
                }

                _nativeApi.SetOutputValue(_handle, false, _channel);
                Thread.Sleep(DeviceSettleDelayMilliseconds);
            }

            _nativeApi.SetOutputValue(_handle, false, _channel);
            throw new InvalidOperationException(
                $"同步触发器输出通道启动失败：通道 {_channel}，" +
                $"已尝试 {StartAttemptCount} 次标准 DO 启动，剩余脉冲 " +
                $"{lastRemainingCount?.ToString() ?? "读取失败"}/{_pulseCount}。" +
                $"请检查同步器外部输出电源、OutCom 接线和 DO{_channel} 输出状态。");
        }

        public void Stop()
        {
            if (_handle == IntPtr.Zero || _handle == new IntPtr(-1) || !_started)
            {
                return;
            }

            _nativeApi.SetOutputValue(_handle, false, _channel);

            _started = false;
        }

        public uint GetRemainingPulseCount()
        {
            EnsureNotDisposed();
            var values = new uint[16];
            if (!_nativeApi.GetRemainingPulseCount(_handle, values, _channel, _channel))
            {
                throw new InvalidOperationException("读取同步触发器剩余脉冲数失败。");
            }

            return values[_channel];
        }

        public void Dispose()
        {
            if (_handle == IntPtr.Zero || _handle == new IntPtr(-1))
            {
                return;
            }

            try
            {
                Stop();
            }
            finally
            {
                _nativeApi.ReleaseDevice(_handle);
                _handle = IntPtr.Zero;
            }
        }

        private void EnsureNotDisposed()
        {
            if (_handle == IntPtr.Zero || _handle == new IntPtr(-1))
            {
                throw new ObjectDisposedException(nameof(DameTriggerSession));
            }
        }
    }
}

internal interface IDame3000NNativeApi
{
    IntPtr CreateDevice(string ipAddress, int port, int sendTimeoutMs, int receiveTimeoutMs);

    bool ReleaseDevice(IntPtr handle);

    bool GetDeviceVersion(IntPtr handle, byte[] version);

    bool SetOutputMode(IntPtr handle, int[] modes, int firstChannel, int lastChannel);

    bool SetPulseWidth(IntPtr handle, uint[] lowWidths, uint[] highWidths, int firstChannel, int lastChannel);

    bool SetPulseOutputCount(IntPtr handle, uint[] pulseCounts, int firstChannel, int lastChannel);

    bool SetOutputValue(IntPtr handle, bool enabled, int channel);

    bool GetRemainingPulseCount(IntPtr handle, uint[] values, int firstChannel, int lastChannel);
}

internal sealed class Dame3000NNativeApi : IDame3000NNativeApi
{
    private const string LibraryName = "DAME3000N_64.dll";

    public IntPtr CreateDevice(string ipAddress, int port, int sendTimeoutMs, int receiveTimeoutMs) =>
        NativeMethods.CreateDevice(ipAddress, port, sendTimeoutMs, receiveTimeoutMs);

    public bool ReleaseDevice(IntPtr handle) => NativeMethods.ReleaseDevice(handle);

    public bool GetDeviceVersion(IntPtr handle, byte[] version) => NativeMethods.GetDeviceVersion(handle, version);

    public bool SetOutputMode(IntPtr handle, int[] modes, int firstChannel, int lastChannel) =>
        NativeMethods.SetOutputMode(handle, modes, firstChannel, lastChannel);

    public bool SetPulseWidth(IntPtr handle, uint[] lowWidths, uint[] highWidths, int firstChannel, int lastChannel) =>
        NativeMethods.SetPulseWidth(handle, lowWidths, highWidths, firstChannel, lastChannel);

    public bool SetPulseOutputCount(IntPtr handle, uint[] pulseCounts, int firstChannel, int lastChannel) =>
        NativeMethods.SetPulseOutputCount(handle, pulseCounts, firstChannel, lastChannel);

    public bool SetOutputValue(IntPtr handle, bool enabled, int channel) =>
        NativeMethods.SetOutputValueLine(handle, enabled ? 1 : 0, channel);

    public bool GetRemainingPulseCount(IntPtr handle, uint[] values, int firstChannel, int lastChannel) =>
        NativeMethods.GetRemainingPulseCount(handle, values, firstChannel, lastChannel);

    private static class NativeMethods
    {
        [DllImport(LibraryName, EntryPoint = "DAME3000N_CreateDevice", CallingConvention = CallingConvention.StdCall, CharSet = CharSet.Ansi)]
        internal static extern IntPtr CreateDevice(
            [MarshalAs(UnmanagedType.LPStr)] string ipAddress,
            int port,
            int sendTimeoutMs,
            int receiveTimeoutMs);

        [DllImport(LibraryName, EntryPoint = "DAME3000N_ReleaseDevice", CallingConvention = CallingConvention.StdCall)]
        [return: MarshalAs(UnmanagedType.Bool)]
        internal static extern bool ReleaseDevice(IntPtr handle);

        [DllImport(LibraryName, EntryPoint = "DAME3000N_GetDeviceVersion", CallingConvention = CallingConvention.StdCall)]
        [return: MarshalAs(UnmanagedType.Bool)]
        internal static extern bool GetDeviceVersion(IntPtr handle, [Out] byte[] version);

        [DllImport(LibraryName, EntryPoint = "DAME3000N_DOSetMode", CallingConvention = CallingConvention.StdCall)]
        [return: MarshalAs(UnmanagedType.Bool)]
        internal static extern bool SetOutputMode(IntPtr handle, int[] modes, int firstChannel, int lastChannel);

        [DllImport(LibraryName, EntryPoint = "DAME3000N_DOSetPulseWidth", CallingConvention = CallingConvention.StdCall)]
        [return: MarshalAs(UnmanagedType.Bool)]
        internal static extern bool SetPulseWidth(
            IntPtr handle,
            uint[] lowWidths,
            uint[] highWidths,
            int firstChannel,
            int lastChannel);

        [DllImport(LibraryName, EntryPoint = "DAME3000N_DOSetPulseOutputCount", CallingConvention = CallingConvention.StdCall)]
        [return: MarshalAs(UnmanagedType.Bool)]
        internal static extern bool SetPulseOutputCount(
            IntPtr handle,
            uint[] pulseCounts,
            int firstChannel,
            int lastChannel);

        [DllImport(LibraryName, EntryPoint = "DAME3000N_DOSetValue_Line", CallingConvention = CallingConvention.StdCall)]
        [return: MarshalAs(UnmanagedType.Bool)]
        internal static extern bool SetOutputValueLine(IntPtr handle, int status, int channel);

        [DllImport(LibraryName, EntryPoint = "DAME3000N_DOGetPulseOutputCountLeft", CallingConvention = CallingConvention.StdCall)]
        [return: MarshalAs(UnmanagedType.Bool)]
        internal static extern bool GetRemainingPulseCount(
            IntPtr handle,
            [In, Out] uint[] values,
            int firstChannel,
            int lastChannel);
    }
}
