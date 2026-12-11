namespace BTFX.Models.Camera;

public sealed class CameraCaptureSettings
{
    public const string DeviceTypeYunxi = "YUNXI";

    public const string DeviceTypeDaheng = "DAHENG";

    public const string DahengSyncModeSoftware = "SOFTWARE";

    public const string DahengSyncModeDameE3014Nh = "DAME_E3014NH";

    public string DeviceType { get; set; } = DeviceTypeYunxi;

    public CameraCaptureBackend Backend { get; set; } = CameraCaptureBackend.DirectShow;

    public string SideCameraName { get; set; } = "Y-CAM-25320046";

    public string FrontCameraName { get; set; } = "Y-CAM-24500213";

    public string DahengSideCameraSerialNumber { get; set; } = string.Empty;

    public string DahengFrontCameraSerialNumber { get; set; } = string.Empty;

    public string DahengSyncMode { get; set; } = DahengSyncModeSoftware;

    public DameTriggerSettings DameTrigger { get; set; } = new();

    public CameraCaptureMode LastMode { get; set; } = CameraCaptureMode.Dual;

    public string Resolution { get; set; } = "3840x2160";

    public int FrameRate { get; set; } = 60;

    public bool LimitDahengHighFrameRateResolution { get; set; }

    public bool IsResolutionAllowed(string resolution, int frameRate)
    {
        if (!LimitDahengHighFrameRateResolution || ResolveBackend() != CameraCaptureBackend.Daheng || frameRate <= 30)
        {
            return true;
        }

        var dimensions = resolution.Split('x');
        return frameRate <= 60
            && dimensions.Length == 2
            && int.TryParse(dimensions[0], out var width)
            && int.TryParse(dimensions[1], out var height)
            && Math.Max(width, height) <= 1920
            && Math.Min(width, height) <= 1080;
    }

    public int DurationSeconds { get; set; } = 10;

    public string ExternalConfigToolPath { get; set; } = string.Empty;

    public CameraTransformOptions SideTransform { get; set; } = new();

    public CameraTransformOptions FrontTransform { get; set; } = new();

    public CameraCaptureBackend ResolveBackend()
    {
        if (string.Equals(DeviceType, DeviceTypeDaheng, StringComparison.OrdinalIgnoreCase))
        {
            return CameraCaptureBackend.Daheng;
        }

        if (string.Equals(DeviceType, DeviceTypeYunxi, StringComparison.OrdinalIgnoreCase))
        {
            return CameraCaptureBackend.DirectShow;
        }

        return Backend;
    }

    public void NormalizeDeviceType()
    {
        DeviceType = ResolveBackend() == CameraCaptureBackend.Daheng ? DeviceTypeDaheng : DeviceTypeYunxi;
        Backend = ResolveBackend();
        DahengSyncMode = ResolveDahengSyncMode() == DahengCameraSyncMode.DameE3014Nh
            ? DahengSyncModeDameE3014Nh
            : DahengSyncModeSoftware;
        DameTrigger ??= new DameTriggerSettings();
    }

    public DahengCameraSyncMode ResolveDahengSyncMode()
    {
        return string.Equals(DahengSyncMode, DahengSyncModeDameE3014Nh, StringComparison.OrdinalIgnoreCase)
            ? DahengCameraSyncMode.DameE3014Nh
            : DahengCameraSyncMode.Software;
    }
}

public enum CameraCaptureBackend
{
    DirectShow,
    Daheng
}

public enum DahengCameraSyncMode
{
    Software,
    DameE3014Nh
}

public sealed class DameTriggerSettings
{
    public string IpAddress { get; set; } = "192.168.2.80";

    public int Port { get; set; } = 502;

    public int OutputChannel { get; set; } = 15;

    public int ConnectTimeoutMs { get; set; } = 3000;

    public string TriggerSource { get; set; } = "Line0";

    public string TriggerActivation { get; set; } = "FallingEdge";

    public uint PulseWidthUnitsPerSecond { get; set; } = 10_000;

    public uint HighLevelWidthUnits { get; set; } = 10;
}

public enum CameraCaptureMode
{
    Single,
    Dual
}

public enum CameraViewRole
{
    Side,
    Front
}

public enum CameraOrientation
{
    Landscape,
    PortraitClockwise
}

public sealed class CameraTransformOptions
{
    public CameraOrientation Orientation { get; set; } = CameraOrientation.Landscape;

    public bool FlipHorizontal { get; set; }
}
