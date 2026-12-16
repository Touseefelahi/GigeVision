using GigeVision.Core.Enums;
using GigeVision.Core.Models;
using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.Diagnostics;
using System.Threading;

namespace GigeVision.Core.Services
{
    /// <summary>
    /// Rebuilds GVSP blocks from packets. It is independent from sockets (so it can be unit tested) and thread safe:
    /// several receive threads may call <see cref="Process"/> at the same time.
    /// <para>
    /// Payload packets are copied straight to their place in a pooled frame buffer (offset = (packet id - 1) * packet payload),
    /// so packets may arrive in any order. Several blocks can be in flight at once (late resends, reordering).
    /// Missing packets are asked again with PACKETRESEND when <see cref="PacketResendEnabled"/> is set.
    /// </para>
    /// </summary>
    public sealed class GvspFrameAssembler
    {
        private const int RecentBlockCount = 32;

        // Payload packets refresh the slot's idle clock only once every this many packets
        // (reading the clock costs about as much as the rest of the packet work at 1500 byte packets)
        private const int ClockRefreshMask = 7;
        private readonly FrameBufferPool pool = new();
        private readonly Slot[] slots;
        private readonly object tableLock = new();
        private readonly ulong[] recentBlocks = new ulong[RecentBlockCount];
        private readonly object recentLock = new();
        private int recentIndex;

        // Slot of the block the last packet belonged to. Nearly every packet goes to the same block as the one
        // before, so this skips the slot table and the closed block list. Always checked again under the slot lock.
        private volatile Slot? currentSlot;
        private long lastPollTicks;
        private int learnedPayloadSize;
        private long lastFrameSize;
        private GvspImageInfo lastImageInfo;

        /// <summary>
        /// Creates an assembler that can hold <paramref name="slotCount"/> blocks in flight
        /// </summary>
        public GvspFrameAssembler(int slotCount = 8)
        {
            if (slotCount < 2) throw new ArgumentOutOfRangeException(nameof(slotCount), "At least 2 slots are needed");
            slots = new Slot[slotCount];
            for (int i = 0; i < slots.Length; i++)
            {
                slots[i] = new Slot();
            }
        }

        /// <summary>
        /// GevSCPSPacketSize: size of the IP packets the camera sends (IP + UDP + GVSP header + payload).
        /// Only used as a first guess, the real payload size is learned from the packets. 0 = learn only.
        /// </summary>
        public int PacketSize { get; set; }

        /// <summary>
        /// Frames missing more packets than this are dropped, otherwise delivered with <see cref="GvspFrame.MissingPackets"/> set
        /// </summary>
        public int MissingPacketTolerance { get; set; }

        /// <summary>
        /// Ask missing packets again with PACKETRESEND through <see cref="ResendRequested"/>
        /// </summary>
        public bool PacketResendEnabled { get; set; }

        /// <summary>
        /// Time to wait for packets of a block before asking them again
        /// </summary>
        public int ResendTimeoutMilliseconds { get; set; } = 30;

        /// <summary>
        /// How many PACKETRESEND rounds per block before giving up
        /// </summary>
        public int MaxResendRounds { get; set; } = 3;

        /// <summary>
        /// An incomplete block with no new packet for this long is closed (dropped or delivered as incomplete)
        /// </summary>
        public int FrameTimeoutMilliseconds { get; set; } = 500;

        /// <summary>
        /// Time to wait after the trailer for data packets still being handled by other receive threads
        /// before asking them again or closing the block
        /// </summary>
        public int TrailerGraceMilliseconds { get; set; } = 2;

        /// <summary>
        /// Called with (block id, first packet id, last packet id, extended id) to ask packets again
        /// </summary>
        public Action<ulong, uint, uint, bool>? ResendRequested { get; set; }

        /// <summary>
        /// Called with every finished frame. The receiver owns the frame and must call <see cref="Release"/> when done.
        /// </summary>
        public Action<GvspFrame>? FrameCompleted { get; set; }

        /// <summary>
        /// Called with (block id, missing packets) for dropped frames
        /// </summary>
        public Action<ulong, int>? FrameDropped { get; set; }

        /// <summary>Last image leader seen</summary>
        public GvspImageInfo LastImageInfo => lastImageInfo;

        /// <summary>Stream uses extended ids</summary>
        public bool IsExtendedId { get; private set; }

