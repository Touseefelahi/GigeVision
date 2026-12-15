using GigeVision.Core.Enums;
using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.Threading;

namespace GigeVision.Core.Models
{
    /// <summary>
    /// Generates GVCP command packets. All multi byte fields are big endian (network order).
    /// </summary>
    public class GvcpCommand
    {
        /// <summary>
        /// GVCP key code, first byte of every command
        /// </summary>
        public const byte GvcpKey = 0x42;

        /// <summary>
        /// Flag: acknowledge required
        /// </summary>
        public const byte FlagAcknowledge = 0x01;

        /// <summary>
        /// Flag: discovery ack may be broadcast / packet resend and event use 64 bit ids
        /// </summary>
        public const byte FlagExtendedIdOrBroadcast = 0x10;

        /// <summary>
        /// Biggest data size of one READMEM/WRITEMEM (spec maximum is 536, we keep it at 512)
        /// </summary>
        public const int MaxMemoryChunk = 512;

        private static int lastRandomRequestId = Environment.TickCount & 0x7FFF;

        /// <summary>
        /// GVCP header
        /// </summary>
        public readonly byte GvcpHeader = GvcpKey;

        /// <summary>
        /// Flag for acknowledgement
        /// </summary>
        public readonly byte flag = FlagAcknowledge;

        /// <summary>
        /// Generates Gvcp Command
        /// </summary>
        public GvcpCommand(byte[] adress, GvcpCommandType type, uint value = 0, ushort requestID = 0, ushort count = 0)
        {
            GenerateCommand(adress, type, requestID, value, count);
        }

        /// <summary>
        /// Generates a multiple register write command
        /// </summary>
        public GvcpCommand(string[] address, uint[] valuesToWrite, ushort requestID = 0, ushort count = 0)
        {
            GenerateCommand(address, valuesToWrite: valuesToWrite, requestID, count);
        }

        /// <summary>
        /// Generate a multiple register read command
        /// </summary>
        public GvcpCommand(string[] address, ushort requestID = 0)
        {
            GenerateCommand(address, requestID);
        }

        /// <summary>
        /// Generate GVCP command without payload (Discovery)
        /// </summary>
        public GvcpCommand(GvcpCommandType command)
        {
            GenerateCommand(Array.Empty<byte>(), command, 0);
        }

        private GvcpCommand(byte[] bytes, GvcpCommandType type, ushort requestId)
        {
            CommandBytes = bytes;
            Type = type;
            RequestId = requestId;
            Address = Array.Empty<byte>();
            IsValid = true;
        }

        /// <summary>
        /// GVCP command type
        /// </summary>
        public GvcpCommandType Type { get; set; }

        /// <summary>
        /// Command bytes for generated command
        /// </summary>
        public byte[] CommandBytes { get; private set; } = Array.Empty<byte>();

        /// <summary>
        /// Length of GVCP command
        /// </summary>
        public int Length { get => CommandBytes.Length; }

        /// <summary>
        /// Request ID
        /// </summary>
        public ushort RequestId { get; set; }

        /// <summary>
        /// Is command valid
        /// </summary>
        public bool IsValid { get; set; }

        /// <summary>
        /// Value of register (for write command)
        /// </summary>
        public uint Value { get; set; }

        /// <summary>
        /// Values for register (for multiple commands)
        /// </summary>
        public List<uint> Values { get; set; } = new();

        /// <summary>
        /// Address of register
        /// </summary>
        public byte[] Address { get; set; } = Array.Empty<byte>();

        /// <summary>
        /// Writes a new request id in the command bytes (used by the transport for retries/new transactions)
        /// </summary>
        public void SetRequestId(ushort requestId)
        {
            RequestId = requestId;
            if (CommandBytes.Length >= 8)
            {
                BinaryPrimitives.WriteUInt16BigEndian(CommandBytes.AsSpan(6, 2), requestId);
            }
        }

        /// <summary>
        /// Generate general GVCP command
        /// </summary>
        public void GenerateCommand(byte[] adress, GvcpCommandType type, ushort requestID, uint valueToWrite = 0, ushort count = 0)
        {
            Address = adress ?? Array.Empty<byte>();
            Type = type;
            Value = valueToWrite;
            if (requestID == 0)
            {
                requestID = NewRandomRequestId();
            }
            RequestId = requestID;
            switch (Type)
            {
                case GvcpCommandType.Discovery:
                    CommandBytes = Header(FlagAcknowledge | FlagExtendedIdOrBroadcast, Type, 0, requestID);
                    break;

                case GvcpCommandType.ReadReg:
                    GenerateReadRegisterCommand(requestID);
                    break;

                case GvcpCommandType.WriteReg:
                    GenerateWriteRegisterCommand(requestID, valueToWrite);
                    break;

                case GvcpCommandType.ReadMem:
                    GenerateReadMemoryCommand(requestID, count);
                    break;

                case GvcpCommandType.WriteMem:
                    var data = new byte[4];
                    BinaryPrimitives.WriteUInt32BigEndian(data, valueToWrite);
                    CommandBytes = WriteMemory(ToAddress(Address), data, requestID).CommandBytes;
                    break;

                default:
                    CommandBytes = Header(FlagAcknowledge, Type, 0, requestID);
                    break;
            }
            IsValid = true;
        }

