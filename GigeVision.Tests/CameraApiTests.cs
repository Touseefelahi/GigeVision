using GigeVision.Core;
using GigeVision.Core.Enums;
using GigeVision.Core.Models;
using GigeVision.Core.Services;
using GigeVision.Simulator;
using System.Collections.Concurrent;
using System.Diagnostics;
using Xunit;
using Gvcp = GigeVision.Core.Services.Gvcp;

namespace GigeVision.Tests;

/// <summary>
/// Typed parameter access, frame metadata and short register writes against the simulator
/// </summary>
public class CameraApiTests
{
    private const string Ip = "127.0.0.1";

    private static SimulatedCamera StartSimulator(Action<SimulatorOptions>? configure = null)
    {
        var options = new SimulatorOptions { GvcpPort = 0, ZipXml = false };
        configure?.Invoke(options);
        var simulator = new SimulatedCamera(options);
        simulator.Start();
        return simulator;
    }

    private static Gvcp Connect(SimulatedCamera simulator)
    {
        var gvcp = new Gvcp { ReceiveTimeoutInMilliseconds = 500, PortGvcp = simulator.GvcpPort };
        gvcp.CameraIp = Ip;
        return gvcp;
    }

    [Fact]
    public async Task ReadsAndWritesTypedParameters()
    {
        using var simulator = StartSimulator();
        using var gvcp = Connect(simulator);
        var camera = new Camera(gvcp);
        Assert.True(await gvcp.ReadXmlFileAsync(Ip));
        Assert.True(await gvcp.TakeControl(false));

        Assert.True(await camera.SetCameraParameter("ExposureTime", 1234.5));
        Assert.Equal(1234.5, await camera.GetParameterValue<double>("ExposureTime"));
        Assert.Equal(1234.5f, await camera.GetParameterValue<float>("ExposureTime"));
        Assert.Equal("us", await camera.GetParameterUnit("ExposureTime"));
        Assert.Equal(10.0, await camera.GetFloatParameterMinValue("ExposureTime"));
        Assert.Equal(1000000.0, await camera.GetFloatParameterMaxValue("ExposureTime"));

        Assert.True(await camera.SetCameraParameter("ReverseX", true));
        Assert.True(await camera.GetParameterValue<bool>("ReverseX"));
        Assert.Equal(1u, simulator.ReadRegister(Features.ReverseX));
        Assert.True(await camera.SetCameraParameter("ReverseX", false));
        Assert.False(await camera.GetParameterValue<bool>("ReverseX"));

        Assert.True(await camera.SetCameraParameter("TestPattern", nameof(TestPattern.Checkerboard)));
        Assert.Equal(TestPattern.Checkerboard, await camera.GetParameterValue<TestPattern>("TestPattern"));
        Assert.False(await camera.SetCameraParameter("TestPattern", "NoSuchEntry"));

        Assert.Equal(640, await camera.GetParameterValue<int>("Width"));
        Assert.Equal(640u, await camera.GetParameterValue<uint>("Width"));
        Assert.Null(await camera.GetParameterValue<double>("NoSuchFeature"));
        Assert.Null(await camera.GetParameterUnit("Width"));
        await gvcp.LeaveControl();
    }

    [Fact]
    public async Task ShortAndUnalignedWritesKeepTheBytesAround()
    {
        using var simulator = StartSimulator();
        using var gvcp = Connect(simulator);
        Assert.True(await gvcp.TakeControl(false));
        uint address = (uint)GvcpRegister.UserDefinedName;
        var original = "ABCDEFGHIJKLMNOP"u8.ToArray();
        Assert.True((await gvcp.WriteMemoryAsync(address, original)).IsSuccess);
        var port = new GenPort(gvcp);

        // 16 bit integer at an odd address, buffer comes little endian like BitConverter gives it
        var reply = await port.WriteAsync(BitConverter.GetBytes((ushort)0x1234), address + 1, 2);
        Assert.True(((GvcpReply)reply).IsSuccess, $"{((GvcpReply)reply).Status} {((GvcpReply)reply).Error}");
        // 16 bit integer at an aligned address: must not clear the other half of the word
        await port.WriteAsync(BitConverter.GetBytes((ushort)0x5678), address + 4, 2);
        // raw bytes across a word boundary
        await port.WriteAsync("xyzuvw"u8.ToArray(), address + 9, 6);

        var read = await gvcp.ReadMemoryAsync(Ip, address, 16);
        var expected = original.ToArray();
        expected[1] = 0x12; expected[2] = 0x34;
        expected[4] = 0x56; expected[5] = 0x78;
        "xyzuvw"u8.ToArray().CopyTo(expected, 9);
        Assert.Equal(expected, read.MemoryValue.Take(16).ToArray());

        // Reading back through the port gives the same values
        Assert.Equal(0x1234u, ((GvcpReply)await port.ReadAsync(address + 1, 2)).RegisterValue);
        Assert.Equal(0x5678u, ((GvcpReply)await port.ReadAsync(address + 4, 2)).RegisterValue);
        await gvcp.LeaveControl();
    }

    [Fact]
    public async Task FrameReceivedCarriesMetadataAndPacketDelayIsWritten()
    {
        using var simulator = StartSimulator(o => o.FrameRate = 60);
        using var gvcp = Connect(simulator);
        var camera = new Camera(gvcp) { StreamPacketDelay = 1000 };
        var frames = new ConcurrentQueue<(ulong block, ulong timestamp, PixelFormat format, int width, int height, bool complete, int length)>();
        camera.FrameReceived += (_, frame) => frames.Enqueue((frame.BlockId, frame.Timestamp, frame.PixelFormat, frame.Width, frame.Height, frame.IsComplete, frame.Length));
        Assert.True(await camera.StartStreamAsync(Ip));
        Assert.Equal(1000u, simulator.ReadRegister(Bootstrap.Scpd0));
        var watch = Stopwatch.StartNew();
        while (frames.Count < 3 && watch.Elapsed < TimeSpan.FromSeconds(10))
        {
            await Task.Delay(20);
        }
        await camera.StopStream();

        Assert.True(frames.Count >= 3, $"{frames.Count} frames");
        var list = frames.ToArray();
        Assert.All(list, f =>
        {
            Assert.Equal(PixelFormat.Mono8, f.format);
            Assert.Equal(640, f.width);
            Assert.Equal(480, f.height);
            Assert.True(f.complete);
            Assert.Equal(640 * 480, f.length);
            Assert.NotEqual(0ul, f.timestamp);
        });
        Assert.True(list[1].block > list[0].block);
        Assert.Equal("Mono8", camera.PixelFormatName);
    }
}
