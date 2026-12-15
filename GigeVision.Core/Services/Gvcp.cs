using GenICam;
using GigeVision.Core.Enums;
using GigeVision.Core.Exceptions;
using GigeVision.Core.Interfaces;
using GigeVision.Core.Models;
using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.Sockets;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Xml;
using Converter = GigeVision.Core.Models.Converter;

namespace GigeVision.Core.Services
{
    /// <summary>
    /// GigE Vision Control Protocol (GVCP) client.
    /// <para>
    /// All traffic to <see cref="CameraIp"/> goes through one control channel (one UDP socket) so the device
    /// always sees the same source port, which is what identifies the controlling application.
    /// Commands are serialized, acknowledges are matched by request id, lost packets are retried
    /// and PENDING_ACK is honoured.
    /// </para>
    /// </summary>
    public class Gvcp : IGvcp, IDisposable
    {
        private const uint CcpControlAccess = 0x2;
        private static readonly HttpClient httpClient = new() { Timeout = TimeSpan.FromSeconds(10) };

        private readonly object channelLock = new();
        private string cameraIP = "";
        private GvcpChannel? controlChannel;
        private CancellationTokenSource? heartbeatCts;
        private Task? heartbeatTask;
        private bool isInControl;
        private int portGvcp = 3956;
        private XmlHelper? xmlHelper;
        private string? xmlLoadedForIp;

        /// <summary>
        /// Gvcp constructor, initializes camera IP
        /// </summary>
        public Gvcp(string ip) : this()
        {
            CameraIp = ip;
        }

        /// <summary>
        /// Gvcp constructor, initializes camera IP and socket timeout
        /// </summary>
        public Gvcp(string ip, int socketReadTimeoutInMilliseconds) : this()
        {
            ReceiveTimeoutInMilliseconds = socketReadTimeoutInMilliseconds;
            CameraIp = ip;
        }

        /// <summary>
        /// Default GVCP constructor
        /// </summary>
        public Gvcp()
        {
            ReceiveTimeoutInMilliseconds = 1000;
        }

        /// <summary>
        /// Time to wait for one acknowledge in milliseconds (each command is retried <see cref="CommandRetries"/> times)
        /// </summary>
        public int ReceiveTimeoutInMilliseconds { get; set; }

        /// <summary>
        /// How many times a command is sent again when no acknowledge arrives
        /// </summary>
        public int CommandRetries { get; set; } = 2;

        /// <summary>
        /// Heartbeat timeout written to the device when control is taken with keep alive
        /// </summary>
        public int HeartbeatTimeoutInMilliseconds { get; set; } = 5000;

        /// <summary>
        /// Camera IP, whenever changed, library reconnects
        /// </summary>
        public string CameraIp
        {
            get => cameraIP;
            set
            {
                if (ValidateIp(value) && value != cameraIP)
                {
                    cameraIP = value;
                    Reconnect();
                    CameraIpChanged?.Invoke(this, EventArgs.Empty);
                }
            }
        }

        /// <summary>
        /// Event fired whenever camera IP changed
        /// </summary>
        public EventHandler CameraIpChanged { get; set; } = null!;

        /// <summary>
        /// Raised when the heartbeat finds that the device released control (heartbeat timeout, other application...)
        /// </summary>
        public EventHandler? ControlLost { get; set; }

        public List<ICategory> CategoryDictionary { get; private set; } = null!;

        /// <summary>
        /// Control socket (null until <see cref="CameraIp"/> is set)
        /// </summary>
        public UdpClient ControlSocket => controlChannel?.Client!;

        /// <summary>
        /// Fired every second while the heartbeat is running (keep alive)
        /// </summary>
        public EventHandler ElapsedOneSecond { get; set; } = null!;

        /// <summary>
        /// True while the heartbeat keeps the control. Set false to stop it.
        /// </summary>
        public bool IsKeepingAlive
        {
            get => heartbeatTask != null && !heartbeatTask.IsCompleted;
            set
            {
                if (!value)
                {
                    StopHeartbeat();
                }
            }
        }

        /// <summary>
        /// True when this application holds the control privilege
        /// </summary>
        public bool IsInControl => isInControl;

        public bool IsLoadingXml { get; private set; }

        public bool IsXmlFileLoaded { get; private set; }

        /// <summary>
        /// Local port of the control socket
        /// </summary>
        public int PortControl => (controlChannel?.Client.Client.LocalEndPoint as IPEndPoint)?.Port ?? 0;

        /// <summary>
        /// GVCP port of the device (3956 by the standard). Change it only for simulators or NAT setups.
        /// </summary>
        public int PortGvcp
        {
            get => portGvcp;
            set
            {
                if (portGvcp != value)
                {
                    portGvcp = value;
                    if (!string.IsNullOrEmpty(cameraIP))
                    {
                        Reconnect();
                    }
                }
            }
        }

        public Dictionary<string, (IPValue, IRegister)> RegistersDictionary { get; set; } = null!;

        /// <summary>
        /// GVCP capabilities of the current device (read on demand, see <see cref="ReadCapabilitiesAsync"/>)
        /// </summary>
        public GvcpCapability Capabilities { get; private set; }

        #region Status Commands

        /// <summary>
        /// Check camera status
        /// </summary>
        public async Task<CameraStatus> CheckCameraStatusAsync(string ip)
        {
            if (!ValidateIp(ip))
            {
                return CameraStatus.UnAvailable;
            }
            var reply = await ReadRegisterAsync(ip, GvcpRegister.GevCCP).ConfigureAwait(false);
            if (!reply.IsSuccess)
            {
                return CameraStatus.UnAvailable;
            }
            if ((reply.RegisterValue & 0x3) == 0)
            {
                return CameraStatus.Available;
            }
            return ip == cameraIP && isInControl ? CameraStatus.InControl : CameraStatus.UnAvailable;
        }

