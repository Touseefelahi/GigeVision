using GigeVision.Core.Enums;
using GigeVision.Core.Models;
using System;
using System.Buffers.Binary;
using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using System.Threading;
using System.Threading.Tasks;

namespace GigeVision.Core.Services
{
    /// <summary>
    /// One GVCP conversation with one device over one UDP socket.
    /// <para>
    /// GVCP allows only one outstanding command per application, so transactions are serialized with a
    /// semaphore. Every acknowledge is matched to the request id; stale or duplicated acknowledges are dropped.
    /// Timeouts retry the same request (same id) and PENDING_ACK extends the wait as the device asks.
    /// </para>
    /// </summary>
    public sealed class GvcpChannel : IDisposable
    {
        private readonly SemaphoreSlim gate = new(1, 1);
        private readonly bool ownsSocket;
        private int requestId;
        private bool disposed;

        /// <summary>
        /// Opens a channel on a new socket connected to the device
        /// </summary>
        public GvcpChannel(IPAddress deviceIp, int port = 3956, IPAddress? localAddress = null)
        {
            Client = new UdpClient(new IPEndPoint(localAddress ?? IPAddress.Any, 0));
            Client.Connect(deviceIp, port);
            RemoteEndPoint = new IPEndPoint(deviceIp, port);
            ownsSocket = true;
            requestId = Random.Shared.Next(1, 0x7FFF);
        }

        /// <summary>
        /// Wraps an existing connected socket (the socket is not disposed with the channel)
        /// </summary>
        public GvcpChannel(UdpClient connectedClient)
        {
            Client = connectedClient;
            RemoteEndPoint = (IPEndPoint)connectedClient.Client.RemoteEndPoint!;
            ownsSocket = false;
            requestId = Random.Shared.Next(1, 0x7FFF);
        }

        /// <summary>
        /// The UDP socket. The source port of this socket identifies us as the controlling application.
        /// </summary>
        public UdpClient Client { get; }

        /// <summary>
        /// Device end point
        /// </summary>
        public IPEndPoint RemoteEndPoint { get; }

        /// <summary>
        /// Time to wait for one acknowledge in ms
        /// </summary>
        public int TimeoutMilliseconds { get; set; } = 500;

        /// <summary>
        /// How many times a command is sent again when no acknowledge arrives
        /// </summary>
        public int Retries { get; set; } = 3;

        /// <summary>
        /// Number of acknowledges dropped because the ack id did not match
        /// </summary>
        public long StaleAcknowledges { get; private set; }

        /// <summary>
        /// Number of PENDING_ACK received
        /// </summary>
        public long PendingAcknowledges { get; private set; }

        /// <summary>
        /// Next request id. Ids are never 0 and wrap at 65535.
        /// </summary>
        public ushort NextRequestId()
        {
            while (true)
            {
                int id = Interlocked.Increment(ref requestId) & 0xFFFF;
                if (id != 0) return (ushort)id;
            }
        }

        /// <summary>
        /// Sends the command and waits for its acknowledge
        /// </summary>
        public async Task<GvcpReply> TransactAsync(GvcpCommand command, CancellationToken cancellationToken = default)
        {
            if (disposed) return new GvcpReply { Error = "Channel closed", Status = GvcpStatus.GEV_STATUS_LOCAL_PROBLEM };
            await gate.WaitAsync(cancellationToken).ConfigureAwait(false);
            try
            {
                command.SetRequestId(NextRequestId());
                var expectedAck = (GvcpCommandType)((int)command.Type + 1);
                for (int attempt = 0; attempt <= Retries; attempt++)
                {
                    try
                    {
                        await Client.SendAsync(command.CommandBytes, cancellationToken).ConfigureAwait(false);
                    }
                    catch (Exception ex) when (ex is SocketException || ex is ObjectDisposedException)
                    {
                        return new GvcpReply { Error = ex.Message, Status = GvcpStatus.GEV_STATUS_LOCAL_PROBLEM };
                    }

                    var reply = await WaitForAcknowledgeAsync(command.RequestId, expectedAck, cancellationToken).ConfigureAwait(false);
                    if (reply != null)
                    {
                        return reply;
                    }
                }
                return new GvcpReply
                {
                    IsSent = true,
                    Status = GvcpStatus.GEV_STATUS_TIMEOUT,
                    Error = $"No acknowledge for {command.Type} after {Retries + 1} tries",
                };
            }
            finally
            {
                gate.Release();
            }
        }

        /// <summary>
        /// Sends a command that has no acknowledge (PACKETRESEND). Does not wait for running transactions.
        /// </summary>
        public void SendWithoutAcknowledge(GvcpCommand command)
        {
            if (disposed) return;
            command.SetRequestId(NextRequestId());
            try
            {
                Client.Send(command.CommandBytes, command.Length);
            }
            catch (Exception ex) when (ex is SocketException || ex is ObjectDisposedException)
            {
            }
        }

        private async Task<GvcpReply?> WaitForAcknowledgeAsync(ushort id, GvcpCommandType expectedAck, CancellationToken cancellationToken)
        {
            var stopwatch = Stopwatch.StartNew();
            long deadline = TimeoutMilliseconds;
            while (true)
            {
                long remaining = deadline - stopwatch.ElapsedMilliseconds;
                if (remaining <= 0) return null;
                using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
                timeout.CancelAfter(TimeSpan.FromMilliseconds(remaining));
                UdpReceiveResult result;
                try
                {
                    result = await Client.ReceiveAsync(timeout.Token).ConfigureAwait(false);
                }
                catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
                {
                    return null;
                }
                catch (SocketException)
                {
                    // ICMP port unreachable on Windows surfaces as connection reset: treat it as a lost packet
                    await Task.Delay(10, cancellationToken).ConfigureAwait(false);
                    continue;
                }
                catch (ObjectDisposedException)
                {
                    return new GvcpReply { Error = "Channel closed", Status = GvcpStatus.GEV_STATUS_LOCAL_PROBLEM };
                }

                var buffer = result.Buffer;
                if (buffer.Length < 8) continue;
                var ackId = BinaryPrimitives.ReadUInt16BigEndian(buffer.AsSpan(6));
                if (ackId != id)
                {
                    StaleAcknowledges++;
                    continue;
                }
                var ackType = (GvcpCommandType)BinaryPrimitives.ReadUInt16BigEndian(buffer.AsSpan(2));
                if (ackType == GvcpCommandType.PendingAck)
                {
                    PendingAcknowledges++;
                    ushort timeToCompletion = buffer.Length >= 12 ? BinaryPrimitives.ReadUInt16BigEndian(buffer.AsSpan(10)) : (ushort)0;
                    deadline = stopwatch.ElapsedMilliseconds + timeToCompletion + TimeoutMilliseconds;
                    continue;
                }

                var reply = new GvcpReply(buffer)
                {
                    IPSender = result.RemoteEndPoint.Address.ToString(),
                    PortSender = result.RemoteEndPoint.Port,
                };
                if (ackType != expectedAck && reply.Status == GvcpStatus.GEV_STATUS_SUCCESS)
                {
                    reply.Status = GvcpStatus.GEV_STATUS_MSG_MISMATCH;
                    reply.Error = $"Expected {expectedAck} but received {ackType}";
                }
                return reply;
            }
        }

        /// <inheritdoc/>
        public void Dispose()
        {
            if (disposed) return;
            disposed = true;
            if (ownsSocket)
            {
                Client.Dispose();
            }
        }
    }
}
