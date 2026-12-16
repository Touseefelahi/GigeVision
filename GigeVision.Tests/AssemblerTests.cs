using GigeVision.Core.Models;
using GigeVision.Core.Services;
using GigeVision.Simulator;
using System.Collections.Concurrent;
using Xunit;

namespace GigeVision.Tests;

public class AssemblerTests
{
    private const int PacketSize = 1500;

    private static byte[] Image(int width, int height, long frame = 0)
    {
        var image = new byte[width * height];
        PatternGenerator.Draw(image, SimPixelFormat.Mono8, width, height, TestPattern.Diagonal, frame);
        return image;
    }

    private static byte[][] Packets(byte[] image, ulong block, int width, int height, bool extended = false, int packetSize = PacketSize)
        => SimulatedCamera.Packetize(image, block, SimPixelFormat.Mono8, width, height, 0, 0, packetSize, extended);

    private static (GvspFrameAssembler assembler, List<(ulong block, byte[] data, GvspFrame frame)> frames, List<ulong> dropped) Create(int packetSize = PacketSize)
    {
        var assembler = new GvspFrameAssembler { PacketSize = packetSize };
        var frames = new List<(ulong, byte[], GvspFrame)>();
        var dropped = new List<ulong>();
        assembler.FrameCompleted = frame =>
        {
            lock (frames) frames.Add((frame.BlockId, frame.ToArray(), frame));
            assembler.Release(frame);
        };
        assembler.FrameDropped = (block, _) => { lock (dropped) dropped.Add(block); };
        return (assembler, frames, dropped);
    }

    [Fact]
    public void AssemblesInOrderFrame()
    {
        var (assembler, frames, _) = Create();
        var image = Image(640, 480);
        foreach (var packet in Packets(image, 1, 640, 480)) assembler.Process(packet);
        var frame = Assert.Single(frames);
        Assert.Equal(image, frame.data);
        Assert.Equal(640, frame.frame.Width);
        Assert.Equal(480, frame.frame.Height);
        Assert.Equal(0, frame.frame.MissingPackets);
    }

    [Fact]
    public void AssemblesShuffledFrameWithDuplicates()
    {
        var (assembler, frames, _) = Create();
        var image = Image(320, 240, 5);
        var packets = Packets(image, 7, 320, 240).ToList();
        packets.AddRange(packets.Take(10));
        var random = new Random(42);
        foreach (var packet in packets.OrderBy(_ => random.Next())) assembler.Process(packet);
        var frame = Assert.Single(frames);
        Assert.Equal(image, frame.data);
        Assert.True(assembler.DuplicatePackets >= 1);
    }

    [Fact]
    public void LastPacketFirstDoesNotCorruptOffsets()
    {
        var (assembler, frames, _) = Create();
        var image = Image(333, 77);
        var packets = Packets(image, 3, 333, 77);
        // Trailer, then the short last data packet, then the rest
        assembler.Process(packets[^1]);
        assembler.Process(packets[^2]);
        foreach (var packet in packets.Take(packets.Length - 2)) assembler.Process(packet);
        var frame = Assert.Single(frames);
        Assert.Equal(image, frame.data);
    }

    [Fact]
    public void RequestsMissingPacketsAndRecovers()
    {
        var (assembler, frames, _) = Create();
        assembler.PacketResendEnabled = true;
        var requested = new List<(ulong block, uint first, uint last)>();
        assembler.ResendRequested = (block, first, last, _) => requested.Add((block, first, last));
        var image = Image(640, 480);
        var packets = Packets(image, 9, 640, 480);
        var lost = new HashSet<int> { 5, 6, 7, 100 };
        for (int i = 0; i < packets.Length; i++)
        {
            if (!lost.Contains(i)) assembler.Process(packets[i]);
        }
        Assert.Empty(frames);
        Thread.Sleep(5);
        assembler.Poll();
        Assert.Equal(new[] { (9ul, 5u, 7u), (9ul, 100u, 100u) }, requested);

        foreach (int id in lost)
        {
            var copy = (byte[])packets[id].Clone();
            copy[0] = 0x01; // status PACKET_RESEND
            copy[1] = 0x00;
            assembler.Process(copy);
        }
        var frame = Assert.Single(frames);
        Assert.Equal(image, frame.data);
        Assert.Equal(4, frame.frame.ResentPackets);
        Assert.Equal(4, assembler.PacketsRecovered);
    }