        /// <summary>
        /// Check camera status
        /// </summary>
        public async Task<CameraStatus> CheckCameraStatusAsync()
        {
            return await CheckCameraStatusAsync(CameraIp).ConfigureAwait(false);
        }

        /// <summary>
        /// Reads the GVCP capability register of the current camera
        /// </summary>
        public async Task<GvcpCapability> ReadCapabilitiesAsync()
        {
            var reply = await ReadRegisterAsync(GvcpRegister.GvcpCapability).ConfigureAwait(false);
            Capabilities = reply.IsSuccess ? (GvcpCapability)reply.RegisterValue : GvcpCapability.None;
            return Capabilities;
        }

        /// <summary>
        /// Forces the IP of camera to be changed to the given IP (gateway 0.0.0.0)
        /// </summary>
        public Task<bool> ForceIPAsync(byte[] macAddress, string iPToSet, string netmask)
        {
            return ForceIPAsync(macAddress, iPToSet, netmask, "0.0.0.0");
        }

        /// <summary>
        /// Forces the IP of camera to be changed to the given IP
        /// </summary>
        public async Task<bool> ForceIPAsync(byte[] macAddress, string iPToSet, string netmask, string gateway, string networkIP = "")
        {
            var command = GvcpCommand.ForceIp(macAddress, Converter.IpToNumber(iPToSet), Converter.IpToNumber(netmask), Converter.IpToNumber(gateway));
            bool status = false;
            await SendBroadCastPacket(command.CommandBytes, (endPoint, data) =>
            {
                if (data.Length >= 8 && data[0] == 0 && data[1] == 0 && data[3] == (byte)GvcpCommandType.ForceIpAck)
                {
                    status = true;
                }
            }, networkIP).ConfigureAwait(false);
            return status;
        }

        /// <summary>
        /// Forces the IP to the camera
        /// </summary>
        public async Task<bool> ForceIPAsync(string macAddress, string iPToSet, string netmask)
        {
            return await ForceIPAsync(Converter.HexStringToByteArray(macAddress), iPToSet, netmask).ConfigureAwait(false);
        }

        /// <summary>
        /// It will get all the devices from the network and then fires the event for updated list
        /// </summary>
        public async void GetAllGigeDevicesInNetworkAsnyc(Action<List<CameraInformation>> listUpdated, string networkIP = "")
        {
            var list = await GetAllGigeDevicesInNetworkAsnyc(networkIP).ConfigureAwait(false);
            listUpdated?.Invoke(list);
        }

        /// <summary>
        /// Broadcast discovery on all interfaces (or on <paramref name="networkIP"/> only) and returns the camera list
        /// </summary>
        public async Task<List<CameraInformation>> GetAllGigeDevicesInNetworkAsnyc(string networkIP = "")
        {
            var cameras = new List<CameraInformation>();
            var discovery = GvcpCommand.Discovery();
            await SendBroadCastPacket(discovery.CommandBytes, (localEndPoint, data, remote) =>
            {
                var camera = TryDecodeDiscoveryPacket(data);
                if (camera == null) return;
                camera.NetworkIP = localEndPoint.Address.ToString();
                camera.Port = remote.Port;
                lock (cameras)
                {
                    if (!cameras.Any(x => x.MAC == camera.MAC && x.IP == camera.IP))
                    {
                        cameras.Add(camera);
                    }
                }
            }, networkIP).ConfigureAwait(false);
            return cameras;
        }

        /// <summary>
        /// Unicast discovery of one device. Works across routers and on loopback where broadcast does not.
        /// </summary>
        public async Task<CameraInformation?> DiscoverAsync(string ip, int port = 3956, int timeoutInMilliseconds = 500)
        {
            using var channel = new GvcpChannel(IPAddress.Parse(ip), port) { TimeoutMilliseconds = timeoutInMilliseconds, Retries = 1 };
            var reply = await channel.TransactAsync(GvcpCommand.Discovery()).ConfigureAwait(false);
            if (!reply.IsSuccess || reply.Reply.Count < 256)
            {
                return null;
            }
            var camera = TryDecodeDiscoveryPacket(reply.Reply.ToArray());
            if (camera != null)
            {
                camera.Port = port;
                camera.NetworkIP = (channel.Client.Client.LocalEndPoint as IPEndPoint)?.Address.ToString() ?? string.Empty;
            }
            return camera;
        }

        public async Task<(IPValue pValue, IRegister register)> GetRegister(string name)
        {
            (IPValue pValue, IRegister register) tuple = new(null!, null!);
            var category = await GetRegisterCategory(name).ConfigureAwait(false);
            if (category == null)
            {
                return tuple;
            }

            if (category.PValue is IPValue pValue)
            {
                tuple.pValue = pValue;
            }

            if (category.PValue is IRegister register)
            {
                tuple.register = register;
            }

            return tuple;
        }

        public async Task<ICategory> GetRegisterCategory(string name)
        {
            if (xmlHelper == null && ValidateIp(cameraIP))
            {
                await ReadXmlFileAsync(cameraIP).ConfigureAwait(false);
            }
            if (xmlHelper == null)
            {
                return null!;
            }
            return await xmlHelper.GetRegisterByName(name).ConfigureAwait(false);
        }

        /// <summary>
        /// Leaves the control if in control
        /// </summary>
        /// <returns>True if the control is released</returns>
        public async Task<bool> LeaveControl()
        {
            StopHeartbeat();
            if (heartbeatTask != null)
            {
                try
                {
                    await heartbeatTask.ConfigureAwait(false);
                }
                catch
                {
                }
                heartbeatTask = null;
            }
            if (!isInControl || controlChannel == null)
            {
                isInControl = false;
                return true;
            }
            var reply = await controlChannel.TransactAsync(GvcpCommand.WriteRegisters(new[] { (uint)GvcpRegister.GevCCP }, new[] { 0u })).ConfigureAwait(false);
            isInControl = false;
            return reply.IsSuccess || reply.Status == GvcpStatus.GEV_STATUS_TIMEOUT;
        }

