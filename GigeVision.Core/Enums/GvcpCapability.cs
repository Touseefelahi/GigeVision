using System;

namespace GigeVision.Core.Enums
{
    /// <summary>
    /// Bits of the GVCP Capability bootstrap register (0x0934)
    /// </summary>
    [Flags]
    public enum GvcpCapability : uint
    {
        None = 0,
        Concatenation = 1u << 0,
        WriteMem = 1u << 1,
        PacketResend = 1u << 2,
        Event = 1u << 3,
        EventData = 1u << 4,
        PendingAck = 1u << 5,
        Action = 1u << 6,
        PrimaryApplicationSwitchover = 1u << 21,
        ExtendedStatusCodes = 1u << 22,
        DiscoveryAckDelayWritable = 1u << 23,
        DiscoveryAckDelay = 1u << 24,
        TestData = 1u << 25,
        ManifestTable = 1u << 26,
        CcpApplicationSocket = 1u << 27,
        LinkSpeed = 1u << 28,
        HeartbeatDisable = 1u << 29,
        SerialNumber = 1u << 30,
        UserDefinedName = 1u << 31,
    }
}