    [Fact]
    public void LostTrailerIsRequestedAfterTimeout()
    {
        var (assembler, frames, _) = Create();
        assembler.PacketResendEnabled = true;
        assembler.ResendTimeoutMilliseconds = 10;
        var requested = new List<(uint first, uint last)>();
        assembler.ResendRequested = (_, first, last, _) => requested.Add((first, last));
        var image = Image(100, 100);
        var packets = Packets(image, 2, 100, 100);
        // Lose the last data packet and the trailer: nothing tells the block ended
        foreach (var packet in packets.Take(packets.Length - 2)) assembler.Process(packet);
        Thread.Sleep(30);
        assembler.Poll();
        Assert.Single(requested);
        Assert.Equal((uint)(packets.Length - 2), requested[0].first);
        assembler.Process(packets[^2]);
        Assert.Single(frames);
    }

    [Fact]
    public void DropsIncompleteFrameWithoutResend()
    {
        var (assembler, frames, dropped) = Create();
        var image = Image(200, 200);
        var packets = Packets(image, 4, 200, 200);
        for (int i = 0; i < packets.Length; i++)
        {
            if (i != 3) assembler.Process(packets[i]);
        }
        Thread.Sleep(5);
        assembler.Poll();
        Assert.Empty(frames);
        Assert.Equal(new[] { 4ul }, dropped);
        // Late packet of a closed block is ignored
        assembler.Process(packets[3]);
        Assert.Empty(frames);
    }

    [Fact]
    public void ToleranceDeliversIncompleteFrame()
    {
        var (assembler, frames, _) = Create();
        assembler.MissingPacketTolerance = 2;
        var image = Image(200, 200);
        var packets = Packets(image, 4, 200, 200);
        for (int i = 0; i < packets.Length; i++)
        {
            if (i != 3) assembler.Process(packets[i]);
        }
        Thread.Sleep(5);
        assembler.Poll();
        var frame = Assert.Single(frames);
        Assert.Equal(1, frame.frame.MissingPackets);
        Assert.Equal(1, assembler.FramesIncomplete);
    }

    [Fact]
    public void ExtendedIdsSupportMoreThan65535Packets()
    {
        const int packetSize = 576;
        var (assembler, frames, _) = Create(packetSize);
        int width = 4096, height = 9100; // 37 MB, 70 000 packets
        var image = Image(width, height);
        var packets = Packets(image, 0x1_0000_0001, width, height, extended: true, packetSize);
        Assert.True(packets.Length > 65537);
        foreach (var packet in packets) assembler.Process(packet);
        var frame = Assert.Single(frames);
        Assert.Equal(0x1_0000_0001ul, frame.block);
        Assert.Equal(image, frame.data);
    }

    [Fact]
    public void ManyThreadsManyFrames()
    {
        var assembler = new GvspFrameAssembler { PacketSize = PacketSize, MissingPacketTolerance = 0 };
        var results = new ConcurrentDictionary<ulong, byte[]>();
        assembler.FrameCompleted = frame =>
        {
            results[frame.BlockId] = frame.ToArray();
            assembler.Release(frame);
        };
        const int frameCount = 40;
        var images = Enumerable.Range(1, frameCount).Select(i => Image(640, 480, i)).ToArray();
        var allPackets = new List<byte[]>();
        // Two frames in flight at a time, interleaved
        for (int f = 0; f < frameCount; f += 2)
        {
            var a = Packets(images[f], (ulong)f + 1, 640, 480);
            var b = Packets(images[f + 1], (ulong)f + 2, 640, 480);
            for (int i = 0; i < a.Length; i++)
            {
                allPackets.Add(a[i]);
                allPackets.Add(b[i]);
            }
        }
        int next = -1;
        var threads = Enumerable.Range(0, 4).Select(_ => new Thread(() =>
        {
            int index;
            while ((index = Interlocked.Increment(ref next)) < allPackets.Count) assembler.Process(allPackets[index]);
        })).ToList();
        threads.ForEach(t => t.Start());
        threads.ForEach(t => t.Join());
        Assert.Equal(frameCount, results.Count);
        for (int f = 0; f < frameCount; f++)
        {
            Assert.Equal(images[f], results[(ulong)f + 1]);
        }
    }

