using GigeVision.Core.Enums;
using GigeVision.Core.Interfaces;
using GigeVision.Core.Models;
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using System.Reflection;
using System.Threading;
using System.Threading.Channels;

namespace GigeVision.Core.Services
{
    /// <summary>
    /// Receives the GVSP stream.
    /// <para>
    /// Work is split over threads so a multi core CPU is used well and a slow consumer never makes the socket overflow:
    /// <list type="bullet">
    /// <item>receive thread(s): only <c>recv</c> and one copy of the payload to its final place in a pooled frame buffer
    /// (<see cref="ReceiveThreadCount"/>, all reading the same socket)</item>
    /// <item>maintenance timer: packet resend and timeouts</item>
    /// <item>delivery thread: raises <see cref="FrameReceived"/>/<see cref="FrameReady"/> in block order;
    /// when the consumer is too slow the oldest waiting frames are dropped (<see cref="DeliveryQueueDepth"/>)</item>
    /// </list>
    /// </para>
    /// </summary>
    public abstract class StreamReceiverBase : BaseNotifyPropertyChanged, IStreamReceiver
    {
        /// <summary>
        /// The stream socket
        /// </summary>
        protected Socket socketRxRaw = null!;

        private readonly List<Thread> receiveThreads = new();
        private Channel<GvspFrame>? deliveryChannel;
        private Thread? deliveryThread;
        private Timer? maintenanceTimer;
        private long lastFirewallPunchKeepAliveSent;
        private ulong lastDeliveredBlockId;
        private long droppedByConsumer;
        private int noDataReported;

        /// <summary>
        /// Receives the GigeStream
        /// </summary>
        public StreamReceiverBase()
        {
            GvspInfo = new GvspInfo();
            MissingPacketTolerance = 0;
            ReceiveTimeoutInMilliseconds = 1000;
            FirewallPunchKeepAliveIntervalInSeconds = 30;
            ReceiveThreadCount = DefaultReceiveThreadCount();
            Assembler = new GvspFrameAssembler(8);
        }

        /// <summary>
        /// The socket receive timeout in milliseconds. After this time without data <see cref="Updates"/> is raised
        /// (the receiver keeps running, so triggered cameras work).
        /// </summary>
        public int ReceiveTimeoutInMilliseconds { get; set; }

        /// <summary>
        /// Time interval from a package to another for firewall traversal. Set value <= 0 to disable it
        /// </summary>
        public int FirewallPunchKeepAliveIntervalInSeconds { get; set; }

        /// <summary>
        /// Event for frame ready (legacy): sender is the block id (ulong), the array is the frame (only valid during the call)
        /// </summary>
        public EventHandler<byte[]> FrameReady { get; set; } = null!;

        /// <summary>
        /// Event for frame ready with all the frame information. The buffer is only valid during the call.
        /// </summary>
        public EventHandler<GvspFrame>? FrameReceived { get; set; }

        /// <summary>
        /// GVSP info for image info
        /// </summary>
        public GvspInfo GvspInfo { get; protected set; }

        /// <summary>
        /// The frame assembler (statistics and tuning)
        /// </summary>
        public GvspFrameAssembler Assembler { get; }

        /// <summary>
        /// Camera IP, used for firewall traversal
        /// </summary>
        public string CameraIP { get; set; } = string.Empty;

        /// <summary>
        /// The camera source traffic port. Required for firewall traversal traffic
        /// </summary>
        public int CameraSourcePort { get; set; }

        /// <summary>
        /// Is multicast enabled
        /// </summary>
        public bool IsMulticast { get; set; }

        /// <summary>
        /// Is listening to receive the stream
        /// </summary>
        public bool IsReceiving { get; set; }

        /// <summary>
        /// Missing packet tolerance, if we lost more than this many packets then the frame will be skipped
        /// </summary>
        public int MissingPacketTolerance
        {
            get => Assembler?.MissingPacketTolerance ?? 0;
            set
            {
                if (Assembler != null) Assembler.MissingPacketTolerance = value;
            }
        }

        /// <summary>
        /// Multicast IP, only used if Multicasting is enabled by setting <see cref="IsMulticast"/> as true
        /// </summary>
        public string MulticastIP { get; set; } = string.Empty;

        /// <summary>
        /// Receiver port
        /// </summary>
        public int PortRx { get; set; }

        /// <summary>
        /// RX IP, required for multicast group
        /// </summary>
        public string RxIP { get; set; } = string.Empty;

