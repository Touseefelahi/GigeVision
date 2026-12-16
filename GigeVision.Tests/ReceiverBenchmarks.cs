using GigeVision.Core.Services;
using GigeVision.Simulator;
using System.Buffers.Binary;
using System.Diagnostics;
using Xunit;
using Xunit.Abstractions;
using Gvcp = GigeVision.Core.Services.Gvcp;

namespace GigeVision.Tests;

/// <summary>
/// Theory that only runs when the GIGE_BENCH environment variable is set (benchmarks are slow and print numbers)
/// </summary>
public sealed class BenchTheoryAttribute : TheoryAttribute
{
    public BenchTheoryAttribute()
    {
        if (string.IsNullOrEmpty(Environment.GetEnvironmentVariable("GIGE_BENCH")))
        {
            Skip = "Benchmark: set GIGE_BENCH=1 to run";
        }
    }
}

/// <summary>
/// CPU cost of the receive hot path and frame delivery under packet loss.
/// Run with: GIGE_BENCH=1 dotnet test -c Release --filter ReceiverBenchmarks --logger "console;verbosity=detailed"
/// </summary>
public class ReceiverBenchmarks
{
    private const int W = 1280, H = 960;
    private readonly ITestOutputHelper output;

    public ReceiverBenchmarks(ITestOutputHelper output)
    {
        this.output = output;
    }

    /// <summary>
    /// Per packet work of the old (master-legacy) receive loop, without the socket: no ordering, no loss handling
    /// </summary>
    private static void LegacyLoop(List<byte[]> packets, byte[][] buffer, ref int bufferIndex)
    {
        const int PacketIDIndex = 6, PayloadOffset = 8;
        int payloadSize = 0;
        foreach (var p in packets)
        {
            Span<byte> singlePacket = p;
            int length = p.Length;
            if (singlePacket[4] == 0x03)
            {
                if (payloadSize == 0) payloadSize = length - PayloadOffset;
                int packetID = (singlePacket[PacketIDIndex] << 8) | singlePacket[PacketIDIndex + 1];
                int bufferStart = (packetID - 1) * payloadSize;
                int bufferLength = length - PayloadOffset;
                singlePacket.Slice(PayloadOffset, bufferLength).CopyTo(buffer[bufferIndex].AsSpan().Slice(bufferStart, bufferLength));
                continue;
            }
            if (singlePacket[4] == 0x02)
            {
                bufferIndex = bufferIndex == 0 ? 1 : 0;
            }
        }
    }

    private static (List<byte[]> packets, List<int> frameOf) Build(int packetSize, int frames)
    {
        var img = new byte[W * H];
        PatternGenerator.Draw(img, SimPixelFormat.Mono8, W, H, TestPattern.Diagonal, 0);
        var all = new List<byte[]>();
        var frameOf = new List<int>();
        for (int f = 0; f < frames; f++)
        {
            foreach (var p in SimulatedCamera.Packetize(img, (ulong)(f + 1), SimPixelFormat.Mono8, W, H, 0, 0, packetSize, false))
            {
                all.Add(p);
                frameOf.Add(f);
            }
        }
        return (all, frameOf);
    }

    /// <summary>
    /// Single thread: same packets for both loops. Block ids are rewritten between rounds (outside the timing)
    /// so the assembler does not see them as duplicates.
    /// </summary>
    [BenchTheory]
    [InlineData(1500)]
    [InlineData(9000)]
    public void HotPathCost(int packetSize)
    {
        const int frames = 40, rounds = 40;
        var (packets, frameOf) = Build(packetSize, frames);
        var buffers = new[] { new byte[W * H], new byte[W * H] };
        int bufferIndex = 0;
        var legacyTimes = new List<double>();
        LegacyLoop(packets, buffers, ref bufferIndex);
        var watch = new Stopwatch();
        for (int r = 0; r < rounds; r++)
        {
            watch.Restart();
            LegacyLoop(packets, buffers, ref bufferIndex);
            legacyTimes.Add(watch.Elapsed.TotalSeconds);
        }

        var assembler = new GvspFrameAssembler { PacketSize = packetSize };
        long done = 0;
        assembler.FrameCompleted = f => { done++; assembler.Release(f); };
        var times = new List<double>();
        long allocated = 0;
        for (int r = 0; r <= rounds; r++)
        {
            for (int i = 0; i < packets.Count; i++)
            {
                BinaryPrimitives.WriteUInt16BigEndian(packets[i].AsSpan(2), (ushort)(r * frames + frameOf[i] + 1));
            }
            long a0 = GC.GetAllocatedBytesForCurrentThread();
            watch.Restart();
            foreach (var p in packets) assembler.Process(p);
            if (r > 0)
            {
                times.Add(watch.Elapsed.TotalSeconds);
                allocated += GC.GetAllocatedBytesForCurrentThread() - a0;
            }
        }
        Assert.Equal(frames * (rounds + 1), done);
        // Median round: the machine running the tests is often shared, so the mean is noisy
        double legacy = Median(legacyTimes), current = Median(times);
        long frameBytes = (long)W * H * frames;
        output.WriteLine($"packet {packetSize} ({packets.Count / frames} packets/frame): " +
            $"legacy {frameBytes / legacy / 1e6:F0} MB/s, {legacy * 1e9 / packets.Count:F0} ns/packet | " +
            $"assembler {frameBytes / current / 1e6:F0} MB/s, {current * 1e9 / packets.Count:F0} ns/packet, {allocated / (frames * rounds)} B/frame");
    }

