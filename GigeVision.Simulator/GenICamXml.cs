using System.Globalization;
using System.IO.Compression;
using System.Text;

namespace GigeVision.Simulator;

/// <summary>
/// Builds the GenICam XML description of the simulator
/// </summary>
public static class GenICamXml
{
    /// <summary>XML text</summary>
    public static string Build(SimulatorOptions options)
    {
        var sb = new StringBuilder();
        sb.AppendLine("<?xml version=\"1.0\" encoding=\"utf-8\"?>");
        sb.AppendLine($"<RegisterDescription ModelName=\"{options.Model}\" VendorName=\"{Escape(options.Manufacturer)}\" ToolTip=\"GigE Vision software camera\" StandardNameSpace=\"GEV\" SchemaMajorVersion=\"1\" SchemaMinorVersion=\"1\" SchemaSubMinorVersion=\"0\" MajorVersion=\"1\" MinorVersion=\"0\" SubMinorVersion=\"0\" ProductGuid=\"6E2A8C1A-5B8E-4E44-9C0C-6B1F3F0B5A01\" VersionGuid=\"0F7D2B9E-21C4-4B53-8B1E-0E9C1A7D3F11\" xmlns=\"http://www.genicam.org/GenApi/Version_1_1\" xmlns:xsi=\"http://www.w3.org/2001/XMLSchema-instance\" xsi:schemaLocation=\"http://www.genicam.org/GenApi/Version_1_1 http://www.genicam.org/GenApi/GenApiSchema_Version_1_1.xsd\">");

        Category(sb, "Root", "Root", "DeviceControl", "ImageFormatControl", "AcquisitionControl", "AnalogControl", "TransportLayerControl");
        Category(sb, "DeviceControl", "Device Control", "DeviceVendorName", "DeviceModelName", "DeviceVersion", "DeviceSerialNumber", "DeviceUserID", "DeviceTemperature", "UserSetLoad");
        Category(sb, "ImageFormatControl", "Image Format Control", "SensorWidth", "SensorHeight", "WidthMax", "HeightMax", "Width", "Height", "OffsetX", "OffsetY", "PixelFormat", "ReverseX", "TestPattern", "PayloadSize");
        Category(sb, "AcquisitionControl", "Acquisition Control", "AcquisitionMode", "AcquisitionStart", "AcquisitionStop", "AcquisitionFrameRate", "ExposureTime", "FrameCounter");
        Category(sb, "AnalogControl", "Analog Control", "Gain");
        Category(sb, "TransportLayerControl", "Transport Layer Control", "TLParamsLocked", "GevHeartbeatTimeout", "GevSCPHostPort", "GevSCPSPacketSize", "GevSCPD", "GevSCDA", "GevSCSP", "GevCCP", "GevGVCPPendingTimeout");

        StringReg(sb, "DeviceVendorName", "Vendor name", Bootstrap.ManufacturerName, 32);
        StringReg(sb, "DeviceModelName", "Model name", Bootstrap.ModelName, 32);
        StringReg(sb, "DeviceVersion", "Device version", Bootstrap.DeviceVersion, 32);
        StringReg(sb, "DeviceSerialNumber", "Serial number", Bootstrap.SerialNumber, 16);
        StringReg(sb, "DeviceUserID", "User defined name", Bootstrap.UserDefinedName, 16, "RW");
        IntegerWithReg(sb, "DeviceTemperature", "Device temperature (degree C)", Features.DeviceTemperature, "RO", null, null);
        CommandWithReg(sb, "UserSetLoad", "Loads the default user set (slow, the camera answers PENDING_ACK)", Features.UserSetLoad);

        IntegerWithReg(sb, "SensorWidth", "Sensor width", Features.SensorWidth, "RO", null, null);
        IntegerWithReg(sb, "SensorHeight", "Sensor height", Features.SensorHeight, "RO", null, null);
        IntegerWithReg(sb, "WidthMax", "Maximum width", Features.WidthMax, "RO", null, null);
        IntegerWithReg(sb, "HeightMax", "Maximum height", Features.HeightMax, "RO", null, null);
        IntegerWithReg(sb, "Width", "Width of the image", Features.Width, "RW", "16", "WidthMaxReg", inc: 4);
        IntegerWithReg(sb, "Height", "Height of the image", Features.Height, "RW", "16", "HeightMaxReg", inc: 2);
        IntegerWithReg(sb, "OffsetX", "Horizontal offset", Features.OffsetX, "RW", "0", null, inc: 4);
        IntegerWithReg(sb, "OffsetY", "Vertical offset", Features.OffsetY, "RW", "0", null, inc: 2);

        sb.AppendLine("  <Enumeration Name=\"PixelFormat\" NameSpace=\"Standard\">");
        sb.AppendLine("    <ToolTip>Format of the pixels</ToolTip>");
        sb.AppendLine("    <DisplayName>Pixel Format</DisplayName>");
        foreach (SimPixelFormat format in Enum.GetValues<SimPixelFormat>())
        {
            sb.AppendLine($"    <EnumEntry Name=\"{format}\" NameSpace=\"Standard\"><DisplayName>{format}</DisplayName><Value>0x{(uint)format:X8}</Value></EnumEntry>");
        }
        sb.AppendLine("    <pValue>PixelFormatReg</pValue>");
        sb.AppendLine("  </Enumeration>");
        IntReg(sb, "PixelFormatReg", Features.PixelFormat, "RW");

        Enumeration(sb, "TestPattern", "Image content", Features.TestPattern, Enum.GetNames<TestPattern>());
        Enumeration(sb, "AcquisitionMode", "Acquisition mode", Features.AcquisitionMode, "Continuous");
        Boolean(sb, "ReverseX", "Flip the image horizontally", Features.ReverseX);
        IntegerWithReg(sb, "PayloadSize", "Bytes of one frame", Features.PayloadSize, "RO", null, null);

        CommandWithReg(sb, "AcquisitionStart", "Starts the acquisition", Features.AcquisitionStart);
        CommandWithReg(sb, "AcquisitionStop", "Stops the acquisition", Features.AcquisitionStop);
        FloatWithReg(sb, "AcquisitionFrameRate", "Frame rate", Features.AcquisitionFrameRate, 1, 500, "Hz");
        FloatWithReg(sb, "ExposureTime", "Exposure time", Features.ExposureTime, 10, 1000000, "us");
        IntegerWithReg(sb, "FrameCounter", "Frames sent since the start", Features.FrameCounter, "RO", null, null);
        IntegerWithReg(sb, "Gain", "Gain in dB", Features.Gain, "RW", "0", null, maxValue: 48);

        IntegerWithReg(sb, "TLParamsLocked", "Transport layer parameters locked", Features.TLParamsLocked, "RW", "0", null, maxValue: 1);
        IntegerWithReg(sb, "GevHeartbeatTimeout", "Heartbeat timeout in ms", Bootstrap.HeartbeatTimeout, "RW", "500", null);
        IntegerWithMaskedReg(sb, "GevSCPHostPort", "Stream channel host port", Bootstrap.Scp0, "RW");
        IntegerWithMaskedReg(sb, "GevSCPSPacketSize", "Stream channel packet size", Bootstrap.Scps0, "RW");
        IntegerWithReg(sb, "GevSCPD", "Stream channel packet delay (ns)", Bootstrap.Scpd0, "RW", "0", null);
        IntegerWithReg(sb, "GevSCDA", "Stream channel destination address", Bootstrap.Scda0, "RW", null, null);
        IntegerWithMaskedReg(sb, "GevSCSP", "Stream channel source port", Bootstrap.Scsp0, "RO");
        IntegerWithReg(sb, "GevCCP", "Control channel privilege", Bootstrap.Ccp, "RW", null, null);
        IntegerWithReg(sb, "GevGVCPPendingTimeout", "Longest command execution time in ms", Bootstrap.PendingTimeout, "RO", null, null);

        sb.AppendLine("  <Port Name=\"Device\" NameSpace=\"Standard\"><ToolTip>Port to the device</ToolTip></Port>");
        sb.AppendLine("</RegisterDescription>");
        return sb.ToString();
    }

