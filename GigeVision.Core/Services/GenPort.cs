using GenICam;
using GigeVision.Core.Interfaces;
using GigeVision.Core.Models;
using System;
using System.Threading.Tasks;

namespace GigeVision.Core
{
    /// <summary>
    /// GenICam port on top of GVCP. Registers are 32 bit big endian; longer nodes use READMEM/WRITEMEM.
    /// </summary>
    public class GenPort : IPort, IBytePort
    {
        public GenPort(IGvcp gvcp)
        {
            Gvcp = gvcp;
        }

        public IGvcp Gvcp { get; }

        public async Task<IReplyPacket> ReadAsync(long? address, long length)
        {
            if (address is null)
            {
                throw new GvcpException(message: "missing address.", new NullReferenceException());
            }

            try
            {
                uint registerAddress = (uint)address.Value;
                // READREG only works on aligned 32 bit registers; anything else goes through READMEM
                if (length == 4 && registerAddress % 4 == 0)
                {
                    return await Gvcp.ReadRegistersAsync(registerAddress).ConfigureAwait(false);
                }
                var aligned = registerAddress & ~3u;
                int skip = (int)(registerAddress - aligned);
                var reply = await Gvcp.ReadMemoryAsync(Gvcp.CameraIp, aligned, (int)length + skip).ConfigureAwait(false);
                if (reply.IsSuccess && skip > 0)
                {
                    reply.MemoryValue = reply.MemoryValue.AsSpan(skip, (int)length).ToArray();
                }
                if (reply.IsSuccess && length <= 4)
                {
                    // Small register: expose the big endian value as RegisterValue
                    uint value = 0;
                    foreach (var b in reply.MemoryValue)
                    {
                        value = (value << 8) | b;
                    }
                    reply.RegisterValue = value;
                }
                return reply;
            }
            catch (Exception ex)
            {
                throw new GvcpException(message: "failed to read register.", ex);
            }
        }

        /// <summary>
        /// Writes bytes as they are (strings). WRITEMEM needs a multiple of 4 bytes, so the end is padded with zeros.
        /// An address that is not on a 4 byte boundary uses read, modify, write so the bytes before it are kept.
        /// </summary>
        public async Task<IReplyPacket> WriteBytesAsync(byte[] data, long address)
        {
            try
            {
                if ((address & 3) != 0)
                {
                    return await ReadModifyWriteAsync((uint)address, data).ConfigureAwait(false);
                }
                var padded = new byte[(data.Length + 3) & ~3];
                Array.Copy(data, padded, data.Length);
                return await Gvcp.WriteMemoryAsync((uint)address, padded).ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                throw new GvcpException(message: "failed to write memory.", ex);
            }
        }

        /// <summary>
        /// Writes a buffer coming from GenICam. Integer buffers (1, 2, 4 or 8 bytes) come little endian (BitConverter)
        /// and are sent big endian. Other buffers (strings, raw bytes) are sent as they are.
        /// GVCP can only write whole aligned 32 bit words, so a write that is shorter than a word or not aligned
        /// reads the words around it first and only changes the bytes of the node (read, modify, write).
        /// </summary>
        /// <remarks>Read, modify, write for short and unaligned nodes is based on PR #135 by onitgroup.</remarks>
        public async Task<IReplyPacket> WriteAsync(byte[] pBuffer, long? address, long length)
        {
            if (address is null)
            {
                throw new GvcpException(message: "missing address.", new NullReferenceException());
            }
            if (pBuffer is null)
            {
                throw new GvcpException(message: "missing write buffer.", new NullReferenceException());
            }
            try
            {
                uint registerAddress = (uint)address.Value;
                int count = (int)length;
                if (count <= 0)
                {
                    count = pBuffer.Length;
                }

                bool isInteger = count <= 4 || count == 8;
                if (count == 4 && registerAddress % 4 == 0)
                {
                    var buffer = new byte[4];
                    Array.Copy(pBuffer, buffer, Math.Min(4, pBuffer.Length));
                    return await Gvcp.WriteRegistersAsync(new[] { registerAddress }, new[] { BitConverter.ToUInt32(buffer, 0) }).ConfigureAwait(false);
                }

                var data = ToDeviceOrder(pBuffer, count, isInteger);
                if (registerAddress % 4 == 0 && count % 4 == 0)
                {
                    return await Gvcp.WriteMemoryAsync(registerAddress, data).ConfigureAwait(false);
                }
                return await ReadModifyWriteAsync(registerAddress, data).ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                throw new GvcpException(message: "failed to write register.", ex);
            }
        }

        /// <summary>
        /// Bytes in the order the device keeps them. Integers are big endian on the wire.
        /// </summary>
        private static byte[] ToDeviceOrder(byte[] pBuffer, int count, bool isInteger)
        {
            var data = new byte[count];
            Array.Copy(pBuffer, data, Math.Min(count, pBuffer.Length));
            if (isInteger && BitConverter.IsLittleEndian)
            {
                Array.Reverse(data);
            }
            return data;
        }

        /// <summary>
        /// Writes bytes that do not cover whole aligned words: reads the covering words, puts the new bytes in and writes the words back.
        /// </summary>
        private async Task<IReplyPacket> ReadModifyWriteAsync(uint address, byte[] data)
        {
            uint alignedStart = address & ~3u;
            uint alignedEnd = (uint)((address + data.Length + 3) & ~3L);
            int span = (int)(alignedEnd - alignedStart);
            int skip = (int)(address - alignedStart);

            var current = await Gvcp.ReadMemoryAsync(Gvcp.CameraIp, alignedStart, span).ConfigureAwait(false);
            if (!current.IsSuccess || current.MemoryValue == null || current.MemoryValue.Length < span)
            {
                return current;
            }

            var words = current.MemoryValue.AsSpan(0, span).ToArray();
            Array.Copy(data, 0, words, skip, data.Length);
            // WRITEMEM, not WRITEREG: the node is not a whole 32 bit register, and some areas (like the user name) only take WRITEMEM
            return await Gvcp.WriteMemoryAsync(alignedStart, words).ConfigureAwait(false);
        }
    }
}
