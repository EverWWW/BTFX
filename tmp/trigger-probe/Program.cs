using GxIAPINET;
using BTFX.Models.Camera;
using BTFX.Services.Implementations;
using System.Text.Json;

var settings = JsonSerializer.Deserialize<CameraCaptureSettings>(File.ReadAllText(Path.GetFullPath("BTFX/bin/Debug/net10.0-windows/Data/Config/camera-capture-settings.json")))!;
var factory = IGXFactory.GetInstance();
var cameras = new List<Camera>();
bool freeRun = args.Contains("--free");
try
{
    factory.Init();
    Thread.Sleep(500);
    var found = new List<IGXDeviceInfo>();
    factory.UpdateAllDeviceList(1000, found);
    foreach (var info in found) Console.WriteLine($"FOUND {info.GetSN()} {info.GetModelName()}");
    foreach (var sn in new[] { settings.DahengSideCameraSerialNumber, settings.DahengFrontCameraSerialNumber })
    {
        var cam = new Camera(sn);
        cameras.Add(cam);
        cam.Open(factory, settings.DameTrigger);
        if (freeRun) cam.FreeRun();
    }
    if (freeRun)
    {
        foreach (var cam in cameras) cam.Start();
        Thread.Sleep(2000);
        foreach (var cam in cameras) cam.Report();
        Environment.ExitCode = cameras.All(c => c.Count > 0) ? 0 : 2;
        return;
    }
    using var trigger = new DameE3014NhTriggerService().PrepareFinitePulse(settings.DameTrigger, 30, 90);
    Console.WriteLine($"TRIGGER {trigger.DeviceModel} DO{settings.DameTrigger.OutputChannel} 30fps 90 pulses");
    foreach (var cam in cameras) cam.Start();
    Thread.Sleep(300);
    trigger.Start();
    for (int i = 0; i < 5; i++)
    {
        Thread.Sleep(1000);
        Console.WriteLine($"T+{i + 1}s remaining={trigger.GetRemainingPulseCount()} " + string.Join(" ", cameras.Select(c => $"{c.Sn}={c.Count}")));
    }
    trigger.Stop();
    foreach (var cam in cameras) cam.Report();
    Environment.ExitCode = cameras.All(c => c.Count == 90 && c.Bad == 0) ? 0 : 2;
}
catch (Exception ex) { Console.WriteLine(ex); Environment.ExitCode = 1; }
finally
{
    foreach (var cam in cameras) cam.Dispose();
    factory.Uninit();
    Console.WriteLine("CLEANUP complete");
}

sealed class Camera(string sn) : IDisposable
{
    public string Sn => sn;
    public int Count;
    public int Bad;
    IGXDevice? device;
    IGXStream? stream;
    IGXFeatureControl? features;
    readonly Dictionary<string, string> originals = new();
    ulong firstId, lastId, firstTime, lastTime;
    public void Open(IGXFactory factory, DameTriggerSettings settings)
    {
        device = factory.OpenDeviceBySN(sn, GX_ACCESS_MODE.GX_ACCESS_EXCLUSIVE) ?? throw new Exception($"Open failed: {sn}");
        features = device.GetRemoteFeatureControl();
        foreach (var name in new[] { "TriggerMode", "TriggerSelector", "TriggerSource", "TriggerActivation", "AcquisitionMode", "AcquisitionFrameRateMode" })
            if (features.IsImplemented(name)) originals[name] = features.GetEnumFeature(name).GetValue();
        Set("TriggerMode", "Off");
        Set("AcquisitionMode", "Continuous");
        Set("AcquisitionFrameRateMode", "Off");
        Set("TriggerSelector", "FrameStart");
        Set("TriggerSource", settings.TriggerSource);
        Set("TriggerActivation", settings.TriggerActivation);
        Set("TriggerMode", "On");
        stream = device.OpenStream(0);
        stream.SetAcqusitionBufferNumber(16);
        stream.RegisterCaptureCallback(this, OnFrame);
        Console.WriteLine($"OPEN {sn} {features.GetIntFeature("Width").GetValue()}x{features.GetIntFeature("Height").GetValue()} exposure={features.GetFloatFeature("ExposureTime").GetValue()}");
    }
    void Set(string name, string value) { if (features!.IsImplemented(name)) features.GetEnumFeature(name).SetValue(value); }
    public void Start() { stream!.StartGrab(); features!.GetCommandFeature("AcquisitionStart").Execute(); }
    public void FreeRun() => Set("TriggerMode", "Off");
    void OnFrame(object user, IFrameData frame)
    {
        try
        {
            if (frame.GetStatus() != GX_FRAME_STATUS_LIST.GX_FRAME_STATUS_SUCCESS) { Interlocked.Increment(ref Bad); return; }
            var id = frame.GetFrameID(); var time = frame.GetTimeStamp();
            if (Count == 0) { firstId = id; firstTime = time; }
            lastId = id; lastTime = time;
            Interlocked.Increment(ref Count);
        }
        catch { Interlocked.Increment(ref Bad); }
    }
    public void Report() => Console.WriteLine($"RESULT {sn} frames={Count} bad={Bad} frameIDs={firstId}..{lastId} deviceTimestamps={firstTime}..{lastTime}");
    public void Dispose()
    {
        try { features?.GetCommandFeature("AcquisitionStop").Execute(); } catch { }
        try { stream?.StopGrab(); stream?.UnregisterCaptureCallback(); stream?.Close(); } catch { }
        try { Set("TriggerMode", "Off"); foreach (var item in originals.Where(x => x.Key != "TriggerMode")) Set(item.Key, item.Value); if (originals.TryGetValue("TriggerMode", out var mode)) Set("TriggerMode", mode); } catch (Exception ex) { Console.WriteLine($"RESTORE {sn}: {ex.Message}"); }
        try { device?.Close(); } catch { }
    }
}