        /// <summary>Payload bytes per data packet (learned)</summary>
        public int PayloadSizePerPacket
        {
            get
            {
                // The configured size is exact (read back from the device), so use it even before a full packet came:
                // the first packet seen can be the short last one when packets arrive out of order.
                int configured = ConfiguredPayloadSize(IsExtendedId);
                return configured > 0 && learnedPayloadSize <= configured ? configured : learnedPayloadSize;
            }
        }

        /// <summary>Statistics</summary>
        public long PacketsReceived;

        /// <summary>Packets that were not GVSP or had an error status</summary>
        public long InvalidPackets;

        /// <summary>Packets received twice or after their block was closed</summary>
        public long DuplicatePackets;

        /// <summary>Packets asked again</summary>
        public long PacketsRequested;

        /// <summary>Packets received with the PACKET_RESEND status</summary>
        public long PacketsRecovered;

        /// <summary>Frames delivered</summary>
        public long FramesCompleted;

        /// <summary>Frames delivered with missing packets</summary>
        public long FramesIncomplete;

        /// <summary>Frames dropped</summary>
        public long FramesDropped;

        /// <summary>
        /// Gives a frame buffer back to the pool
        /// </summary>
        public void Release(GvspFrame frame)
        {
            pool.Return(frame.Buffer);
            frame.Buffer = Array.Empty<byte>();
        }

        /// <summary>
        /// Feeds one UDP datagram
        /// </summary>
        public void Process(ReadOnlySpan<byte> datagram)
        {
            if (TryProcessFast(datagram)) return;

            if (!GvspPacket.TryParse(datagram, out var packet))
            {
                Interlocked.Increment(ref InvalidPackets);
                return;
            }
            if (((ushort)packet.Status & 0x8000) != 0)
            {
                // Error answer to a resend (packet unavailable...): the block will time out
                Interlocked.Increment(ref PacketsReceived);
                Interlocked.Increment(ref InvalidPackets);
                return;
            }
            ulong blockId = packet.BlockId;
            if (!packet.IsExtendedId && blockId == 0)
            {
                // Block id 0 is reserved (test packets)
                Interlocked.Increment(ref PacketsReceived);
                return;
            }
            if (IsExtendedId != packet.IsExtendedId) IsExtendedId = packet.IsExtendedId;
            ProcessSlow(packet, blockId);
        }

        /// <summary>
        /// Fast path, taken by nearly every packet: a data packet of the block in progress.
        /// It reads the few header bytes it needs straight from the datagram (like the old receive loop did),
        /// takes one lock, reads the clock only every few packets and touches no shared counter.
        /// Anything else (leader, trailer, new block, resend after the trailer, error status) returns false
        /// and goes the full way.
        /// </summary>
        private bool TryProcessFast(ReadOnlySpan<byte> datagram)
        {
            var current = currentSlot;
            if (current == null || datagram.Length < GvspPacket.StandardHeaderLength) return false;
            byte formatByte = datagram[4];
            ulong blockId;
            uint packetId;
            int headerLength;
            if (formatByte == 0x03)
            {
                blockId = BinaryPrimitives.ReadUInt16BigEndian(datagram.Slice(2));
                packetId = (uint)((datagram[5] << 16) | (datagram[6] << 8) | datagram[7]);
                headerLength = GvspPacket.StandardHeaderLength;
            }
            else if (formatByte == 0x83 && datagram.Length >= GvspPacket.ExtendedHeaderLength)
            {
                blockId = BinaryPrimitives.ReadUInt64BigEndian(datagram.Slice(8));
                packetId = BinaryPrimitives.ReadUInt32BigEndian(datagram.Slice(16));
                headerLength = GvspPacket.ExtendedHeaderLength;
            }
            else
            {
                return false;
            }
            ushort status = BinaryPrimitives.ReadUInt16BigEndian(datagram);
            if ((status & 0x8000) != 0 || packetId == 0 || current.BlockId != blockId) return false;

            List<Action>? callbacks = null;
            lock (current.Sync)
            {
                if (!current.Active || current.BlockId != blockId || current.HasTrailer) return false;
                current.Packets++;
                OnPayload(current, datagram.Slice(headerLength), packetId, status == (ushort)GvcpStatus.GEV_STATUS_PACKET_RESEND);
                if ((current.Packets & ClockRefreshMask) == 0)
                {
                    current.LastTicks = Stopwatch.GetTimestamp();
                }
                if (current.Expected >= 0 && current.Received >= current.Expected && current.HasLeader)
                {
                    Close(current, ref callbacks);
                }
            }
            Run(callbacks);
            return true;
        }