        /// <summary>
        /// Reads all register of camera
        /// </summary>
        public async Task ReadAllRegisterAddressFromCameraAsync(string cameraIp)
        {
            try
            {
                IsLoadingXml = true;
                if (!ValidateIp(cameraIp)) throw new InvalidIpException();
                await LoadXmlAsync(cameraIp, force: true, readAllCategories: true).ConfigureAwait(false);
                if (CategoryDictionary?.Count > 0)
                {
                    RegistersDictionary = new Dictionary<string, (IPValue, IRegister)>();
                    await ReadAllRegisters(CategoryDictionary).ConfigureAwait(false);
                }
            }
            finally
            {
                IsLoadingXml = false;
            }
        }

        /// <summary>
        /// Reads all register of camera
        /// </summary>
        public async Task ReadAllRegisterAddressFromCameraAsync()
        {
            await ReadAllRegisterAddressFromCameraAsync(CameraIp).ConfigureAwait(false);
        }

        public async Task ReadAllRegisterAddressFromCameraAsync(IGvcp gvcp)
        {
            await ReadAllRegisterAddressFromCameraAsync(gvcp.CameraIp).ConfigureAwait(false);
        }

        /// <summary>
        /// Reads device memory. Large reads are split in 512 byte READMEM commands. The count does not need to be a multiple of 4.
        /// </summary>
        public async Task<GvcpReply> ReadMemoryAsync(string ip, uint address, int count)
        {
            if (!ValidateIp(ip))
            {
                return new GvcpReply() { Error = "IP is not valid", Status = GvcpStatus.GEV_STATUS_INVALID_PARAMETER };
            }
            var data = new byte[count];
            GvcpReply lastReply = new();
            int offset = 0;
            await UseChannelAsync(ip, async channel =>
            {
                while (offset < count)
                {
                    int chunk = Math.Min(GvcpCommand.MaxMemoryChunk, count - offset);
                    lastReply = await channel.TransactAsync(GvcpCommand.ReadMemory(address + (uint)offset, (ushort)chunk)).ConfigureAwait(false);
                    if (!lastReply.IsSuccess || lastReply.MemoryValue == null)
                    {
                        return;
                    }
                    int copy = Math.Min(chunk, lastReply.MemoryValue.Length);
                    Array.Copy(lastReply.MemoryValue, 0, data, offset, copy);
                    if (copy < chunk)
                    {
                        lastReply.Status = GvcpStatus.GEV_STATUS_INVALID_ADDRESS;
                        lastReply.Error = "Short READMEM acknowledge";
                        return;
                    }
                    offset += chunk;
                }
            }).ConfigureAwait(false);
            if (lastReply.IsSuccess)
            {
                lastReply.MemoryValue = data;
                if (count >= 4)
                {
                    lastReply.RegisterValue = BinaryPrimitives.ReadUInt32BigEndian(data);
                }
            }
            return lastReply;
        }

        public async Task<GvcpReply> ReadMemoryAsync(string ip, byte[] memoryAddress, ushort count)
        {
            return await ReadMemoryAsync(ip, AddressFromBytes(memoryAddress), count).ConfigureAwait(false);
        }

        public async Task<GvcpReply> ReadMemoryAsync(string memoryAddressOrKey, ushort count)
        {
            return await ReadMemoryAsync(CameraIp, Converter.RegisterStringToByteArray(memoryAddressOrKey), count).ConfigureAwait(false);
        }

        /// <summary>
        /// Read Register
        /// </summary>
        public async Task<GvcpReply> ReadRegisterAsync(string ip, byte[] registerAddress)
        {
            if (!ValidateIp(ip))
            {
                return new GvcpReply() { Error = "IP is not valid", Status = GvcpStatus.GEV_STATUS_INVALID_PARAMETER };
            }
            var addresses = AddressesFromBytes(registerAddress);
            return await TransactAsync(ip, GvcpCommand.ReadRegisters(addresses)).ConfigureAwait(false);
        }

        /// <summary>
        /// Read one or more 32 bit registers
        /// </summary>
        public async Task<GvcpReply> ReadRegistersAsync(params uint[] addresses)
        {
            return await TransactAsync(CameraIp, GvcpCommand.ReadRegisters(addresses)).ConfigureAwait(false);
        }

        public async Task<GvcpReply> ReadRegisterAsync(GvcpRegister register)
        {
            return await ReadRegistersAsync((uint)register).ConfigureAwait(false);
        }

        public async Task<GvcpReply> ReadRegisterAsync(string Ip, string registerAddress)
        {
            return await ReadRegisterAsync(Ip, Converter.RegisterStringToByteArray(registerAddress)).ConfigureAwait(false);
        }

        public async Task<GvcpReply> ReadRegisterAsync(byte[] registerAddress)
        {
            return await ReadRegisterAsync(CameraIp, registerAddress).ConfigureAwait(false);
        }

        public async Task<GvcpReply> ReadRegisterAsync(string registerAddressOrKey)
        {
            return await ReadRegisterAsync(CameraIp, Converter.RegisterStringToByteArray(registerAddressOrKey)).ConfigureAwait(false);
        }

        public async Task<GvcpReply> ReadRegisterAsync(string Ip, string[] registerAddresses)
        {
            return await ReadRegisterAsync(Ip, Converter.RegisterStringsToByteArray(registerAddresses)).ConfigureAwait(false);
        }