    /// <summary>XML file content as stored in the device: zipped or plain UTF-8</summary>
    public static byte[] BuildFile(SimulatorOptions options, out string fileName)
    {
        var xml = Encoding.UTF8.GetBytes(Build(options));
        if (!options.ZipXml)
        {
            fileName = "GigeVisionSimulator.xml";
            return xml;
        }
        fileName = "GigeVisionSimulator.zip";
        using var memory = new MemoryStream();
        using (var zip = new ZipArchive(memory, ZipArchiveMode.Create, true))
        {
            var entry = zip.CreateEntry("GigeVisionSimulator.xml", CompressionLevel.Optimal);
            using var stream = entry.Open();
            stream.Write(xml);
        }
        return memory.ToArray();
    }

    private static string Escape(string text) => System.Security.SecurityElement.Escape(text) ?? string.Empty;

    private static string Hex(uint address) => "0x" + address.ToString("X8", CultureInfo.InvariantCulture);

    private static void Category(StringBuilder sb, string name, string displayName, params string[] features)
    {
        sb.AppendLine($"  <Category Name=\"{name}\" NameSpace=\"Standard\">");
        sb.AppendLine($"    <DisplayName>{displayName}</DisplayName>");
        foreach (var feature in features)
        {
            sb.AppendLine($"    <pFeature>{feature}</pFeature>");
        }
        sb.AppendLine("  </Category>");
    }

