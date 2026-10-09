using Sunnyou.Interconnection;
using Xunit;

namespace Sunnyou.Interconnection.Tests;

public class FourGAuthorizationPolicyTests
{
    [Fact]
    public void ApplyAuthorization_ZeroCount_EnablesUnlimitedAssessments()
    {
        var settings = new FourGOptions { IsLocked = true };

        FourGAuthorizationPolicy.ApplyAuthorization(settings, 0);

        Assert.True(settings.AuthorizationControlEnabled);
        Assert.False(settings.IsLocked);
        Assert.True(settings.IsUnlimitedAuthorization);
        Assert.Equal((ushort)0, settings.RemainingAuthorizationCount);
    }

    [Fact]
    public void CompleteSuccessfulAssessment_DecrementsCountAndLocksWhenExhausted()
    {
        var settings = new FourGOptions();
        FourGAuthorizationPolicy.ApplyAuthorization(settings, 2);

        FourGAuthorizationPolicy.CompleteSuccessfulAssessment(settings);

        Assert.False(settings.IsLocked);
        Assert.Equal((ushort)1, settings.RemainingAuthorizationCount);

        FourGAuthorizationPolicy.CompleteSuccessfulAssessment(settings);

        Assert.True(settings.IsLocked);
        Assert.Equal((ushort)0, settings.RemainingAuthorizationCount);
    }

    [Fact]
    public void CompleteSuccessfulAssessment_DoesNotConsumeUnlimitedAuthorization()
    {
        var settings = new FourGOptions();
        FourGAuthorizationPolicy.ApplyAuthorization(settings, 0);

        FourGAuthorizationPolicy.CompleteSuccessfulAssessment(settings);

        Assert.False(settings.IsLocked);
        Assert.True(settings.IsUnlimitedAuthorization);
    }

    [Fact]
    public void ResetForApplicationStart_RelocksAuthorizationControlledDevice()
    {
        var settings = new FourGOptions();
        FourGAuthorizationPolicy.ApplyAuthorization(settings, 3);

        FourGAuthorizationPolicy.ResetForApplicationStart(settings);

        Assert.True(settings.AuthorizationControlEnabled);
        Assert.True(settings.IsLocked);
        Assert.False(settings.IsUnlimitedAuthorization);
        Assert.Equal((ushort)0, settings.RemainingAuthorizationCount);
    }

    [Fact]
    public void ResetForApplicationStart_PreservesDisabledAuthorizationMode()
    {
        var settings = new FourGOptions();

        FourGAuthorizationPolicy.ResetForApplicationStart(settings);

        Assert.False(settings.AuthorizationControlEnabled);
        Assert.False(settings.IsLocked);
    }
}