        /// <summary>
        /// Leader, trailer, first packet of a block, resends after the trailer, out of order blocks
        /// </summary>
        private void ProcessSlow(GvspPacket packet, ulong blockId)
        {
            if (IsRecentlyClosed(blockId))
            {
                Interlocked.Increment(ref PacketsReceived);
                Interlocked.Increment(ref DuplicatePackets);
                return;
            }

            long now = Stopwatch.GetTimestamp();
            List<Action>? callbacks = null;
            var slot = GetOrCreateSlot(blockId, now, ref callbacks);
            bool counted = false;
            if (slot != null)
            {
                lock (slot.Sync)
                {
                    if (slot.Active && slot.BlockId == blockId)
                    {
                        counted = true;
                        slot.Packets++;
                        slot.Extended = packet.IsExtendedId;
                        slot.LastTicks = now;
                        switch (packet.Format)
                        {
                            case GvspPacketFormat.Leader:
                                OnLeader(slot, packet);
                                break;

                            case GvspPacketFormat.Payload:
                                OnPayload(slot, packet);
                                break;

                            case GvspPacketFormat.Trailer:
                                slot.HasTrailer = true;
                                slot.Expected = (int)(packet.PacketId - 1);
                                break;
                        }
                        Evaluate(slot, now, ref callbacks);
                        if (slot.Active && packet.Format != GvspPacketFormat.Trailer) currentSlot = slot;
                    }
                }
            }
            if (!counted)
            {
                Interlocked.Increment(ref PacketsReceived);
                if (slot == null) Interlocked.Increment(ref DuplicatePackets);
            }
            Run(callbacks);
        }

        /// <summary>
        /// Handles timeouts: asks missing packets again and closes blocks that stopped receiving. Call it every few ms.
        /// </summary>
        public void Poll()
        {
            long now = Stopwatch.GetTimestamp();
            long previousPoll = lastPollTicks;
            lastPollTicks = now;
            List<Action>? callbacks = null;
            foreach (var slot in slots)
            {
                lock (slot.Sync)
                {
                    if (!slot.Active) continue;
                    if (slot.Packets != slot.PolledPackets)
                    {
                        // Packets came since the last poll, so the block was active at least until then.
                        // The fast path refreshes LastTicks only every few packets, and a slow (paced) stream
                        // must not look idle.
                        slot.PolledPackets = slot.Packets;
                        if (previousPoll > slot.LastTicks) slot.LastTicks = previousPoll;
                    }
                    long idle = ElapsedMs(slot.LastTicks, now);
                    if (idle >= FrameTimeoutMilliseconds)
                    {
                        Close(slot, ref callbacks);
                        continue;
                    }
                    if (slot.HasTrailer)
                    {
                        Evaluate(slot, now, ref callbacks);
                        if (slot.Active && PacketResendEnabled && slot.ResendRounds >= MaxResendRounds && now >= slot.ResendDeadline)
                        {
                            Close(slot, ref callbacks);
                        }
                        continue;
                    }
                    if (PacketResendEnabled && slot.ResendRounds < MaxResendRounds && now >= slot.ResendDeadline && idle >= ResendTimeoutMilliseconds)
                    {
                        // Nothing came for a while: the end of the block (or the trailer) is lost
                        RequestMissing(slot, now, ref callbacks, includeTail: true);
                    }
                    else if (PacketResendEnabled && slot.ResendRounds >= MaxResendRounds && now >= slot.ResendDeadline)
                    {
                        Close(slot, ref callbacks);
                    }
                }
            }
            Run(callbacks);
        }

        /// <summary>
        /// Drops every block in flight (stream stop)
        /// </summary>
        public void Reset()
        {
            lock (tableLock)
            {
                foreach (var slot in slots)
                {
                    lock (slot.Sync)
                    {
                        if (slot.Active)
                        {
                            FlushPacketCount(slot);
                            pool.Return(slot.Buffer);
                            slot.Clear();
                        }
                    }
                }
            }
        }

        private static long ElapsedMs(long from, long to) => (to - from) * 1000 / Stopwatch.Frequency;

        private static void Run(List<Action>? callbacks)
        {
            if (callbacks == null) return;
            foreach (var callback in callbacks)
            {
                callback();
            }
        }

