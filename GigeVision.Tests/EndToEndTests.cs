using GenICam;
using GigeVision.Core.Enums;
using GigeVision.Core.Models;
using GigeVision.Core.Services;
using GigeVision.Simulator;
using System.Collections.Concurrent;
using System.Diagnostics;
using Xunit;
using Xunit.Abstractions;
using Gvcp = GigeVision.Core.Services.Gvcp;

namespace GigeVision.Tests;

/// <summary>
/// Library against the simulated camera over loopback
/// </summary>
public class EndToEndTests
{
    private const string Ip = "127.0.0.1";
    private readonly ITestOutputHelper output;

    public EndToEndTests(ITestOutputHelper output)
    {
        this.output = output;
    }

    private static SimulatedCamera StartSimulator(Action<SimulatorOptions>? configure = null)
    {
        var options = new SimulatorOptions { GvcpPort = 0 };
        configure?.Invoke(options);
        var simulator = new SimulatedCamera(options);
        simulator.Start();
        return simulator;
    }

    private static Gvcp Connect(SimulatedCamera simulator, int timeout = 500)
    {
        var gvcp = new Gvcp { ReceiveTimeoutInMilliseconds = timeout, PortGvcp = simulator.GvcpPort };
        gvcp.CameraIp = Ip;
        return gvcp;
    }

    [Fact]
    public async Task DiscoversSimulator()
    {
        using var simulator = StartSimulator();
        using var gvcp = new Gvcp();
        var info = await gvcp.DiscoverAsync(Ip, simulator.GvcpPort);
        Assert.NotNull(info);
        Assert.Equal("SimCam-1", info!.Model);
        Assert.Equal("SIM0001", info.SerialNumber);
        Assert.Equal(Ip, info.IP);
    }

    [Fact]
    public async Task LoadsXmlAndReadsFeatures()
    {
        using var simulator = StartSimulator();
        using var gvcp = Connect(simulator);
        Assert.True(await gvcp.ReadXmlFileAsync(Ip));
        await gvcp.ReadAllRegisterAddressFromCameraAsync();
        Assert.NotEmpty(gvcp.CategoryDictionary);
        Assert.Contains("ExposureTime", gvcp.RegistersDictionary.Keys);
        Assert.Contains("GevSCPSPacketSize", gvcp.RegistersDictionary.Keys);
        var width = (await gvcp.GetRegister("Width")).pValue;
        Assert.Equal(640, await width.GetValueAsync());
        var vendor = await gvcp.GetRegisterCategory("DeviceVendorName");
        Assert.NotNull(vendor);
        var pixelFormat = (await gvcp.GetRegister("PixelFormat")).pValue;
        Assert.Equal((long)PixelFormat.Mono8, await pixelFormat.GetValueAsync());
    }

    [Fact]
    public async Task ReadsAndWritesFloatFeatures()
    {
        using var simulator = StartSimulator();
        using var gvcp = Connect(simulator);
        Assert.True(await gvcp.ReadXmlFileAsync(Ip));
        var exposure = Assert.IsAssignableFrom<IFloat>(await gvcp.GetRegisterCategory("ExposureTime"));
        Assert.Equal(10000.0, await exposure.GetValueAsync());
        Assert.True(await gvcp.TakeControl(false));
        await exposure.SetValueAsync(1234.5);
        Assert.Equal(1234.5, await exposure.GetValueAsync());
        Assert.Equal(1234.5f, BitConverter.Int32BitsToSingle((int)simulator.ReadRegister(Features.ExposureTime)));
        Assert.Equal(1000000.0, await exposure.GetMaxAsync());
        await gvcp.LeaveControl();
    }

    [Fact]
    public async Task ControlIsExclusive()
    {
        using var simulator = StartSimulator();
        using var first = Connect(simulator);
        using var second = Connect(simulator);
        Assert.True(await first.TakeControl(false));
        Assert.False(await second.TakeControl(false));
        var denied = await second.WriteRegisterAsync(GvcpRegister.GevSCPD, 5);
        Assert.Equal(GvcpStatus.GEV_STATUS_ACCESS_DENIED, denied.Status);
        Assert.True((await first.WriteRegisterAsync(GvcpRegister.GevSCPD, 5)).IsSuccess);
        Assert.True(await first.LeaveControl());
        Assert.True(await second.TakeControl(false));
        await second.LeaveControl();
    }

    [Fact]
    public async Task HeartbeatKeepsControlAndTimeoutReleasesIt()
    {
        using var simulator = StartSimulator();
        using var keeper = Connect(simulator);
        keeper.HeartbeatTimeoutInMilliseconds = 600;
        Assert.True(await keeper.TakeControl(true));
        await Task.Delay(1500);
        Assert.NotNull(simulator.Controller);
        Assert.True(keeper.IsInControl);
        Assert.True(await keeper.LeaveControl());
        Assert.Null(simulator.Controller);

        using var silent = Connect(simulator);
        Assert.True(await silent.TakeControl(false));
        Assert.True((await silent.WriteRegisterAsync(GvcpRegister.HeartbeatTimeout, 500)).IsSuccess);
        await Task.Delay(1200);
        Assert.Null(simulator.Controller);
    }