        public async Task<GvcpReply> ReadRegisterAsync(string[] registerAddresses)
        {
            return await ReadRegisterAsync(CameraIp, Converter.RegisterStringsToByteArray(registerAddresses)).ConfigureAwait(false);
        }

        public async Task<GvcpReply> ReadRegisterAsync(string Ip, GvcpRegister register)
        {
            if (!ValidateIp(Ip))
            {
                return new GvcpReply() { Error = "IP is not valid", Status = GvcpStatus.GEV_STATUS_INVALID_PARAMETER };
            }
            return await TransactAsync(Ip, GvcpCommand.ReadRegisters(new[] { (uint)register })).ConfigureAwait(false);
        }

        /// <summary>
        /// Loads the GenICam XML of the camera (cached per IP, pass the IP again after a change of camera)
        /// </summary>
        public async Task<bool> ReadXmlFileAsync(string ip = null!)
        {
            if (string.IsNullOrEmpty(ip))
            {
                ip = CameraIp;
            }
            if (!ValidateIp(ip))
            {
                throw new InvalidIpException();
            }
            try
            {
                await LoadXmlAsync(ip, force: false).ConfigureAwait(false);
                IsXmlFileLoaded = true;
            }
            catch (InvalidIpException)
            {
                throw;
            }
            catch (Exception)
            {
                IsXmlFileLoaded = false;
                xmlLoadedForIp = null;
            }
            return IsXmlFileLoaded;
        }

        /// <summary>
        /// Takes control of the device
        /// </summary>
        /// <param name="KeepAlive">If true a heartbeat keeps the control alive until <see cref="LeaveControl"/></param>
        /// <returns>Control Status</returns>
        public async Task<bool> TakeControl(bool KeepAlive = true)
        {
            var channel = EnsureControlChannel();
            if (channel == null)
            {
                return false;
            }
            if (!isInControl)
            {
                var reply = await channel.TransactAsync(GvcpCommand.WriteRegisters(new[] { (uint)GvcpRegister.GevCCP }, new[] { CcpControlAccess })).ConfigureAwait(false);
                if (!reply.IsSuccess)
                {
                    return false;
                }
                isInControl = true;
            }
            if (KeepAlive && !IsKeepingAlive)
            {
                await channel.TransactAsync(GvcpCommand.WriteRegisters(new[] { (uint)GvcpRegister.HeartbeatTimeout }, new[] { (uint)HeartbeatTimeoutInMilliseconds })).ConfigureAwait(false);
                StartHeartbeat(channel);
            }
            return true;
        }

        /// <summary>
        /// Write Memory (one 32 bit value)
        /// </summary>
        public async Task<GvcpReply> WriteMemoryAsync(string memoryAddress, uint valueToWrite)
        {
            var data = new byte[4];
            BinaryPrimitives.WriteUInt32BigEndian(data, valueToWrite);
            return await WriteMemoryAsync(AddressFromBytes(Converter.RegisterStringToByteArray(memoryAddress)), data).ConfigureAwait(false);
        }

        /// <summary>
        /// Write Memory, any length (split in 512 byte WRITEMEM commands)
        /// </summary>
        public async Task<GvcpReply> WriteMemoryAsync(uint address, byte[] data)
        {
            GvcpReply reply = new();
            for (int offset = 0; offset < data.Length || offset == 0; offset += GvcpCommand.MaxMemoryChunk)
            {
                int chunk = Math.Min(GvcpCommand.MaxMemoryChunk, data.Length - offset);
                var bytes = data.AsSpan(offset, Math.Max(chunk, 0)).ToArray();
                reply = await WriteWithControlAsync(() => GvcpCommand.WriteMemory(address + (uint)offset, bytes)).ConfigureAwait(false);
                if (!reply.IsSuccess || data.Length == 0) break;
            }
            return reply;
        }

        /// <summary>
        /// Write one or more 32 bit registers on the current camera
        /// </summary>
        public async Task<GvcpReply> WriteRegistersAsync(uint[] addresses, uint[] values)
        {
            return await WriteWithControlAsync(() => GvcpCommand.WriteRegisters(addresses, values)).ConfigureAwait(false);
        }

        public async Task<GvcpReply> WriteRegisterAsync(UdpClient socket, byte[] registerAddress, uint valueToWrite)
        {
            return await TransactOnSocketAsync(socket, GvcpCommand.WriteRegisters(AddressesFromBytes(registerAddress).Take(1).ToArray(), new[] { valueToWrite })).ConfigureAwait(false);
        }

        public async Task<GvcpReply> WriteRegisterAsync(UdpClient socket, string registerAddress, uint valueToWrite)
        {
            return await WriteRegisterAsync(socket, Converter.RegisterStringToByteArray(registerAddress), valueToWrite).ConfigureAwait(false);
        }

        public async Task<GvcpReply> WriteRegisterAsync(UdpClient socket, string[] registerAddress, uint[] valuesToWrite)
        {
            return await TransactOnSocketAsync(socket, GvcpCommand.WriteRegisters(AddressesFromBytes(Converter.RegisterStringsToByteArray(registerAddress)), valuesToWrite)).ConfigureAwait(false);
        }

        public async Task<GvcpReply> WriteRegisterAsync(UdpClient socket, GvcpRegister register, uint valueToWrite)
        {
            return await TransactOnSocketAsync(socket, GvcpCommand.WriteRegisters(new[] { (uint)register }, new[] { valueToWrite })).ConfigureAwait(false);
        }

        public async Task<GvcpReply> WriteRegisterAsync(string Ip, byte[] registerAddress, uint valueToWrite)
        {
            return await WriteRegistersOnDeviceAsync(Ip, AddressesFromBytes(registerAddress).Take(1).ToArray(), new[] { valueToWrite }).ConfigureAwait(false);
        }

