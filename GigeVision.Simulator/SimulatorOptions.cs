using System.Net;

namespace GigeVision.Simulator;

/// <summary>
/// Settings of a simulated camera. Most of them can also be changed while it runs.
/// </summary>
public sealed class SimulatorOptions
{
    /// <summary>Address the GVCP and GVSP sockets bind to (127.0.0.1 for local tests, 0.0.0.0 for the network)</summary>
    public IPAddress BindAddress { get; set; } = IPAddress.Loopback;

    /// <summary>IP reported in discovery / bootstrap (defaults to the bind address, or the first LAN address when binding to any)</summary>
    public IPAddress? ReportedAddress { get; set; }

    /// <summary>GVCP port. 3956 is the standard one, use 0 to pick a free port (tests)</summary>
    public int GvcpPort { get; set; } = Gvcp.Port;

    public byte[] MacAddress { get; set; } = { 0x02, 0x47, 0x56, 0x53, 0x49, 0x4D };
    public string Manufacturer { get; set; } = "GigeVision Simulator";
    public string Model { get; set; } = "SimCam-1";
    public string DeviceVersion { get; set; } = "1.0.0";
    public string ManufacturerInfo { get; set; } = "Software camera for tests";
    public string SerialNumber { get; set; } = "SIM0001";
    public string UserDefinedName { get; set; } = "Simulator";

    public int SensorWidth { get; set; } = 1280;
    public int SensorHeight { get; set; } = 960;
    public int Width { get; set; } = 640;
    public int Height { get; set; } = 480;
    public SimPixelFormat PixelFormat { get; set; } = SimPixelFormat.Mono8;
    public double FrameRate { get; set; } = 30;
    public TestPattern Pattern { get; set; } = TestPattern.Diagonal;

    /// <summary>GVSP 2.0 extended ids (64 bit block id, 32 bit packet id, 20 byte header)</summary>
    public bool ExtendedIds { get; set; }

    /// <summary>Store the XML zipped (Local:...zip) or as plain text (Local:...xml)</summary>
    public bool ZipXml { get; set; } = true;

    /// <summary>Probability (0..1) to drop a GVSP data packet on its first transmission</summary>
    public double StreamPacketLoss { get; set; }

    /// <summary>Also drop leaders and trailers (with <see cref="StreamPacketLoss"/>)</summary>
    public bool DropLeaderAndTrailer { get; set; }

    /// <summary>Probability (0..1) to ignore a GVCP command (tests retries)</summary>
    public double GvcpCommandLoss { get; set; }

    /// <summary>Probability (0..1) to send a stale acknowledge (old ack id) before the right one (tests ack matching)</summary>
    public double GvcpStaleAckRate { get; set; }

    /// <summary>Support PACKETRESEND</summary>
    public bool SupportPacketResend { get; set; } = true;

    /// <summary>Time UserSetLoad takes; the device answers PENDING_ACK first when it is longer than <see cref="PendingAckThreshold"/></summary>
    public TimeSpan UserSetLoadDuration { get; set; } = TimeSpan.FromMilliseconds(1500);

    /// <summary>Commands longer than this get a PENDING_ACK</summary>
    public TimeSpan PendingAckThreshold { get; set; } = TimeSpan.FromMilliseconds(200);

    /// <summary>Frames kept for packet resend</summary>
    public int ResendHistoryFrames { get; set; } = 16;

    /// <summary>Default heartbeat timeout in ms</summary>
    public uint HeartbeatTimeoutMs { get; set; } = 3000;
}
