using BTFX.Models.Camera;
using Xunit;

namespace BTFX.Tests;

public class CameraResolutionLimitTests
{
    [Theory]
    [InlineData(true, "DAHENG", 90, "2048x1536", false)]
    [InlineData(true, "DAHENG", 90, "3840x2160", false)]
    [InlineData(true, "DAHENG", 90, "1920x1080", false)]
    [InlineData(true, "DAHENG", 90, "1280x960", false)]
    [InlineData(true, "DAHENG", 60, "2048x1536", false)]
    [InlineData(true, "DAHENG", 60, "1920x1080", true)]
    [InlineData(true, "DAHENG", 60, "1280x960", true)]
    [InlineData(true, "DAHENG", 30, "1920x1080", true)]
    [InlineData(true, "DAHENG", 30, "2048x1536", true)]
    [InlineData(false, "DAHENG", 90, "2048x1536", true)]
    [InlineData(true, "YUNXI", 60, "3840x2160", true)]
    public void RestrictsDahengFrameRateByResolution(bool enabled, string device, int fps, string resolution, bool expected)
    {
        var settings = new CameraCaptureSettings
        {
            DeviceType = device,
            LimitDahengHighFrameRateResolution = enabled
        };
        Assert.Equal(expected, settings.IsResolutionAllowed(resolution, fps));
    }

    [Fact]
    public void OldConfigurationKeepsUnrestrictedBehavior()
    {
        var settings = System.Text.Json.JsonSerializer.Deserialize<CameraCaptureSettings>("{\"DeviceType\":\"DAHENG\"}")!;
        Assert.False(settings.LimitDahengHighFrameRateResolution);
        Assert.True(settings.IsResolutionAllowed("2048x1536", 90));
    }
}