        public async Task<GvcpReply> WriteRegisterAsync(string Ip, string registerAddress, uint valueToWrite)
        {
            return await WriteRegisterAsync(Ip, Converter.RegisterStringToByteArray(registerAddress), valueToWrite).ConfigureAwait(false);
        }

        public async Task<GvcpReply> WriteRegisterAsync(string Ip, string[] registerAddress, uint[] valuesToWrite)
        {
            return await WriteRegistersOnDeviceAsync(Ip, AddressesFromBytes(Converter.RegisterStringsToByteArray(registerAddress)), valuesToWrite).ConfigureAwait(false);
        }

        public async Task<GvcpReply> WriteRegisterAsync(string Ip, GvcpRegister register, uint valueToWrite)
        {
            return await WriteRegistersOnDeviceAsync(Ip, new[] { (uint)register }, new[] { valueToWrite }).ConfigureAwait(false);
        }

        public async Task<GvcpReply> WriteRegisterAsync(byte[] registerAddressOrKey, uint valueToWrite)
        {
            var address = AddressesFromBytes(registerAddressOrKey).Take(1).ToArray();
            return await WriteRegistersAsync(address, new[] { valueToWrite }).ConfigureAwait(false);
        }

        public async Task<GvcpReply> WriteRegisterAsync(string registerAddress, uint valueToWrite)
        {
            return await WriteRegisterAsync(Converter.RegisterStringToByteArray(registerAddress), valueToWrite).ConfigureAwait(false);
        }

        public async Task<GvcpReply> WriteRegisterAsync(string[] registerAddress, uint[] valueToWrite)
        {
            return await WriteRegistersAsync(AddressesFromBytes(Converter.RegisterStringsToByteArray(registerAddress)), valueToWrite).ConfigureAwait(false);
        }

        public async Task<GvcpReply> WriteRegisterAsync(GvcpRegister register, uint valueToWrite)
        {
            return await WriteRegistersAsync(new[] { (uint)register }, new[] { valueToWrite }).ConfigureAwait(false);
        }

        /// <summary>
        /// Asks the camera to send again GVSP packets [first..last] of a block (PACKETRESEND has no acknowledge)
        /// </summary>
        public void RequestPacketResend(ulong blockId, uint firstPacketId, uint lastPacketId, bool extendedId, ushort streamChannel = 0)
        {
            var channel = EnsureControlChannel();
            channel?.SendWithoutAcknowledge(GvcpCommand.PacketResend(streamChannel, blockId, firstPacketId, lastPacketId, extendedId));
        }

        /// <inheritdoc/>
        public void Dispose()
        {
            StopHeartbeat();
            lock (channelLock)
            {
                controlChannel?.Dispose();
                controlChannel = null;
            }
            GC.SuppressFinalize(this);
        }

        internal static CameraInformation? TryDecodeDiscoveryPacket(byte[] discoveryPacket)
        {
            if (discoveryPacket.Length < 256 || discoveryPacket[0] != 0 || discoveryPacket[1] != 0 || discoveryPacket[3] != (byte)GvcpCommandType.DiscoveryAck)
            {
                return null;
            }
            var span = discoveryPacket.AsSpan();
            var cameraInfo = new CameraInformation()
            {
                IP = new IPAddress(span.Slice(44, 4)).ToString(),
                SubnetMask = new IPAddress(span.Slice(60, 4)).ToString(),
                Gateway = new IPAddress(span.Slice(76, 4)).ToString(),
                SpecVersion = $"{BinaryPrimitives.ReadUInt16BigEndian(span.Slice(8))}.{BinaryPrimitives.ReadUInt16BigEndian(span.Slice(10))}",
            };
            span.Slice(18, 6).CopyTo(cameraInfo.MacAddress);
            cameraInfo.MAC = string.Join(":", cameraInfo.MacAddress.Select(x => x.ToString("x2")));
            cameraInfo.ManufacturerName = ReadString(span.Slice(80, 32));
            cameraInfo.Model = ReadString(span.Slice(112, 32));
            cameraInfo.Version = ReadString(span.Slice(144, 32));
            cameraInfo.ManufacturerSpecificInformation = ReadString(span.Slice(176, 48));
            cameraInfo.SerialNumber = ReadString(span.Slice(224, 16));
            cameraInfo.UserDefinedName = ReadString(span.Slice(240, 16));
            return cameraInfo;
        }

        /// <summary>
        /// Parses a GenICam XML URL as found in the FirstURL/SecondURL bootstrap registers
        /// </summary>
        internal static XmlUrl ParseXmlUrl(string url)
        {
            url = url.Trim('\0', ' ', '\r', '\n', '\t');
            int queryIndex = url.IndexOf('?');
            string query = queryIndex >= 0 ? url.Substring(queryIndex + 1) : string.Empty;
            string core = queryIndex >= 0 ? url.Substring(0, queryIndex) : url;
            var result = new XmlUrl { Raw = url, Query = query };
            if (core.StartsWith("local:", StringComparison.OrdinalIgnoreCase))
            {
                var parts = core.Substring(6).Split(';');
                if (parts.Length < 3)
                {
                    throw new FormatException($"Invalid local XML URL: {url}");
                }
                result.Kind = XmlUrlKind.Local;
                result.FileName = parts[0].Trim();
                result.Address = ParseHex(parts[1]);
                result.Length = (int)ParseHex(parts[2]);
            }
            else if (core.StartsWith("file:", StringComparison.OrdinalIgnoreCase))
            {
                result.Kind = XmlUrlKind.File;
                string path = Uri.TryCreate(core, UriKind.Absolute, out var uri) && uri.IsFile ? uri.LocalPath : core.Substring(5).TrimStart('/');
                result.Location = Uri.UnescapeDataString(path);
                result.FileName = Path.GetFileName(result.Location);
            }
            else if (core.StartsWith("http:", StringComparison.OrdinalIgnoreCase) || core.StartsWith("https:", StringComparison.OrdinalIgnoreCase))
            {
                result.Kind = XmlUrlKind.Http;
                result.Location = core;
                result.FileName = Path.GetFileName(new Uri(core).AbsolutePath);
            }
            else
            {
                throw new FormatException($"Unknown XML URL scheme: {url}");
            }
            return result;
        }

