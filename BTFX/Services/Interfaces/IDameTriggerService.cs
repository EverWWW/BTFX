using BTFX.Models.Camera;

namespace BTFX.Services.Interfaces;

public interface IDameTriggerService
{
    IDameTriggerSession PrepareFinitePulse(
        DameTriggerSettings settings,
        int frameRate,
        int pulseCount);
}

public interface IDameTriggerSession : IDisposable
{
    string DeviceModel { get; }

    void Start();

    void Stop();

    uint GetRemainingPulseCount();
}
