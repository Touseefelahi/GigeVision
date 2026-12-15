namespace GigeVision.Simulator;

/// <summary>
/// GigE Vision protocol constants used by the simulator
/// </summary>
public static class Gvcp
{
    public const int Port = 3956;
    public const byte Key = 0x42;

    public const ushort DiscoveryCmd = 0x0002, DiscoveryAck = 0x0003;
    public const ushort ForceIpCmd = 0x0004, ForceIpAck = 0x0005;
    public const ushort PacketResendCmd = 0x0040;
    public const ushort ReadRegCmd = 0x0080, ReadRegAck = 0x0081;
    public const ushort WriteRegCmd = 0x0082, WriteRegAck = 0x0083;
    public const ushort ReadMemCmd = 0x0084, ReadMemAck = 0x0085;
    public const ushort WriteMemCmd = 0x0086, WriteMemAck = 0x0087;
    public const ushort PendingAck = 0x0089;

    public const ushort Success = 0x0000;
    public const ushort PacketResend = 0x0100;
    public const ushort NotImplemented = 0x8001;
    public const ushort InvalidParameter = 0x8002;
    public const ushort InvalidAddress = 0x8003;
    public const ushort WriteProtect = 0x8004;
    public const ushort BadAlignment = 0x8005;
    public const ushort AccessDenied = 0x8006;
    public const ushort Busy = 0x8007;
    public const ushort PacketUnavailable = 0x800C;
    public const ushort InvalidHeader = 0x800E;
}

/// <summary>
/// Bootstrap register addresses
/// </summary>
public static class Bootstrap
{
    public const uint Version = 0x0000;
    public const uint DeviceMode = 0x0004;
    public const uint MacHigh = 0x0008;
    public const uint MacLow = 0x000C;
    public const uint SupportedIpConfig = 0x0010;
    public const uint CurrentIpConfig = 0x0014;
    public const uint CurrentIp = 0x0024;
    public const uint CurrentSubnet = 0x0034;
    public const uint CurrentGateway = 0x0044;
    public const uint ManufacturerName = 0x0048;
    public const uint ModelName = 0x0068;
    public const uint DeviceVersion = 0x0088;
    public const uint ManufacturerInfo = 0x00A8;
    public const uint SerialNumber = 0x00D8;
    public const uint UserDefinedName = 0x00E8;
    public const uint FirstUrl = 0x0200;
    public const uint SecondUrl = 0x0400;
    public const uint NumberOfInterfaces = 0x0600;
    public const uint PersistentIp = 0x064C;
    public const uint PersistentSubnet = 0x065C;
    public const uint PersistentGateway = 0x066C;
    public const uint MessageChannelCount = 0x0900;
    public const uint StreamChannelCount = 0x0904;
    public const uint GvspCapability = 0x092C;
    public const uint MessageChannelCapability = 0x0930;
    public const uint GvcpCapability = 0x0934;
    public const uint HeartbeatTimeout = 0x0938;
    public const uint TimestampFrequencyHigh = 0x093C;
    public const uint TimestampFrequencyLow = 0x0940;
    public const uint TimestampControl = 0x0944;
    public const uint TimestampValueHigh = 0x0948;
    public const uint TimestampValueLow = 0x094C;
    public const uint GvcpConfiguration = 0x0954;
    public const uint PendingTimeout = 0x0958;
    public const uint Ccp = 0x0A00;
    public const uint PrimaryApplicationPort = 0x0A04;
    public const uint PrimaryApplicationIp = 0x0A14;
    public const uint Scp0 = 0x0D00;
    public const uint Scps0 = 0x0D04;
    public const uint Scpd0 = 0x0D08;
    public const uint Scda0 = 0x0D18;
    public const uint Scsp0 = 0x0D1C;
    public const uint Scc0 = 0x0D20;
    public const uint Sccfg0 = 0x0D24;

    // GVCP capability bits
    public const uint CapConcatenation = 1u << 0;
    public const uint CapWriteMem = 1u << 1;
    public const uint CapPacketResend = 1u << 2;
    public const uint CapPendingAck = 1u << 5;
    public const uint CapExtendedStatus = 1u << 22;
    public const uint CapSerialNumber = 1u << 30;
    public const uint CapUserName = 1u << 31;
}

/// <summary>
/// Addresses of the simulator specific (GenICam described) registers
/// </summary>
public static class Features
{
    public const uint Width = 0x10000;
    public const uint Height = 0x10004;
    public const uint OffsetX = 0x10008;
    public const uint OffsetY = 0x1000C;
    public const uint PixelFormat = 0x10010;
    public const uint AcquisitionStart = 0x10014;
    public const uint AcquisitionStop = 0x10018;
    public const uint TLParamsLocked = 0x1001C;
    public const uint AcquisitionFrameRate = 0x10020;
    public const uint ExposureTime = 0x10024;
    public const uint PayloadSize = 0x10028;
    public const uint SensorWidth = 0x1002C;
    public const uint SensorHeight = 0x10030;
    public const uint TestPattern = 0x10034;
    public const uint Gain = 0x10038;
    public const uint AcquisitionMode = 0x1003C;
    public const uint WidthMax = 0x10040;
    public const uint HeightMax = 0x10044;
    public const uint ReverseX = 0x10048;
    public const uint UserSetLoad = 0x10050;
    public const uint DeviceTemperature = 0x10054;
    public const uint FrameCounter = 0x10058;

    /// <summary>Device memory where the XML file is stored</summary>
    public const uint XmlFileAddress = 0x200000;
}

/// <summary>
/// PFNC pixel formats the simulator can produce
/// </summary>
public enum SimPixelFormat : uint
{
    Mono8 = 0x01080001,
    Mono16 = 0x01100007,
    BayerRG8 = 0x01080009,
    BayerGR8 = 0x01080008,
    RGB8 = 0x02180014,
    BGR8 = 0x02180015,
    Mono12p = 0x010C0047,
}

/// <summary>
/// Image content
/// </summary>
public enum TestPattern
{
    /// <summary>pixel = x + y + frame (deterministic, used by the tests)</summary>
    Diagonal = 0,
    ColorBars = 1,
    Checkerboard = 2,
    MovingBox = 3,
    Noise = 4,
}
