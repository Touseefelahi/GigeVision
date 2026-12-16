using GenICam.Mvvm;
using System;
using System.IO;
using System.Text;
using System.Threading.Tasks;

namespace GenICam
{
    /// <summary>
    /// GenICam String register implementation.
    /// </summary>
    public class GenStringReg : GenCategory, IString
    {
        /// <summary>
        /// Initializes a new instance of the <see cref="GenStringReg"/> class.
        /// </summary>
        /// <param name="categoryProperties">The Category properties.</param>
        /// <param name="address">The address.</param>
        /// <param name="length">The length.</param>
        /// <param name="accessMode">The access mode.</param>
        /// <param name="genPort">The GenICam port.</param>
        public GenStringReg(CategoryProperties categoryProperties, long address, ushort length, GenAccessMode accessMode, IPort genPort, IPValue pValue)
        : base(categoryProperties, pValue)
        {
            CategoryProperties = categoryProperties;
            Address = address;
            Length = length;
            GenPort = genPort;
            GetValueCommand = new DelegateCommand(ExecuteGetValueCommand);
            SetValueCommand = new DelegateCommand(ExecuteSetValueCommand);
        }

        /// <summary>
        /// Gets register Address in hex format.
        /// </summary>
        public long Address { get; private set; }

        /// <summary>
        /// Gets register Length.
        /// </summary>
        public long Length { get; private set; }

        /// <summary>
        /// Gets the GenICam Port.
        /// </summary>
        public IPort GenPort { get; }

        /// <summary>
        /// Gets or sets the value.
        /// </summary>
        public string Value { get; set; }
        public GenAccessMode AccessMode { get; private set; }

        /// <inheritdoc/>
        public async Task<string> GetValueAsync()
        {
            try
            {
                var reply = await Get(Length);
                //bad check; it has to be checked and handled from GenPort side.
                if (string.IsNullOrEmpty(reply.Error) && reply.MemoryValue != null)
                {
                    Value = Decode(reply.MemoryValue);
                }
            }
            catch (DecoderFallbackException ex)
            {
                throw new GenICamException(message: "Failed to get the register value", ex);
            }
            catch (ArgumentNullException ex)
            {
                throw new GenICamException(message: "Failed to get the register value", ex);
            }
            catch (ArgumentException ex)
            {
                throw new GenICamException(message: "Failed to get the register value", ex);
            }

            return Value;
        }

        /// <inheritdoc/>
        public async Task<IReplyPacket> SetValueAsync(string value)
        {
            try
            {
                if (PValue is IRegister register)
                {
                    return await SetStringValue(value, register);
                }

                return await SetStringValue(value);
            }
            catch (Exception ex)
            {
                throw new GenICamException(message: "Failed to set  the string register value", ex);
            }
        }

        private async Task<IReplyPacket> SetStringValue(string value, IRegister register)
        {
                var length = register.GetLength();
                var pBuffer = Encode(value, length);

                var reply = await register.SetAsync(pBuffer, length);
                if (reply.IsSentAndReplyReceived)
                {
                    // Keep what the camera got, which is cut to the register length
                    Value = Decode(pBuffer);
                }

                return reply;
        }

        private async Task<IReplyPacket> SetStringValue(string value)
        {

                var length = GetLength();
                var pBuffer = Encode(value, length);

                var reply = await SetAsync(pBuffer, length);
                if (reply.IsSentAndReplyReceived)
                {
                    // Keep what the camera got, which is cut to the register length
                    Value = Decode(pBuffer);
                }

                return reply;
        }

        /// <inheritdoc/>
        public long GetMaxLength() => Length;

        /// <summary>
        /// GenICam strings are zero terminated and the register is padded with zeros: keep only the text before the first zero.
        /// </summary>
        private static string Decode(byte[] memory)
        {
            int end = Array.IndexOf(memory, (byte)0);
            return Encoding.ASCII.GetString(memory, 0, end < 0 ? memory.Length : end);
        }

        /// <summary>
        /// Writes the text and fills the rest of the register with zeros, so the old text does not show after the new one.
        /// </summary>
        private static byte[] Encode(string value, long length)
        {
            var text = Encoding.ASCII.GetBytes(value ?? string.Empty);
            if (length <= 0)
            {
                return text;
            }

            var buffer = new byte[length];
            Array.Copy(text, buffer, Math.Min(text.Length, buffer.Length));
            return buffer;
        }

        /// <summary>
        /// Gets the reply packet.
        /// </summary>
        /// <param name="length">The length of bytes to read.</param>
        /// <returns>A <see cref="Task{TResult}"/> representing the result of the asynchronous operation.</returns>
        public async Task<IReplyPacket> Get(long length) => await GenPort.ReadAsync(Address, length);

        /// <summary>
        /// Sets the bytes for a specific length.
        /// </summary>
        /// <param name="pBuffer">The buffer of bytes to set.</param>
        /// <param name="length">The length of bytes to write.</param>
        /// <returns>A <see cref="Task{TResult}"/> representing the result of the asynchronous operation.</returns>
        public async Task<IReplyPacket> SetAsync(byte[] pBuffer, long length)
        {
            // Text must go out in order; IPort.WriteAsync swaps 4 and 8 byte buffers as if they were integers
            if (GenPort is IBytePort bytePort)
            {
                return await bytePort.WriteBytesAsync(pBuffer, Address);
            }

            return await GenPort.WriteAsync(pBuffer, Address, length);
        }

        /// <summary>
        /// Gets the address async.
        /// </summary>
        /// <returns>The address as a long.</returns>
        public async Task<long?> GetAddressAsync() => Address;

        /// <summary>
        /// Gets the length.
        /// </summary>
        /// <returns>The length.</returns>
        public long GetLength() => Length;

        /// <summary>
        /// Gets the register bytes async.
        /// </summary>
        /// <returns>The byte array.</returns>
        public async Task<byte[]> GetAsync()
        {
            try
            {
                if (await GetAddressAsync() is long address)
                {
                    var addressBytes = BitConverter.GetBytes(address);
                    Array.Reverse(addressBytes);
                    return addressBytes;
                }

                throw new GenICamException(message: "Failed to get the register address", new InvalidDataException());
            }
            catch (Exception ex)
            {
                throw new GenICamException(message: "Failed to get the register address", ex);
            }
        }

        private async void ExecuteGetValueCommand()
        {
            Value = await GetValueAsync();
            RaisePropertyChanged(nameof(Value));
        }

        private async void ExecuteSetValueCommand()
        {
            await SetValueAsync(Value);
        }
    }
}