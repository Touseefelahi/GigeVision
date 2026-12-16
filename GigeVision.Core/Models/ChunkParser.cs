using System;
using System.Buffers.Binary;
using System.Collections.Generic;

namespace GigeVision.Core.Models
{
    /// <summary>
    /// One chunk of a GVSP block: where its data sits in the frame buffer.
    /// </summary>
    public readonly struct ChunkData
    {
        /// <summary>Creates a chunk entry</summary>
        public ChunkData(uint id, int offset, int length)
        {
            Id = id;
            Offset = offset;
            Length = length;
        }

        /// <summary>Chunk id (the ChunkID of the feature in the camera XML)</summary>
        public uint Id { get; }

        /// <summary>Start of the chunk data in the frame buffer</summary>
        public int Offset { get; }

        /// <summary>Bytes of chunk data (the 8 byte tag is not counted)</summary>
        public int Length { get; }
    }

    /// <summary>
    /// Reads GigE Vision chunk data. In chunk mode every piece of the block (the image too) is followed by an
    /// 8 byte tag: ChunkID (4 bytes, big endian) and ChunkLength (4 bytes, big endian). The tags are found by
    /// walking back from the end of the block.
    /// <code>
    /// [image data][id][length][chunk 1 data][id][length] ... [chunk N data][id][length]
    /// </code>
    /// To read a chunk value, look up its ChunkID and type in the camera XML (ChunkDataControl category).
    /// </summary>
    public static class ChunkParser
    {
        /// <summary>Size of the id and length tag after each chunk</summary>
        public const int TagLength = 8;

        /// <summary>
        /// Lists the chunks of a block, first chunk first.
        /// </summary>
        /// <param name="block">The whole block (for example <see cref="GvspFrame.Data"/>).</param>
        /// <param name="chunks">The chunks found.</param>
        /// <returns>False when the layout is broken (a length that points outside the block).</returns>
        public static bool TryParse(ReadOnlySpan<byte> block, out List<ChunkData> chunks)
        {
            chunks = new List<ChunkData>();
            int end = block.Length;
            while (end > 0)
            {
                if (end < TagLength)
                {
                    return false;
                }
                uint id = BinaryPrimitives.ReadUInt32BigEndian(block.Slice(end - TagLength));
                uint length = BinaryPrimitives.ReadUInt32BigEndian(block.Slice(end - 4));
                int start = end - TagLength - (int)Math.Min(length, int.MaxValue);
                if (length > int.MaxValue || start < 0)
                {
                    return false;
                }
                chunks.Add(new ChunkData(id, start, (int)length));
                end = start;
            }
            chunks.Reverse();
            return true;
        }

        /// <summary>
        /// Finds one chunk by id.
        /// </summary>
        /// <param name="block">The whole block.</param>
        /// <param name="id">The ChunkID.</param>
        /// <param name="data">The chunk data.</param>
        /// <returns>True when found.</returns>
        public static bool TryGetChunk(ReadOnlySpan<byte> block, uint id, out ReadOnlySpan<byte> data)
        {
            data = default;
            int end = block.Length;
            while (end >= TagLength)
            {
                uint chunkId = BinaryPrimitives.ReadUInt32BigEndian(block.Slice(end - TagLength));
                uint length = BinaryPrimitives.ReadUInt32BigEndian(block.Slice(end - 4));
                long start = end - TagLength - (long)length;
                if (start < 0)
                {
                    return false;
                }
                if (chunkId == id)
                {
                    data = block.Slice((int)start, (int)length);
                    return true;
                }
                end = (int)start;
            }
            return false;
        }
    }
}