        /// <summary>
        /// GevSCPSPacketSize the camera uses (first guess for the payload size of the packets)
        /// </summary>
        public int PacketSize
        {
            get => Assembler.PacketSize;
            set => Assembler.PacketSize = value;
        }

        /// <summary>
        /// Ask lost packets again (the camera must support PACKETRESEND)
        /// </summary>
        public bool IsPacketResendEnabled
        {
            get => Assembler.PacketResendEnabled;
            set => Assembler.PacketResendEnabled = value;
        }

        /// <summary>
        /// Sends a PACKETRESEND: (block id, first packet id, last packet id, extended id). Set by <see cref="Camera"/>.
        /// </summary>
        public Action<ulong, uint, uint, bool>? PacketResendRequested { get; set; }

        /// <summary>
        /// Number of threads reading the socket. 1 is enough up to 1 GigE on most machines, use 2 or more for 10 GigE.
        /// </summary>
        public int ReceiveThreadCount { get; set; }

        /// <summary>
        /// Frames waiting for the consumer before the oldest is dropped
        /// </summary>
        public int DeliveryQueueDepth { get; set; } = 4;

        /// <summary>
        /// Requested socket receive buffer. The OS may give less (see <see cref="ActualSocketBufferSize"/>).
        /// </summary>
        public int SocketBufferSize { get; set; } = 64 * 1024 * 1024;

        /// <summary>
        /// Socket receive buffer the OS accepted
        /// </summary>
        public int ActualSocketBufferSize { get; private set; }

        /// <summary>
        /// Frames dropped because the consumer was too slow
        /// </summary>
        public long FramesDroppedByConsumer => Interlocked.Read(ref droppedByConsumer);

        /// <summary>
        /// Event for general updates, the sender is an <see cref="UpdateType"/>
        /// </summary>
        public EventHandler<string> Updates { get; set; } = null!;

        /// <summary>
        /// A good default: one receive thread on small machines, two from 8 logical cores
        /// </summary>
        public static int DefaultReceiveThreadCount() => Environment.ProcessorCount >= 8 ? 2 : 1;

        /// <summary>
        /// Start Rx threads
        /// </summary>
        public void StartRxThread()
        {
            SetupSocketRxRaw();
            IsReceiving = true;
            lastDeliveredBlockId = 0;
            noDataReported = 0;
            Assembler.Reset();
            Assembler.ResendRequested = (block, first, last, extended) =>
            {
                PacketResendRequested?.Invoke(block, first, last, extended);
            };
            Assembler.FrameCompleted = EnqueueFrame;
            Assembler.FrameDropped = (block, missing) =>
                Updates?.Invoke(UpdateType.FrameLoss, $"Frame {block} dropped, {missing} packets missing");

            deliveryChannel = Channel.CreateBounded<GvspFrame>(
                new BoundedChannelOptions(Math.Max(1, DeliveryQueueDepth))
                {
                    FullMode = BoundedChannelFullMode.DropOldest,
                    SingleReader = true,
                    SingleWriter = false,
                },
                frame =>
                {
                    Interlocked.Increment(ref droppedByConsumer);
                    Assembler.Release(frame);
                });
            deliveryThread = new Thread(DeliveryLoop)
            {
                Name = "GVSP delivery",
                IsBackground = true,
            };
            deliveryThread.Start();

            maintenanceTimer = new Timer(_ => Maintenance(), null, 5, 5);

            receiveThreads.Clear();
            bool legacyReceiver = IsReceiverOverridden();
            int count = legacyReceiver ? 1 : Math.Max(1, ReceiveThreadCount);
            for (int i = 0; i < count; i++)
            {
                var thread = new Thread(i == 0 ? Receiver : ReceiveLoop)
                {
                    Priority = ThreadPriority.Highest,
                    Name = $"GVSP receive {i}",
                    IsBackground = true,
                };
                receiveThreads.Add(thread);
                thread.Start();
            }
        }

        /// <summary>
        /// Stop reception threads
        /// </summary>
        public void StopReception()
        {
            IsReceiving = false;
            try
            {
                socketRxRaw?.Close();
                socketRxRaw?.Dispose();
            }
            catch (Exception)
            {
            }
            maintenanceTimer?.Dispose();
            maintenanceTimer = null;
            deliveryChannel?.Writer.TryComplete();
            foreach (var thread in receiveThreads)
            {
                if (thread != Thread.CurrentThread) thread.Join(500);
            }
            if (deliveryThread != null && deliveryThread != Thread.CurrentThread)
            {
                deliveryThread.Join(1000);
            }
            Assembler.Reset();
        }

