using GigeVision.Core.Enums;
using System;
using System.Collections.Concurrent;
using System.Collections.Generic;

namespace GigeVision.Core.Models
{
    /// <summary>
    /// One received block (frame). The buffer is pooled: it is only valid during the event that hands the frame out.
    /// Call <see cref="ToArray"/> to keep a copy.
    /// </summary>
    public sealed class GvspFrame
    {
        internal GvspFrame(byte[] buffer, int length)
        {
            Buffer = buffer;
            Length = length;
        }

        /// <summary>Block id (frame counter of the camera)</summary>
        public ulong BlockId { get; internal set; }

        /// <summary>Device timestamp from the leader (ticks of the device clock)</summary>
        public ulong Timestamp { get; internal set; }

        /// <summary>Pixel format from the leader</summary>
        public PixelFormat PixelFormat { get; internal set; }

        /// <summary>Width in pixels</summary>
        public int Width { get; internal set; }

        /// <summary>Height in pixels</summary>
        public int Height { get; internal set; }

        /// <summary>Region offset X</summary>
        public int OffsetX { get; internal set; }

        /// <summary>Region offset Y</summary>
        public int OffsetY { get; internal set; }

        /// <summary>Payload type from the leader (Image = 1)</summary>
        public ushort PayloadType { get; internal set; }

        /// <summary>Pooled buffer, can be longer than <see cref="Length"/></summary>
        public byte[] Buffer { get; internal set; }

        /// <summary>Bytes of payload in <see cref="Buffer"/></summary>
        public int Length { get; internal set; }

        /// <summary>Number of data packets of the block</summary>
        public int PacketCount { get; internal set; }

        /// <summary>Data packets that never arrived (frame delivered because of the missing packet tolerance)</summary>
        public int MissingPackets { get; internal set; }

        /// <summary>Data packets recovered with PACKETRESEND</summary>
        public int ResentPackets { get; internal set; }

        /// <summary>True when the leader was received (otherwise the image fields come from the previous frame)</summary>
        public bool HasLeader { get; internal set; }

        /// <summary>
        /// Chunk data follows the image (camera in chunk mode). Use <see cref="TryGetChunks"/> to read it.
        /// </summary>
        public bool HasChunkData => (PayloadType & 0x4000) != 0 || (PayloadType & 0x3FFF) == (ushort)GvspPayloadType.ExtendedChunkData;

        /// <summary>
        /// Lists the chunks of the block (the image is the first one). Offsets are into <see cref="Data"/>.
        /// </summary>
        /// <returns>False when the frame has no chunk data or the layout is broken.</returns>
        public bool TryGetChunks(out List<ChunkData> chunks)
        {
            if (!HasChunkData)
            {
                chunks = new List<ChunkData>();
                return false;
            }
            return ChunkParser.TryParse(Data, out chunks);
        }

        /// <summary>All packets received</summary>
        public bool IsComplete => MissingPackets == 0;

        /// <summary>The payload</summary>
        public ReadOnlySpan<byte> Data => Buffer.AsSpan(0, Length);

        /// <summary>Copy of the payload that stays valid after the event</summary>
        public byte[] ToArray() => Data.ToArray();
    }

    /// <summary>
    /// Pool of pinned frame buffers, keyed by exact size
    /// </summary>
    internal sealed class FrameBufferPool
    {
        private const int MaxBuffersPerSize = 16;
        private readonly ConcurrentDictionary<int, ConcurrentBag<byte[]>> pool = new();

        public byte[] Rent(int size)
        {
            if (pool.TryGetValue(size, out var bag) && bag.TryTake(out var buffer))
            {
                return buffer;
            }
            return GC.AllocateUninitializedArray<byte>(size, pinned: true);
        }

        public void Return(byte[]? buffer)
        {
            if (buffer == null) return;
            var bag = pool.GetOrAdd(buffer.Length, _ => new ConcurrentBag<byte[]>());
            if (bag.Count < MaxBuffersPerSize)
            {
                bag.Add(buffer);
            }
        }
    }
}
