using GigeVision.Core.Enums;
using GigeVision.Core.Models;
using GigeVision.Core.Services;
using System.Buffers.Binary;
using Xunit;

namespace GigeVision.Tests;

public class ProtocolTests
{
    [Fact]
    public void ReadRegisterCommandIsBigEndian()
    {
        var command = GvcpCommand.ReadRegisters(new uint[] { 0x0A00, 0x0D04 }, 0x1234);
        Assert.Equal(new byte[] { 0x42, 0x01, 0x00, 0x80, 0x00, 0x08, 0x12, 0x34, 0, 0, 0x0A, 0, 0, 0, 0x0D, 0x04 }, command.CommandBytes);
    }

    [Fact]
    public void LegacyConstructorsStillBuildValidCommands()
    {
        var read = new GvcpCommand(new byte[] { 0, 0, 0x0A, 0 }, GvcpCommandType.ReadReg, requestID: 7);
        Assert.Equal(12, read.Length);
        var write = new GvcpCommand(new[] { "0x0A00", "0x0938" }, new uint[] { 2, 3000 }, 9);
        Assert.Equal(8 + 16, write.Length);
        Assert.Equal(16, BinaryPrimitives.ReadUInt16BigEndian(write.CommandBytes.AsSpan(4)));
        var writeMem = new GvcpCommand(new byte[] { 0, 0, 0, 0xE8 }, GvcpCommandType.WriteMem, 0x41424344, 3);
        Assert.Equal(0x0086, BinaryPrimitives.ReadUInt16BigEndian(writeMem.CommandBytes.AsSpan(2)));
        Assert.Equal(new byte[] { 0, 0, 0, 0xE8, 0x41, 0x42, 0x43, 0x44 }, writeMem.CommandBytes.AsSpan(8).ToArray());
    }

    [Fact]
    public void RequestIdIsNeverZero()
    {
        for (int i = 0; i < 70000; i++)
        {
            Assert.NotEqual(0, GvcpCommand.NewRandomRequestId());
        }
    }

    [Fact]
    public void PacketResendStandardLayout()
    {
        var command = GvcpCommand.PacketResend(0, 0x1_2345, 10, 0x1234567, extendedId: false, requestId: 5);
        var bytes = command.CommandBytes;
        Assert.Equal(20, bytes.Length);
        Assert.Equal(0x00, bytes[1]); // no ack
        Assert.Equal(0x0040, BinaryPrimitives.ReadUInt16BigEndian(bytes.AsSpan(2)));
        Assert.Equal(12, BinaryPrimitives.ReadUInt16BigEndian(bytes.AsSpan(4)));
        Assert.Equal(0x2345, BinaryPrimitives.ReadUInt16BigEndian(bytes.AsSpan(10)));
        Assert.Equal(10u, BinaryPrimitives.ReadUInt32BigEndian(bytes.AsSpan(12)));
        Assert.Equal(0x234567u, BinaryPrimitives.ReadUInt32BigEndian(bytes.AsSpan(16)));
    }

    [Fact]
    public void PacketResendExtendedLayout()
    {
        var bytes = GvcpCommand.PacketResend(0, 0x0102030405060708, 70000, 70010, extendedId: true, requestId: 5).CommandBytes;
        Assert.Equal(28, bytes.Length);
        Assert.Equal(0x10, bytes[1]);
        Assert.Equal(20, BinaryPrimitives.ReadUInt16BigEndian(bytes.AsSpan(4)));
        Assert.Equal(70000u, BinaryPrimitives.ReadUInt32BigEndian(bytes.AsSpan(12)));
        Assert.Equal(70010u, BinaryPrimitives.ReadUInt32BigEndian(bytes.AsSpan(16)));
        Assert.Equal(0x0102030405060708ul, BinaryPrimitives.ReadUInt64BigEndian(bytes.AsSpan(20)));
    }