    private static double Median(List<double> values)
    {
        values.Sort();
        return values[values.Count / 2];
    }

    /// <summary>
    /// Two threads feeding the same assembler (like two receive threads on one socket)
    /// </summary>
    [BenchTheory]
    [InlineData(1500)]
    [InlineData(9000)]
    public void HotPathCostTwoThreads(int packetSize)
    {
        const int frames = 40, rounds = 40;
        var (packets, frameOf) = Build(packetSize, frames);
        long totalPackets = (long)packets.Count * rounds;
        var assembler = new GvspFrameAssembler { PacketSize = packetSize };
        long done = 0;
        assembler.FrameCompleted = f => { Interlocked.Increment(ref done); assembler.Release(f); };
        double elapsed = 0;
        for (int r = 0; r <= rounds; r++)
        {
            for (int i = 0; i < packets.Count; i++)
            {
                BinaryPrimitives.WriteUInt16BigEndian(packets[i].AsSpan(2), (ushort)(r * frames + frameOf[i] + 1));
            }
            var watch = Stopwatch.StartNew();
            // Two readers taking the next packet in turn, like two threads reading one socket
            int next = -1;
            Parallel.For(0, 2, _ =>
            {
                int i;
                while ((i = Interlocked.Increment(ref next)) < packets.Count) assembler.Process(packets[i]);
            });
            assembler.Poll();
            if (r > 0) elapsed += watch.Elapsed.TotalSeconds;
        }
        output.WriteLine($"packet {packetSize}, 2 threads: {elapsed * 1e9 / totalPackets:F0} ns/packet wall, " +
            $"{(long)W * H * frames * rounds / elapsed / 1e6:F0} MB/s, frames {done} of {frames * (rounds + 1)}, dropped {assembler.FramesDropped}");
    }

    /// <summary>
    /// End to end with the simulated camera: share of frames delivered under packet loss, with and without resend
    /// </summary>
    [BenchTheory]
    [InlineData(0.001, false)]
    [InlineData(0.001, true)]
    [InlineData(0.01, false)]
    [InlineData(0.01, true)]
    public async Task Loss(double loss, bool resend)
    {
        using var simulator = new SimulatedCamera(new SimulatorOptions { GvcpPort = 0, Width = W, Height = H, FrameRate = 30, StreamPacketLoss = loss });
        simulator.Start();
        using var gvcp = new Gvcp { PortGvcp = simulator.GvcpPort };
        gvcp.CameraIp = "127.0.0.1";
        var receiver = new StreamReceiverBufferswap();
        var camera = new Camera(gvcp) { StreamReceiver = receiver, IsPacketResendEnabled = resend };
        long frames = 0;
        camera.FrameReady += (_, _) => Interlocked.Increment(ref frames);
        Assert.True(await camera.StartStreamAsync("127.0.0.1"));
        await Task.Delay(500);
        long s0 = simulator.Statistics.FramesSent, f0 = Interlocked.Read(ref frames);
        await Task.Delay(5000);
        long sent = simulator.Statistics.FramesSent - s0, got = Interlocked.Read(ref frames) - f0;
        await camera.StopStream();
        var a = receiver.Assembler;
        output.WriteLine($"loss {loss * 100}% resend {resend}: sent {sent}, delivered {got} ({100.0 * got / sent:F1}%), recovered packets {a.PacketsRecovered}, dropped {a.FramesDropped}");
    }

    /// <summary>
    /// End to end CPU: process CPU time per received frame while streaming 1280x960 at 150 fps from the simulator
    /// (includes the simulator's own sending cost, so compare runs, not absolute values)
    /// </summary>
    [BenchTheory]
    [InlineData(1)]
    [InlineData(2)]
    public async Task EndToEndCpu(int threads)
    {
        using var simulator = new SimulatedCamera(new SimulatorOptions { GvcpPort = 0, Width = W, Height = H, FrameRate = 150 });
        simulator.Start();
        using var gvcp = new Gvcp { PortGvcp = simulator.GvcpPort };
        gvcp.CameraIp = "127.0.0.1";
        var receiver = new StreamReceiverBufferswap { ReceiveThreadCount = threads };
        var camera = new Camera(gvcp) { StreamReceiver = receiver };
        long frames = 0;
        camera.FrameReady += (_, _) => Interlocked.Increment(ref frames);
        Assert.True(await camera.StartStreamAsync("127.0.0.1"));
        await Task.Delay(500);
        var process = Process.GetCurrentProcess();
        process.Refresh();
        var cpu0 = process.TotalProcessorTime;
        long f0 = Interlocked.Read(ref frames), s0 = simulator.Statistics.FramesSent;
        await Task.Delay(4000);
        process.Refresh();
        var cpu = process.TotalProcessorTime - cpu0;
        long got = Interlocked.Read(ref frames) - f0, sent = simulator.Statistics.FramesSent - s0;
        await camera.StopStream();
        output.WriteLine($"end to end, {threads} receive thread(s): sent {sent}, received {got}, process CPU {cpu.TotalMilliseconds / Math.Max(1, got):F2} ms/frame");
    }
}
