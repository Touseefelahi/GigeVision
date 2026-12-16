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
        /// </summary>
        public async Task<IReplyPacket> WriteBytesAsync(byte[] data, long address)
        {
            var padded = new byte[(data.Length + 3) & ~3];
            Array.Copy(data, padded, data.Length);
            try
            {
                return await Gvcp.WriteMemoryAsync((uint)address, padded).ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                throw new GvcpException(message: "failed to write memory.", ex);
            }
        }

        /// <summary>
        /// Writes a buffer coming from GenICam. Integer buffers come little endian (BitConverter) and are sent big endian.
        /// </summary>
        public async Task<IReplyPacket> WriteAsync(byte[] pBuffer, long? address, long length)
        {
            if (address is null)
            {
                throw new GvcpException(message: "missing address.", new NullReferenceException());
            }
            try
            {
                uint registerAddress = (uint)address.Value;
                if (length <= 4 && registerAddress % 4 == 0)
                {
                    var buffer = new byte[4];
                    Array.Copy(pBuffer, buffer, Math.Min(4, pBuffer.Length));
                    return await Gvcp.WriteRegistersAsync(new[] { registerAddress }, new[] { BitConverter.ToUInt32(buffer, 0) }).ConfigureAwait(false);
                }
                var data = (byte[])pBuffer.Clone();
                if (length == 8 && BitConverter.IsLittleEndian)
                {
                    Array.Reverse(data);
                }
                return await Gvcp.WriteMemoryAsync(registerAddress, data).ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                throw new GvcpException(message: "failed to write register.", ex);
            }
        }
    }
}