    [Fact]
    public async Task ControlLostIsReported()
    {
        using var simulator = StartSimulator();
        using var gvcp = Connect(simulator);
        gvcp.HeartbeatTimeoutInMilliseconds = 400;
        var lost = new TaskCompletionSource();
        gvcp.ControlLost += (_, _) => lost.TrySetResult();
        Assert.True(await gvcp.TakeControl(true));
        simulator.ReleaseControl();
        var completed = await Task.WhenAny(lost.Task, Task.Delay(3000));
        Assert.Same(lost.Task, completed);
        Assert.False(gvcp.IsInControl);
    }

    [Fact]
    public async Task RetriesLostCommands()
    {
        using var simulator = StartSimulator(o => o.GvcpCommandLoss = 0.3);
        using var gvcp = Connect(simulator, timeout: 80);
        gvcp.CommandRetries = 8;
        for (int i = 0; i < 40; i++)
        {
            var reply = await gvcp.ReadRegistersAsync(Features.Width, Features.Height);
            Assert.True(reply.IsSuccess, reply.Status.ToString());
            Assert.Equal(new uint[] { 640, 480 }, reply.RegisterValues);
        }
        Assert.True(simulator.Statistics.CommandsIgnored > 0);
    }

    [Fact]
    public async Task IgnoresStaleAcknowledges()
    {
        using var simulator = StartSimulator(o => o.GvcpStaleAckRate = 0.4);
        using var gvcp = Connect(simulator, timeout: 300);
        for (int i = 0; i < 40; i++)
        {
            uint address = i % 2 == 0 ? Features.Width : Features.Height;
            var reply = await gvcp.ReadRegistersAsync(address);
            Assert.True(reply.IsSuccess);
            Assert.Equal(i % 2 == 0 ? 640u : 480u, reply.RegisterValue);
        }
    }

    [Fact]
    public async Task WaitsForPendingAcknowledge()
    {
        using var simulator = StartSimulator(o => o.UserSetLoadDuration = TimeSpan.FromMilliseconds(1200));
        using var gvcp = Connect(simulator, timeout: 300);
        gvcp.CommandRetries = 0;
        Assert.True(await gvcp.ReadXmlFileAsync(Ip));
        Assert.True(await gvcp.TakeControl(false));
        var userSetLoad = (await gvcp.GetRegister("UserSetLoad")).pValue;
        var watch = Stopwatch.StartNew();
        var reply = (GvcpReply)await userSetLoad.SetValueAsync(1);
        Assert.True(reply.IsSuccess, reply.Status.ToString());
        Assert.True(watch.ElapsedMilliseconds >= 1100);
        Assert.True(simulator.Statistics.PendingAcksSent > 0);
        await gvcp.LeaveControl();
    }

    [Theory]
    [InlineData(4, "Cam1")]
    [InlineData(8, "Camera 2")]
    [InlineData(16, "Line 3")]
    public async Task WritesStringRegistersInOrder(ushort length, string text)
    {
        using var simulator = StartSimulator(o => o.ZipXml = false);
        using var gvcp = Connect(simulator);
        Assert.True(await gvcp.TakeControl(false));
        var properties = new CategoryProperties(string.Empty, "DeviceUserID", string.Empty, string.Empty, GenVisibility.Beginner, false);
        var userId = new GenStringReg(properties, (long)GvcpRegister.UserDefinedName, length, GenAccessMode.RW, new GigeVision.Core.GenPort(gvcp), null);

        Assert.True((await userId.SetValueAsync(text)).IsSentAndReplyReceived);

        var read = await gvcp.ReadMemoryAsync(Ip, (uint)GvcpRegister.UserDefinedName, 16);
        Assert.Equal(text, System.Text.Encoding.ASCII.GetString(read.MemoryValue, 0, text.Length));
        Assert.Equal(text, userId.Value);
        Assert.Equal(text, await userId.GetValueAsync());
        await gvcp.LeaveControl();
    }

    [Fact]
    public async Task ReadsAndWritesMemory()
    {
        using var simulator = StartSimulator(o => o.ZipXml = false);
        using var gvcp = Connect(simulator);
        Assert.True(await gvcp.TakeControl(false));
        var name = "Hello camera 123"u8.ToArray();
        Assert.True((await gvcp.WriteMemoryAsync((uint)GvcpRegister.UserDefinedName, name)).IsSuccess);
        var read = await gvcp.ReadMemoryAsync(Ip, (uint)GvcpRegister.UserDefinedName, name.Length);
        Assert.True(read.IsSuccess);
        Assert.Equal(name, read.MemoryValue.Take(name.Length).ToArray());
        // A long read is split in chunks
        var xml = await gvcp.ReadMemoryAsync(Ip, Features.XmlFileAddress, 3000);
        Assert.True(xml.IsSuccess);
        Assert.Equal(3000, xml.MemoryValue.Length);
        Assert.StartsWith("<?xml", System.Text.Encoding.ASCII.GetString(xml.MemoryValue));
        await gvcp.LeaveControl();
    }