        /// <summary>
        /// Called on the delivery thread for every frame. Default: raises <see cref="FrameReceived"/> and <see cref="FrameReady"/>.
        /// </summary>
        protected virtual void OnFrameReceived(GvspFrame frame)
        {
            FrameReceived?.Invoke(this, frame);
            var frameReady = FrameReady;
            if (frameReady != null)
            {
                var buffer = frame.Buffer.Length == frame.Length ? frame.Buffer : frame.ToArray();
                frameReady.Invoke(frame.BlockId, buffer);
            }
        }

        /// <summary>
        /// Legacy: waits for the first leader and fills <see cref="GvspInfo"/> (used by custom receivers that override <see cref="Receiver"/>)
        /// </summary>
        protected void DetectGvspType()
        {
            var singlePacket = new byte[65536];
            GvspImageInfo info = default;
            bool hasLeader = false;
            while (!hasLeader)
            {
                int length = socketRxRaw.Receive(singlePacket);
                if (GvspPacket.TryParse(singlePacket.AsSpan(0, length), out var packet) && packet.TryReadImageLeader(out info))
                {
                    hasLeader = true;
                    GvspInfo.IsDecodingAsVersion2 = packet.IsExtendedId;
                }
            }
            GvspInfo.SetDecodingTypeParameter();
            UpdateGvspInfo(info.Width, info.Height, info.PixelFormat);

            while (true)
            {
                int length = socketRxRaw.Receive(singlePacket);
                if (GvspPacket.TryParse(singlePacket.AsSpan(0, length), out var packet) && packet.Format == GvspPacketFormat.Payload)
                {
                    GvspInfo.PacketLength = length;
                    GvspInfo.PayloadSize = length - packet.HeaderLength;
                    break;
                }
            }
            GvspInfo.FinalPacketID = (int)((GvspInfo.RawImageSize + GvspInfo.PayloadSize - 1) / GvspInfo.PayloadSize);
        }

        /// <summary>
        /// Receive loop of the first receive thread. Override it to build a fully custom receiver (legacy);
        /// then only one receive thread is used.
        /// </summary>
        protected virtual void Receiver()
        {
            ReceiveLoop();
        }

        /// <summary>
        /// Default receive loop: recv and hand the datagram to the assembler
        /// </summary>
        protected void ReceiveLoop()
        {
            var buffer = GC.AllocateUninitializedArray<byte>(65536, pinned: true);
            var socket = socketRxRaw;
            while (IsReceiving)
            {
                int length;
                try
                {
                    length = socket.Receive(buffer);
                }
                catch (SocketException ex) when (ex.SocketErrorCode == SocketError.TimedOut || ex.SocketErrorCode == SocketError.WouldBlock)
                {
                    if (IsReceiving && Interlocked.Exchange(ref noDataReported, 1) == 0)
                    {
                        Updates?.Invoke(UpdateType.ConnectionIssue, $"No stream data for {ReceiveTimeoutInMilliseconds} ms");
                    }
                    continue;
                }
                catch (SocketException ex) when (ex.SocketErrorCode == SocketError.ConnectionReset || ex.SocketErrorCode == SocketError.MessageSize)
                {
                    continue;
                }
                catch (Exception ex) when (ex is SocketException || ex is ObjectDisposedException)
                {
                    if (IsReceiving)
                    {
                        Updates?.Invoke(UpdateType.StreamStopped, ex.Message);
                    }
                    IsReceiving = false;
                    break;
                }
                noDataReported = 0;
                Assembler.Process(buffer.AsSpan(0, length));
            }
        }

        private static bool IsDerivedOverride(MethodInfo? method) => method != null && method.DeclaringType != typeof(StreamReceiverBase);

        private bool IsReceiverOverridden()
        {
            var method = GetType().GetMethod(nameof(Receiver), BindingFlags.Instance | BindingFlags.NonPublic);
            return IsDerivedOverride(method);
        }

        private void EnqueueFrame(GvspFrame frame)
        {
            var channel = deliveryChannel;
            if (channel == null || !channel.Writer.TryWrite(frame))
            {
                Assembler.Release(frame);
            }
        }

