using GenICam;
using GigeVision.Core.Models;
using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using System.Xml;
using Xunit;

namespace GenICam.Tests
{
    /// <summary>
    /// Loads the real vendor XML files in this folder and reads the main features through a fake register map.
    /// Hikrobot writes every value on its own line with spaces around it, which the parser used to choke on.
    /// </summary>
    public class VendorXmlTests
    {
        /// <summary>
        /// A device that keeps its registers in memory. Values are stored the way GVCP reads them (big endian, 32 bit).
        /// </summary>
        private sealed class MemoryPort : IPort
        {
            public readonly Dictionary<long, uint> Registers = new();

            public readonly Dictionary<long, byte[]> Memory = new();

            public readonly List<long> Writes = new();

            public Task<IReplyPacket> ReadAsync(long? address, long length)
            {
                Registers.TryGetValue(address ?? 0, out uint value);
                var memory = new byte[Math.Max(length, 4)];
                BinaryPrimitives.WriteUInt32BigEndian(memory, value);
                if (Memory.TryGetValue(address ?? 0, out var bytes))
                {
                    Array.Copy(bytes, memory, Math.Min(bytes.Length, memory.Length));
                }

                return Task.FromResult<IReplyPacket>(new GvcpReply { IsSent = true, IsSentAndReplyReceived = true, RegisterValue = value, MemoryValue = memory });
            }

            public Task<IReplyPacket> WriteAsync(byte[] pBuffer, long? address, long length)
            {
                Writes.Add(address ?? 0);
                Memory[address ?? 0] = pBuffer.ToArray();
                Registers[address ?? 0] = BitConverter.ToUInt32(pBuffer.Concat(new byte[4]).Take(4).ToArray());
                return Task.FromResult<IReplyPacket>(new GvcpReply { IsSent = true, IsSentAndReplyReceived = true });
            }
        }

        private const long HikrobotWidthAddress = 0x00030360;
        private const long HikrobotHeightAddress = 0x000303a0;
        private const long HikrobotPixelFormatAddress = 0x00030610;
        private const long HikrobotAcquisitionStartAddress = 0x00030804;
        private const long HikrobotReverseXAddress = 0x00030608;
        private const long HikrobotExposureTimeAddress = 0x00030b04;
        private const long HikrobotDeviceModelNameAddress = 0x0068;

        private static async Task<(XmlHelper Helper, MemoryPort Port)> Load(string file, bool readAll = false)
        {
            var document = new XmlDocument();
            document.Load(file);
            var port = new MemoryPort();
            var helper = new XmlHelper(document, port);
            await helper.LoadUp(readAll);
            return (helper, port);
        }

        [Fact]
        public async Task Hikrobot_ReadsWidthAndHeight()
        {
            var (helper, port) = await Load("Hikrobot.xml");
            port.Registers[HikrobotWidthAddress] = 1920;
            port.Registers[HikrobotHeightAddress] = 1080;

            var width = Assert.IsAssignableFrom<IInteger>(await helper.GetRegisterByName("Width"));
            var height = Assert.IsAssignableFrom<IInteger>(await helper.GetRegisterByName("Height"));

            Assert.Equal(1920, await width.GetValueAsync());
            Assert.Equal(1080, await height.GetValueAsync());
        }

        [Fact]
        public async Task Hikrobot_WritesWidthToItsRegister()
        {
            var (helper, port) = await Load("Hikrobot.xml");
            var width = Assert.IsAssignableFrom<IInteger>(await helper.GetRegisterByName("Width"));

            await width.SetValueAsync(640);

            Assert.Contains(HikrobotWidthAddress, port.Writes);
        }