    [Fact]
    public void ReplyKeepsAckIdAndStatusOnErrors()
    {
        var reply = new GvcpReply(new byte[] { 0x80, 0x06, 0x00, 0x83, 0x00, 0x04, 0x00, 0x2A, 0, 0, 0, 0 });
        Assert.Equal(GvcpStatus.GEV_STATUS_ACCESS_DENIED, reply.Status);
        Assert.Equal(42, reply.AcknowledgementID);
        Assert.True(reply.IsSentAndReplyReceived);
        Assert.True(reply.IsSent);
    }

    [Fact]
    public void ReplyDecodesMultipleRegisters()
    {
        var reply = new GvcpReply(new byte[] { 0, 0, 0, 0x81, 0, 8, 0, 1, 0, 0, 0, 5, 0, 0, 1, 0 });
        Assert.Equal(new uint[] { 5, 256 }, reply.RegisterValues);
        Assert.Equal(5u, reply.RegisterValue);
    }

    [Theory]
    [InlineData("Local:Camera.zip;8000;1A2B?SchemaVersion=1.1.0", XmlUrlKind.Local, "Camera.zip", 0x8000u, 0x1A2B)]
    [InlineData("local:Camera.xml;0x10000;0x200", XmlUrlKind.Local, "Camera.xml", 0x10000u, 0x200)]
    [InlineData("Local:Basler_acA1300.zip;C0000000;1F4E5\0\0\0", XmlUrlKind.Local, "Basler_acA1300.zip", 0xC0000000u, 0x1F4E5)]
    public void ParsesLocalUrls(string url, XmlUrlKind kind, string file, uint address, int length)
    {
        var parsed = Gvcp.ParseXmlUrl(url);
        Assert.Equal(kind, parsed.Kind);
        Assert.Equal(file, parsed.FileName);
        Assert.Equal(address, parsed.Address);
        Assert.Equal(length, parsed.Length);
    }

    [Fact]
    public void ParsesFileAndHttpUrls()
    {
        var file = Gvcp.ParseXmlUrl("File:///tmp/my%20camera.xml?SchemaVersion=1.0.0");
        Assert.Equal(XmlUrlKind.File, file.Kind);
        Assert.Equal("/tmp/my camera.xml", file.Location);
        var http = Gvcp.ParseXmlUrl("http://www.example.com/cam/file.zip");
        Assert.Equal(XmlUrlKind.Http, http.Kind);
        Assert.Equal("file.zip", http.FileName);
    }

    [Theory]
    [InlineData(PixelFormat.Mono8, 100, 10, 1000)]
    [InlineData(PixelFormat.Mono16, 100, 10, 2000)]
    [InlineData(PixelFormat.RGB8Packed, 100, 10, 3000)]
    [InlineData(PixelFormat.Mono12Packed, 100, 10, 1500)]
    [InlineData(PixelFormat.Mono10p, 4, 1, 5)]
    [InlineData(PixelFormat.YUV422Packed, 10, 10, 200)]
    public void FrameSizeFollowsPfnc(PixelFormat format, int width, int height, long expected)
    {
        Assert.Equal(expected, PixelFormatInfo.FrameSize(format, width, height));
    }

    [Fact]
    public void ParsesStandardAndExtendedHeaders()
    {
        var standard = new byte[] { 0, 0, 0x12, 0x34, 0x03, 0x01, 0x02, 0x03, 9, 9 };
        Assert.True(GvspPacket.TryParse(standard, out var p1));
        Assert.False(p1.IsExtendedId);
        Assert.Equal(0x1234ul, p1.BlockId);
        Assert.Equal(0x010203u, p1.PacketId);
        Assert.Equal(GvspPacketFormat.Payload, p1.Format);
        Assert.Equal(2, p1.Body.Length);

        var extended = new byte[24];
        extended[4] = 0x83;
        BinaryPrimitives.WriteUInt64BigEndian(extended.AsSpan(8), 0xAABBCCDD00112233);
        BinaryPrimitives.WriteUInt32BigEndian(extended.AsSpan(16), 0x01020304);
        Assert.True(GvspPacket.TryParse(extended, out var p2));
        Assert.True(p2.IsExtendedId);
        Assert.Equal(0xAABBCCDD00112233ul, p2.BlockId);
        Assert.Equal(0x01020304u, p2.PacketId);
        Assert.Equal(4, p2.Body.Length);
    }
}
