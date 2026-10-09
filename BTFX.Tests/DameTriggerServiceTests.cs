using System.Text;
using BTFX.Models.Camera;
using BTFX.Services.Implementations;
using Xunit;

namespace BTFX.Tests;

public sealed class DameTriggerServiceTests
{
    [Fact]
    public void NormalizeDeviceType_DefaultsMissingDahengSyncModeToSoftware()
    {
        var settings = new CameraCaptureSettings
        {
            DeviceType = CameraCaptureSettings.DeviceTypeDaheng,
            DahengSyncMode = string.Empty
        };

        settings.NormalizeDeviceType();

        Assert.Equal(CameraCaptureSettings.DahengSyncModeSoftware, settings.DahengSyncMode);
        Assert.Equal(DahengCameraSyncMode.Software, settings.ResolveDahengSyncMode());
    }

    [Fact]
    public void CalculatePulseWidths_UsesConfigurableUnitBase()
    {
        var settings = new DameTriggerSettings
        {
            PulseWidthUnitsPerSecond = 10_000,
            HighLevelWidthUnits = 10
        };

        var widths = DameE3014NhTriggerService.CalculatePulseWidths(settings, 90);

        Assert.Equal(101u, widths.LowWidth);
        Assert.Equal(10u, widths.HighWidth);
    }

    [Fact]
    public void PrepareAndStart_ConfiguresE3014NhFinitePulseRegisters()
    {
        var native = new FakeNativeApi("DAM-E3014NH V1.0")
        {
            RemainingPulseCount = 900,
            DecreaseRemainingCountOnAcceptedStart = true
        };
        var service = new DameE3014NhTriggerService(native);
        var settings = new DameTriggerSettings
        {
            IpAddress = "192.168.2.80",
            Port = 502,
            OutputChannel = 0,
            PulseWidthUnitsPerSecond = 10_000,
            HighLevelWidthUnits = 10
        };

        using var session = service.PrepareFinitePulse(settings, frameRate: 90, pulseCount: 900);

        Assert.Empty(native.PulseCounts);
        session.Start();

        Assert.Equal("192.168.2.80", native.ConnectedIpAddress);
        Assert.Equal(4, native.Modes[0]);
        Assert.Equal(101u, native.LowWidths[0]);
        Assert.Equal(10u, native.HighWidths[0]);
        Assert.Equal(900u, native.PulseCounts[0]);
        Assert.Equal([(0, false), (0, true)], native.PulseStartWrites);
        Assert.Equal(["start:false", "count", "start:true"], native.StartOperations);

        session.Stop();

        Assert.Equal([(0, false), (0, true), (0, false)], native.PulseStartWrites);
    }

    [Fact]
    public void Prepare_RejectsUnexpectedDeviceModelAndReleasesHandle()
    {
        var native = new FakeNativeApi("DAM-E3021N V1.0");
        var service = new DameE3014NhTriggerService(native);

        var exception = Assert.Throws<InvalidOperationException>(() =>
            service.PrepareFinitePulse(new DameTriggerSettings(), 60, 600));

        Assert.Contains("型号不匹配", exception.Message, StringComparison.Ordinal);
        Assert.True(native.Released);
    }

    [Fact]
    public void Start_RetriesRejectedStartCommand()
    {
        var native = new FakeNativeApi("DAM-E3014N V1.0")
        {
            RejectedStartCommandCount = 1,
            RemainingPulseCount = 900,
            DecreaseRemainingCountOnAcceptedStart = true
        };
        var service = new DameE3014NhTriggerService(native);
        var settings = new DameTriggerSettings
        {
            OutputChannel = 15
        };

        using var session = service.PrepareFinitePulse(settings, frameRate: 90, pulseCount: 900);
        session.Start();

        Assert.Equal([(15, false), (15, true), (15, true)], native.PulseStartWrites);
    }

    [Fact]
    public void Start_WhenOutputDoesNotBegin_ReportsOutputPowerDiagnostic()
    {
        var native = new FakeNativeApi("DAM-E3014N V1.0")
        {
            RemainingPulseCount = 900
        };
        var service = new DameE3014NhTriggerService(native);

        using var session = service.PrepareFinitePulse(
            new DameTriggerSettings { OutputChannel = 15 },
            frameRate: 90,
            pulseCount: 900);
        var exception = Assert.Throws<InvalidOperationException>(session.Start);

        Assert.Contains("标准 DO 启动", exception.Message, StringComparison.Ordinal);
        Assert.Contains("外部输出电源", exception.Message, StringComparison.Ordinal);
        Assert.Equal(
            [(15, false), (15, true), (15, false), (15, true), (15, false), (15, true), (15, false), (15, false)],
            native.PulseStartWrites);
    }

    private sealed class FakeNativeApi : IDame3000NNativeApi
    {
        private readonly string _model;

        public FakeNativeApi(string model)
        {
            _model = model;
        }

        public string ConnectedIpAddress { get; private set; } = string.Empty;

        public bool Released { get; private set; }

        public int[] Modes { get; private set; } = Array.Empty<int>();

        public uint[] LowWidths { get; private set; } = Array.Empty<uint>();

        public uint[] HighWidths { get; private set; } = Array.Empty<uint>();

        public uint[] PulseCounts { get; private set; } = Array.Empty<uint>();

        public List<(int Channel, bool Value)> PulseStartWrites { get; } = new();

        public List<string> StartOperations { get; } = new();

        public int RejectedStartCommandCount { get; set; }

        public uint RemainingPulseCount { get; set; }

        public bool DecreaseRemainingCountOnAcceptedStart { get; set; }

        public IntPtr CreateDevice(string ipAddress, int port, int sendTimeoutMs, int receiveTimeoutMs)
        {
            ConnectedIpAddress = ipAddress;
            return new IntPtr(42);
        }

        public bool ReleaseDevice(IntPtr handle)
        {
            Released = true;
            return true;
        }

        public bool GetDeviceVersion(IntPtr handle, byte[] version)
        {
            var bytes = Encoding.ASCII.GetBytes(_model);
            Array.Copy(bytes, version, bytes.Length);
            return true;
        }

        public bool SetOutputMode(IntPtr handle, int[] modes, int firstChannel, int lastChannel)
        {
            Modes = modes.ToArray();
            return true;
        }

        public bool SetPulseWidth(IntPtr handle, uint[] lowWidths, uint[] highWidths, int firstChannel, int lastChannel)
        {
            LowWidths = lowWidths.ToArray();
            HighWidths = highWidths.ToArray();
            return true;
        }

        public bool SetPulseOutputCount(IntPtr handle, uint[] pulseCounts, int firstChannel, int lastChannel)
        {
            PulseCounts = pulseCounts.ToArray();
            StartOperations.Add("count");
            return true;
        }

        public bool SetOutputValue(IntPtr handle, bool started, int channel)
        {
            PulseStartWrites.Add((channel, started));
            StartOperations.Add($"start:{started.ToString().ToLowerInvariant()}");
            if (started && RejectedStartCommandCount > 0)
            {
                RejectedStartCommandCount--;
                return false;
            }

            if (started && DecreaseRemainingCountOnAcceptedStart && RemainingPulseCount > 0)
            {
                RemainingPulseCount--;
            }

            return true;
        }

        public bool GetRemainingPulseCount(IntPtr handle, uint[] values, int firstChannel, int lastChannel)
        {
            values[firstChannel] = RemainingPulseCount;
            return true;
        }
    }
}