        [Fact]
        public async Task Hikrobot_ReadsPixelFormatEntries()
        {
            var (helper, port) = await Load("Hikrobot.xml");
            port.Registers[HikrobotPixelFormatAddress] = 0x01080001;

            var pixelFormat = Assert.IsType<GenEnumeration>(await helper.GetRegisterByName("PixelFormat"));

            Assert.Equal(0x01080001, pixelFormat.Entries["Mono8"].Value);
            Assert.Equal(0x01080001, await pixelFormat.GetValueAsync());
            Assert.Equal("Mono8", pixelFormat.GetEntry(0x01080001).Key);
        }

        [Fact]
        public async Task Hikrobot_AcquisitionStartWritesTheCommandRegister()
        {
            var (helper, port) = await Load("Hikrobot.xml");

            var start = Assert.IsType<GenCommand>(await helper.GetRegisterByName("AcquisitionStart"));
            await start.Execute();

            Assert.Contains(HikrobotAcquisitionStartAddress, port.Writes);
        }

        [Fact]
        public async Task Hikrobot_ReadsExposureTime()
        {
            var (helper, port) = await Load("Hikrobot.xml");
            port.Registers[HikrobotExposureTimeAddress] = 5000;

            var exposure = Assert.IsType<GenFloat>(await helper.GetRegisterByName("ExposureTime"));

            Assert.Equal(5000.0, await exposure.GetFloatValueAsync());
        }

        [Fact]
        public async Task Hikrobot_ReadsReverseX()
        {
            var (helper, port) = await Load("Hikrobot.xml");
            port.Registers[HikrobotReverseXAddress] = 1;

            var reverseX = Assert.IsAssignableFrom<IBoolean>(await helper.GetRegisterByName("ReverseX"));

            Assert.True(await reverseX.GetValueAsync());
        }

        [Fact]
        public async Task Hikrobot_ReadsDeviceModelName()
        {
            var (helper, port) = await Load("Hikrobot.xml");
            port.Memory[HikrobotDeviceModelNameAddress] = System.Text.Encoding.ASCII.GetBytes("MV-CA013-20GM\0");

            var model = Assert.IsAssignableFrom<IString>(await helper.GetRegisterByName("DeviceModelName"));

            Assert.Equal("MV-CA013-20GM", await model.GetValueAsync());
        }

        [Fact]
        public async Task Hikrobot_WritesDeviceUserId()
        {
            var (helper, port) = await Load("Hikrobot.xml");
            var userId = Assert.IsAssignableFrom<IString>(await helper.GetRegisterByName("DeviceUserID"));

            await userId.SetValueAsync("Line 2");

            Assert.Single(port.Writes);
            Assert.Equal("Line 2", await userId.GetValueAsync());
        }

        [Fact]
        public async Task Hikrobot_TooLongStringIsCutToTheRegisterLength()
        {
            var (helper, _) = await Load("Hikrobot.xml");
            var userId = Assert.IsType<GenStringReg>(await helper.GetRegisterByName("DeviceUserID"));
            var tooLong = new string('A', (int)userId.GetMaxLength() + 10);

            await userId.SetValueAsync(tooLong);

            Assert.Equal(new string('A', (int)userId.GetMaxLength()), userId.Value);
        }

        [Fact]
        public async Task Hikrobot_PropertiesAreTrimmed()
        {
            var (helper, _) = await Load("Hikrobot.xml");

            var width = Assert.IsAssignableFrom<ICategory>(await helper.GetRegisterByName("Width"));

            Assert.Equal("Width", width.CategoryProperties.Name);
            Assert.Equal(GenVisibility.Beginner, width.CategoryProperties.Visibility);
            Assert.Equal("Width of the image provided by the device (in pixels).", width.CategoryProperties.ToolTip);
            Assert.True(width.CategoryProperties.IsStreamable);
        }

        [Fact]
        public async Task Hikrobot_LoadsTheWholeFeatureTree()
        {
            var (helper, _) = await Load("Hikrobot.xml", readAll: true);

            var root = Assert.Single(helper.CategoryDictionary);
            Assert.NotEmpty(root.PFeatures);
        }

