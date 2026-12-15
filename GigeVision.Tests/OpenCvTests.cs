using Emgu.CV;
using Emgu.CV.CvEnum;
using GigeVision.Core.Enums;
using GigeVision.Core.Services;
using GigeVision.OpenCV;
using GigeVision.Simulator;
using System.Diagnostics;
using Xunit;
using Gvcp = GigeVision.Core.Services.Gvcp;

namespace GigeVision.Tests;

public class OpenCvTests
{
    private static bool OpenCvAvailable()
    {
        try
        {
            using var mat = new Mat(2, 2, DepthType.Cv8U, 1);
            return CvInvoke.CountNonZero(mat) >= 0;
        }
        catch (Exception)
        {
            return false;
        }
    }

    [Fact]
    public void ConvertsFormatsToMat()
    {
        if (!OpenCvAvailable()) return;
        using var mono = new Mat();
        Assert.True(MatConverter.ToMat(new byte[] { 1, 2, 3, 4 }, PixelFormat.Mono8, 2, 2, mono));
        Assert.Equal(DepthType.Cv8U, mono.Depth);
        Assert.Equal(4, mono.GetData().Cast<byte>().Sum(b => b) / 2.5);

        using var packed = new Mat();
        Assert.True(MatConverter.ToMat(new byte[] { 0xAB, 0x3C, 0x12 }, PixelFormat.Mono12Packed, 2, 1, packed));
        Assert.Equal(DepthType.Cv16U, packed.Depth);
        var values = (ushort[,])packed.GetData();
        Assert.Equal(0xABC, values[0, 0]);
        Assert.Equal(0x123, values[0, 1]);

        using var rgb = new Mat();
        Assert.True(MatConverter.ToMat(new byte[] { 10, 20, 30 }, PixelFormat.RGB8, 1, 1, rgb));
        var bgr = (byte[,,])rgb.GetData();
        Assert.Equal(30, bgr[0, 0, 0]);
        Assert.Equal(10, bgr[0, 0, 2]);
    }

    [Theory]
    [InlineData(PixelFormat.BayerRG8, new byte[] { 200, 100, 100, 50 })]
    [InlineData(PixelFormat.BayerGR8, new byte[] { 100, 200, 50, 100 })]
    [InlineData(PixelFormat.BayerGB8, new byte[] { 100, 50, 200, 100 })]
    [InlineData(PixelFormat.BayerBG8, new byte[] { 50, 100, 100, 200 })]
    public void DemosaicCodesMatchPfnc(PixelFormat format, byte[] cell)
    {
        if (!OpenCvAvailable()) return;
        // A 4x4 image made of the same 2x2 cell: red 200, green 100, blue 50
        var image = new byte[16];
        for (int y = 0; y < 4; y++)
            for (int x = 0; x < 4; x++)
                image[(y * 4) + x] = cell[((y & 1) * 2) + (x & 1)];
        using var mat = new Mat();
        Assert.True(MatConverter.ToMat(image, format, 4, 4, mat, demosaic: true));
        var data = (byte[,,])mat.GetData();
        // Centre pixel, away from the borders
        Assert.InRange(data[1, 1, 2], 180, 220); // R
        Assert.InRange(data[1, 1, 1], 80, 120);  // G
        Assert.InRange(data[1, 1, 0], 30, 70);   // B
    }

    [Fact]
    public async Task ReceivesMatsFromSimulator()
    {
        if (!OpenCvAvailable()) return;
        using var simulator = new SimulatedCamera(new SimulatorOptions { GvcpPort = 0, FrameRate = 60, PixelFormat = SimPixelFormat.BayerRG8, Pattern = TestPattern.ColorBars });
        simulator.Start();
        using var gvcp = new Gvcp { PortGvcp = simulator.GvcpPort };
        gvcp.CameraIp = "127.0.0.1";
        var receiver = new StreamReceiverOpenCv(3) { Demosaic = true };
        int frames = 0;
        receiver.MatReady += (_, e) =>
        {
            Assert.Equal(3, e.Mat.NumberOfChannels);
            Assert.Equal(640, e.Mat.Width);
            Interlocked.Increment(ref frames);
        };
        var camera = new Camera(gvcp) { StreamReceiver = receiver };
        Assert.True(await camera.StartStreamAsync("127.0.0.1"));
        var watch = Stopwatch.StartNew();
        while (frames < 10 && watch.ElapsedMilliseconds < 5000) await Task.Delay(20);
        await camera.StopStream();
        Assert.True(frames >= 10);
        Assert.Equal(0, receiver.LossCount);
    }
}
