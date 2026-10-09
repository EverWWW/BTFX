using System.IO;
using Sunnyou.Interconnection;
using Xunit;

namespace Sunnyou.Interconnection.Tests;

public sealed class FourGAuthorizationStoreTests : IDisposable
{
    private readonly string _directory = Path.Combine(Path.GetTempPath(), "BTFX-FourG-" + Guid.NewGuid());
    private string StatePath => Path.Combine(_directory, "authorization-state.json");

    [Fact]
    public void PersistedLockOverridesLegacyDisabledConfiguration()
    {
        var store = new FourGAuthorizationStore(StatePath);
        var settings = new FourGOptions();
        FourGAuthorizationPolicy.Lock(settings);
        store.Save(settings);
        var restored = store.Load(new FourGOptions());
        Assert.True(store.Exists);
        Assert.True(restored.Enabled);
        Assert.True(restored.AuthorizationControlEnabled);
        Assert.True(restored.IsLocked);
    }

    [Fact]
    public void CorruptPrimaryRecoversBackupInLockedStateEvenIfBackupWasUnlocked()
    {
        var store = new FourGAuthorizationStore(StatePath);
        var state = new FourGOptions();
        store.Save(state);
        FourGAuthorizationPolicy.Lock(state);
        store.Save(state);
        File.WriteAllText(StatePath, "broken");
        var recovered = store.Load(new FourGOptions());
        Assert.True(recovered.AuthorizationControlEnabled);
        Assert.True(recovered.IsLocked);
    }

    [Fact]
    public void CorruptBothCopiesDoesNotResetToUnlockedDefaults()
    {
        var store = new FourGAuthorizationStore(StatePath);
        store.Save(new FourGOptions());
        File.WriteAllText(StatePath, "{}");
        File.WriteAllText(StatePath + ".bak", "{}");
        Assert.Throws<InvalidDataException>(() => store.Load(new FourGOptions()));
    }

    [Fact]
    public void FailedWriteThrowsAndPreviousStateRemainsReadable()
    {
        var store = new FourGAuthorizationStore(StatePath);
        var state = new FourGOptions();
        FourGAuthorizationPolicy.Lock(state);
        store.Save(state);
        Directory.CreateDirectory(StatePath + ".tmp");
        FourGAuthorizationPolicy.Disable(state);
        Assert.ThrowsAny<Exception>(() => store.Save(state));
        Assert.True(store.Load(new FourGOptions()).IsLocked);
    }

    [Fact]
    public void DisabledAuthorizationSurvivesRestartWhenPrimaryIsValid()
    {
        var store = new FourGAuthorizationStore(StatePath);
        store.Save(new FourGOptions());
        var state = store.Load(new FourGOptions { AuthorizationControlEnabled = true });
        FourGAuthorizationPolicy.ResetForApplicationStart(state);
        Assert.False(state.AuthorizationControlEnabled);
        Assert.False(state.IsLocked);
    }

    public void Dispose()
    {
        if (Directory.Exists(_directory)) Directory.Delete(_directory, recursive: true);
    }
}
