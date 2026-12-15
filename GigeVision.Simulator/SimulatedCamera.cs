using System.Buffers.Binary;
using System.Diagnostics;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Text;

namespace GigeVision.Simulator;

/// <summary>
/// Counters of a simulated camera
/// </summary>
public sealed class SimulatorStatistics
{
    public long CommandsReceived;
    public long CommandsIgnored;
    public long FramesSent;
    public long PacketsSent;
    public long PacketsDropped;
    public long ResendRequests;
    public long PacketsResent;
    public long PendingAcksSent;
}

/// <summary>
/// A software GigE Vision camera: GVCP server (discovery, registers, memory, control privilege, heartbeat,
/// pending ack, packet resend) and GVSP streamer (standard or extended ids) with a test pattern.
/// </summary>
public sealed class SimulatedCamera : IDisposable
{
    private const int BootstrapSize = 0x10000;
    private const int FeatureSize = 0x100;

    private readonly object sync = new();
    private readonly byte[] bootstrap = new byte[BootstrapSize];
    private readonly byte[] features = new byte[FeatureSize];
    private readonly Dictionary<ulong, byte[][]> history = new();
    private readonly Queue<ulong> historyOrder = new();
    private readonly Stopwatch clock = Stopwatch.StartNew();
    private readonly Random random = new();
    private byte[] xmlFile = Array.Empty<byte>();
    private UdpClient? gvcpSocket;
    private UdpClient? streamSocket;
    private Thread? gvcpThread;
    private Thread? streamThread;
    private volatile bool running;
    private volatile bool acquiring;
    private IPEndPoint? controller;
    private long controllerLastSeen;
    private ushort lastControllerRequestId;
    private byte[]? lastControllerAck;
    private ulong nextBlockId = 1;
    private long frameCounter;

    public SimulatedCamera(SimulatorOptions? options = null)
    {
        Options = options ?? new SimulatorOptions();
        InitializeRegisters();
    }

    /// <summary>Settings</summary>
    public SimulatorOptions Options { get; }

    /// <summary>Counters</summary>
    public SimulatorStatistics Statistics { get; } = new();

    /// <summary>GVCP end point once started</summary>
    public IPEndPoint? GvcpEndPoint { get; private set; }

    /// <summary>IP address to give to the library (the reported address)</summary>
    public string IpAddress => ReportedAddress.ToString();

    /// <summary>GVCP port once started</summary>
    public int GvcpPort => GvcpEndPoint?.Port ?? Options.GvcpPort;

    public bool IsRunning => running;

    public bool IsAcquiring => acquiring;

    /// <summary>Controlling application, null when free</summary>
    public IPEndPoint? Controller
    {
        get
        {
            lock (sync) return controller;
        }
    }

    /// <summary>Human readable log</summary>
    public event Action<string>? Log;

    /// <summary>Control, acquisition or stream settings changed</summary>
    public event EventHandler? StateChanged;

    /// <summary>A frame was sent (block id, frame buffer); the buffer is reused afterwards</summary>
    public event Action<ulong, byte[]>? FrameSent;

    private IPAddress ReportedAddress => Options.ReportedAddress ?? (IPAddress.Any.Equals(Options.BindAddress) ? FirstLanAddress() : Options.BindAddress);