        [Fact]
        public async Task Imperx_LoadsTheWholeFeatureTree()
        {
            var (helper, _) = await Load("Imperx.xml", readAll: true);

            var root = Assert.Single(helper.CategoryDictionary);
            Assert.NotEmpty(root.PFeatures);
            Assert.IsAssignableFrom<IInteger>(await helper.GetRegisterByName("Width"));
        }

        /// <summary>
        /// Small file with the odd spellings in one place: padded values, uppercase hex, hex representation without 0x,
        /// padded pValue/pAddress names, a formula split over lines and a register with two pAddress nodes.
        /// </summary>
        [Fact]
        public async Task PaddedValuesAreParsed()
        {
            const string xml = """
                <RegisterDescription xmlns="http://www.genicam.org/GenApi/Version_1_0" StandardNameSpace="GEV" ModelName="Test" VendorName="Test">
                  <Category Name="Root" NameSpace="Standard">
                    <pFeature>
                      Width
                    </pFeature>
                  </Category>
                  <Integer Name="Width" NameSpace="Standard">
                    <Visibility>
                      Expert
                    </Visibility>
                    <pValue>
                      Width_Reg
                    </pValue>
                  </Integer>
                  <IntReg Name="Width_Reg">
                    <pAddress>
                      Width_Address
                    </pAddress>
                    <Length>
                      4
                    </Length>
                    <AccessMode>
                      RW
                    </AccessMode>
                    <pPort>
                      Device
                    </pPort>
                    <Sign>
                      Unsigned
                    </Sign>
                    <Endianess>
                      BigEndian
                    </Endianess>
                  </IntReg>
                  <Integer Name="Height">
                    <pValue>Height_Reg</pValue>
                  </Integer>
                  <IntReg Name="Height_Reg">
                    <Address>0x10</Address>
                    <pAddress>Base_Address</pAddress>
                    <pAddress>
                      Region_Offset
                    </pAddress>
                    <Length>4</Length>
                    <AccessMode>RO</AccessMode>
                    <pPort>Device</pPort>
                    <Sign>Unsigned</Sign>
                    <Endianess>BigEndian</Endianess>
                  </IntReg>
                  <Integer Name="Region_Offset">
                    <Value>8</Value>
                  </Integer>
                  <IntSwissKnife Name="Width_Address">
                    <pVariable Name="BASE">
                      Base_Address
                    </pVariable>
                    <Formula>
                      BASE +
                      0x20
                    </Formula>
                  </IntSwissKnife>
                  <Integer Name="Base_Address">
                    <Value>
                      0X00001000
                    </Value>
                  </Integer>
                  <Integer Name="HexValue">
                    <Value>
                      1F
                    </Value>
                    <Representation>
                      HexNumber
                    </Representation>
                  </Integer>
                  <Port Name="Device" NameSpace="Standard" />
                </RegisterDescription>
                """;
            var document = new XmlDocument();
            document.LoadXml(xml);
            var port = new MemoryPort();
            port.Registers[0x1020] = 800;
            port.Registers[0x1018] = 600; // 0x10 + 0x1000 + 8
            var helper = new XmlHelper(document, port);
            await helper.LoadUp(true);

            var width = Assert.IsAssignableFrom<IInteger>(await helper.GetRegisterByName("Width"));
            Assert.Equal(800, await width.GetValueAsync());
            Assert.Equal(GenVisibility.Expert, ((ICategory)width).CategoryProperties.Visibility);

            // Two pAddress nodes plus Address are added up
            var height = Assert.IsAssignableFrom<IInteger>(await helper.GetRegisterByName("Height"));
            Assert.Equal(600, await height.GetValueAsync());

            var hex = Assert.IsAssignableFrom<IInteger>(await helper.GetRegisterByName("HexValue"));
            Assert.Equal(0x1F, await hex.GetValueAsync());
        }
    }
}
