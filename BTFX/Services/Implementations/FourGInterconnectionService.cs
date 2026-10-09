using System.IO;
using BTFX.Common;
using BTFX.Services.Interfaces;
using Sunnyou.Interconnection;
using ToolHelper.LoggingDiagnostics.Abstractions;

namespace BTFX.Services.Implementations;

/// <summary>Maps BTFX configuration and analysis lifecycle onto the reusable client.</summary>
public sealed class FourGInterconnectionService(
    ISettingsService settingsService, ILogHelper? logHelper = null) : IFourGInterconnectionService
{
    private FourGClient? _client;
    private bool _disposed;

    public bool IsEnabled => _client?.IsEnabled == true;
    public bool IsModuleConnected => _client?.IsModuleConnected == true;
    public bool IsPlatformOnline => _client?.IsPlatformOnline == true;
    public bool IsAuthorizationControlEnabled => _client?.IsAuthorizationControlEnabled == true;
    public bool IsLocked => _client?.IsLocked == true;

    public void Start()
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (_client is not null) return;
        var app = settingsService.CurrentSettings;
        var settings = app.FourG;
        _client = new FourGClient(new FourGOptions
        {
            Enabled = app.InterconnectionEnabled,
            AutoDetectPort = settings.AutoDetectPort,
            PortName = settings.PortName,
            DeviceNameContains = settings.DeviceNameContains,
            BaudRate = settings.BaudRate,
            Channel = settings.Channel,
            HeartbeatSeconds = settings.HeartbeatSeconds,
            ReconnectSeconds = settings.ReconnectSeconds,
            SoftwareVersion = Constants.VERSION_FULL,
            AuthorizationControlEnabled = settings.AuthorizationControlEnabled,
            IsLocked = settings.IsLocked,
            RemainingAuthorizationCount = settings.RemainingAuthorizationCount,
            IsUnlimitedAuthorization = settings.IsUnlimitedAuthorization
        }, Path.Combine(AppContext.BaseDirectory, "Data", "Interconnection", "authorization-state.json"),
            logHelper is null ? null : new LogAdapter(logHelper));
        _client.Start();
    }

    public FourGAccessDecision CanStartAnalysis() => Client.CanStartOperation();
    public FourGAccessDecision TryBeginAnalysis() => Client.TryBeginOperation();
    public void NotifyAnalysisFinished(bool completedNormally) => Client.CompleteOperation(completedNormally);
    private FourGClient Client => _client ?? throw new InvalidOperationException("4G service has not started.");
    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _client?.Dispose();
    }

    private sealed class LogAdapter(ILogHelper log) : IFourGLog
    {
        public void Information(string message) => log.Information(message);
        public void Warning(string message) => log.Warning(message);
        public void Error(string message, Exception exception) => log.Error(message, exception);
    }
}
