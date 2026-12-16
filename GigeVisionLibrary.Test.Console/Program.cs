using GigeVision.Core.Models;
using GigeVision.Core.Services;
using System.Diagnostics;

// Console sample: receive the stream of a GigE Vision camera and print frame statistics.
// Usage: GigeVisionLibrary.Test.Console [camera ip] [seconds] [gvcp port]
// Without an ip the first camera found on the network is used.

int seconds = args.Length > 1 && int.TryParse(args[1], out int s) ? s : 10;
int gvcpPort = args.Length > 2 && int.TryParse(args[2], out int p) ? p : 3956;

var gvcp = new Gvcp { PortGvcp = gvcpPort };
string? ip = args.Length > 0 ? args[0] : null;
if (ip is null)
{
    var cameras = await gvcp.GetAllGigeDevicesInNetworkAsnyc();
    Console.WriteLine($"{cameras.Count} camera(s) found");
    if (cameras.Count == 0) return 1;
    ip = cameras[0].IP;
    Console.WriteLine($"Using {cameras[0].Model} at {ip}");
}

gvcp.CameraIp = ip;
var receiver = new StreamReceiverBufferswap();
var camera = new Camera(gvcp) { StreamReceiver = receiver };
camera.Updates += (_, message) => Console.WriteLine($"Library: {message}");

long frames = 0, incomplete = 0, bytes = 0, resent = 0;
receiver.FrameReceived += (_, frame) =>
{
    // Runs on the library's delivery thread. frame.Buffer is reused after this returns: copy what you keep.
    Interlocked.Increment(ref frames);
    Interlocked.Add(ref bytes, frame.Length);
    Interlocked.Add(ref resent, frame.ResentPackets);
    if (!frame.IsComplete) Interlocked.Increment(ref incomplete);
};

if (!await camera.StartStreamAsync())
{
    Console.WriteLine("Could not start the stream");
    return 2;
}
Console.WriteLine($"Streaming {camera.Width}x{camera.Height}, receiving for {seconds} s. Press Ctrl+C to stop early.");

using var stop = new CancellationTokenSource(TimeSpan.FromSeconds(seconds));
Console.CancelKeyPress += (_, e) => { e.Cancel = true; stop.Cancel(); };
var clock = Stopwatch.StartNew();
long lastFrames = 0;
try
{
    using var timer = new PeriodicTimer(TimeSpan.FromSeconds(1));
    while (await timer.WaitForNextTickAsync(stop.Token))
    {
        long now = Interlocked.Read(ref frames);
        Console.WriteLine($"{clock.Elapsed.TotalSeconds,5:F0} s  {now - lastFrames,4} fps  frames {now}  incomplete {Interlocked.Read(ref incomplete)}  resent packets {Interlocked.Read(ref resent)}  {Interlocked.Read(ref bytes) / clock.Elapsed.TotalSeconds / 1e6:F1} MB/s");
        lastFrames = now;
    }
}
catch (OperationCanceledException)
{
}

await camera.StopStream();
Console.WriteLine($"Done: {frames} frames, {incomplete} incomplete");
return 0;
