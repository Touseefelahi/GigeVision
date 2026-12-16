using GenICam;
using GigeVision.Core.Models;
using System.Buffers.Binary;
using System.Xml;
using Xunit;

namespace GigeVision.Tests;

/// <summary>
/// Float features through Converter and SwissKnife nodes keep their fraction and always use fresh register values
/// </summary>
public class FloatFeatureTests
{
    private sealed class MemoryPort : IPort
    {
        public readonly Dictionary<long, uint> Registers = new();

        public Task<IReplyPacket> ReadAsync(long? address, long length)
        {
            Registers.TryGetValue(address ?? 0, out uint value);
            var memory = new byte[Math.Max(4, length)];
            BinaryPrimitives.WriteUInt32BigEndian(memory, value);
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
            <pFeature>ExposureTime</pFeature>
            <pFeature>LineTime</pFeature>
            <pFeature>HalfWidth</pFeature>
          </Category>
          <Float Name="ExposureTime" NameSpace="Standard">
            <pValue>ExposureTimeConverter</pValue>
            <Min>0</Min>
            <Max>100000</Max>
            <Unit>us</Unit>
          </Float>
          <Converter Name="ExposureTimeConverter">
            <pVariable Name="TIMEBASE">TimeBaseReg</pVariable>
            <FormulaTo>FROM / TIMEBASE</FormulaTo>
            <FormulaFrom>TO * TIMEBASE</FormulaFrom>
            <pValue>ExposureTimeRaw</pValue>
            <Slope>Increasing</Slope>
          </Converter>
          <FloatReg Name="TimeBaseReg">
            <Address>0x100</Address>
            <Length>4</Length>
            <AccessMode>RO</AccessMode>
            <pPort>Device</pPort>
            <Endianess>BigEndian</Endianess>
          </FloatReg>
          <IntReg Name="ExposureTimeRaw">
            <Address>0x104</Address>
            <Length>4</Length>
            <AccessMode>RW</AccessMode>
            <pPort>Device</pPort>
            <Sign>Unsigned</Sign>
            <Endianess>BigEndian</Endianess>
          </IntReg>
          <Float Name="LineTime" NameSpace="Standard">
            <pValue>LineTimeKnife</pValue>
            <Unit>us</Unit>
          </Float>
          <SwissKnife Name="LineTimeKnife">
            <pVariable Name="RAW">ExposureTimeRaw</pVariable>
            <Constant Name="CLOCK">8</Constant>
            <Expression Name="TICKS">RAW + 1</Expression>
            <Formula>TICKS / CLOCK</Formula>
          </SwissKnife>
          <Integer Name="HalfWidth" NameSpace="Standard">
            <pValue>HalfWidthKnife</pValue>
          </Integer>
          <IntSwissKnife Name="HalfWidthKnife">
            <pVariable Name="W">ExposureTimeRaw</pVariable>
            <Formula>W / 2</Formula>
          </IntSwissKnife>
          <Port Name="Device" NameSpace="Standard" />
        </RegisterDescription>
        """;

    private static async Task<(XmlHelper helper, MemoryPort port)> Load()
    {
        var document = new XmlDocument();
        document.LoadXml(Xml);
        var port = new MemoryPort();
        port.Registers[0x100] = (uint)BitConverter.SingleToInt32Bits(0.5f);
        port.Registers[0x104] = 3;
        var helper = new XmlHelper(document, port);
        await helper.LoadUp(true);
        return (helper, port);
    }

    [Fact]
    public async Task ConverterKeepsFractionAndUnit()
    {
        var (helper, _) = await Load();
        var exposure = Assert.IsType<GenFloat>(await helper.GetRegisterByName("ExposureTime"));
        Assert.Equal("us", exposure.GetUnit());
        // 3 * 0.5 = 1.5, the old code rounded this to 1
        Assert.Equal(1.5, await exposure.GetFloatValueAsync());
        Assert.Equal(1.5, await ((IDoubleValue)exposure).GetDoubleValueAsync());
        Assert.IsAssignableFrom<IDoubleValue>(exposure.PValue);
    }

    [Fact]
    public async Task ConverterReadsFreshValuesEveryTime()
    {
        var (helper, port) = await Load();
        var exposure = Assert.IsType<GenFloat>(await helper.GetRegisterByName("ExposureTime"));
        Assert.Equal(1.5, await exposure.GetFloatValueAsync());
        // The old converter replaced TO in its own formula text, so the second read gave the first value again
        port.Registers[0x104] = 10;
        Assert.Equal(5.0, await exposure.GetFloatValueAsync());
        port.Registers[0x100] = (uint)BitConverter.SingleToInt32Bits(0.25f);
        Assert.Equal(2.5, await exposure.GetFloatValueAsync());
    }

    [Fact]
    public async Task ConverterWritesThroughFormulaTo()
    {
        var (helper, port) = await Load();
        var exposure = Assert.IsType<GenFloat>(await helper.GetRegisterByName("ExposureTime"));
        await exposure.SetValueAsync(12.5);
        Assert.Equal(25u, port.Registers[0x104]);
        Assert.Equal(12.5, exposure.Value);
        // A second write must not reuse the first FROM value
        await exposure.SetValueAsync(4.0);
        Assert.Equal(8u, port.Registers[0x104]);
    }

    [Fact]
    public async Task SwissKnifeUsesConstantsExpressionsAndFreshVariables()
    {
        var (helper, port) = await Load();
        var lineTime = Assert.IsType<GenFloat>(await helper.GetRegisterByName("LineTime"));
        Assert.Equal(0.5, await lineTime.GetFloatValueAsync());   // (3 + 1) / 8
        port.Registers[0x104] = 11;
        Assert.Equal(1.5, await lineTime.GetFloatValueAsync());   // (11 + 1) / 8
        var knife = Assert.IsAssignableFrom<IDoubleValue>(lineTime.PValue);
        await Assert.ThrowsAsync<NotSupportedException>(() => knife.SetDoubleValueAsync(1));
    }

    [Fact]
    public async Task IntSwissKnifeDropsTheFraction()
    {
        var (helper, port) = await Load();
        port.Registers[0x104] = 7;
        var half = Assert.IsAssignableFrom<ICategory>(await helper.GetRegisterByName("HalfWidth"));
        Assert.Equal(3, await half.PValue.GetValueAsync());
        Assert.Equal(3.5, await DoubleValue.ReadAsync(half.PValue));
    }
}