        private void DeliveryLoop()
        {
            var reader = deliveryChannel!.Reader;
            try
            {
                while (reader.WaitToReadAsync().AsTask().GetAwaiter().GetResult())
                {
                    while (reader.TryRead(out var frame))
                    {
                        try
                        {
                            ReportBlockGap(frame.BlockId);
                            UpdateGvspInfo(frame.Width, frame.Height, frame.PixelFormat);
                            GvspInfo.IsDecodingAsVersion2 = Assembler.IsExtendedId;
                            GvspInfo.PayloadSize = Assembler.PayloadSizePerPacket;
                            GvspInfo.FinalPacketID = frame.PacketCount;
                            OnFrameReceived(frame);
                        }
                        catch (Exception ex)
                        {
                            Updates?.Invoke(UpdateType.ConnectionIssue, $"Frame handler failed: {ex.Message}");
                        }
                        finally
                        {
                            Assembler.Release(frame);
                        }
                    }
                }
            }
            catch (ChannelClosedException)
            {
            }
            // Give back what is left
            while (reader.TryRead(out var frame))
            {
                Assembler.Release(frame);
            }
        }

        private void ReportBlockGap(ulong blockId)
        {
            var last = lastDeliveredBlockId;
            lastDeliveredBlockId = blockId;
            if (last == 0 || blockId <= last) return;
            ulong missed = blockId - last - 1;
            if (missed > 0 && missed < 10000)
            {
                Updates?.Invoke(UpdateType.FrameLoss, $"{missed} Image missed between {last}-{blockId}");
            }
        }

        private void UpdateGvspInfo(int width, int height, PixelFormat pixelFormat)
        {
            if (width <= 0 || height <= 0) return;
            GvspInfo.Width = width;
            GvspInfo.Height = height;
            GvspInfo.BytesPerPixel = PixelFormatInfo.BytesPerPixel(pixelFormat);
            GvspInfo.RawImageSize = (int)PixelFormatInfo.FrameSize(pixelFormat, width, height);
            GvspInfo.IsImageData = true;
        }

        private void Maintenance()
        {
            if (!IsReceiving) return;
            try
            {
                Assembler.Poll();
                if (FirewallPunchKeepAliveIntervalInSeconds > 0 &&
                    (Stopwatch.GetTimestamp() - lastFirewallPunchKeepAliveSent) / (double)Stopwatch.Frequency >= FirewallPunchKeepAliveIntervalInSeconds)
                {
                    SendFirewallPunch();
                }
            }
            catch (Exception)
            {
            }
        }

        private void SendFirewallPunch()
        {
            lastFirewallPunchKeepAliveSent = Stopwatch.GetTimestamp();
            if (CameraSourcePort > 0 && IPAddress.TryParse(CameraIP, out var cameraIp))
            {
                try
                {
                    socketRxRaw.SendTo(new byte[8], new IPEndPoint(cameraIp, CameraSourcePort));
                }
                catch (Exception)
                {
                }
            }
        }

        /// <summary>
        /// Sets up socket parameters
        /// </summary>
        private void SetupSocketRxRaw()
        {
            try
            {
                if (socketRxRaw != null)
                {
                    socketRxRaw.Close();
                    socketRxRaw.Dispose();
                }
                socketRxRaw = new Socket(AddressFamily.InterNetwork, SocketType.Dgram, ProtocolType.Udp);
                if (IsMulticast)
                {
                    socketRxRaw.SetSocketOption(SocketOptionLevel.Socket, SocketOptionName.ReuseAddress, true);
                }
                socketRxRaw.Bind(new IPEndPoint(IPAddress.Any, PortRx));
                socketRxRaw.ReceiveTimeout = ReceiveTimeoutInMilliseconds;
                ActualSocketBufferSize = SetLargestReceiveBuffer(socketRxRaw, SocketBufferSize);

                if (IsMulticast)
                {
                    var localIp = IPAddress.TryParse(RxIP, out var rx) ? rx : IPAddress.Any;
                    MulticastOption mcastOption = new(IPAddress.Parse(MulticastIP), localIp);
                    socketRxRaw.SetSocketOption(SocketOptionLevel.IP, SocketOptionName.AddMembership, mcastOption);
                }
                SendFirewallPunch();
            }
            catch (Exception ex)
            {
                Updates?.Invoke(UpdateType.ConnectionIssue, ex.Message);
            }
        }

        private static int SetLargestReceiveBuffer(Socket socket, int requested)
        {
            for (int size = requested; size >= 256 * 1024; size /= 2)
            {
                try
                {
                    socket.ReceiveBufferSize = size;
                    return socket.ReceiveBufferSize;
                }
                catch (SocketException)
                {
                }
            }
            return socket.ReceiveBufferSize;
        }
    }
}
