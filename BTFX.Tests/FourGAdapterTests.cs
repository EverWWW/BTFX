using BTFX.Services.Implementations;
using Xunit;

namespace BTFX.Tests;

public sealed class FourGAdapterTests
{
    [Fact]
    public void HLHTOverridesLegacySwitchWithoutOpeningSerialPort()
    {
        var settings = new SettingsService();
        settings.CurrentSettings.InterconnectionEnabled = false;
        settings.CurrentSettings.FourG.Enabled = true;
        using var service = new FourGInterconnectionService(settings);
        service.Start();
        Assert.False(service.IsEnabled);
        Assert.False(service.IsModuleConnected);
        Assert.True(service.TryBeginAnalysis().IsAllowed);
        service.NotifyAnalysisFinished(true);
    }
}
