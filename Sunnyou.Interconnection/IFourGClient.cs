namespace Sunnyou.Interconnection;

public enum FourGAccessDenialReason
{
    None,
    ModuleOffline,
    PlatformOffline,
    DeviceLocked,
    AuthorizationStateUnavailable
}

public readonly record struct FourGAccessDecision(bool IsAllowed, FourGAccessDenialReason DenialReason)
{
    public static FourGAccessDecision Allowed => new(true, FourGAccessDenialReason.None);
}

public interface IFourGClient : IDisposable
{
    bool IsEnabled { get; }

    bool IsModuleConnected { get; }

    bool IsPlatformOnline { get; }

    bool IsAuthorizationControlEnabled { get; }

    bool IsLocked { get; }

    void Start();

    FourGAccessDecision CanStartOperation();

    FourGAccessDecision TryBeginOperation();

    void CompleteOperation(bool completedNormally);
}