    [Fact]
    public void CountsEveryPacketAndLatePacketsAreDuplicates()
    {
        var (assembler, frames, _) = Create();
        var image = Image(640, 480);
        var packets = Packets(image, 3, 640, 480);
        foreach (var packet in packets) assembler.Process(packet);
        Assert.Single(frames);
        Assert.Equal(packets.Length, assembler.PacketsReceived);
        // The frame is delivered as soon as its last data packet is in, so the trailer comes after the close
        Assert.Equal(1, assembler.DuplicatePackets);

        // A data packet of the closed block (a late resend) is not a new block
        assembler.Process(packets[5]);
        Assert.Single(frames);
        Assert.Equal(2, assembler.DuplicatePackets);
        Assert.Equal(packets.Length + 1, assembler.PacketsReceived);
    }

    [Fact]
    public void DuplicateDataPacketsInTheMiddleOfABlockAreIgnored()
    {
        var (assembler, frames, _) = Create();
        var image = Image(640, 480, 3);
        var packets = Packets(image, 9, 640, 480);
        for (int i = 0; i < packets.Length; i++)
        {
            assembler.Process(packets[i]);
            if (i > 0 && i < packets.Length - 1) assembler.Process(packets[i]);
        }
        var frame = Assert.Single(frames);
        Assert.Equal(image, frame.data);
        // Every repeated data packet, plus the trailer that comes after the frame was delivered
        Assert.Equal(packets.Length - 1, assembler.DuplicatePackets);
    }

    [Fact]
    public void ResentPacketsAreCountedOnTheFastPath()
    {
        var (assembler, frames, _) = Create();
        var image = Image(640, 480, 4);
        var packets = Packets(image, 11, 640, 480);
        // Mark a few data packets as resent (status 0x0100), they still go to their place
        foreach (int i in new[] { 3, 4, 50 })
        {
            packets[i] = (byte[])packets[i].Clone();
            packets[i][0] = 0x01;
            packets[i][1] = 0x00;
        }
        foreach (var packet in packets) assembler.Process(packet);
        var frame = Assert.Single(frames);
        Assert.Equal(image, frame.data);
        Assert.Equal(3, frame.frame.ResentPackets);
        Assert.Equal(3, assembler.PacketsRecovered);
    }

    [Fact]
    public void SlowPacedStreamIsNotTreatedAsIdle()
    {
        var (assembler, frames, _) = Create(100);
        assembler.PacketResendEnabled = true;
        assembler.ResendTimeoutMilliseconds = 200;
        assembler.FrameTimeoutMilliseconds = 300;
        int resends = 0;
        assembler.ResendRequested = (_, _, _, _) => Interlocked.Increment(ref resends);
        var image = Image(32, 32, 2);
        var packets = Packets(image, 21, 32, 32, packetSize: 100);
        Assert.True(packets.Length > 12);
        // One packet every 40 ms, polled every 5 ms: 8 packets take longer than the resend and frame timeouts,
        // but no gap between two packets comes close to them
        foreach (var packet in packets)
        {
            assembler.Process(packet);
            for (int i = 0; i < 8; i++)
            {
                Thread.Sleep(5);
                assembler.Poll();
            }
        }
        var frame = Assert.Single(frames);
        Assert.Equal(image, frame.data);
        Assert.Equal(0, resends);
    }

    [Fact]
    public void PixelFormatHelpers()
    {
        Assert.True(PixelFormatInfo.IsBayer(GigeVision.Core.Enums.PixelFormat.BayerRG8));
        Assert.True(PixelFormatInfo.IsMonochrome(GigeVision.Core.Enums.PixelFormat.Mono12));
        Assert.True(PixelFormatInfo.IsPacked(GigeVision.Core.Enums.PixelFormat.Mono12Packed));
    }
}
