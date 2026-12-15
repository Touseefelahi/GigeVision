using GenICam;
using GigeVision.Core.Enums;
using System;
using System.Buffers.Binary;
using System.Collections.Generic;

namespace GigeVision.Core.Models
{
    /// <summary>
    /// Decodes GVCP acknowledgment
    /// </summary>
    public class GvcpReply : IReplyPacket
    {
        /// <summary>
        /// Decode GVCP acknowledgment packet
        /// </summary>
        public GvcpReply(byte[] buffer)
        {
            DetectCommand(buffer);
        }

        /// <summary>
        /// Default constructor
        /// </summary>
        public GvcpReply()
        {
        }

        /// <summary>
        /// Error to display if any
        /// </summary>
        public string Error { get; set; } = string.Empty;

        /// <summary>
        /// IP address of the sender
        /// </summary>
        public string IPSender { get; set; } = string.Empty;

        /// <summary>
        /// The command was sent on the network
        /// </summary>
        public bool IsSent { get; set; }

        /// <summary>
        /// The command was sent and the device answered (whatever the status)
        /// </summary>
        public bool IsSentAndReplyReceived { get; set; }

        /// <summary>
        /// Sending Port
        /// </summary>
        public int PortSender { get; set; }

        /// <summary>
        /// Raw reply packet
        /// </summary>
        public List<byte> Reply { get; private set; } = new();

        /// <summary>
        /// Register value (first register for a multiple read)
        /// </summary>
        public uint RegisterValue { get; set; }

        /// <summary>
        /// For Multiple register reading
        /// </summary>
        public List<uint> RegisterValues { get; set; } = new();

        /// <summary>
        /// Memory Value (READMEM data, without the address field)
        /// </summary>
        public byte[] MemoryValue { get; set; } = null!;

        /// <summary>
        /// acknowledgment id
        /// </summary>
        public ushort AcknowledgementID { get; set; }

        /// <summary>
        /// The packet looked like a valid GVCP acknowledge
        /// </summary>
        public bool IsValid { get; set; }

        /// <summary>
        /// GVCP command type of the acknowledge
        /// </summary>
        public GvcpCommandType Type { get; set; }

        /// <summary>
        /// GEV_Status
        /// </summary>
        public GvcpStatus Status { get; set; } = GvcpStatus.GEV_STATUS_ERROR;

        /// <summary>
        /// For WRITEREG acknowledge: index of the first register that failed (or count written when all succeeded)
        /// </summary>
        public ushort WriteRegisterIndex { get; set; }

        /// <summary>
        /// For PENDINGACK: time the device needs to complete the command in ms
        /// </summary>
        public ushort TimeToCompletion { get; set; }

        /// <summary>
        /// Shortcut for Status == GEV_STATUS_SUCCESS
        /// </summary>
        public bool IsSuccess => Status == GvcpStatus.GEV_STATUS_SUCCESS;

        /// <summary>
        /// Sets the reply
        /// </summary>
        public void SetReply(byte[] reply)
        {
            Reply = new List<byte>(reply);
        }

        /// <summary>
        /// Sets the reply
        /// </summary>
        public void SetReply(List<byte> reply)
        {
            Reply = reply;
        }

        /// <summary>
        /// Detect command/Decode Command
        /// </summary>
        public void DetectCommand(byte[] buffer)
        {
            if (buffer == null || buffer.Length < 8)
            {
                IsValid = false;
                return;
            }

            var span = buffer.AsSpan();
            Status = (GvcpStatus)BinaryPrimitives.ReadUInt16BigEndian(span);
            Type = (GvcpCommandType)BinaryPrimitives.ReadUInt16BigEndian(span.Slice(2));
            var length = BinaryPrimitives.ReadUInt16BigEndian(span.Slice(4));
            AcknowledgementID = BinaryPrimitives.ReadUInt16BigEndian(span.Slice(6));
            IsSent = true;
            IsSentAndReplyReceived = true;
            SetReply(buffer);
            IsValid = Enum.IsDefined(typeof(GvcpCommandType), Type);
            if (!IsValid || Status != GvcpStatus.GEV_STATUS_SUCCESS)
            {
                if (Status != GvcpStatus.GEV_STATUS_SUCCESS && string.IsNullOrEmpty(Error))
                {
                    Error = Status.ToString();
                }
                return;
            }

            var payload = span.Slice(8, Math.Min(length, buffer.Length - 8));
            switch (Type)
            {
                case GvcpCommandType.ReadRegAck:
                    RegisterValues = new List<uint>(payload.Length / 4);
                    for (int i = 0; i + 4 <= payload.Length; i += 4)
                    {
                        RegisterValues.Add(BinaryPrimitives.ReadUInt32BigEndian(payload.Slice(i)));
                    }
                    if (RegisterValues.Count > 0)
                    {
                        RegisterValue = RegisterValues[0];
                    }
                    break;

                case GvcpCommandType.WriteRegAck:
                    if (payload.Length >= 4)
                    {
                        WriteRegisterIndex = BinaryPrimitives.ReadUInt16BigEndian(payload.Slice(2));
                    }
                    break;

                case GvcpCommandType.ReadMemAck:
                    if (payload.Length >= 4)
                    {
                        MemoryValue = payload.Slice(4).ToArray();
                        if (MemoryValue.Length >= 4)
                        {
                            RegisterValue = BinaryPrimitives.ReadUInt32BigEndian(MemoryValue);
                        }
                    }
                    break;

                case GvcpCommandType.PendingAck:
                    if (payload.Length >= 4)
                    {
                        TimeToCompletion = BinaryPrimitives.ReadUInt16BigEndian(payload.Slice(2));
                    }
                    break;
            }
        }

        /// <inheritdoc/>
        public override string ToString() => $"{Type} {Status} ack {AcknowledgementID}{(string.IsNullOrEmpty(Error) ? "" : " " + Error)}";
    }
}