        /// <summary>
        /// Builds READREG for one or more 32 bit register addresses
        /// </summary>
        public static GvcpCommand ReadRegisters(IReadOnlyList<uint> addresses, ushort requestId = 0)
        {
            requestId = requestId == 0 ? NewRandomRequestId() : requestId;
            var bytes = Header(FlagAcknowledge, GvcpCommandType.ReadReg, (ushort)(addresses.Count * 4), requestId, addresses.Count * 4);
            for (int i = 0; i < addresses.Count; i++)
            {
                BinaryPrimitives.WriteUInt32BigEndian(bytes.AsSpan(8 + (4 * i)), addresses[i]);
            }
            return new GvcpCommand(bytes, GvcpCommandType.ReadReg, requestId);
        }

        /// <summary>
        /// Builds WRITEREG for one or more (address, value) pairs
        /// </summary>
        public static GvcpCommand WriteRegisters(IReadOnlyList<uint> addresses, IReadOnlyList<uint> values, ushort requestId = 0)
        {
            if (addresses.Count != values.Count)
            {
                throw new ArgumentException("Length mismatch between addresses and values to write");
            }
            requestId = requestId == 0 ? NewRandomRequestId() : requestId;
            var bytes = Header(FlagAcknowledge, GvcpCommandType.WriteReg, (ushort)(addresses.Count * 8), requestId, addresses.Count * 8);
            for (int i = 0; i < addresses.Count; i++)
            {
                BinaryPrimitives.WriteUInt32BigEndian(bytes.AsSpan(8 + (8 * i)), addresses[i]);
                BinaryPrimitives.WriteUInt32BigEndian(bytes.AsSpan(12 + (8 * i)), values[i]);
            }
            return new GvcpCommand(bytes, GvcpCommandType.WriteReg, requestId);
        }

        /// <summary>
        /// Builds READMEM. Count is rounded up to a multiple of 4 as the protocol requires.
        /// </summary>
        public static GvcpCommand ReadMemory(uint address, ushort count, ushort requestId = 0)
        {
            requestId = requestId == 0 ? NewRandomRequestId() : requestId;
            count = (ushort)((count + 3) & ~3);
            var bytes = Header(FlagAcknowledge, GvcpCommandType.ReadMem, 8, requestId, 8);
            BinaryPrimitives.WriteUInt32BigEndian(bytes.AsSpan(8), address);
            BinaryPrimitives.WriteUInt16BigEndian(bytes.AsSpan(14), count);
            return new GvcpCommand(bytes, GvcpCommandType.ReadMem, requestId);
        }

        /// <summary>
        /// Builds WRITEMEM. Data is padded with zeros to a multiple of 4.
        /// </summary>
        public static GvcpCommand WriteMemory(uint address, ReadOnlySpan<byte> data, ushort requestId = 0)
        {
            requestId = requestId == 0 ? NewRandomRequestId() : requestId;
            int padded = (data.Length + 3) & ~3;
            var bytes = Header(FlagAcknowledge, GvcpCommandType.WriteMem, (ushort)(4 + padded), requestId, 4 + padded);
            BinaryPrimitives.WriteUInt32BigEndian(bytes.AsSpan(8), address);
            data.CopyTo(bytes.AsSpan(12));
            return new GvcpCommand(bytes, GvcpCommandType.WriteMem, requestId);
        }

        /// <summary>
        /// Builds PACKETRESEND (no acknowledge). When <paramref name="extendedId"/> is true the 64 bit block id
        /// and 32 bit packet ids are used, otherwise 16 bit block id and 24 bit packet ids.
        /// </summary>
        public static GvcpCommand PacketResend(ushort streamChannel, ulong blockId, uint firstPacketId, uint lastPacketId, bool extendedId, ushort requestId = 0)
        {
            requestId = requestId == 0 ? NewRandomRequestId() : requestId;
            ushort length = (ushort)(extendedId ? 20 : 12);
            var bytes = Header(extendedId ? FlagExtendedIdOrBroadcast : (byte)0, GvcpCommandType.PacketResend, length, requestId, length);
            var span = bytes.AsSpan(8);
            BinaryPrimitives.WriteUInt16BigEndian(span, streamChannel);
            if (extendedId)
            {
                BinaryPrimitives.WriteUInt16BigEndian(span.Slice(2), 0);
                BinaryPrimitives.WriteUInt32BigEndian(span.Slice(4), firstPacketId);
                BinaryPrimitives.WriteUInt32BigEndian(span.Slice(8), lastPacketId);
                BinaryPrimitives.WriteUInt64BigEndian(span.Slice(12), blockId);
            }
            else
            {
                BinaryPrimitives.WriteUInt16BigEndian(span.Slice(2), (ushort)blockId);
                BinaryPrimitives.WriteUInt32BigEndian(span.Slice(4), firstPacketId & 0x00FFFFFF);
                BinaryPrimitives.WriteUInt32BigEndian(span.Slice(8), lastPacketId & 0x00FFFFFF);
            }
            return new GvcpCommand(bytes, GvcpCommandType.PacketResend, requestId);
        }

