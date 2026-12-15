namespace GigeVision.Core.Enums
{
    /// <summary>
    /// GigE Vision status codes, used in GVCP acknowledges and GVSP packet headers
    /// </summary>
    public enum GvcpStatus
    {
        GEV_STATUS_SUCCESS = 0x0000,

        /// <summary>
        /// GVSP only: the packet is a retransmission (answer to PACKETRESEND)
        /// </summary>
        GEV_STATUS_PACKET_RESEND = 0x0100,

        GEV_STATUS_NOT_IMPLEMENTED = 0x8001,
        GEV_STATUS_INVALID_PARAMETER = 0x8002,
        GEV_STATUS_INVALID_ADDRESS = 0x8003,
        GEV_STATUS_WRITE_PROTECT = 0x8004,
        GEV_STATUS_BAD_ALIGNMENT = 0x8005,
        GEV_STATUS_ACCESS_DENIED = 0x8006,
        GEV_STATUS_BUSY = 0x8007,
        GEV_STATUS_LOCAL_PROBLEM = 0x8008,
        GEV_STATUS_MSG_MISMATCH = 0x8009,
        GEV_STATUS_INVALID_PROTOCOL = 0x800A,
        GEV_STATUS_NO_MSG = 0x800B,
        GEV_STATUS_PACKET_UNAVAILABLE = 0x800C,
        GEV_STATUS_DATA_OVERRUN = 0x800D,
        GEV_STATUS_INVALID_HEADER = 0x800E,
        GEV_STATUS_WRONG_CONFIG = 0x800F,
        GEV_STATUS_PACKET_NOT_YET_AVAILABLE = 0x8010,
        GEV_STATUS_PACKET_AND_PREV_REMOVED_FROM_MEMORY = 0x8011,
        GEV_STATUS_PACKET_REMOVED_FROM_MEMORY = 0x8012,
        GEV_STATUS_NO_REF_TIME = 0x8013,
        GEV_STATUS_PACKET_TEMPORARILY_UNAVAILABLE = 0x8014,
        GEV_STATUS_OVERFLOW = 0x8015,
        GEV_STATUS_ACTION_LATE = 0x8016,
        GEV_STATUS_LEADER_TRAILER_OVERFLOW = 0x8017,
        GEV_STATUS_ERROR = 0x8FFF,

        /// <summary>
        /// Library internal: no acknowledge was received before the timeout (not sent by devices)
        /// </summary>
        GEV_STATUS_TIMEOUT = 0xFFFF,
    }
}
