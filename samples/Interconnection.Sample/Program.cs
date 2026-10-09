using Sunnyou.Interconnection;

// Disabled by default: running this sample does not open hardware or write authorization state.
using var client = new FourGClient(new FourGOptions
{
    Enabled = false,
    AutoDetectPort = false,
    PortName = "COM3",
    Channel = 1,
    SoftwareVersion = "1.0.0.1"
}, Path.Combine(AppContext.BaseDirectory, "Data", "authorization-state.json"));

client.Start();
var decision = client.TryBeginOperation();
if (!decision.IsAllowed)
{
    Console.WriteLine($"Operation denied: {decision.DenialReason}");
    return;
}

var succeeded = false;
try
{
    // Replace with the host's operation; mark success only after its success condition is met.
    await Task.Delay(10);
    succeeded = true;
    Console.WriteLine("Integration sample completed; no hardware was accessed.");
}
finally
{
    client.CompleteOperation(succeeded);
}
