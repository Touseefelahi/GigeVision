using GigeVision.Core.Enums;
using System;
using System.Buffers.Binary;
using System.Runtime.CompilerServices;

namespace GigeVision.Core.Models
{
    /// <summary>
    /// GVSP packet formats (low 4 bits of header byte 4)
    /// </summary>
    public enum GvspPacketFormat : byte
    {
        Leader = 1,
        Trailer = 2,
        Payload = 3,
        AllIn = 4,
        H264 = 5,
        MultiZone = 6,
        MultiPart = 7,
        GenDC = 8,
    }

    /// <summary>
    /// GVSP payload types (leader/trailer), bit 14 marks extended chunk mode
    /// </summary>
    public enum GvspPayloadType : ushort
    {
        Image = 0x0001,
        RawData = 0x0002,
        File = 0x0003,
        ChunkData = 0x0004,
        ExtendedChunkData = 0x0005,
        Jpeg = 0x0006,
        Jpeg2000 = 0x0007,
        H264 = 0x0008,
        MultiZoneImage = 0x0009,
        MultiPart = 0x000A,
        GenDC = 0x000B,
        DeviceSpecific = 0x8000,
    }

    /// <summary>
    /// Zero allocation view on a GVSP packet. Handles the standard header (16 bit block id, 24 bit packet id)
    /// and the extended id header (EI flag, 64 bit block id, 32 bit packet id).
    /// <code>
    /// Standard (8 bytes):  status(2) block_id(2) EI|format(1) packet_id(3)
    /// Extended (20 bytes): status(2) flags(2) EI|format(1) reserved(3) block_id(8) packet_id(4)
    /// </code>
    /// </summary>
    public readonly ref struct GvspPacket
    {
        public const int StandardHeaderLength = 8;
        public const int ExtendedHeaderLength = 20;

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        private GvspPacket(ReadOnlySpan<byte> packet, bool extended)
        {
            Raw = packet;
            IsExtendedId = extended;
            HeaderLength = extended ? ExtendedHeaderLength : StandardHeaderLength;
            Status = (GvcpStatus)BinaryPrimitives.ReadUInt16BigEndian(packet);
            Format = (GvspPacketFormat)(packet[4] & 0x0F);
            if (extended)
            {
                BlockId = BinaryPrimitives.ReadUInt64BigEndian(packet.Slice(8));
                PacketId = BinaryPrimitives.ReadUInt32BigEndian(packet.Slice(16));
            }
            else
            {
                BlockId = BinaryPrimitives.ReadUInt16BigEndian(packet.Slice(2));
                PacketId = (uint)((packet[5] << 16) | (packet[6] << 8) | packet[7]);
            }
        }

        /// <summary>The whole packet</summary>
        public ReadOnlySpan<byte> Raw { get; }

        /// <summary>Extended id mode (GVSP 2.0+)</summary>
        public bool IsExtendedId { get; }

        /// <summary>8 or 20</summary>
        public int HeaderLength { get; }

        /// <summary>Status, GEV_STATUS_PACKET_RESEND for retransmitted packets</summary>
        public GvcpStatus Status { get; }

        /// <summary>Packet format</summary>
        public GvspPacketFormat Format { get; }

        /// <summary>Block (frame) id: 16 bit standard, 64 bit extended</summary>
        public ulong BlockId { get; }

        /// <summary>Packet id: 0 = leader, 1..N payload, N+1 trailer. 24 bit standard, 32 bit extended.</summary>
        public uint PacketId { get; }

        /// <summary>Bytes after the header</summary>
        public ReadOnlySpan<byte> Body => Raw.Slice(HeaderLength);

        /// <summary>Payload type, valid for leader and trailer</summary>
        public ushort PayloadType => Body.Length >= 4 ? BinaryPrimitives.ReadUInt16BigEndian(Body.Slice(2)) : (ushort)0;

        /// <summary>
        /// Parses the header, false if the packet is too short or not GVSP
        /// </summary>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static bool TryParse(ReadOnlySpan<byte> packet, out GvspPacket result)
        {
            result = default;
            if (packet.Length < StandardHeaderLength)
            {
                return false;
            }
            bool extended = (packet[4] & 0x80) != 0;
            if (extended && packet.Length < ExtendedHeaderLength)
            {
                return false;
            }
            int format = packet[4] & 0x0F;
            if (format == 0 || format > 8)
            {
                return false;
            }
            result = new GvspPacket(packet, extended);
            return true;
        }

        /// <summary>
        /// Reads the image leader fields. Returns false if this is not an image leader.
        /// </summary>
        public bool TryReadImageLeader(out GvspImageInfo info)
        {
            info = default;
            var body = Body;
            if (Format != GvspPacketFormat.Leader || body.Length < 36)
            {
                return false;
            }
            var payloadType = (ushort)(BinaryPrimitives.ReadUInt16BigEndian(body.Slice(2)) & 0x3FFF);
            if (payloadType != (ushort)GvspPayloadType.Image && payloadType != (ushort)GvspPayloadType.ExtendedChunkData)
            {
                return false;
            }
            info = new GvspImageInfo
            {
                PayloadType = BinaryPrimitives.ReadUInt16BigEndian(body.Slice(2)),
                Timestamp = BinaryPrimitives.ReadUInt64BigEndian(body.Slice(4)),
                PixelFormat = (PixelFormat)BinaryPrimitives.ReadUInt32BigEndian(body.Slice(12)),
                Width = (int)BinaryPrimitives.ReadUInt32BigEndian(body.Slice(16)),
                Height = (int)BinaryPrimitives.ReadUInt32BigEndian(body.Slice(20)),
                OffsetX = (int)BinaryPrimitives.ReadUInt32BigEndian(body.Slice(24)),
                OffsetY = (int)BinaryPrimitives.ReadUInt32BigEndian(body.Slice(28)),
                PaddingX = BinaryPrimitives.ReadUInt16BigEndian(body.Slice(32)),
                PaddingY = BinaryPrimitives.ReadUInt16BigEndian(body.Slice(34)),
            };
            return true;
        }

        /// <summary>
        /// Leader of a raw data payload: payload size in bytes
        /// </summary>
        public bool TryReadRawDataLeader(out ulong timestamp, out long payloadSize)
        {
            timestamp = 0;
            payloadSize = 0;
            var body = Body;
            if (Format != GvspPacketFormat.Leader || body.Length < 20 || (BinaryPrimitives.ReadUInt16BigEndian(body.Slice(2)) & 0x3FFF) != (ushort)GvspPayloadType.RawData)
            {
                return false;
            }
            timestamp = BinaryPrimitives.ReadUInt64BigEndian(body.Slice(4));
            payloadSize = (long)BinaryPrimitives.ReadUInt64BigEndian(body.Slice(12));
            return true;
        }
    }

    /// <summary>
    /// Image fields of a GVSP leader
    /// </summary>
    public struct GvspImageInfo
    {
        public ushort PayloadType;
        public ulong Timestamp;
        public PixelFormat PixelFormat;
        public int Width;
        public int Height;
        public int OffsetX;
        public int OffsetY;
        public ushort PaddingX;
        public ushort PaddingY;

        /// <summary>
        /// Chunk data follows the image: payload type 0x4001 (image with the extended chunk flag, GVSP 2.0)
        /// or 0x0005 (extended chunk data, GVSP 1.x).
        /// </summary>
        public bool HasChunkData => (PayloadType & 0x4000) != 0 || (PayloadType & 0x3FFF) == (ushort)GvspPayloadType.ExtendedChunkData;

        /// <summary>
        /// Bytes of image data (padding included)
        /// </summary>
        public long ImageSize => PixelFormatInfo.FrameSize(PixelFormat, Width, Height) + ((long)PaddingX * Height) + PaddingY;
    }
}