        private static uint ParseHex(string value)
        {
            value = value.Trim();
            if (value.StartsWith("0x", StringComparison.OrdinalIgnoreCase))
            {
                value = value.Substring(2);
            }
            return uint.Parse(value, System.Globalization.NumberStyles.HexNumber);
        }

        private static string ReadString(ReadOnlySpan<byte> bytes)
        {
            int end = bytes.IndexOf((byte)0);
            if (end >= 0) bytes = bytes.Slice(0, end);
            return Encoding.ASCII.GetString(bytes).Trim();
        }

        private static uint AddressFromBytes(byte[] address)
        {
            uint value = 0;
            foreach (var b in address.Take(4))
            {
                value = (value << 8) | b;
            }
            return value;
        }

        private static uint[] AddressesFromBytes(byte[] address)
        {
            if (address.Length < 4)
            {
                return new[] { AddressFromBytes(address) };
            }
            var list = new uint[address.Length / 4];
            for (int i = 0; i < list.Length; i++)
            {
                list[i] = BinaryPrimitives.ReadUInt32BigEndian(address.AsSpan(i * 4, 4));
            }
            return list;
        }

        private static Stream UnZipEncodedZipFile(byte[] encodedZipFile)
        {
            using var zipFile = new ZipArchive(new MemoryStream(encodedZipFile), ZipArchiveMode.Read, false);
            var entry = zipFile.Entries.FirstOrDefault(x => x.FullName.EndsWith(".xml", StringComparison.OrdinalIgnoreCase)) ?? zipFile.Entries.First();
            var unZipFile = new MemoryStream();
            using (var stream = entry.Open())
            {
                stream.CopyTo(unZipFile);
            }
            unZipFile.Position = 0;
            return unZipFile;
        }

        private static byte[] TrimTrailingZeros(byte[] data)
        {
            int length = data.Length;
            while (length > 0 && data[length - 1] == 0)
            {
                length--;
            }
            return length == data.Length ? data : data.AsSpan(0, length).ToArray();
        }

        private GvcpChannel CreateChannel(IPAddress ip)
        {
            return new GvcpChannel(ip, PortGvcp)
            {
                TimeoutMilliseconds = ReceiveTimeoutInMilliseconds > 0 ? ReceiveTimeoutInMilliseconds : 1000,
                Retries = CommandRetries,
            };
        }

        private GvcpChannel? EnsureControlChannel()
        {
            lock (channelLock)
            {
                if (controlChannel == null && ValidateIp(cameraIP))
                {
                    controlChannel = CreateChannel(IPAddress.Parse(cameraIP));
                }
                if (controlChannel != null)
                {
                    controlChannel.TimeoutMilliseconds = ReceiveTimeoutInMilliseconds > 0 ? ReceiveTimeoutInMilliseconds : 1000;
                    controlChannel.Retries = CommandRetries;
                }
                return controlChannel;
            }
        }

        private async Task UseChannelAsync(string ip, Func<GvcpChannel, Task> action)
        {
            if (ip == cameraIP && EnsureControlChannel() is GvcpChannel control)
            {
                await action(control).ConfigureAwait(false);
                return;
            }
            using var channel = CreateChannel(IPAddress.Parse(ip));
            await action(channel).ConfigureAwait(false);
        }

        private async Task<GvcpReply> TransactAsync(string ip, GvcpCommand command)
        {
            GvcpReply reply = new();
            await UseChannelAsync(ip, async channel => reply = await channel.TransactAsync(command).ConfigureAwait(false)).ConfigureAwait(false);
            return reply;
        }

        private async Task<GvcpReply> TransactOnSocketAsync(UdpClient socket, GvcpCommand command)
        {
            if (controlChannel != null && ReferenceEquals(socket, controlChannel.Client))
            {
                return await controlChannel.TransactAsync(command).ConfigureAwait(false);
            }
            using var channel = new GvcpChannel(socket)
            {
                TimeoutMilliseconds = ReceiveTimeoutInMilliseconds > 0 ? ReceiveTimeoutInMilliseconds : 1000,
                Retries = CommandRetries,
            };
            return await channel.TransactAsync(command).ConfigureAwait(false);
        }

        /// <summary>
        /// Writes on the current camera. If the device answers ACCESS_DENIED because nobody holds the control,
        /// control is taken for this single write and released again.
        /// </summary>
        private async Task<GvcpReply> WriteWithControlAsync(Func<GvcpCommand> commandFactory)
        {
            var channel = EnsureControlChannel();
            if (channel == null)
            {
                return new GvcpReply { Error = "Camera IP is not set", Status = GvcpStatus.GEV_STATUS_INVALID_PARAMETER };
            }
            var reply = await channel.TransactAsync(commandFactory()).ConfigureAwait(false);
            if (reply.Status == GvcpStatus.GEV_STATUS_ACCESS_DENIED && !isInControl)
            {
                if (await TakeControl(false).ConfigureAwait(false))
                {
                    reply = await channel.TransactAsync(commandFactory()).ConfigureAwait(false);
                    await LeaveControl().ConfigureAwait(false);
                }
            }
            return reply;
        }

