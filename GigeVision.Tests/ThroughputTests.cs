using GigeVision.Core.Services;
using GigeVision.Simulator;
using System.Diagnostics;
using Xunit;
using Xunit.Abstractions;
using Gvcp = GigeVision.Core.Services.Gvcp;

namespace GigeVision.Tests;

/// <summary>
/// High rate stream over loopback with one and two receive threads (prints the numbers)
/// </summary>
public class ThroughputTests
{
    private readonly ITestOutputHelper output;

    public ThroughputTests(ITestOutputHelper output)
    {
        this.output = output;
    }

    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(4)]
    public async Task HighFrameRate(int threads)
    {
        using var simulator = new SimulatedCamera(new SimulatorOptions
        {
            GvcpPort = 0,
            Width = 1280,
            Height = 960,
            FrameRate = 150,
            Pattern = TestPattern.Checkerboard,
        });
        simulator.Start();
        using var gvcp = new Gvcp { PortGvcp = simulator.GvcpPort };
        gvcp.CameraIp = "127.0.0.1";
        var receiver = new StreamReceiverBufferswap { ReceiveThreadCount = threads };
        var camera = new Camera(gvcp) { StreamReceiver = receiver };
        long frames = 0;
        camera.FrameReady += (_, _) => Interlocked.Increment(ref frames);
        Assert.True(await camera.StartStreamAsync("127.0.0.1"));
        await Task.Delay(500);
        long start = Interlocked.Read(ref frames);
        long sentStart = simulator.Statistics.FramesSent;
        var watch = Stopwatch.StartNew();
        await Task.Delay(3000);
        long received = Interlocked.Read(ref frames) - start;
        long sent = simulator.Statistics.FramesSent - sentStart;
        await camera.StopStream();
        var a = receiver.Assembler;
        output.WriteLine($"threads {threads}: sent {sent / watch.Elapsed.TotalSeconds:F1} fps, received {received / watch.Elapsed.TotalSeconds:F1} fps, " +
            $"packet size {camera.Payload}, socket buffer {receiver.ActualSocketBufferSize / 1024} KB, dropped {a.FramesDropped}, recovered packets {a.PacketsRecovered}, consumer drops {receiver.FramesDroppedByConsumer}");
        Assert.True(received >= sent * 0.9, $"received {received} of {sent}");
    }
}
