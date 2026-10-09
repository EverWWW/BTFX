namespace Sunnyou.Interconnection;

/// <summary>Startup snapshot supplied by the host; no configuration file is read by the library.</summary>
public sealed class FourGOptions
{
    public bool Enabled { get; set; }
    public bool AutoDetectPort { get; set; } = true;
    public string PortName { get; set; } = string.Empty;
    public string DeviceNameContains { get; set; } = "Neoway USB OPEN_CON";
    public int BaudRate { get; set; } = 9600;
    public byte Channel { get; set; } = 1;
    public int HeartbeatSeconds { get; set; } = 30;
    public int ReconnectSeconds { get; set; } = 5;
    public string SoftwareVersion { get; set; } = "0.0.0.0";

    // Initial migration only. Once present, the independent state file takes precedence.
    public bool AuthorizationControlEnabled { get; set; }
    public bool IsLocked { get; set; }
    public ushort RemainingAuthorizationCount { get; set; }
    public bool IsUnlimitedAuthorization { get; set; }

    internal FourGOptions Snapshot() => (FourGOptions)MemberwiseClone();
}
