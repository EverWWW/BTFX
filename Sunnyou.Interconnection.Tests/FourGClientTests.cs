using System.IO;
using Sunnyou.Interconnection;
using Xunit;

namespace Sunnyou.Interconnection.Tests;

public sealed class FourGClientTests : IDisposable
{
    private readonly string _directory = Path.Combine(Path.GetTempPath(), "BTFX-FourG-Service-" + Guid.NewGuid());
    private string StatePath => Path.Combine(_directory, "state.json");
    private readonly List<FourGProtocolFrame> _replies = [];

    private FourGClient Create(bool enabled = true)
    {
        var settings = new FourGOptions { Enabled = enabled };
        var service = new FourGClient(settings, new(StatePath), frameWriter: bytes =>
        {
            Assert.True(FourGProtocolCodec.TryReadFrame(bytes.ToList(), out var frame));
            _replies.Add(frame);
        });
        service.InitializeAuthorization();
        return service;
    }

    [Fact]
    public void FailedGrantPersistenceSendsNoSuccessAckAndBlocksAnalysis()
    {
        using var service = Create();
        Directory.CreateDirectory(StatePath + ".tmp");
        service.HandleFrame(new(1, 0x92, [0, 1, 0, 0, 0, 0]));
        Assert.Empty(_replies);
        Assert.Equal(FourGAccessDenialReason.AuthorizationStateUnavailable, service.CanStartOperation().DenialReason);
    }

    [Fact]
    public void FailedDisablePersistenceSendsFailureAndRemainsLocked()
    {
        using var service = Create();
        service.HandleFrame(new(1, 0x94, [0, 0, 0]));
        Directory.CreateDirectory(StatePath + ".tmp");
        service.HandleFrame(new(1, 0x95, [0, 0, 0]));
        Assert.Equal(0x15, _replies.Last().Command);
        Assert.Equal(1, _replies.Last().Data[0]);
        Assert.True(service.IsLocked);
    }

    [Fact]
    public void WrongChannelAndShortGrantCannotUnlockDevice()
    {
        using var service = Create();
        service.HandleFrame(new(1, 0x94, [0, 0, 0]));
        var count = _replies.Count;
        service.HandleFrame(new(2, 0x95, [0, 0, 0]));
        service.HandleFrame(new(1, 0x92, []));
        Assert.Equal(count, _replies.Count);
        Assert.True(service.IsLocked);
    }

    [Fact]
    public void DisabledSwitchPreservesStateAndReenabledSwitchRestoresLock()
    {
        using (var service = Create()) service.HandleFrame(new(1, 0x94, [0, 0, 0]));
        var original = File.ReadAllText(StatePath);
        using (var disabled = Create(enabled: false))
        {
            Assert.False(disabled.IsEnabled);
            Assert.True(disabled.TryBeginOperation().IsAllowed);
            disabled.HandleFrame(new(1, 0x95, [0, 0, 0]));
            disabled.CompleteOperation(true);
            Assert.Equal(original, File.ReadAllText(StatePath));
        }
        using var restarted = Create();
        Assert.True(restarted.IsEnabled);
        Assert.True(restarted.IsLocked);
        Assert.Equal(FourGAccessDenialReason.DeviceLocked, restarted.TryBeginOperation().DenialReason);
    }

    [Fact]
    public void PublicClientMustBeStartedAndCannotBeUsedAfterDisposal()
    {
        var client = new FourGClient(new FourGOptions(), StatePath);
        Assert.Throws<InvalidOperationException>(() => client.TryBeginOperation());
        client.Start();
        Assert.True(client.TryBeginOperation().IsAllowed);
        client.CompleteOperation(false);
        client.Dispose();
        Assert.Throws<ObjectDisposedException>(() => client.TryBeginOperation());
        Assert.Throws<ObjectDisposedException>(() => client.Start());
    }

    [Fact]
    public void CallerConfigurationChangesDoNotMutateStartupSnapshot()
    {
        var options = new FourGOptions { Enabled = false };
        using var client = new FourGClient(options, StatePath);
        options.Enabled = true;
        client.Start();
        Assert.False(client.IsEnabled);
        Assert.True(client.TryBeginOperation().IsAllowed);
    }

    [Fact]
    public void SoftwareVersionReplyUsesHostProvidedVersion()
    {
        byte[]? reply = null;
        using var client = new FourGClient(new FourGOptions
        {
            Enabled = true,
            SoftwareVersion = "V2.3.4.5"
        }, new FourGAuthorizationStore(StatePath), frameWriter: bytes => reply = bytes);
        client.InitializeAuthorization();
        client.HandleFrame(new(1, 0x88, [0]));
        Assert.NotNull(reply);
        Assert.True(FourGProtocolCodec.TryReadFrame(reply!.ToList(), out var frame));
        Assert.Equal(0x08, frame.Command);
        Assert.Equal(new byte[] { 2, 3, 4, 5 }, frame.Data);
    }

    [Fact]
    public void NoFourGInstallationRetainsNormalAnalysisFlow()
    {
        using var service = Create(enabled: false);
        Assert.False(service.IsEnabled);
        Assert.True(service.TryBeginOperation().IsAllowed);
        service.CompleteOperation(true);
        Assert.False(File.Exists(StatePath));
    }

    public void Dispose()
    {
        if (Directory.Exists(_directory)) Directory.Delete(_directory, recursive: true);
    }
}