        private int ConfiguredPayloadSize(bool extended)
        {
            if (PacketSize <= 0) return 0;
            return PacketSize - 20 - 8 - (extended ? GvspPacket.ExtendedHeaderLength : GvspPacket.StandardHeaderLength);
        }

        private Slot? GetOrCreateSlot(ulong blockId, long now, ref List<Action>? callbacks)
        {
            lock (tableLock)
            {
                Slot? free = null;
                Slot? oldest = null;
                foreach (var slot in slots)
                {
                    if (slot.Active)
                    {
                        if (slot.BlockId == blockId) return slot;
                        if (oldest == null || slot.FirstTicks < oldest.FirstTicks) oldest = slot;
                    }
                    else
                    {
                        free ??= slot;
                    }
                }
                if (IsRecentlyClosed(blockId))
                {
                    // Another thread closed this block after the caller checked: a late packet, not a new block
                    return null;
                }
                if (free == null)
                {
                    // All slots busy: the oldest block will not complete any more
                    lock (oldest!.Sync)
                    {
                        Close(oldest, ref callbacks);
                    }
                    free = oldest;
                }
                lock (free.Sync)
                {
                    free.Clear();
                    free.Active = true;
                    free.BlockId = blockId;
                    free.FirstTicks = now;
                    free.LastTicks = now;
                    free.ResendDeadline = now;
                }
                return free;
            }
        }

        private void OnLeader(Slot slot, GvspPacket packet)
        {
            slot.HasLeader = true;
            if (packet.TryReadImageLeader(out var info))
            {
                slot.Info = info;
                lastImageInfo = info;
                if (info.HasChunkData || PixelFormatInfo.IsCompressed(info.PixelFormat))
                {
                    // Chunk data after the image, or a compressed image: the block is longer or shorter than
                    // width x height, so the trailer tells where it ends. The image size is only a buffer hint.
                    slot.DataLength = 0;
                    EnsureCapacity(slot, info.ImageSize);
                }
                else
                {
                    slot.DataLength = info.ImageSize;
                }
            }
            else if (packet.TryReadRawDataLeader(out var timestamp, out var payloadSize))
            {
                slot.Info = new GvspImageInfo { PayloadType = (ushort)GvspPayloadType.RawData, Timestamp = timestamp };
                slot.DataLength = payloadSize;
            }
            else
            {
                slot.Info = new GvspImageInfo { PayloadType = packet.PayloadType };
            }
            if (slot.DataLength > 0)
            {
                EnsureCapacity(slot, slot.DataLength);
                int payloadSize = PayloadSizePerPacket;
                if (payloadSize > 0 && !slot.HasTrailer)
                {
                    slot.Expected = (int)((slot.DataLength + payloadSize - 1) / payloadSize);
                    slot.ExpectedFor = payloadSize;
                }
            }
        }

        private void OnPayload(Slot slot, GvspPacket packet)
        {
            if (packet.PacketId == 0)
            {
                return;
            }
            OnPayload(slot, packet.Body, packet.PacketId, packet.Status == GvcpStatus.GEV_STATUS_PACKET_RESEND);
        }

        private void OnPayload(Slot slot, ReadOnlySpan<byte> data, uint packetId, bool resent)
        {
            int length = data.Length;
            if (length > learnedPayloadSize)
            {
                // The biggest payload seen is the payload size of every packet except the last one
                learnedPayloadSize = length;
            }
            int payloadSize = PayloadSizePerPacket;
            long offset = (long)(packetId - 1) * payloadSize;
            long end = offset + length;
            if (slot.DataLength > 0 && end > slot.DataLength)
            {
                // Last packet can be padded by the device: keep only the image bytes
                end = Math.Max(offset, slot.DataLength);
                length = (int)(end - offset);
            }
            if (!slot.TrySetReceived(packetId))
            {
                Interlocked.Increment(ref DuplicatePackets);
                return;
            }
            EnsureCapacity(slot, end);
            data.Slice(0, length).CopyTo(slot.Buffer.AsSpan((int)offset, length));
            slot.Received++;
            if (end > slot.WrittenEnd) slot.WrittenEnd = end;
            if (resent)
            {
                slot.Resent++;
                Interlocked.Increment(ref PacketsRecovered);
            }
            if (!slot.HasTrailer && slot.HasLeader && slot.DataLength > 0 && payloadSize > 0 && payloadSize != slot.ExpectedFor)
            {
                slot.Expected = (int)((slot.DataLength + payloadSize - 1) / payloadSize);
                slot.ExpectedFor = payloadSize;
            }
        }

