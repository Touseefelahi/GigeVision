using GenICam;
using GigeVision.Core.Models;
using System.Buffers.Binary;
using System.Xml;
using Xunit;

namespace GigeVision.Tests;

/// <summary>
/// GenICam XML constructs seen in Cognex/Baumer files that used to break the parser (issue 123)
/// </summary>
public class XmlParsingTests
{
    private sealed class MemoryPort : IPort
    {
        public readonly Dictionary<long, uint> Registers = new();

        public Task<IReplyPacket> ReadAsync(long? address, long length)
        {
            Registers.TryGetValue(address ?? 0, out uint value);
            var memory = new byte[length];
            if (length >= 4) BinaryPrimitives.WriteUInt32BigEndian(memory, value);
            return Task.FromResult<IReplyPacket>(new GvcpReply { IsSent = true, IsSentAndReplyReceived = true, RegisterValue = value, MemoryValue = memory });
        }

        public Task<IReplyPacket> WriteAsync(byte[] pBuffer, long? address, long length)
        {
            Registers[address ?? 0] = BitConverter.ToUInt32(pBuffer.Concat(new byte[4]).Take(4).ToArray());
            return Task.FromResult<IReplyPacket>(new GvcpReply { IsSent = true, IsSentAndReplyReceived = true });
        }
    }

    private const string Xml = """
        <RegisterDescription xmlns="http://www.genicam.org/GenApi/Version_1_0" StandardNameSpace="GEV" ModelName="Test" VendorName="Test">
          <Category Name="Root" NameSpace="Standard">
            <pFeature>Info</pFeature>
            <pFeature>Control</pFeature>
          </Category>
          <Category Name="Info" NameSpace="Standard">
            <pFeature>DeviceFirmwareVersion</pFeature>
          </Category>
          <Category Name="Control" NameSpace="Standard">
            <pFeature>ExposureTimeAbs</pFeature>
          </Category>
          <StringReg Name="DeviceFirmwareVersion">
            <Address>0x100</Address>
            <pLength>FirmwareLengthFao</pLength>
            <pPort>Device</pPort>
          </StringReg>
          <IntReg Name="FirmwareLengthFao">
            <Address>0x200</Address>
            <Length>4</Length>
            <AccessMode>RO</AccessMode>
            <pPort>Device</pPort>
            <Sign>Unsigned</Sign>
            <Endianess>BigEndian</Endianess>
          </IntReg>
          <Float Name="ExposureTimeAbs" NameSpace="Standard">
            <pValue>ExposureTimeAbs_CtrlValueFao</pValue>
            <Unit>us</Unit>
          </Float>
          <Converter Name="ExposureTimeAbs_CtrlValueFao">
            <FormulaTo>FROM * 2</FormulaTo>
            <FormulaFrom>TO / 2</FormulaFrom>
            <pValue>ExposureTimeRaw</pValue>
            <Slope>Increasing</Slope>
          </Converter>
          <IntReg Name="ExposureTimeRaw">
            <Address>0x300</Address>
            <Length>4</Length>
            <AccessMode>RW</AccessMode>
            <pPort>Device</pPort>
            <Sign>Unsigned</Sign>
            <Endianess>BigEndian</Endianess>
          </IntReg>
          <Port Name="Device" NameSpace="Standard" />
        </RegisterDescription>
        """;

    [Fact]
    public async Task LoadsStringRegWithPointerLengthAndConverterWithoutVendorSuffix()
    {
        var document = new XmlDocument();
        document.LoadXml(Xml);
        var port = new MemoryPort();
        port.Registers[0x200] = 16;
        port.Registers[0x300] = 500;
        var helper = new XmlHelper(document, port);
        await helper.LoadUp(true);
        Assert.Single(helper.CategoryDictionary);

        var firmware = Assert.IsAssignableFrom<IString>(await helper.GetRegisterByName("DeviceFirmwareVersion"));
        Assert.Equal(16, ((GenStringReg)firmware).Length);

        var exposure = Assert.IsType<GenFloat>(await helper.GetRegisterByName("ExposureTimeAbs"));
        Assert.NotNull(exposure.PValue);
        Assert.Equal(250.0, await exposure.GetFloatValueAsync());
    }
}