    private static void StringReg(StringBuilder sb, string name, string tip, uint address, int length, string access = "RO")
    {
        sb.AppendLine($"  <StringReg Name=\"{name}\" NameSpace=\"Standard\">");
        sb.AppendLine($"    <ToolTip>{tip}</ToolTip><DisplayName>{name}</DisplayName><Visibility>Beginner</Visibility>");
        sb.AppendLine($"    <Address>{Hex(address)}</Address><Length>{length}</Length><AccessMode>{access}</AccessMode><pPort>Device</pPort>");
        sb.AppendLine("  </StringReg>");
    }

    private static void IntReg(StringBuilder sb, string name, uint address, string access)
    {
        sb.AppendLine($"  <IntReg Name=\"{name}\" NameSpace=\"Custom\">");
        sb.AppendLine($"    <Address>{Hex(address)}</Address><Length>4</Length><AccessMode>{access}</AccessMode><pPort>Device</pPort><Sign>Unsigned</Sign><Endianess>BigEndian</Endianess>");
        sb.AppendLine("  </IntReg>");
    }

    private static void IntegerWithReg(StringBuilder sb, string name, string tip, uint address, string access, string? min, string? pMax, int inc = 1, long? maxValue = null)
    {
        sb.AppendLine($"  <Integer Name=\"{name}\" NameSpace=\"Standard\">");
        sb.AppendLine($"    <ToolTip>{tip}</ToolTip><DisplayName>{name}</DisplayName><Visibility>Beginner</Visibility>");
        sb.AppendLine($"    <pValue>{name}Reg</pValue>");
        if (min != null) sb.AppendLine($"    <Min>{min}</Min>");
        if (pMax != null) sb.AppendLine($"    <pMax>{pMax}</pMax>");
        else if (maxValue != null) sb.AppendLine($"    <Max>{maxValue}</Max>");
        if (inc != 1) sb.AppendLine($"    <Inc>{inc}</Inc>");
        sb.AppendLine("    <Representation>Linear</Representation>");
        sb.AppendLine("  </Integer>");
        IntReg(sb, name + "Reg", address, access);
    }