        private void EnsureCapacity(Slot slot, long needed)
        {
            if (slot.Buffer != null && slot.Buffer.Length >= needed)
            {
                return;
            }
            long size = Math.Max(needed, slot.DataLength > 0 ? slot.DataLength : lastFrameSize);
            if (size > int.MaxValue) throw new InvalidOperationException("Frame too big");
            var buffer = pool.Rent((int)size);
            if (slot.Buffer != null)
            {
                slot.Buffer.AsSpan(0, (int)Math.Min(slot.WrittenEnd, slot.Buffer.Length)).CopyTo(buffer);
                pool.Return(slot.Buffer);
            }
            slot.Buffer = buffer;
        }

        private void Evaluate(Slot slot, long now, ref List<Action>? callbacks)
        {
            if (slot.Expected >= 0 && slot.Received >= slot.Expected && (slot.HasTrailer || slot.HasLeader))
            {
                Close(slot, ref callbacks);
                return;
            }
            if (slot.HasTrailer && slot.Expected >= 0 && slot.Received < slot.Expected)
            {
                // With several receive threads the trailer can be handled a moment before the last data packets
                if (slot.TrailerTicks == 0) slot.TrailerTicks = now;
                if (ElapsedMs(slot.TrailerTicks, now) < TrailerGraceMilliseconds) return;
                if (PacketResendEnabled && slot.ResendRounds < MaxResendRounds)
                {
                    if (now >= slot.ResendDeadline)
                    {
                        RequestMissing(slot, now, ref callbacks, includeTail: false);
                    }
                }
                else if (!PacketResendEnabled)
                {
                    Close(slot, ref callbacks);
                }
            }
        }

        private void RequestMissing(Slot slot, long now, ref List<Action>? callbacks, bool includeTail)
        {
            var handler = ResendRequested;
            slot.ResendRounds++;
            slot.ResendDeadline = now + (ResendTimeoutMilliseconds * Stopwatch.Frequency / 1000);
            if (handler == null) return;

            int last = slot.Expected >= 0 ? slot.Expected : (int)slot.MaxPacketId;
            var ranges = new List<(uint first, uint last)>();
            if (!slot.HasLeader && lastImageInfo.Width == 0)
            {
                ranges.Add((0, 0));
            }
            uint start = 0;
            for (uint id = 1; id <= last; id++)
            {
                bool missing = !slot.IsReceived(id);
                if (missing && start == 0) start = id;
                if (!missing && start != 0)
                {
                    ranges.Add((start, id - 1));
                    start = 0;
                }
                if (ranges.Count >= 64) break;
            }
            if (start != 0) ranges.Add((start, (uint)last));
            if (includeTail && !slot.HasTrailer)
            {
                // Ask the trailer too (and any packet after the last one we know of)
                uint tailFirst = (uint)last + 1;
                uint tailLast = slot.Expected >= 0 ? (uint)slot.Expected + 1 : tailFirst;
                if (ranges.Count > 0 && ranges[^1].last + 1 == tailFirst)
                {
                    ranges[^1] = (ranges[^1].first, tailLast);
                }
                else
                {
                    ranges.Add((tailFirst, tailLast));
                }
            }
            if (ranges.Count == 0) return;
            ulong blockId = slot.BlockId;
            bool extended = slot.Extended;
            foreach (var range in ranges)
            {
                Interlocked.Add(ref PacketsRequested, range.last - range.first + 1);
            }
            (callbacks ??= new()).Add(() =>
            {
                foreach (var range in ranges)
                {
                    handler(blockId, range.first, range.last, extended);
                }
            });
        }

