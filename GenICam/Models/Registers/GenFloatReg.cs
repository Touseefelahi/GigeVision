using System;
using System.Buffers.Binary;
using System.Threading.Tasks;

namespace GenICam
{
    /// <summary>
    /// IEEE 754 float (4 bytes) or double (8 bytes) register. GigE Vision registers are big endian.
    /// </summary>
    public class GenFloatReg : Models.RegisterBase, IDoubleValue
    {
        /// <summary>
        /// Initializes a new instance of the <see cref="GenFloatReg"/> class.
        /// </summary>
        public GenFloatReg(long? address, long length, GenAccessMode accessMode, object pAddress, IPort genPort)
            : base(address, length, accessMode, pAddress, genPort)
        {
        }

        /// <summary>
        /// Reads the register as a floating point value
        /// </summary>
        public async Task<double?> GetDoubleAsync()
        {
            var reply = await GenPort.ReadAsync(await GetAddressAsync().ConfigureAwait(false), Length).ConfigureAwait(false);
            if (!reply.IsSentAndReplyReceived)
            {
                return null;
            }
            if (Length == 8)
            {
                var bytes = reply.MemoryValue;
                if (bytes == null || bytes.Length < 8) return null;
                return BinaryPrimitives.ReadDoubleBigEndian(bytes);
            }
            return BitConverter.Int32BitsToSingle((int)reply.RegisterValue);
        }

        /// <summary>
        /// Writes a floating point value to the register
        /// </summary>
        public async Task<IReplyPacket> SetDoubleAsync(double value)
        {
            // The port takes little endian buffers (BitConverter) and sends them big endian
            byte[] buffer = Length == 8
                ? BitConverter.GetBytes(BitConverter.DoubleToInt64Bits(value))
                : BitConverter.GetBytes(BitConverter.SingleToInt32Bits((float)value));
            return await SetAsync(buffer, Length).ConfigureAwait(false);
        }

        /// <inheritdoc/>
        public override async Task<long?> GetValueAsync()
        {
            var value = await GetDoubleAsync().ConfigureAwait(false);
            return value is double d ? (long)Math.Round(d) : null;
        }

        /// <inheritdoc/>
        public override Task<IReplyPacket> SetValueAsync(long value) => SetDoubleAsync(value);

        /// <inheritdoc/>
        Task<double?> IDoubleValue.GetDoubleValueAsync() => GetDoubleAsync();

        /// <inheritdoc/>
        Task<IReplyPacket> IDoubleValue.SetDoubleValueAsync(double value) => SetDoubleAsync(value);
    }
}