    /// <summary>
    /// Opens the sockets and starts the GVCP and stream threads
    /// </summary>
    public void Start()
    {
        if (running) return;
        gvcpSocket = new UdpClient(new IPEndPoint(Options.BindAddress, Options.GvcpPort)) { EnableBroadcast = true };
        gvcpSocket.Client.ReceiveTimeout = 100;
        if (OperatingSystem.IsWindows())
        {
            // Ignore ICMP port unreachable (SIO_UDP_CONNRESET)
            gvcpSocket.Client.IOControl(-1744830452, new byte[] { 0 }, null);
        }
        GvcpEndPoint = (IPEndPoint)gvcpSocket.Client.LocalEndPoint!;
        streamSocket = new UdpClient(new IPEndPoint(Options.BindAddress, 0));
        streamSocket.Client.SendBufferSize = 8 * 1024 * 1024;
        lock (sync)
        {
            WriteU32(Bootstrap.Scsp0, (uint)((IPEndPoint)streamSocket.Client.LocalEndPoint!).Port);
            var ip = ReportedAddress.GetAddressBytes();
            WriteU32(Bootstrap.CurrentIp, BinaryPrimitives.ReadUInt32BigEndian(ip));
        }
        running = true;
        gvcpThread = new Thread(GvcpLoop) { IsBackground = true, Name = "Simulator GVCP" };
        streamThread = new Thread(StreamLoop) { IsBackground = true, Name = "Simulator GVSP" };
        gvcpThread.Start();
        streamThread.Start();
        Info($"Camera {Options.Model} listening on {GvcpEndPoint}, stream source port {ReadU32(Bootstrap.Scsp0)}");
        StateChanged?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>
    /// Stops everything
    /// </summary>
    public void Stop()
    {
        if (!running) return;
        running = false;
        acquiring = false;
        gvcpSocket?.Dispose();
        streamSocket?.Dispose();
        gvcpThread?.Join(1000);
        streamThread?.Join(1000);
        lock (sync)
        {
            controller = null;
            WriteU32(Bootstrap.Ccp, 0);
        }
        Info("Camera stopped");
        StateChanged?.Invoke(this, EventArgs.Empty);
    }

    public void Dispose() => Stop();

    /// <summary>Reads a 32 bit register as the device would answer it</summary>
    public uint ReadRegister(uint address)
    {
        lock (sync)
        {
            return ReadRegisterLocked(address, out _);
        }
    }

    /// <summary>Writes a register from the device side (GUI), without access checks</summary>
    public void SetRegister(uint address, uint value)
    {
        lock (sync)
        {
            WriteRegisterLocked(address, value, fromNetwork: false);
        }
        StateChanged?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>Frame rate (device side)</summary>
    public double FrameRate
    {
        get => BitConverter.Int32BitsToSingle((int)ReadRegister(Features.AcquisitionFrameRate));
        set => SetRegister(Features.AcquisitionFrameRate, (uint)BitConverter.SingleToInt32Bits((float)value));
    }

    /// <summary>Starts the acquisition from the device side (as if AcquisitionStart was written)</summary>
    public void StartAcquisitionLocal() => SetRegister(Features.AcquisitionStart, 1);

    /// <summary>Stops the acquisition from the device side</summary>
    public void StopAcquisitionLocal() => SetRegister(Features.AcquisitionStop, 1);

    /// <summary>Releases the control privilege (as if the heartbeat expired)</summary>
    public void ReleaseControl()
    {
        lock (sync)
        {
            ReleaseControlLocked("released by the device");
        }
        StateChanged?.Invoke(this, EventArgs.Empty);
    }

    private static IPAddress FirstLanAddress()
    {
        foreach (var nic in NetworkInterface.GetAllNetworkInterfaces())
        {
            if (nic.OperationalStatus != OperationalStatus.Up || nic.NetworkInterfaceType == NetworkInterfaceType.Loopback) continue;
            foreach (var address in nic.GetIPProperties().UnicastAddresses)
            {
                if (address.Address.AddressFamily == AddressFamily.InterNetwork)
                {
                    return address.Address;
                }
            }
        }
        return IPAddress.Loopback;
    }

    private void Info(string message) => Log?.Invoke($"{DateTime.Now:HH:mm:ss.fff} {message}");

    #region Registers

    private void InitializeRegisters()
    {
        var o = Options;
        WriteU32(Bootstrap.Version, (2u << 16) | 2u); // GigE Vision 2.2
        WriteU32(Bootstrap.DeviceMode, 0x80000001); // big endian, UTF-8
        WriteU32(Bootstrap.MacHigh, (uint)((o.MacAddress[0] << 8) | o.MacAddress[1]));
        WriteU32(Bootstrap.MacLow, BinaryPrimitives.ReadUInt32BigEndian(o.MacAddress.AsSpan(2)));
        WriteU32(Bootstrap.SupportedIpConfig, 0x00000007);
        WriteU32(Bootstrap.CurrentIpConfig, 0x00000006);
        WriteU32(Bootstrap.CurrentSubnet, 0xFF000000);
        WriteString(Bootstrap.ManufacturerName, o.Manufacturer, 32);
        WriteString(Bootstrap.ModelName, o.Model, 32);
        WriteString(Bootstrap.DeviceVersion, o.DeviceVersion, 32);
        WriteString(Bootstrap.ManufacturerInfo, o.ManufacturerInfo, 48);
        WriteString(Bootstrap.SerialNumber, o.SerialNumber, 16);
        WriteString(Bootstrap.UserDefinedName, o.UserDefinedName, 16);
        WriteU32(Bootstrap.NumberOfInterfaces, 1);
        WriteU32(Bootstrap.MessageChannelCount, 0);
        WriteU32(Bootstrap.StreamChannelCount, 1);
        WriteU32(Bootstrap.GvspCapability, 0x80000000); // SCSPx registers supported
        uint capability = Bootstrap.CapConcatenation | Bootstrap.CapWriteMem | Bootstrap.CapPendingAck | Bootstrap.CapExtendedStatus | Bootstrap.CapSerialNumber | Bootstrap.CapUserName;
        if (o.SupportPacketResend) capability |= Bootstrap.CapPacketResend;
        WriteU32(Bootstrap.GvcpCapability, capability);
        WriteU32(Bootstrap.HeartbeatTimeout, o.HeartbeatTimeoutMs);
        WriteU32(Bootstrap.TimestampFrequencyHigh, 0);
        WriteU32(Bootstrap.TimestampFrequencyLow, 1_000_000_000);
        WriteU32(Bootstrap.PendingTimeout, (uint)o.UserSetLoadDuration.TotalMilliseconds + 500);
        WriteU32(Bootstrap.Scps0, 1500);
        WriteU32(Bootstrap.Scc0, 0x80000000);

        WriteFeature(Features.SensorWidth, (uint)o.SensorWidth);
        WriteFeature(Features.SensorHeight, (uint)o.SensorHeight);
        WriteFeature(Features.WidthMax, (uint)o.SensorWidth);
        WriteFeature(Features.HeightMax, (uint)o.SensorHeight);
        WriteFeature(Features.Width, (uint)o.Width);
        WriteFeature(Features.Height, (uint)o.Height);
        WriteFeature(Features.PixelFormat, (uint)o.PixelFormat);
        WriteFeature(Features.AcquisitionFrameRate, (uint)BitConverter.SingleToInt32Bits((float)o.FrameRate));
        WriteFeature(Features.ExposureTime, (uint)BitConverter.SingleToInt32Bits(10000f));
        WriteFeature(Features.TestPattern, (uint)o.Pattern);
        WriteFeature(Features.Gain, 0);

        xmlFile = GenICamXml.BuildFile(o, out var fileName);
        var url = $"Local:{fileName};{Features.XmlFileAddress:X};{xmlFile.Length:X}?SchemaVersion=1.1.0";
        WriteString(Bootstrap.FirstUrl, url, 512);
        WriteString(Bootstrap.SecondUrl, url, 512);
    }

    private void WriteString(uint address, string text, int length)
    {
        var span = bootstrap.AsSpan((int)address, length);
        span.Clear();
        var bytes = Encoding.ASCII.GetBytes(text);
        bytes.AsSpan(0, Math.Min(bytes.Length, length - 1)).CopyTo(span);
    }

    private void WriteU32(uint address, uint value) => BinaryPrimitives.WriteUInt32BigEndian(bootstrap.AsSpan((int)address), value);

    private uint ReadU32(uint address) => BinaryPrimitives.ReadUInt32BigEndian(bootstrap.AsSpan((int)address));

    private void WriteFeature(uint address, uint value) => BinaryPrimitives.WriteUInt32BigEndian(features.AsSpan((int)(address - Features.Width)), value);

    private uint ReadFeature(uint address) => BinaryPrimitives.ReadUInt32BigEndian(features.AsSpan((int)(address - Features.Width)));

    private static bool IsFeature(uint address) => address >= Features.Width && address < Features.Width + FeatureSize;

    private ulong TimestampNs => (ulong)(clock.ElapsedTicks * (1_000_000_000.0 / Stopwatch.Frequency));

    private int CurrentPayloadSize()
    {
        return PatternGenerator.FrameSize((SimPixelFormat)ReadFeature(Features.PixelFormat), (int)ReadFeature(Features.Width), (int)ReadFeature(Features.Height));
    }

    private uint ReadRegisterLocked(uint address, out ushort status)
    {
        status = Gvcp.Success;
        if (address % 4 != 0)
        {
            status = Gvcp.BadAlignment;
            return 0;
        }
        if (address < BootstrapSize)
        {
            switch (address)
            {
                case Bootstrap.TimestampValueHigh:
                case Bootstrap.TimestampValueLow:
                    return ReadU32(address);
            }
            return ReadU32(address);
        }
        if (IsFeature(address))
        {
            switch (address)
            {
                case Features.AcquisitionStart:
                case Features.AcquisitionStop:
                case Features.UserSetLoad:
                    return 0;

                case Features.PayloadSize:
                    return (uint)CurrentPayloadSize();

                case Features.DeviceTemperature:
                    return (uint)(38 + (clock.Elapsed.TotalSeconds % 5));

                case Features.FrameCounter:
                    return (uint)Interlocked.Read(ref frameCounter);
            }
            return ReadFeature(address);
        }
        if (address >= Features.XmlFileAddress && address < Features.XmlFileAddress + xmlFile.Length + 4)
        {
            int offset = (int)(address - Features.XmlFileAddress);
            Span<byte> value = stackalloc byte[4];
            for (int i = 0; i < 4; i++)
            {
                value[i] = offset + i < xmlFile.Length ? xmlFile[offset + i] : (byte)0;
            }
            return BinaryPrimitives.ReadUInt32BigEndian(value);
        }
        status = Gvcp.InvalidAddress;
        return 0;
    }

    /// <summary>Returns a GVCP status</summary>
    private ushort WriteRegisterLocked(uint address, uint value, bool fromNetwork)
    {
        if (address % 4 != 0) return Gvcp.BadAlignment;
        bool tlLocked = ReadFeature(Features.TLParamsLocked) != 0;
        switch (address)
        {
            case Bootstrap.HeartbeatTimeout:
                WriteU32(address, Math.Max(500u, value));
                return Gvcp.Success;

            case Bootstrap.TimestampControl:
                if ((value & 1) != 0) clock.Restart();
                if ((value & 2) != 0)
                {
                    var ts = TimestampNs;
                    WriteU32(Bootstrap.TimestampValueHigh, (uint)(ts >> 32));
                    WriteU32(Bootstrap.TimestampValueLow, (uint)ts);
                }
                return Gvcp.Success;

            case Bootstrap.Scp0:
                WriteU32(address, value & 0xFFFF);
                StateChangedAsync();
                return Gvcp.Success;

            case Bootstrap.Scps0:
                {
                    uint size = value & 0xFFFF;
                    if (size < 576 || size > 16000)
                    {
                        return Gvcp.InvalidParameter;
                    }
                    // Like many cameras: packet size is a multiple of 4, flags are kept except the fire test packet bit
                    WriteU32(address, (value & 0x7FFF0000) | (size & ~3u));
                    return Gvcp.Success;
                }

            case Bootstrap.Scpd0:
            case Bootstrap.Scda0:
                WriteU32(address, value);
                StateChangedAsync();
                return Gvcp.Success;

            case Bootstrap.Ccp:
                // handled by the caller (needs the sender)
                return Gvcp.Success;

            case Bootstrap.CurrentIpConfig:
            case Bootstrap.PersistentIp:
            case Bootstrap.PersistentSubnet:
            case Bootstrap.PersistentGateway:
            case Bootstrap.GvcpConfiguration:
                WriteU32(address, value);
                return Gvcp.Success;
        }

        if (address < BootstrapSize)
        {
            return Gvcp.WriteProtect;
        }

        if (!IsFeature(address))
        {
            return Gvcp.InvalidAddress;
        }

        switch (address)
        {
            case Features.Width:
            case Features.Height:
            case Features.OffsetX:
            case Features.OffsetY:
            case Features.PixelFormat:
                if (acquiring || (fromNetwork && tlLocked))
                {
                    return Gvcp.AccessDenied;
                }
                return WriteGeometry(address, value);

            case Features.AcquisitionStart:
                if (value == 1 && !acquiring)
                {
                    acquiring = true;
                    Info("Acquisition started");
                    StateChangedAsync();
                }
                return Gvcp.Success;

            case Features.AcquisitionStop:
                if (value == 1 && acquiring)
                {
                    acquiring = false;
                    Info("Acquisition stopped");
                    StateChangedAsync();
                }
                return Gvcp.Success;

            case Features.TLParamsLocked:
            case Features.ReverseX:
            case Features.AcquisitionMode:
                WriteFeature(address, value & 1);
                return Gvcp.Success;

            case Features.TestPattern:
                if (value > (uint)TestPattern.Noise) return Gvcp.InvalidParameter;
                WriteFeature(address, value);
                StateChangedAsync();
                return Gvcp.Success;

            case Features.Gain:
                if (value > 48) return Gvcp.InvalidParameter;
                WriteFeature(address, value);
                return Gvcp.Success;

            case Features.AcquisitionFrameRate:
                {
                    float rate = BitConverter.Int32BitsToSingle((int)value);
                    if (!(rate >= 1 && rate <= 500)) return Gvcp.InvalidParameter;
                    WriteFeature(address, value);
                    return Gvcp.Success;
                }

            case Features.ExposureTime:
                {
                    float exposure = BitConverter.Int32BitsToSingle((int)value);
                    if (!(exposure >= 10 && exposure <= 1_000_000)) return Gvcp.InvalidParameter;
                    WriteFeature(address, value);
                    return Gvcp.Success;
                }

            case Features.UserSetLoad:
                // Slow command: handled by the caller (pending ack), then the defaults come back
                if (value == 1)
                {
                    WriteFeature(Features.Width, (uint)Options.Width);
                    WriteFeature(Features.Height, (uint)Options.Height);
                    WriteFeature(Features.OffsetX, 0);
                    WriteFeature(Features.OffsetY, 0);
                    WriteFeature(Features.Gain, 0);
                }
                return Gvcp.Success;
        }
        return Gvcp.WriteProtect;
    }

    private ushort WriteGeometry(uint address, uint value)
    {
        uint width = ReadFeature(Features.Width), height = ReadFeature(Features.Height);
        uint offsetX = ReadFeature(Features.OffsetX), offsetY = ReadFeature(Features.OffsetY);
        switch (address)
        {
            case Features.Width: width = value; break;
            case Features.Height: height = value; break;
            case Features.OffsetX: offsetX = value; break;
            case Features.OffsetY: offsetY = value; break;
            case Features.PixelFormat:
                if (!Enum.IsDefined(typeof(SimPixelFormat), value)) return Gvcp.InvalidParameter;
                WriteFeature(address, value);
                StateChangedAsync();
                return Gvcp.Success;
        }
        if (width < 16 || height < 16 || width % 4 != 0 || height % 2 != 0 || offsetX % 4 != 0 || offsetY % 2 != 0 ||
            width + offsetX > Options.SensorWidth || height + offsetY > Options.SensorHeight)
        {
            return Gvcp.InvalidParameter;
        }
        WriteFeature(address, value);
        StateChangedAsync();
        return Gvcp.Success;
    }

    private void StateChangedAsync() => ThreadPool.QueueUserWorkItem(_ => StateChanged?.Invoke(this, EventArgs.Empty));

    private bool ReadMemoryLocked(uint address, Span<byte> destination)
    {
        if (address + destination.Length <= BootstrapSize)
        {
            bootstrap.AsSpan((int)address, destination.Length).CopyTo(destination);
            return true;
        }
        if (IsFeature(address) && address + destination.Length <= Features.Width + FeatureSize)
        {
            for (int i = 0; i < destination.Length; i += 4)
            {
                BinaryPrimitives.WriteUInt32BigEndian(destination.Slice(i), ReadRegisterLocked(address + (uint)i, out _));
            }
            return true;
        }
        if (address >= Features.XmlFileAddress && address + destination.Length <= Features.XmlFileAddress + ((xmlFile.Length + 3) & ~3))
        {
            destination.Clear();
            int offset = (int)(address - Features.XmlFileAddress);
            int count = Math.Min(destination.Length, xmlFile.Length - offset);
            if (count > 0) xmlFile.AsSpan(offset, count).CopyTo(destination);
            return true;
        }
        return false;
    }

    private ushort WriteMemoryLocked(uint address, ReadOnlySpan<byte> data)
    {
        if (address >= Bootstrap.UserDefinedName && address + data.Length <= Bootstrap.UserDefinedName + 16)
        {
            data.CopyTo(bootstrap.AsSpan((int)address));
            return Gvcp.Success;
        }
        for (int i = 0; i < data.Length; i += 4)
        {
            var status = WriteRegisterLocked(address + (uint)i, BinaryPrimitives.ReadUInt32BigEndian(data.Slice(i)), true);
            if (status != Gvcp.Success) return status;
        }
        return Gvcp.Success;
    }

    #endregion Registers

    #region GVCP

    private void GvcpLoop()
    {
        var socket = gvcpSocket!;
        while (running)
        {
            CheckHeartbeat();
            UdpReceiveResult received;
            try
            {
                IPEndPoint? remote = null;
                var data = socket.Receive(ref remote);
                received = new UdpReceiveResult(data, remote!);
            }
            catch (SocketException ex) when (ex.SocketErrorCode == SocketError.TimedOut || ex.SocketErrorCode == SocketError.ConnectionReset)
            {
                continue;
            }
            catch (Exception)
            {
                break;
            }
            try
            {
                HandleCommand(received.Buffer, received.RemoteEndPoint);
            }
            catch (Exception ex)
            {
                Info($"GVCP handler error: {ex.Message}");
            }
        }
    }

    private void CheckHeartbeat()
    {
        bool changed = false;
        lock (sync)
        {
            if (controller != null)
            {
                long timeout = ReadU32(Bootstrap.HeartbeatTimeout);
                if (clock.ElapsedMilliseconds - controllerLastSeen > timeout)
                {
                    ReleaseControlLocked("heartbeat timeout");
                    changed = true;
                }
            }
        }
        if (changed) StateChanged?.Invoke(this, EventArgs.Empty);
    }

    private void ReleaseControlLocked(string reason)
    {
        if (controller == null) return;
        Info($"Control of {controller} released ({reason})");
        controller = null;
        lastControllerAck = null;
        WriteU32(Bootstrap.Ccp, 0);
        WriteU32(Bootstrap.PrimaryApplicationPort, 0);
        WriteU32(Bootstrap.PrimaryApplicationIp, 0);
        acquiring = false;
        WriteFeature(Features.TLParamsLocked, 0);
    }

    private void HandleCommand(byte[] packet, IPEndPoint sender)
    {
        if (packet.Length < 8 || packet[0] != Gvcp.Key)
        {
            return;
        }
        Interlocked.Increment(ref Statistics.CommandsReceived);
        if (Options.GvcpCommandLoss > 0 && random.NextDouble() < Options.GvcpCommandLoss)
        {
            Interlocked.Increment(ref Statistics.CommandsIgnored);
            return;
        }
        byte flags = packet[1];
        ushort command = BinaryPrimitives.ReadUInt16BigEndian(packet.AsSpan(2));
        ushort length = BinaryPrimitives.ReadUInt16BigEndian(packet.AsSpan(4));
        ushort requestId = BinaryPrimitives.ReadUInt16BigEndian(packet.AsSpan(6));
        var payload = packet.AsSpan(8, Math.Min(length, packet.Length - 8));
        bool ackRequired = (flags & 0x01) != 0;

        if (command == Gvcp.PacketResendCmd)
        {
            HandlePacketResend(payload, (flags & 0x10) != 0);
            return;
        }

        byte[]? ack;
        lock (sync)
        {
            bool isController = controller != null && controller.Equals(sender);
            if (isController)
            {
                controllerLastSeen = clock.ElapsedMilliseconds;
                if (requestId == lastControllerRequestId && lastControllerAck != null)
                {
                    // Retransmission of the last command: answer again without executing it twice
                    ack = lastControllerAck;
                    goto send;
                }
            }

            if (command == Gvcp.WriteRegCmd && IsSlowCommand(payload) && isController)
            {
                // Long command: tell the host to wait
                var pending = Ack(Gvcp.Success, Gvcp.PendingAck, requestId, 4);
                BinaryPrimitives.WriteUInt16BigEndian(pending.AsSpan(10), (ushort)Options.UserSetLoadDuration.TotalMilliseconds);
                Send(pending, sender);
                Interlocked.Increment(ref Statistics.PendingAcksSent);
                Monitor.Exit(sync);
                try
                {
                    Thread.Sleep(Options.UserSetLoadDuration);
                }
                finally
                {
                    Monitor.Enter(sync);
                }
            }

            ack = command switch
            {
                Gvcp.DiscoveryCmd => DiscoveryAck(requestId),
                Gvcp.ForceIpCmd => ForceIp(payload, requestId),
                Gvcp.ReadRegCmd => ReadRegisters(payload, requestId),
                Gvcp.WriteRegCmd => WriteRegisters(payload, requestId, sender, isController),
                Gvcp.ReadMemCmd => ReadMemory(payload, requestId),
                Gvcp.WriteMemCmd => WriteMemory(payload, requestId, isController),
                _ => Ack(Gvcp.NotImplemented, (ushort)(command + 1), requestId, 0),
            };
            if (ack != null && controller != null && controller.Equals(sender))
            {
                lastControllerRequestId = requestId;
                lastControllerAck = ack;
            }
        }
    send:
        if (ack == null || (!ackRequired && command != Gvcp.DiscoveryCmd))
        {
            return;
        }
        if (Options.GvcpStaleAckRate > 0 && random.NextDouble() < Options.GvcpStaleAckRate)
        {
            // An old acknowledge arriving late: a correct host must ignore it
            var stale = (byte[])ack.Clone();
            BinaryPrimitives.WriteUInt16BigEndian(stale.AsSpan(6), (ushort)(requestId - 1));
            Send(stale, sender);
        }
        Send(ack, sender);
    }

    private bool IsSlowCommand(ReadOnlySpan<byte> payload)
    {
        if (Options.UserSetLoadDuration <= Options.PendingAckThreshold) return false;
        for (int i = 0; i + 8 <= payload.Length; i += 8)
        {
            if (BinaryPrimitives.ReadUInt32BigEndian(payload.Slice(i)) == Features.UserSetLoad) return true;
        }
        return false;
    }

    private void Send(byte[] data, IPEndPoint target)
    {
        try
        {
            gvcpSocket?.Send(data, data.Length, target);
        }
        catch (Exception)
        {
        }
    }

    private static byte[] Ack(ushort status, ushort ackCommand, ushort ackId, int payloadLength)
    {
        var ack = new byte[8 + payloadLength];
        BinaryPrimitives.WriteUInt16BigEndian(ack, status);
        BinaryPrimitives.WriteUInt16BigEndian(ack.AsSpan(2), ackCommand);
        BinaryPrimitives.WriteUInt16BigEndian(ack.AsSpan(4), (ushort)payloadLength);
        BinaryPrimitives.WriteUInt16BigEndian(ack.AsSpan(6), ackId);
        return ack;
    }

    private byte[] DiscoveryAck(ushort requestId)
    {
        var ack = Ack(Gvcp.Success, Gvcp.DiscoveryAck, requestId, 248);
        var body = ack.AsSpan(8);
        BinaryPrimitives.WriteUInt16BigEndian(body, 2);
        BinaryPrimitives.WriteUInt16BigEndian(body.Slice(2), 2);
        BinaryPrimitives.WriteUInt32BigEndian(body.Slice(4), ReadU32(Bootstrap.DeviceMode));
        Options.MacAddress.AsSpan(0, 6).CopyTo(body.Slice(10));
        BinaryPrimitives.WriteUInt32BigEndian(body.Slice(16), ReadU32(Bootstrap.SupportedIpConfig));
        BinaryPrimitives.WriteUInt32BigEndian(body.Slice(20), ReadU32(Bootstrap.CurrentIpConfig));
        BinaryPrimitives.WriteUInt32BigEndian(body.Slice(36), ReadU32(Bootstrap.CurrentIp));
        BinaryPrimitives.WriteUInt32BigEndian(body.Slice(52), ReadU32(Bootstrap.CurrentSubnet));
        BinaryPrimitives.WriteUInt32BigEndian(body.Slice(68), ReadU32(Bootstrap.CurrentGateway));
        bootstrap.AsSpan((int)Bootstrap.ManufacturerName, 32).CopyTo(body.Slice(72));
        bootstrap.AsSpan((int)Bootstrap.ModelName, 32).CopyTo(body.Slice(104));
        bootstrap.AsSpan((int)Bootstrap.DeviceVersion, 32).CopyTo(body.Slice(136));
        bootstrap.AsSpan((int)Bootstrap.ManufacturerInfo, 48).CopyTo(body.Slice(168));
        bootstrap.AsSpan((int)Bootstrap.SerialNumber, 16).CopyTo(body.Slice(216));
        bootstrap.AsSpan((int)Bootstrap.UserDefinedName, 16).CopyTo(body.Slice(232));
        return ack;
    }

    private byte[]? ForceIp(ReadOnlySpan<byte> payload, ushort requestId)
    {
        if (payload.Length < 56) return Ack(Gvcp.InvalidParameter, Gvcp.ForceIpAck, requestId, 0);
        if (!payload.Slice(2, 6).SequenceEqual(Options.MacAddress)) return null;
        WriteU32(Bootstrap.CurrentIp, BinaryPrimitives.ReadUInt32BigEndian(payload.Slice(20)));
        WriteU32(Bootstrap.CurrentSubnet, BinaryPrimitives.ReadUInt32BigEndian(payload.Slice(36)));
        WriteU32(Bootstrap.CurrentGateway, BinaryPrimitives.ReadUInt32BigEndian(payload.Slice(52)));
        Info("FORCEIP received (the simulator keeps its socket address)");
        return Ack(Gvcp.Success, Gvcp.ForceIpAck, requestId, 0);
    }

    private byte[] ReadRegisters(ReadOnlySpan<byte> payload, ushort requestId)
    {
        int count = payload.Length / 4;
        if (count == 0 || count > 135)
        {
            return Ack(Gvcp.InvalidParameter, Gvcp.ReadRegAck, requestId, 0);
        }
        var ack = Ack(Gvcp.Success, Gvcp.ReadRegAck, requestId, count * 4);
        for (int i = 0; i < count; i++)
        {
            uint address = BinaryPrimitives.ReadUInt32BigEndian(payload.Slice(i * 4));
            uint value = ReadRegisterLocked(address, out var status);
            if (status != Gvcp.Success)
            {
                // Values read so far are returned with the error status
                var error = Ack(status, Gvcp.ReadRegAck, requestId, i * 4);
                ack.AsSpan(8, i * 4).CopyTo(error.AsSpan(8));
                return error;
            }
            BinaryPrimitives.WriteUInt32BigEndian(ack.AsSpan(8 + (i * 4)), value);
        }
        return ack;
    }

    private byte[] WriteRegisters(ReadOnlySpan<byte> payload, ushort requestId, IPEndPoint sender, bool isController)
    {
        int count = payload.Length / 8;
        if (count == 0 || count > 67)
        {
            return Ack(Gvcp.InvalidParameter, Gvcp.WriteRegAck, requestId, 4);
        }
        ushort written = 0;
        ushort status = Gvcp.Success;
        for (int i = 0; i < count; i++)
        {
            uint address = BinaryPrimitives.ReadUInt32BigEndian(payload.Slice(i * 8));
            uint value = BinaryPrimitives.ReadUInt32BigEndian(payload.Slice((i * 8) + 4));
            if (address == Bootstrap.Ccp)
            {
                status = WriteCcp(value, sender, isController);
                if (status == Gvcp.Success && controller != null && controller.Equals(sender))
                {
                    isController = true;
                    controllerLastSeen = clock.ElapsedMilliseconds;
                }
                else if (status == Gvcp.Success)
                {
                    isController = false;
                }
            }
            else if (!isController)
            {
                status = Gvcp.AccessDenied;
            }
            else
            {
                status = WriteRegisterLocked(address, value, fromNetwork: true);
            }
            if (status != Gvcp.Success) break;
            written++;
        }
        var ack = Ack(status, Gvcp.WriteRegAck, requestId, 4);
        BinaryPrimitives.WriteUInt16BigEndian(ack.AsSpan(10), written);
        return ack;
    }

    private ushort WriteCcp(uint value, IPEndPoint sender, bool isController)
    {
        bool wantsControl = (value & 0x3) != 0;
        if (controller != null && !isController)
        {
            return Gvcp.AccessDenied;
        }
        if (wantsControl)
        {
            if (controller == null)
            {
                controller = sender;
                controllerLastSeen = clock.ElapsedMilliseconds;
                Info($"Control taken by {sender}");
                StateChangedAsync();
            }
            WriteU32(Bootstrap.Ccp, value & 0x3);
            WriteU32(Bootstrap.PrimaryApplicationPort, (uint)sender.Port);
            WriteU32(Bootstrap.PrimaryApplicationIp, BinaryPrimitives.ReadUInt32BigEndian(sender.Address.MapToIPv4().GetAddressBytes()));
        }
        else
        {
            ReleaseControlLocked("released by the application");
            StateChangedAsync();
        }
        return Gvcp.Success;
    }

    private byte[] ReadMemory(ReadOnlySpan<byte> payload, ushort requestId)
    {
        if (payload.Length < 8) return Ack(Gvcp.InvalidParameter, Gvcp.ReadMemAck, requestId, 0);
        uint address = BinaryPrimitives.ReadUInt32BigEndian(payload);
        ushort count = BinaryPrimitives.ReadUInt16BigEndian(payload.Slice(6));
        if (address % 4 != 0) return Ack(Gvcp.BadAlignment, Gvcp.ReadMemAck, requestId, 0);
        if (count == 0 || count % 4 != 0 || count > 536) return Ack(Gvcp.InvalidParameter, Gvcp.ReadMemAck, requestId, 0);
        var ack = Ack(Gvcp.Success, Gvcp.ReadMemAck, requestId, 4 + count);
        BinaryPrimitives.WriteUInt32BigEndian(ack.AsSpan(8), address);
        if (!ReadMemoryLocked(address, ack.AsSpan(12, count)))
        {
            return Ack(Gvcp.InvalidAddress, Gvcp.ReadMemAck, requestId, 0);
        }
        return ack;
    }

    private byte[] WriteMemory(ReadOnlySpan<byte> payload, ushort requestId, bool isController)
    {
        var ack = Ack(Gvcp.Success, Gvcp.WriteMemAck, requestId, 4);
        if (payload.Length < 8 || (payload.Length - 4) % 4 != 0)
        {
            BinaryPrimitives.WriteUInt16BigEndian(ack, Gvcp.InvalidParameter);
            return ack;
        }
        if (!isController)
        {
            BinaryPrimitives.WriteUInt16BigEndian(ack, Gvcp.AccessDenied);
            return ack;
        }
        uint address = BinaryPrimitives.ReadUInt32BigEndian(payload);
        var status = WriteMemoryLocked(address, payload.Slice(4));
        BinaryPrimitives.WriteUInt16BigEndian(ack, status);
        BinaryPrimitives.WriteUInt16BigEndian(ack.AsSpan(10), status == Gvcp.Success ? (ushort)(payload.Length - 4) : (ushort)0);
        return ack;
    }

    #endregion GVCP

    #region GVSP

    private void HandlePacketResend(ReadOnlySpan<byte> payload, bool extended)
    {
        if (!Options.SupportPacketResend || payload.Length < 12) return;
        Interlocked.Increment(ref Statistics.ResendRequests);
        ulong blockId;
        uint first, last;
        if (extended && payload.Length >= 20)
        {
            first = BinaryPrimitives.ReadUInt32BigEndian(payload.Slice(4));
            last = BinaryPrimitives.ReadUInt32BigEndian(payload.Slice(8));
            blockId = BinaryPrimitives.ReadUInt64BigEndian(payload.Slice(12));
        }
        else
        {
            blockId = BinaryPrimitives.ReadUInt16BigEndian(payload.Slice(2));
            first = BinaryPrimitives.ReadUInt32BigEndian(payload.Slice(4)) & 0xFFFFFF;
            last = BinaryPrimitives.ReadUInt32BigEndian(payload.Slice(8)) & 0xFFFFFF;
        }

        byte[][]? packets;
        IPEndPoint? target;
        lock (sync)
        {
            history.TryGetValue(blockId, out packets);
            target = StreamTarget();
        }
        if (target == null) return;
        if (last < first || last - first > 100000) return;
        for (uint id = first; id <= last; id++)
        {
            if (packets != null && id < packets.Length)
            {
                var copy = (byte[])packets[id].Clone();
                BinaryPrimitives.WriteUInt16BigEndian(copy, Gvcp.PacketResend);
                SendStream(copy, target);
                Interlocked.Increment(ref Statistics.PacketsResent);
            }
            else
            {
                // Not in memory any more: send an empty packet with the error status
                var error = new byte[extended ? 20 : 8];
                WriteGvspHeader(error, Gvcp.PacketUnavailable, blockId, 3, id, extended);
                SendStream(error, target);
            }
        }
    }

    private IPEndPoint? StreamTarget()
    {
        uint destination = ReadU32(Bootstrap.Scda0);
        uint port = ReadU32(Bootstrap.Scp0) & 0xFFFF;
        if (destination == 0 || port == 0) return null;
        var bytes = new byte[4];
        BinaryPrimitives.WriteUInt32BigEndian(bytes, destination);
        return new IPEndPoint(new IPAddress(bytes), (int)port);
    }

    private void StreamLoop()
    {
        long nextFrameTicks = 0;
        byte[] image = Array.Empty<byte>();
        while (running)
        {
            IPEndPoint? target;
            SimPixelFormat format;
            int width, height, offsetX, offsetY, packetSize;
            double frameRate;
            TestPattern pattern;
            bool reverseX, extended;
            uint packetDelayNs;
            lock (sync)
            {
                target = acquiring ? StreamTarget() : null;
                format = (SimPixelFormat)ReadFeature(Features.PixelFormat);
                width = (int)ReadFeature(Features.Width);
                height = (int)ReadFeature(Features.Height);
                offsetX = (int)ReadFeature(Features.OffsetX);
                offsetY = (int)ReadFeature(Features.OffsetY);
                frameRate = BitConverter.Int32BitsToSingle((int)ReadFeature(Features.AcquisitionFrameRate));
                pattern = (TestPattern)ReadFeature(Features.TestPattern);
                reverseX = ReadFeature(Features.ReverseX) != 0;
                packetSize = (int)(ReadU32(Bootstrap.Scps0) & 0xFFFF);
                packetDelayNs = ReadU32(Bootstrap.Scpd0);
                extended = Options.ExtendedIds;
            }
            if (target == null)
            {
                nextFrameTicks = 0;
                Thread.Sleep(5);
                continue;
            }

            long now = clock.ElapsedTicks;
            if (nextFrameTicks == 0) nextFrameTicks = now;
            if (now < nextFrameTicks)
            {
                var wait = TimeSpan.FromTicks((long)((nextFrameTicks - now) * (TimeSpan.TicksPerSecond / (double)Stopwatch.Frequency)));
                if (wait > TimeSpan.FromMilliseconds(2))
                {
                    Thread.Sleep(wait - TimeSpan.FromMilliseconds(1));
                }
                else
                {
                    Thread.SpinWait(50);
                }
                continue;
            }
            nextFrameTicks += (long)(Stopwatch.Frequency / Math.Max(1, frameRate));
            if (clock.ElapsedTicks - nextFrameTicks > Stopwatch.Frequency)
            {
                nextFrameTicks = clock.ElapsedTicks; // do not try to catch up after a long pause
            }

            int size = PatternGenerator.FrameSize(format, width, height);
            if (image.Length != size) image = new byte[size];
            long frameNumber = Interlocked.Increment(ref frameCounter) - 1;
            PatternGenerator.Draw(image, format, width, height, pattern, frameNumber, offsetX, offsetY, reverseX);
            ulong blockId = NextBlockId(extended);
            var packets = Packetize(image, blockId, format, width, height, offsetX, offsetY, packetSize, extended);
            lock (sync)
            {
                history[blockId] = packets;
                historyOrder.Enqueue(blockId);
                while (historyOrder.Count > Math.Max(1, Options.ResendHistoryFrames))
                {
                    history.Remove(historyOrder.Dequeue());
                }
            }
            for (int i = 0; i < packets.Length && running; i++)
            {
                bool isData = i > 0 && i < packets.Length - 1;
                if (Options.StreamPacketLoss > 0 && (isData || Options.DropLeaderAndTrailer) && random.NextDouble() < Options.StreamPacketLoss)
                {
                    Interlocked.Increment(ref Statistics.PacketsDropped);
                    continue;
                }
                SendStream(packets[i], target);
                if (packetDelayNs > 0)
                {
                    var until = clock.ElapsedTicks + (long)(packetDelayNs * (Stopwatch.Frequency / 1e9));
                    while (clock.ElapsedTicks < until) Thread.SpinWait(10);
                }
            }
            Interlocked.Increment(ref Statistics.FramesSent);
            FrameSent?.Invoke(blockId, image);
        }
    }

    private ulong NextBlockId(bool extended)
    {
        ulong id = nextBlockId++;
        if (!extended && nextBlockId > 0xFFFF)
        {
            nextBlockId = 1; // 16 bit block ids wrap and skip 0
        }
        return id;
    }

    private void SendStream(byte[] packet, IPEndPoint target)
    {
        try
        {
            streamSocket?.Send(packet, packet.Length, target);
            Interlocked.Increment(ref Statistics.PacketsSent);
        }
        catch (SocketException ex) when (ex.SocketErrorCode == SocketError.NoBufferSpaceAvailable)
        {
            Thread.Sleep(1);
            try
            {
                streamSocket?.Send(packet, packet.Length, target);
            }
            catch (Exception)
            {
            }
        }
        catch (Exception)
        {
        }
    }

    /// <summary>
    /// Builds leader, payload packets and trailer of one frame
    /// </summary>
    public static byte[][] Packetize(ReadOnlySpan<byte> image, ulong blockId, SimPixelFormat format, int width, int height, int offsetX, int offsetY, int packetSize, bool extended, ulong timestamp = 0)
    {
        int header = extended ? 20 : 8;
        int payloadSize = Math.Max(4, packetSize - 20 - 8 - header);
        int dataPackets = (image.Length + payloadSize - 1) / payloadSize;
        var packets = new byte[dataPackets + 2][];

        var leader = new byte[header + 36];
        WriteGvspHeader(leader, Gvcp.Success, blockId, 1, 0, extended);
        var body = leader.AsSpan(header);
        BinaryPrimitives.WriteUInt16BigEndian(body.Slice(2), 0x0001);
        BinaryPrimitives.WriteUInt64BigEndian(body.Slice(4), timestamp == 0 ? (ulong)Stopwatch.GetTimestamp() : timestamp);
        BinaryPrimitives.WriteUInt32BigEndian(body.Slice(12), (uint)format);
        BinaryPrimitives.WriteUInt32BigEndian(body.Slice(16), (uint)width);
        BinaryPrimitives.WriteUInt32BigEndian(body.Slice(20), (uint)height);
        BinaryPrimitives.WriteUInt32BigEndian(body.Slice(24), (uint)offsetX);
        BinaryPrimitives.WriteUInt32BigEndian(body.Slice(28), (uint)offsetY);
        packets[0] = leader;

        for (int i = 0; i < dataPackets; i++)
        {
            int offset = i * payloadSize;
            int length = Math.Min(payloadSize, image.Length - offset);
            var packet = new byte[header + length];
            WriteGvspHeader(packet, Gvcp.Success, blockId, 3, (uint)(i + 1), extended);
            image.Slice(offset, length).CopyTo(packet.AsSpan(header));
            packets[i + 1] = packet;
        }

        var trailer = new byte[header + 8];
        WriteGvspHeader(trailer, Gvcp.Success, blockId, 2, (uint)(dataPackets + 1), extended);
        BinaryPrimitives.WriteUInt16BigEndian(trailer.AsSpan(header + 2), 0x0001);
        BinaryPrimitives.WriteUInt32BigEndian(trailer.AsSpan(header + 4), (uint)height);
        packets[^1] = trailer;
        return packets;
    }

    /// <summary>
    /// Writes a GVSP header (standard: 8 bytes, extended: 20 bytes)
    /// </summary>
    public static void WriteGvspHeader(Span<byte> packet, ushort status, ulong blockId, byte format, uint packetId, bool extended)
    {
        BinaryPrimitives.WriteUInt16BigEndian(packet, status);
        if (extended)
        {
            BinaryPrimitives.WriteUInt16BigEndian(packet.Slice(2), 0);
            packet[4] = (byte)(0x80 | format);
            packet[5] = packet[6] = packet[7] = 0;
            BinaryPrimitives.WriteUInt64BigEndian(packet.Slice(8), blockId);
            BinaryPrimitives.WriteUInt32BigEndian(packet.Slice(16), packetId);
        }
        else
        {
            BinaryPrimitives.WriteUInt16BigEndian(packet.Slice(2), (ushort)blockId);
            packet[4] = format;
            packet[5] = (byte)(packetId >> 16);
            packet[6] = (byte)(packetId >> 8);
            packet[7] = (byte)packetId;
        }
    }

    #endregion GVSP
}