        /// <summary>
        /// Builds DISCOVERY (allow broadcast acknowledge)
        /// </summary>
        public static GvcpCommand Discovery(ushort requestId = 0)
        {
            requestId = requestId == 0 ? NewRandomRequestId() : requestId;
            return new GvcpCommand(Header(FlagAcknowledge | FlagExtendedIdOrBroadcast, GvcpCommandType.Discovery, 0, requestId), GvcpCommandType.Discovery, requestId);
        }

        /// <summary>
        /// Builds FORCEIP
        /// </summary>
        public static GvcpCommand ForceIp(ReadOnlySpan<byte> macAddress, uint ip, uint subnetMask, uint gateway, ushort requestId = 0)
        {
            requestId = requestId == 0 ? NewRandomRequestId() : requestId;
            var bytes = Header(FlagAcknowledge, GvcpCommandType.ForceIp, 56, requestId, 56);
            macAddress.Slice(0, 6).CopyTo(bytes.AsSpan(10));
            BinaryPrimitives.WriteUInt32BigEndian(bytes.AsSpan(28), ip);
            BinaryPrimitives.WriteUInt32BigEndian(bytes.AsSpan(44), subnetMask);
            BinaryPrimitives.WriteUInt32BigEndian(bytes.AsSpan(60), gateway);
            return new GvcpCommand(bytes, GvcpCommandType.ForceIp, requestId);
        }

        /// <summary>
        /// A non zero pseudo random request id, for commands built without an explicit one
        /// </summary>
        public static ushort NewRandomRequestId()
        {
            int id = Interlocked.Increment(ref lastRandomRequestId) & 0xFFFF;
            return (ushort)(id == 0 ? 1 : id);
        }

        private static byte[] Header(byte flags, GvcpCommandType type, ushort length, ushort requestId, int payloadLength = 0)
        {
            var bytes = new byte[8 + payloadLength];
            bytes[0] = GvcpKey;
            bytes[1] = flags;
            BinaryPrimitives.WriteUInt16BigEndian(bytes.AsSpan(2), (ushort)type);
            BinaryPrimitives.WriteUInt16BigEndian(bytes.AsSpan(4), length);
            BinaryPrimitives.WriteUInt16BigEndian(bytes.AsSpan(6), requestId);
            return bytes;
        }

        private static uint ToAddress(byte[] address)
        {
            if (address == null || address.Length == 0) return 0;
            uint value = 0;
            foreach (var b in address)
            {
                value = (value << 8) | b;
            }
            return value;
        }

        private static uint[] ToAddresses(byte[] address)
        {
            var list = new uint[address.Length / 4];
            for (int i = 0; i < list.Length; i++)
            {
                list[i] = BinaryPrimitives.ReadUInt32BigEndian(address.AsSpan(i * 4, 4));
            }
            return list;
        }

        private void GenerateCommand(string[] addressess, ushort requestID, ushort count = 0)
        {
            var addresses = ToAddresses(Converter.RegisterStringsToByteArray(addressess));
            var command = ReadRegisters(addresses, requestID);
            CopyFrom(command);
        }

        private void GenerateCommand(string[] addressess, uint[] valuesToWrite, ushort requestID, ushort count = 0)
        {
            if (addressess.Length != valuesToWrite.Length) throw new ArgumentException("Length mismatch between address and values to write");
            var addresses = ToAddresses(Converter.RegisterStringsToByteArray(addressess));
            var command = WriteRegisters(addresses, valuesToWrite, requestID);
            CopyFrom(command);
            Values = new List<uint>(valuesToWrite);
        }

        private void CopyFrom(GvcpCommand command)
        {
            CommandBytes = command.CommandBytes;
            Type = command.Type;
            RequestId = command.RequestId;
            IsValid = true;
        }

        private void GenerateReadRegisterCommand(ushort requestID)
        {
            // Address may hold several 4 byte addresses
            CopyFrom(ReadRegisters(ToAddresses(PadAddress(Address)), requestID));
        }

        private void GenerateWriteRegisterCommand(ushort requestID, uint valueToWrite)
        {
            CopyFrom(WriteRegisters(new[] { ToAddress(Address) }, new[] { valueToWrite }, requestID));
        }

        private void GenerateReadMemoryCommand(ushort requestID, ushort count)
        {
            CopyFrom(ReadMemory(ToAddress(Address), count, requestID));
        }

        private static byte[] PadAddress(byte[] address)
        {
            if (address.Length % 4 == 0) return address;
            var padded = new byte[(address.Length + 3) & ~3];
            Array.Copy(address, 0, padded, padded.Length - address.Length, address.Length);
            return padded;
        }
    }
}