    private async Task<(Dictionary<ulong, byte[]> sent, ConcurrentDictionary<ulong, byte[]> received, Camera camera)> StreamAsync(
        SimulatedCamera simulator, int frames, bool resend = true, int tolerance = 0, TimeSpan? maxTime = null)
    {
        var sent = new Dictionary<ulong, byte[]>();
        simulator.FrameSent += (block, image) =>
        {
            lock (sent) sent[block] = image.ToArray();
        };
        var gvcp = Connect(simulator);
        var camera = new Camera(gvcp) { IsPacketResendEnabled = resend, MissingPacketTolerance = tolerance };
        var received = new ConcurrentDictionary<ulong, byte[]>();
        camera.FrameReady += (sender, data) => received[(ulong)sender!] = data.ToArray();
        camera.Updates += (_, message) => output.WriteLine(message);
        Assert.True(await camera.StartStreamAsync(Ip));
        var watch = Stopwatch.StartNew();
        while (received.Count < frames && watch.Elapsed < (maxTime ?? TimeSpan.FromSeconds(10)))
        {
            await Task.Delay(20);
        }
        Assert.Equal(0, (int)(await camera.StopStream() ? 1 : 0));
        return (sent, received, camera);
    }

    private static void AssertFramesMatch(Dictionary<ulong, byte[]> sent, ConcurrentDictionary<ulong, byte[]> received)
    {
        lock (sent)
        {
            foreach (var (block, data) in received)
            {
                Assert.True(sent.ContainsKey(block), $"Block {block} was never sent");
                Assert.Equal(sent[block], data);
            }
        }
    }

    [Fact]
    public async Task StreamsFrames()
    {
        using var simulator = StartSimulator(o => o.FrameRate = 60);
        var (sent, received, camera) = await StreamAsync(simulator, 20);
        Assert.True(received.Count >= 20, $"{received.Count} frames");
        AssertFramesMatch(sent, received);
        Assert.False(simulator.IsAcquiring);
        Assert.Null(simulator.Controller);
        Assert.Equal(0u, simulator.ReadRegister(Bootstrap.Scda0));
        output.WriteLine($"Packet size {camera.Payload}");
    }

    [Theory]
    [InlineData(SimPixelFormat.Mono16)]
    [InlineData(SimPixelFormat.RGB8)]
    [InlineData(SimPixelFormat.Mono12p)]
    public async Task StreamsOtherPixelFormats(SimPixelFormat format)
    {
        using var simulator = StartSimulator(o => { o.FrameRate = 60; o.PixelFormat = format; });
        var (sent, received, camera) = await StreamAsync(simulator, 5);
        Assert.True(received.Count >= 5);
        Assert.Equal(PatternGenerator.FrameSize(format, 640, 480), received.First().Value.Length);
        Assert.Equal((uint)format, (uint)camera.PixelFormat);
        AssertFramesMatch(sent, received);
    }

    [Fact]
    public async Task StreamsWithExtendedIds()
    {
        using var simulator = StartSimulator(o => { o.FrameRate = 60; o.ExtendedIds = true; });
        var (sent, received, camera) = await StreamAsync(simulator, 10);
        Assert.True(received.Count >= 10);
        AssertFramesMatch(sent, received);
        Assert.True(((StreamReceiverBase)camera.StreamReceiver).Assembler.IsExtendedId);
    }

    [Fact]
    public async Task RecoversLostPacketsWithResend()
    {
        using var simulator = StartSimulator(o => { o.FrameRate = 30; o.StreamPacketLoss = 0.02; });
        var (sent, received, camera) = await StreamAsync(simulator, 20);
        var assembler = ((StreamReceiverBase)camera.StreamReceiver).Assembler;
        output.WriteLine($"dropped by sim {simulator.Statistics.PacketsDropped}, resent {simulator.Statistics.PacketsResent}, recovered {assembler.PacketsRecovered}, frames dropped {assembler.FramesDropped}");
        Assert.True(camera.IsPacketResendSupported);
        Assert.True(received.Count >= 20);
        Assert.True(simulator.Statistics.PacketsDropped > 0);
        Assert.True(assembler.PacketsRecovered > 0);
        AssertFramesMatch(sent, received);
    }

    [Fact]
    public async Task RecoversLostLeaderAndTrailer()
    {
        using var simulator = StartSimulator(o => { o.FrameRate = 20; o.StreamPacketLoss = 0.05; o.DropLeaderAndTrailer = true; });
        var (sent, received, _) = await StreamAsync(simulator, 15);
        Assert.True(received.Count >= 15);
        AssertFramesMatch(sent, received);
    }

    [Fact]
    public async Task DropsDamagedFramesWithoutResend()
    {
        using var simulator = StartSimulator(o => { o.FrameRate = 30; o.StreamPacketLoss = 0.02; });
        var (sent, received, camera) = await StreamAsync(simulator, 1000, resend: false, maxTime: TimeSpan.FromSeconds(1.5));
        var assembler = ((StreamReceiverBase)camera.StreamReceiver).Assembler;
        Assert.True(assembler.FramesDropped > 0);
        Assert.Equal(0, simulator.Statistics.ResendRequests);
        AssertFramesMatch(sent, received);
    }
}