    private static void IntegerWithMaskedReg(StringBuilder sb, string name, string tip, uint address, string access)
    {
        sb.AppendLine($"  <Integer Name=\"{name}\" NameSpace=\"Standard\">");
        sb.AppendLine($"    <ToolTip>{tip}</ToolTip><DisplayName>{name}</DisplayName><Visibility>Expert</Visibility>");
        sb.AppendLine($"    <pValue>{name}Reg</pValue>");
        sb.AppendLine("  </Integer>");
        sb.AppendLine($"  <MaskedIntReg Name=\"{name}Reg\" NameSpace=\"Custom\">");
        sb.AppendLine($"    <Address>{Hex(address)}</Address><Length>4</Length><AccessMode>{access}</AccessMode><pPort>Device</pPort><LSB>31</LSB><MSB>16</MSB><Sign>Unsigned</Sign><Endianess>BigEndian</Endianess>");
        sb.AppendLine("  </MaskedIntReg>");
    }

    private static void CommandWithReg(StringBuilder sb, string name, string tip, uint address)
    {
        sb.AppendLine($"  <Command Name=\"{name}\" NameSpace=\"Standard\">");
        sb.AppendLine($"    <ToolTip>{tip}</ToolTip><DisplayName>{name}</DisplayName><Visibility>Beginner</Visibility>");
        sb.AppendLine($"    <pValue>{name}Reg</pValue>");
        sb.AppendLine("    <CommandValue>1</CommandValue>");
        sb.AppendLine("  </Command>");
        IntReg(sb, name + "Reg", address, "WO");
    }

    private static void FloatWithReg(StringBuilder sb, string name, string tip, uint address, double min, double max, string unit)
    {
        sb.AppendLine($"  <Float Name=\"{name}\" NameSpace=\"Standard\">");
        sb.AppendLine($"    <ToolTip>{tip}</ToolTip><DisplayName>{name}</DisplayName><Visibility>Beginner</Visibility>");
        sb.AppendLine($"    <pValue>{name}Reg</pValue>");
        sb.AppendLine($"    <Min>{min.ToString(CultureInfo.InvariantCulture)}</Min><Max>{max.ToString(CultureInfo.InvariantCulture)}</Max>");
        sb.AppendLine($"    <Unit>{unit}</Unit>");
        sb.AppendLine("    <Representation>Linear</Representation>");
        sb.AppendLine("  </Float>");
        sb.AppendLine($"  <FloatReg Name=\"{name}Reg\" NameSpace=\"Custom\">");
        sb.AppendLine($"    <Address>{Hex(address)}</Address><Length>4</Length><AccessMode>RW</AccessMode><pPort>Device</pPort><Endianess>BigEndian</Endianess>");
        sb.AppendLine("  </FloatReg>");
    }

    private static void Enumeration(StringBuilder sb, string name, string tip, uint address, params string[] entries)
    {
        sb.AppendLine($"  <Enumeration Name=\"{name}\" NameSpace=\"Standard\">");
        sb.AppendLine($"    <ToolTip>{tip}</ToolTip><DisplayName>{name}</DisplayName><Visibility>Beginner</Visibility>");
        for (int i = 0; i < entries.Length; i++)
        {
            sb.AppendLine($"    <EnumEntry Name=\"{entries[i]}\" NameSpace=\"Standard\"><DisplayName>{entries[i]}</DisplayName><Value>{i}</Value></EnumEntry>");
        }
        sb.AppendLine($"    <pValue>{name}Reg</pValue>");
        sb.AppendLine("  </Enumeration>");
        IntReg(sb, name + "Reg", address, "RW");
    }

    private static void Boolean(StringBuilder sb, string name, string tip, uint address)
    {
        sb.AppendLine($"  <Boolean Name=\"{name}\" NameSpace=\"Standard\">");
        sb.AppendLine($"    <ToolTip>{tip}</ToolTip><DisplayName>{name}</DisplayName><Visibility>Beginner</Visibility>");
        sb.AppendLine($"    <pValue>{name}Reg</pValue>");
        sb.AppendLine("    <OnValue>1</OnValue><OffValue>0</OffValue>");
        sb.AppendLine("  </Boolean>");
        IntReg(sb, name + "Reg", address, "RW");
    }
}
