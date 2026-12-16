using Emgu.CV;
using GenICam;
using GigeVision.Core.Enums;
using GigeVision.Core.Imaging;
using GigeVision.Core.Services;
using GigeVision.OpenCV;
using System.Text;
using Gvcp = GigeVision.Core.Services.Gvcp;

namespace GigeVision.Tests;

/// <summary>
/// The code samples of README.md, kept here so they are compiled on every build.
/// If you change a sample here, change it in README.md too (and the other way round).
/// These methods are never run: they need a real camera.
/// </summary>
internal static class ReadmeExamples
{
    public static async Task QuickStart()
    {
        using var gvcp = new Gvcp();
        var cameras = await gvcp.GetAllGigeDevicesInNetworkAsnyc();
        if (cameras.Count == 0) return;

        gvcp.CameraIp = cameras[0].IP;
        var camera = new Camera(gvcp);
        camera.FrameReady += (sender, rawFrame) =>
        {
            // One full frame. The buffer is reused, so copy it if you keep it.
            Console.WriteLine($"Frame of {rawFrame.Length} bytes");
        };

        if (await camera.StartStreamAsync())
        {
            await Task.Delay(5000);
            await camera.StopStream();
        }
    }

    public static async Task FindCameras()
    {
        using var gvcp = new Gvcp();
        var cameras = await gvcp.GetAllGigeDevicesInNetworkAsnyc();
        foreach (var info in cameras)
        {
            Console.WriteLine($"{info.ManufacturerName} {info.Model} ({info.SerialNumber}) at {info.IP}, found on PC address {info.NetworkIP}");
        }

        // A camera behind a router, or one you already know the IP of
        var one = await gvcp.DiscoverAsync("192.168.10.99");
    }

    public static async Task ReadRegister()
    {
        using var gvcp = new Gvcp { CameraIp = "192.168.10.99" };

        var reply = await gvcp.ReadRegisterAsync(GvcpRegister.GevSCPSPacketSize);
        if (reply.IsSuccess)
        {
            Console.WriteLine($"0x0D04 = 0x{reply.RegisterValue:X8}");
        }

        // The same register by address
        var sameReply = await gvcp.ReadRegisterAsync("0x0D04");
    }

    public static async Task WriteRegister()
    {
        using var gvcp = new Gvcp { CameraIp = "192.168.10.99" };

        if (!await gvcp.TakeControl())
        {
            throw new Exception("Another application has control of the camera");
        }

        var reply = await gvcp.WriteRegisterAsync(GvcpRegister.GevSCPD, 1000);
        Console.WriteLine(reply.IsSuccess ? "Written" : $"Failed: {reply.Status}");

        await gvcp.LeaveControl();
    }

    public static async Task ReadMemory()
    {
        using var gvcp = new Gvcp { CameraIp = "192.168.10.99" };

        // 32 bytes from 0x0048, the manufacturer name in the bootstrap registers
        var reply = await gvcp.ReadMemoryAsync(gvcp.CameraIp, 0x0048, 32);
        if (reply.IsSuccess)
        {
            Console.WriteLine(Encoding.ASCII.GetString(reply.MemoryValue).TrimEnd('\0'));
        }
    }

    public static async Task Features()
    {
        using var gvcp = new Gvcp { CameraIp = "192.168.10.99" };

        // Downloads the GenICam XML from the camera and reads it
        if (!await gvcp.ReadXmlFileAsync())
        {
            return;
        }

        // Float feature
        if (await gvcp.GetRegisterCategory("ExposureTime") is IFloat exposure)
        {
            Console.WriteLine($"Exposure {await exposure.GetValueAsync()} {exposure.GetUnit()}, max {await exposure.GetMaxAsync()}");

            if (await gvcp.TakeControl())
            {
                await exposure.SetValueAsync(5000);
                await gvcp.LeaveControl();
            }
        }

        // Integer feature
        if (await gvcp.GetRegisterCategory("Width") is IInteger width)
        {
            Console.WriteLine($"Width {await width.GetValueAsync()} (min {await width.GetMinAsync()}, max {await width.GetMaxAsync()})");
        }

        // Enumeration feature: list the choices
        if (await gvcp.GetRegisterCategory("PixelFormat") is IEnumeration pixelFormat)
        {
            foreach (var name in pixelFormat.GetEntries().Keys)
            {
                Console.WriteLine(name);
            }
        }

        // Any feature by name, value as a number
        var (pValue, _) = await gvcp.GetRegister("Height");
        long? height = await pValue.GetValueAsync();
    }

    public static async Task FeaturesByType()
    {
        using var gvcp = new Gvcp { CameraIp = "192.168.10.99" };
        var camera = new Camera(gvcp);
        if (!await camera.SyncParameters() || !await gvcp.TakeControl())
        {
            return;
        }

        double? exposure = await camera.GetParameterValue<double>("ExposureTime");
        string? unit = await camera.GetParameterUnit("ExposureTime");
        await camera.SetCameraParameter("ExposureTime", 5000.0);       // double
        await camera.SetCameraParameter("ReverseX", true);              // bool
        await camera.SetCameraParameter("PixelFormat", "Mono8");       // enumeration entry by name
        int? width = await camera.GetParameterValue<int>("Width");

        await gvcp.LeaveControl();
    }

    public static async Task StreamWithFrameDetails()
    {
        using var gvcp = new Gvcp { CameraIp = "192.168.10.99" };
        var receiver = new StreamReceiverBufferswap();
        var camera = new Camera(gvcp) { StreamReceiver = receiver };

        receiver.FrameReceived += (sender, frame) =>
        {
            // Runs on the library's delivery thread. frame.Buffer is reused after this returns.
            Console.WriteLine($"Block {frame.BlockId}: {frame.Width}x{frame.Height} {frame.PixelFormat}, " +
                              $"missing {frame.MissingPackets}, resent {frame.ResentPackets}");

            if (frame.IsComplete)
            {
                var bgra = new byte[frame.Width * frame.Height * 4];
                PixelConverter.ToBgra32(frame, bgra);
            }
        };

        // Leave the PC address out and the library picks the network card that routes to the camera
        bool started = await camera.StartStreamAsync("192.168.10.221");
        await Task.Delay(5000);
        await camera.StopStream();
    }

    public static async Task StreamToOpenCv()
    {
        using var gvcp = new Gvcp { CameraIp = "192.168.10.99" };
        var receiver = new StreamReceiverOpenCv { Demosaic = true };
        var camera = new Camera(gvcp) { StreamReceiver = receiver };

        receiver.MatReady += (sender, e) =>
        {
            // e.Mat is one of the receiver's ring buffers. Clone it if you keep it.
            using Mat copy = e.Mat.Clone();
        };

        await camera.StartStreamAsync();
    }

    public static async Task ForceIp()
    {
        using var gvcp = new Gvcp();
        var cameras = await gvcp.GetAllGigeDevicesInNetworkAsnyc();
        if (cameras.Count > 0)
        {
            bool done = await gvcp.ForceIPAsync(cameras[0].MacAddress, "192.168.10.243", "255.255.255.0");
            Console.WriteLine(done ? "IP changed" : "Camera did not answer");
        }
    }

    public static void SocketBuffer()
    {
        var receiver = new StreamReceiverBufferswap
        {
            SocketBufferSize = 64 * 1024 * 1024
        };
        // After the stream starts: what the OS really gave
        Console.WriteLine(receiver.ActualSocketBufferSize);
    }
}