        /// <summary>
        /// Closes a block: delivers it (complete or within tolerance) or drops it. Must hold slot.Sync.
        /// </summary>
        private void Close(Slot slot, ref List<Action>? callbacks)
        {
            if (!slot.Active) return;
            ulong blockId = slot.BlockId;
            int expected = slot.Expected;
            if (expected < 0 && slot.DataLength > 0 && PayloadSizePerPacket > 0)
            {
                expected = (int)((slot.DataLength + PayloadSizePerPacket - 1) / PayloadSizePerPacket);
            }
            if (expected < 0) expected = (int)slot.MaxPacketId;
            int missing = Math.Max(0, expected - slot.Received);
            RememberClosed(blockId);
            FlushPacketCount(slot);

            if (slot.Received == 0 || missing > MissingPacketTolerance || slot.Buffer == null)
            {
                pool.Return(slot.Buffer);
                slot.Clear();
                Interlocked.Increment(ref FramesDropped);
                var dropped = FrameDropped;
                if (dropped != null)
                {
                    (callbacks ??= new()).Add(() => dropped(blockId, missing));
                }
                return;
            }

            var info = slot.HasLeader ? slot.Info : lastImageInfo;
            long length = slot.DataLength > 0 ? slot.DataLength : slot.WrittenEnd;
            lastFrameSize = length;
            var frame = new GvspFrame(slot.Buffer, (int)length)
            {
                BlockId = blockId,
                Timestamp = info.Timestamp,
                PixelFormat = info.PixelFormat,
                Width = info.Width,
                Height = info.Height,
                OffsetX = info.OffsetX,
                OffsetY = info.OffsetY,
                PayloadType = info.PayloadType,
                PacketCount = expected,
                MissingPackets = missing,
                ResentPackets = slot.Resent,
                HasLeader = slot.HasLeader,
            };
            slot.Buffer = null;
            slot.Clear();
            Interlocked.Increment(ref FramesCompleted);
            if (missing > 0) Interlocked.Increment(ref FramesIncomplete);
            var completed = FrameCompleted;
            if (completed != null)
            {
                (callbacks ??= new()).Add(() => completed(frame));
            }
            else
            {
                pool.Return(frame.Buffer);
            }
        }

        /// <summary>
        /// Packets of a block are counted in the slot (no shared counter per packet) and added up when it closes
        /// </summary>
        private void FlushPacketCount(Slot slot)
        {
            if (slot.Packets > 0)
            {
                Interlocked.Add(ref PacketsReceived, slot.Packets);
                slot.Packets = 0;
            }
        }

        private void RememberClosed(ulong blockId)
        {
            lock (recentLock)
            {
                recentBlocks[recentIndex] = blockId;
                recentIndex = (recentIndex + 1) % RecentBlockCount;
            }
        }

        private bool IsRecentlyClosed(ulong blockId)
        {
            lock (recentLock)
            {
                for (int i = 0; i < RecentBlockCount; i++)
                {
                    if (recentBlocks[i] == blockId && blockId != 0) return true;
                }
            }
            return false;
        }

        private sealed class Slot
        {
            public readonly object Sync = new();
            public bool Active;
            public ulong BlockId;
            public byte[]? Buffer;
            public long DataLength;
            public long WrittenEnd;
            public ulong[] Bitmap = new ulong[64];
            public int Received;
            public int Expected = -1;
            public int ExpectedFor;
            public int Packets;
            public int PolledPackets;
            public uint MaxPacketId;
            public bool HasLeader;
            public bool HasTrailer;
            public bool Extended;
            public GvspImageInfo Info;
            public long FirstTicks;
            public long LastTicks;
            public long ResendDeadline;
            public int ResendRounds;
            public int Resent;
            public long TrailerTicks;

            public bool TrySetReceived(uint packetId)
            {
                int word = (int)(packetId >> 6);
                if (word >= Bitmap.Length)
                {
                    Array.Resize(ref Bitmap, Math.Max(word + 1, Bitmap.Length * 2));
                }
                ulong mask = 1UL << (int)(packetId & 63);
                if ((Bitmap[word] & mask) != 0) return false;
                Bitmap[word] |= mask;
                if (packetId > MaxPacketId) MaxPacketId = packetId;
                return true;
            }

            public bool IsReceived(uint packetId)
            {
                int word = (int)(packetId >> 6);
                return word < Bitmap.Length && (Bitmap[word] & (1UL << (int)(packetId & 63))) != 0;
            }

            public void Clear()
            {
                Active = false;
                BlockId = 0;
                Buffer = null;
                DataLength = 0;
                WrittenEnd = 0;
                Array.Clear(Bitmap);
                Received = 0;
                Expected = -1;
                ExpectedFor = 0;
                Packets = 0;
                PolledPackets = 0;
                MaxPacketId = 0;
                HasLeader = false;
                HasTrailer = false;
                Info = default;
                ResendRounds = 0;
                Resent = 0;
                TrailerTicks = 0;
            }
        }
    }
}
