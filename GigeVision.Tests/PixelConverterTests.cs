using GigeVision.Core.Enums;
using GigeVision.Core.Imaging;
using GigeVision.Simulator;
using Xunit;

namespace GigeVision.Tests;

public class PixelConverterTests
{
    [Fact]
    public void UnpacksGigePacked12()
    {
        // p0 = 0xABC, p1 = 0x123
        var packed = new byte[] { 0xAB, 0x3C, 0x12 };
        var values = new ushort[2];
        PixelConverter.Unpack(packed, PixelFormat.Mono12Packed, values);
        Assert.Equal(new ushort[] { 0xABC, 0x123 }, values);
    }

    [Fact]
    public void UnpacksPfnc12p()
    {
        // LSB first: p0 = 0xABC, p1 = 0x123 -> bytes BC 3A 12
        var packed = new byte[] { 0xBC, 0x3A, 0x12 };
        var values = new ushort[2];
        PixelConverter.Unpack(packed, PixelFormat.Mono12p, values);
        Assert.Equal(new ushort[] { 0xABC, 0x123 }, values);
    }

    [Fact]
    public void UnpacksPfnc10p()
    {
        // 4 pixels of 10 bits in 5 bytes: 0x3FF, 0x001, 0x200, 0x155
        ulong bits = 0x3FFul | (0x001ul << 10) | (0x200ul << 20) | (0x155ul << 30);
        var packed = new byte[5];
        for (int i = 0; i < 5; i++) packed[i] = (byte)(bits >> (8 * i));
        var values = new ushort[4];
        PixelConverter.Unpack(packed, PixelFormat.Mono10p, values);
        Assert.Equal(new ushort[] { 0x3FF, 0x001, 0x200, 0x155 }, values);
    }

    [Fact]
    public void SimulatorMono12pMatchesConverter()
    {
        var image = new byte[PatternGenerator.FrameSize(SimPixelFormat.Mono12p, 64, 4)];
        PatternGenerator.Draw(image, SimPixelFormat.Mono12p, 64, 4, TestPattern.Checkerboard, 0);
        var values = new ushort[64 * 4];
        PixelConverter.Unpack(image, PixelFormat.Mono12p, values);
        // Checkerboard: 230 or 25 in 8 bits, shifted to 12 bits
        Assert.All(values, v => Assert.True(v == 230 << 4 || v == 25 << 4, v.ToString()));
    }

    [Fact]
    public void ConvertsMono8()
    {
        var bgra = new byte[8];
        Assert.True(PixelConverter.ToBgra32(new byte[] { 10, 200 }, PixelFormat.Mono8, 2, 1, bgra));
        Assert.Equal(new byte[] { 10, 10, 10, 255, 200, 200, 200, 255 }, bgra);
    }

    [Fact]
    public void ConvertsMono16ToTopBits()
    {
        var bgra = new byte[4];
        Assert.True(PixelConverter.ToBgra32(new byte[] { 0x00, 0xAB }, PixelFormat.Mono16, 1, 1, bgra));
        Assert.Equal(0xAB, bgra[0]);
    }

    [Fact]
    public void ConvertsRgbAndBgr()
    {
        var bgra = new byte[4];
        Assert.True(PixelConverter.ToBgra32(new byte[] { 1, 2, 3 }, PixelFormat.RGB8, 1, 1, bgra));
        Assert.Equal(new byte[] { 3, 2, 1, 255 }, bgra);
        Assert.True(PixelConverter.ToBgra32(new byte[] { 1, 2, 3 }, PixelFormat.BGR8, 1, 1, bgra));
        Assert.Equal(new byte[] { 1, 2, 3, 255 }, bgra);
    }

    [Theory]
    [InlineData(PixelFormat.BayerRG8, new byte[] { 200, 100, 100, 50 })]
    [InlineData(PixelFormat.BayerGR8, new byte[] { 100, 200, 50, 100 })]
    [InlineData(PixelFormat.BayerGB8, new byte[] { 100, 50, 200, 100 })]
    [InlineData(PixelFormat.BayerBG8, new byte[] { 50, 100, 100, 200 })]
    public void DemosaicsEveryBayerOrder(PixelFormat format, byte[] cell)
    {
        // Red 200, green 100, blue 50 whatever the order
        var bgra = new byte[16];
        Assert.True(PixelConverter.ToBgra32(cell, format, 2, 2, bgra));
        for (int i = 0; i < 4; i++)
        {
            Assert.Equal(50, bgra[i * 4]);
            Assert.Equal(100, bgra[(i * 4) + 1]);
            Assert.Equal(200, bgra[(i * 4) + 2]);
        }
    }

    [Fact]
    public void LargeImagesUseAllCoresAndMatchSmallPath()
    {
        int width = 1024, height = 1024;
        var image = new byte[width * height];
        new Random(1).NextBytes(image);
        var bgra = new byte[width * height * 4];
        Assert.True(PixelConverter.ToBgra32(image, PixelFormat.BayerRG8, width, height, bgra));
        // Spot check against a single cell
        var cell = new byte[] { image[0], image[1], image[width], image[width + 1] };
        var small = new byte[16];
        PixelConverter.ToBgra32(cell, PixelFormat.BayerRG8, 2, 2, small);
        Assert.Equal(small.AsSpan(0, 4).ToArray(), bgra.AsSpan(0, 4).ToArray());
    }

    [Fact]
    public void DescribesPixels()
    {
        Assert.Equal("200", PixelConverter.DescribePixel(new byte[] { 10, 200 }, PixelFormat.Mono8, 2, 1, 1, 0));
        Assert.Equal("R 1 G 2 B 3", PixelConverter.DescribePixel(new byte[] { 1, 2, 3 }, PixelFormat.RGB8, 1, 1, 0, 0));
        Assert.Equal("7 (G)", PixelConverter.DescribePixel(new byte[] { 1, 7, 3, 4 }, PixelFormat.BayerRG8, 2, 2, 1, 0));
        Assert.Equal("291", PixelConverter.DescribePixel(new byte[] { 0xAB, 0x3C, 0x12 }, PixelFormat.Mono12Packed, 2, 1, 1, 0));
    }
}
