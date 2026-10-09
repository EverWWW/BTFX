using Sunnyou.Interconnection;

namespace BTFX.Services.Interfaces;

public interface IFourGInterconnectionService : IDisposable
{
    bool IsEnabled { get; }

    bool IsModuleConnected { get; }

    bool IsPlatformOnline { get; }

    bool IsAuthorizationControlEnabled { get; }

    bool IsLocked { get; }

    void Start();

    FourGAccessDecision CanStartAnalysis();

    FourGAccessDecision TryBeginAnalysis();

    void NotifyAnalysisFinished(bool completedNormally);
}
