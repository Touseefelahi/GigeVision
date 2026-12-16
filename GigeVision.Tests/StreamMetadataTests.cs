using GigeVision.Core.Enums;
using GigeVision.Core.Models;
using GigeVision.Core.Services;
using GigeVision.Simulator;
using System.Buffers.Binary;
using Xunit;

namespace GigeVision.Tests;

/// <summary>
/// Vendor pixel formats, compressed frames and chunk data
/// </summary>
public class StreamMetadataTests
{
    private const int PacketSize = 1500;
    private const uint QoiBayerRG8 = 0x81080B99;

    private static (GvspFrameAssembler assembler, List<(byte[] data, GvspFrame frame)> frames) Create()
    {
        var assembler = new GvspFrameAssembler { PacketSize = PacketSize };
        var frames = new List<(byte[], GvspFrame)>();
        assembler.FrameCompleted = frame =>
        {
            frames.Add((frame.ToArray(), frame));
            assembler.Release(frame);
        };
        return (assembler, frames);
    }

    private static byte[][] Packets(byte[] payload, ulong block, uint pixelFormat, int width, int height, ushort payloadType)
    {
        var packets = SimulatedCamera.Packetize(payload, block, (SimPixelFormat)pixelFormat, width, height, 0, 0, PacketSize, extended: false, timestamp: 123456789);
        BinaryPrimitives.WriteUInt16BigEndian(packets[0].AsSpan(8 + 2), payloadType);
        BinaryPrimitives.WriteUInt16BigEndian(packets[^1].AsSpan(8 + 2), payloadType);
        return packets;
    }

    private static byte[] Pattern(int length, int seed)
    {
        var data = new byte[length];
        for (int i = 0; i < data.Length; i++) data[i] = (byte)(i * 7 + seed);
        return data;
    }

    private static void AppendChunk(List<byte> block, uint id, byte[] data)
    {
        block.AddRange(data);
        var tag = new byte[8];
        BinaryPrimitives.WriteUInt32BigEndian(tag, id);
        BinaryPrimitives.WriteUInt32BigEndian(tag.AsSpan(4), (uint)data.Length);
        block.AddRange(tag);
    }

    [Fact]
    public void RegisteredFormatHasNameSizeAndBayerFlag()
    {
        PixelFormatRegistry.Register(QoiBayerRG8, new CustomPixelFormat("QOI_BayerRG8", 8, isBayer: true, isCompressed: true));
        try
        {
            var format = (PixelFormat)QoiBayerRG8;
            Assert.Equal("QOI_BayerRG8", PixelFormatInfo.GetName(format));
            Assert.Equal(8, PixelFormatInfo.BitsPerPixel(format));
            Assert.Equal(640 * 480, PixelFormatInfo.FrameSize(format, 640, 480));
            Assert.True(PixelFormatInfo.IsBayer(format));
            Assert.True(PixelFormatInfo.IsCompressed(format));
            Assert.True(PixelFormatInfo.IsCustom(format));
        }
        finally
        {
            PixelFormatRegistry.Unregister(QoiBayerRG8);
        }
        Assert.Equal("0x81080B99", PixelFormatInfo.GetName(QoiBayerRG8));
        Assert.Equal("Mono8", PixelFormatInfo.GetName(PixelFormat.Mono8));
        Assert.False(PixelFormatInfo.IsBayer((PixelFormat)QoiBayerRG8));
    }

    [Fact]
    public void PixelFormatEnumHoldsVendorCodes()
    {
        // The enum is uint now, so vendor codes with bit 31 set stay positive
        Assert.Equal(QoiBayerRG8, (uint)(PixelFormat)QoiBayerRG8);
        Assert.Equal(typeof(uint), Enum.GetUnderlyingType(typeof(PixelFormat)));
    }

    [Fact]
    public void CompressedFrameSizeComesFromTheTrailer()
    {
        PixelFormatRegistry.Register(QoiBayerRG8, new CustomPixelFormat("QOI_BayerRG8", 8, isBayer: true, isCompressed: true));
        try
        {
            var (assembler, frames) = Create();
            // Two frames of different compressed sizes, both far below 640 x 480
            var first = Pattern(10_000, 1);
            var second = Pattern(4_321, 2);
            foreach (var packet in Packets(first, 1, QoiBayerRG8, 640, 480, 0x0001)) assembler.Process(packet);
            foreach (var packet in Packets(second, 2, QoiBayerRG8, 640, 480, 0x0001)) assembler.Process(packet);
            Assert.Equal(2, frames.Count);
            Assert.Equal(first, frames[0].data);
            Assert.Equal(second, frames[1].data);
            Assert.True(frames[0].frame.IsComplete);
            Assert.Equal((PixelFormat)QoiBayerRG8, frames[1].frame.PixelFormat);
        }
        finally
        {
            PixelFormatRegistry.Unregister(QoiBayerRG8);
        }
    }

    [Theory]
    [InlineData((ushort)0x4001)]
    [InlineData((ushort)0x0005)]
    public void ChunkDataIsKeptAndParsed(ushort payloadType)
    {
        var (assembler, frames) = Create();
        var image = Pattern(64 * 48, 3);
        var timestamp = new byte[8];
        BinaryPrimitives.WriteUInt64LittleEndian(timestamp, 987654321);
        var exposure = BitConverter.GetBytes(1234.5);
        var block = new List<byte>();
        AppendChunk(block, 0xA5A5A5A5, image);
        AppendChunk(block, 0x00000001, timestamp);
        AppendChunk(block, 0x00010006, exposure);
        var payload = block.ToArray();

        foreach (var packet in Packets(payload, 9, (uint)PixelFormat.Mono8, 64, 48, payloadType)) assembler.Process(packet);

        var (data, frame) = Assert.Single(frames);
        Assert.Equal(payload, data);
        Assert.True(frame.HasChunkData);
        Assert.Equal(123456789ul, frame.Timestamp);
        Assert.Equal(9ul, frame.BlockId);

        Assert.True(ChunkParser.TryParse(data, out var chunks));
        Assert.Equal(new uint[] { 0xA5A5A5A5, 1, 0x00010006 }, chunks.Select(c => c.Id));
        Assert.Equal(0, chunks[0].Offset);
        Assert.Equal(image.Length, chunks[0].Length);
        Assert.True(ChunkParser.TryGetChunk(data, 0x00010006, out var exposureData));
        Assert.Equal(1234.5, BitConverter.ToDouble(exposureData));
        Assert.False(ChunkParser.TryGetChunk(data, 0x1234, out _));
    }

    [Fact]
    public void ImageWithoutChunksIsNotParsed()
    {
        var (assembler, frames) = Create();
        var image = Pattern(64 * 48, 4);
        foreach (var packet in Packets(image, 1, (uint)PixelFormat.Mono8, 64, 48, 0x0001)) assembler.Process(packet);
        var frame = Assert.Single(frames).frame;
        Assert.False(frame.HasChunkData);
    }

    [Fact]
    public void BrokenChunkLayoutIsRejected()
    {
        var block = new byte[16];
        BinaryPrimitives.WriteUInt32BigEndian(block.AsSpan(8), 1);
        BinaryPrimitives.WriteUInt32BigEndian(block.AsSpan(12), 100); // longer than the block
        Assert.False(ChunkParser.TryParse(block, out _));
        Assert.False(ChunkParser.TryParse(new byte[5], out _));
        Assert.True(ChunkParser.TryParse(ReadOnlySpan<byte>.Empty, out var none));
        Assert.Empty(none);
    }
}