        private async Task<GvcpReply> WriteRegistersOnDeviceAsync(string ip, uint[] addresses, uint[] values)
        {
            if (!ValidateIp(ip))
            {
                return new GvcpReply() { Error = "IP is not valid", Status = GvcpStatus.GEV_STATUS_INVALID_PARAMETER };
            }
            if (ip == cameraIP)
            {
                return await WriteRegistersAsync(addresses, values).ConfigureAwait(false);
            }
            using var channel = CreateChannel(IPAddress.Parse(ip));
            var control = await channel.TransactAsync(GvcpCommand.WriteRegisters(new[] { (uint)GvcpRegister.GevCCP }, new[] { CcpControlAccess })).ConfigureAwait(false);
            if (!control.IsSuccess)
            {
                return new GvcpReply() { Status = GvcpStatus.GEV_STATUS_ACCESS_DENIED, Error = "Could not take control" };
            }
            var reply = await channel.TransactAsync(GvcpCommand.WriteRegisters(addresses, values)).ConfigureAwait(false);
            await channel.TransactAsync(GvcpCommand.WriteRegisters(new[] { (uint)GvcpRegister.GevCCP }, new[] { 0u })).ConfigureAwait(false);
            return reply;
        }

        #region XML

        /// <summary>
        /// Reads the XML file (bytes and file name) following FirstURL, then SecondURL.
        /// </summary>
        internal async Task<(byte[] data, string fileName)> GetRawXmlFileFromCamera(string ip)
        {
            Exception? lastError = null;
            foreach (var urlRegister in new[] { GvcpRegister.FirstURL, GvcpRegister.SecondURL })
            {
                try
                {
                    var urlReply = await ReadMemoryAsync(ip, (uint)urlRegister, 512).ConfigureAwait(false);
                    if (!urlReply.IsSuccess)
                    {
                        lastError = new GvcpException($"Unable to read {urlRegister}: {urlReply.Status}", null!);
                        if (urlReply.Status == GvcpStatus.GEV_STATUS_TIMEOUT) break;
                        continue;
                    }
                    var urlText = ReadString(urlReply.MemoryValue);
                    if (string.IsNullOrWhiteSpace(urlText)) continue;
                    var url = ParseXmlUrl(urlText);
                    byte[] data = url.Kind switch
                    {
                        XmlUrlKind.Local => await ReadLocalFileAsync(ip, url).ConfigureAwait(false),
                        XmlUrlKind.File => await File.ReadAllBytesAsync(url.Location).ConfigureAwait(false),
                        XmlUrlKind.Http => await httpClient.GetByteArrayAsync(url.Location).ConfigureAwait(false),
                        _ => Array.Empty<byte>(),
                    };
                    return (data, url.FileName);
                }
                catch (Exception ex)
                {
                    lastError = ex;
                }
            }
            throw new GvcpException("Unable to read the GenICam XML file from the device", lastError!);
        }

        private async Task<byte[]> ReadLocalFileAsync(string ip, XmlUrl url)
        {
            var reply = await ReadMemoryAsync(ip, url.Address, url.Length).ConfigureAwait(false);
            if (!reply.IsSuccess)
            {
                throw new GvcpException($"Unable to read the XML file from device memory: {reply.Status}", null!);
            }
            return reply.MemoryValue;
        }

        private async Task<Stream> GetXmlFileFromCamera(string ip)
        {
            var (fileData, fileName) = await GetRawXmlFileFromCamera(ip).ConfigureAwait(false);
            if (fileData.Length == 0)
            {
                throw new GvcpException("The XML file of the device is empty", null!);
            }
            if (fileName.EndsWith(".zip", StringComparison.OrdinalIgnoreCase) || (fileData.Length > 4 && fileData[0] == 'P' && fileData[1] == 'K'))
            {
                return UnZipEncodedZipFile(fileData);
            }
            // Many devices pad the file with zeros, which XmlDocument refuses
            return new MemoryStream(TrimTrailingZeros(fileData));
        }

        private async Task LoadXmlAsync(string ip, bool force, bool readAllCategories = false)
        {
            if (!force && xmlHelper != null && xmlLoadedForIp == ip && (!readAllCategories || CategoryDictionary?.Count > 0))
            {
                return;
            }
            var xml = new XmlDocument();
            using (var stream = await GetXmlFileFromCamera(ip).ConfigureAwait(false))
            {
                xml.Load(stream);
            }
            var helper = new XmlHelper(xml, new GenPort(this));
            await helper.LoadUp(readAllCategories).ConfigureAwait(false);
            xmlHelper = helper;
            xmlLoadedForIp = ip;
            CategoryDictionary = helper.CategoryDictionary;
            IsXmlFileLoaded = true;
        }

        public async Task SaveXmlFileFromCamera(string path, string ip = null!)
        {
            if (string.IsNullOrEmpty(ip))
            {
                ip = CameraIp;
            }
            else if (!ValidateIp(ip))
            {
                throw new InvalidIpException();
            }

            var (fileData, fileName) = await GetRawXmlFileFromCamera(ip).ConfigureAwait(false);
            if (string.IsNullOrWhiteSpace(fileName))
            {
                fileName = "camera.xml";
            }
            await File.WriteAllBytesAsync(Path.Combine(path, fileName), fileName.EndsWith(".zip", StringComparison.OrdinalIgnoreCase) ? fileData : TrimTrailingZeros(fileData)).ConfigureAwait(false);
        }

        private async Task ReadAllRegisters(List<ICategory> categories)
        {
            if (categories == null)
                return;
            foreach (var category in categories)
            {
                if (category == null)
                    continue;

                if (category.PFeatures != null)
                    await ReadAllRegisters(category.PFeatures).ConfigureAwait(false);
                if (category.CategoryProperties?.Name is string name && !RegistersDictionary.ContainsKey(name))
                {
                    (IPValue, IRegister) tuple = new(null!, null!);
                    if (category.PValue is IPValue pValue)
                    {
                        tuple.Item1 = pValue;
                    }
                    if (category.PValue is IRegister register)
                    {
                        tuple.Item2 = register;
                    }
                    RegistersDictionary.Add(name, tuple);
                }
            }
        }

