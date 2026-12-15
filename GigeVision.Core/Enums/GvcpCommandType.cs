using System;

namespace GigeVision.Core.Enums
{
    /// <summary>
    /// GVCP command and acknowledge codes (GigE Vision 2.x / 3.0)
    /// </summary>
    public enum GvcpCommandType
    {
        Discovery = 0x0002,
        DiscoveryAck = 0x0003,
        ForceIp = 0x0004,
        ForceIpAck = 0x0005,
        PacketResend = 0x0040,
        PacketResendAck = 0x0041,
        ReadReg = 0x0080,
        ReadRegAck = 0x0081,
        WriteReg = 0x0082,
        WriteRegAck = 0x0083,
        ReadMem = 0x0084,
        ReadMemAck = 0x0085,
        WriteMem = 0x0086,
        WriteMemAck = 0x0087,

        /// <summary>
        /// Kept for backward compatibility, use <see cref="WriteMemAck"/>
        /// </summary>
        [Obsolete("Typo, use WriteMemAck")]
        WrireMemAck = 0x0087,

        Invalid = 0x0088,
        PendingAck = 0x0089,
        Event = 0x00C0,
        EventAck = 0x00C1,
        EventData = 0x00C2,
        EventDataAck = 0x00C3,
        Action = 0x0100,
        ActionAck = 0x0101,
    }
}
