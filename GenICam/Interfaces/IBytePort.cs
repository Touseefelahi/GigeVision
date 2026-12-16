using System.Threading.Tasks;

namespace GenICam
{
    /// <summary>
    /// A port that can write a block of bytes as it is, in order.
    /// <see cref="IPort.WriteAsync"/> treats 4 and 8 byte buffers as integers and swaps their byte order,
    /// which is right for numbers but wrong for text.
    /// </summary>
    public interface IBytePort
    {
        /// <summary>
        /// Writes the bytes to the device in the given order, with no byte swapping.
        /// </summary>
        /// <param name="data">The bytes to write.</param>
        /// <param name="address">The address to write to.</param>
        /// <returns>The reply.</returns>
        Task<IReplyPacket> WriteBytesAsync(byte[] data, long address);
    }
}