        #endregion XML

        #endregion Status Commands

        private void Reconnect()
        {
            StopHeartbeat();
            lock (channelLock)
            {
                controlChannel?.Dispose();
                controlChannel = null;
                isInControl = false;
                xmlHelper = null;
                xmlLoadedForIp = null;
                IsXmlFileLoaded = false;
            }
            EnsureControlChannel();
        }

        private void StartHeartbeat(GvcpChannel channel)
        {
            StopHeartbeat();
            var cts = new CancellationTokenSource();
            heartbeatCts = cts;
            heartbeatTask = Task.Run(() => HeartbeatLoop(channel, cts.Token));
        }

        private void StopHeartbeat()
        {
            var cts = heartbeatCts;
            heartbeatCts = null;
            if (cts != null)
            {
                cts.Cancel();
                cts.Dispose();
            }
        }

        private async Task HeartbeatLoop(GvcpChannel channel, CancellationToken token)
        {
            int interval = Math.Clamp(HeartbeatTimeoutInMilliseconds / 4, 50, 1000);
            using var timer = new PeriodicTimer(TimeSpan.FromMilliseconds(interval));
            var stopwatch = System.Diagnostics.Stopwatch.StartNew();
            long nextSecond = 1000;
            int failures = 0;
            try
            {
                while (await timer.WaitForNextTickAsync(token).ConfigureAwait(false))
                {
                    var reply = await channel.TransactAsync(GvcpCommand.ReadRegisters(new[] { (uint)GvcpRegister.GevCCP }), token).ConfigureAwait(false);
                    if (reply.IsSuccess)
                    {
                        failures = 0;
                        if ((reply.RegisterValue & 0x3) == 0)
                        {
                            isInControl = false;
                            ControlLost?.Invoke(this, EventArgs.Empty);
                            return;
                        }
                    }
                    else if (++failures >= 3)
                    {
                        // Keep trying: the device keeps us in control until its heartbeat timeout expires
                        failures = 0;
                    }

                    if (stopwatch.ElapsedMilliseconds >= nextSecond)
                    {
                        nextSecond += 1000;
                        ElapsedOneSecond?.Invoke(this, EventArgs.Empty);
                    }
                }
            }
            catch (OperationCanceledException)
            {
            }
            catch (ObjectDisposedException)
            {
            }
        }

        /// <summary>
        /// This function sends a broadcast packet on every interface (or on the given one) and collects the replies
        /// </summary>
        private Task SendBroadCastPacket(byte[] packet, Action<IPEndPoint, byte[]> receptionEvent, string ipNetworkFixed = "", string allowedNetMask = "*")
        {
            return SendBroadCastPacket(packet, (local, data, remote) => receptionEvent(local, data), ipNetworkFixed, allowedNetMask);
        }

        private async Task SendBroadCastPacket(byte[] packet, Action<IPEndPoint, byte[], IPEndPoint> receptionEvent, string ipNetworkFixed = "", string allowedNetMask = "*")
        {
            List<IPAddress> ips = new();
            if (IPAddress.TryParse(ipNetworkFixed, out IPAddress? ip))
            {
                ips.Add(ip);
            }
            else
            {
                foreach (var ipString in NetworkService.GetAllInterfaces(allowedNetMask))
                {
                    if (IPAddress.TryParse(ipString, out IPAddress? ipToAdd))
                    {
                        ips.Add(ipToAdd);
                    }
                }
            }

            var tasks = ips.Select(ipNetwork => Task.Run(() =>
            {
                try
                {
                    using var broadcastClientLocal = new UdpClient() { EnableBroadcast = true };
                    broadcastClientLocal.Client.SetSocketOption(SocketOptionLevel.Socket, SocketOptionName.ReuseAddress, true);
                    broadcastClientLocal.Client.Bind(new IPEndPoint(ipNetwork, 0));
                    broadcastClientLocal.Client.ReceiveTimeout = 500;
                    broadcastClientLocal.Send(packet, packet.Length, new IPEndPoint(IPAddress.Broadcast, PortGvcp));
                    var deadline = DateTime.UtcNow.AddMilliseconds(1000);
                    while (DateTime.UtcNow < deadline)
                    {
                        try
                        {
                            IPEndPoint? endPointRx = null;
                            var data = broadcastClientLocal.Receive(ref endPointRx);
                            receptionEvent?.Invoke((IPEndPoint)broadcastClientLocal.Client.LocalEndPoint!, data, endPointRx);
                        }
                        catch (SocketException)
                        {
                            break;
                        }
                    }
                }
                catch (Exception)
                {
                    // Interface without broadcast support or not usable: skip it
                }
            }));
            await Task.WhenAll(tasks).ConfigureAwait(false);
        }

        private static bool ValidateIp(string ipString)
        {
            if (string.IsNullOrWhiteSpace(ipString))
            {
                return false;
            }
            string[] splitValues = ipString.Split('.');
            if (splitValues.Length != 4)
            {
                return false;
            }
            return splitValues.All(r => byte.TryParse(r, out _));
        }
    }

    /// <summary>
    /// Where the GenICam XML file is stored
    /// </summary>
    public enum XmlUrlKind
    {
        Local,
        File,
        Http,
    }

    /// <summary>
    /// Parsed GenICam XML URL
    /// </summary>
    public sealed class XmlUrl
    {
        public string Raw { get; set; } = string.Empty;
        public XmlUrlKind Kind { get; set; }
        public string FileName { get; set; } = string.Empty;
        public uint Address { get; set; }
        public int Length { get; set; }
        public string Location { get; set; } = string.Empty;
        public string Query { get; set; } = string.Empty;
    }
}
