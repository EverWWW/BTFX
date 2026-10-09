using Xunit;

namespace BTFX.Tests;

public sealed class FourGConfigurationTests
{
    [Fact]
    public void SwitchUsesExactHLHTNameAndOverridesLegacyEnabled()
    {
        var options = new System.Text.Json.JsonSerializerOptions
        {
            PropertyNamingPolicy = System.Text.Json.JsonNamingPolicy.CamelCase
        };
        var settings = System.Text.Json.JsonSerializer.Deserialize<BTFX.Models.AppSettings>(
            "{\"HLHT\":false,\"fourG\":{\"enabled\":true}}", options)!;
        Assert.False(settings.InterconnectionEnabled);
        Assert.True(settings.FourG.Enabled);
        var json = System.Text.Json.JsonSerializer.Serialize(settings, options);
        Assert.Contains("\"HLHT\":false", json);
        Assert.DoesNotContain("interconnectionEnabled", json);
    }
}
