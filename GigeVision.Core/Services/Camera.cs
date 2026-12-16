using GigeVision.Core.Enums;
using GigeVision.Core.Interfaces;
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Net;
using System.Net.Sockets;
using System.Threading.Tasks;
using GenICam;
using GigeVision.Core.Models;
using Converter = GigeVision.Core.Models.Converter;

namespace GigeVision.Core.Services
{
    /// <summary>
    /// Camera class is responsible to initialize the stream and receive the stream
    /// </summary>
    public class Camera : BaseNotifyPropertyChanged, ICamera
    {
        /// <summary>
        /// frame ready action
        /// </summary>
        public Action<byte[]> frameReadyAction;

        /// <summary>
        /// External buffer it has to set from externally using <see cref="SetBuffer(byte[])"/>
        /// </summary>
        internal IntPtr externalBuffer;

        /// <summary>
        /// Raw bytes
        /// </summary>
        internal byte[] rawBytes;

        private bool isMulticast;
        private bool isStreaming;
        private uint payload = 0;
        private int portRx;
        private string rxIP;
        private uint width, height, offsetX, offsetY, bytesPerPixel;
        private Dictionary<string,ICategory> cameraParametersCache;
        private readonly System.Threading.SemaphoreSlim syncLock = new(1, 1);

        /// <summary>
        /// Camera constructor with initialized Gvcp Controller
        /// </summary>
        /// <param name="gvcp">GVCP Controller</param>
        public Camera(IGvcp gvcp)
        {
            Gvcp = gvcp;
            cameraParametersCache = new Dictionary<string, ICategory>();
            Task.Run(async () => await SyncParameters().ConfigureAwait(false));
            Init();
        }

        /// <summary>
        /// Register dictionary of camera
        /// </summary>
        /// <summary>
        /// Default camera constructor initializes the controller
        /// </summary>
        public Camera()
        {
            Gvcp = new Gvcp();
            cameraParametersCache = new Dictionary<string, ICategory>();
            Init();
        }

        /// <summary>
        /// Event for frame ready
        /// </summary>
        public EventHandler<byte[]> FrameReady { get; set; }

        /// <summary>
        /// Raised for every frame with its metadata: block id, device timestamp, pixel format, size, missing and
        /// resent packets, and chunk data. The buffer is only valid during the event, call
        /// <see cref="GvspFrame.ToArray"/> to keep it.
        /// </summary>
        public EventHandler<GvspFrame>? FrameReceived { get; set; }

        /// <summary>
        /// GVCP controller
        /// </summary>
        public IGvcp Gvcp { get; private set; }

        /// <summary>
        /// The source port from camera to host for GSVP protocol
        /// </summary>
        public int SCSPPort
        {
            get;
            private set;
        }
        
        /// <summary>
        /// Camera height
        /// </summary>
        public uint Height
        {
            get => height;
            set
            {
                if (value != height)
                {
                    height = value;
                    OnPropertyChanged(nameof(Height));
                }
            }
        }

        /// <summary>
        /// Camera IP
        /// </summary>
        public string IP
        {
            get => Gvcp.CameraIp;
            set
            {
                Gvcp.CameraIp = value;
                OnPropertyChanged(nameof(IP));
            }
        }

        /// <summary>
        /// The receive socket timeout in milliseconds. Set -1 for infinite timeout
        /// </summary>
        public int ReceiveTimeoutInMilliseconds
        {
            get => Gvcp.ReceiveTimeoutInMilliseconds;
            set
            {
                Gvcp.ReceiveTimeoutInMilliseconds = value;
                if (StreamReceiver != null)
                {
                    StreamReceiver.ReceiveTimeoutInMilliseconds = value;   
                }
                
                OnPropertyChanged(nameof(ReceiveTimeoutInMilliseconds));
            }
        }

        
        /// <summary>
        /// Multi-Cast Option
        /// </summary>
        public bool IsMulticast
        {
            get => isMulticast;
            set { isMulticast = value; OnPropertyChanged(nameof(IsMulticast)); }
        }

        /// <summary>
        /// Gets the raw data from the camera. Set false to get RGB frame instead of BayerGR8
        /// </summary>
        public bool IsRawFrame { get; set; } = true;

        /// <summary>
        /// Camera stream status
        /// </summary>
        public bool IsStreaming
        {
            get => isStreaming;
            set
            {
                isStreaming = value;
                OnPropertyChanged(nameof(IsStreaming));
            }
        }

        /// <summary>
        /// If we set the external buffer using <see cref="SetBuffer(byte[])"/> this will be set
        /// true and software will copy stream on this buffer
        /// </summary>
        public bool IsUsingExternalBuffer { get; set; }

        /// <summary>
        /// Frames missing more packets than this are dropped (after packet resend if enabled)
        /// </summary>
        public int MissingPacketTolerance { get; set; } = 0;

        /// <summary>
        /// Ask lost packets again when the camera supports PACKETRESEND
        /// </summary>
        public bool IsPacketResendEnabled { get; set; } = true;

        /// <summary>
        /// The camera supports PACKETRESEND (read at stream start)
        /// </summary>
        public bool IsPacketResendSupported { get; private set; }

        /// <summary>
        /// Motor Controller for camera, zoom/focus/iris control if any
        /// </summary>
        public MotorControl MotorController { get; set; }

        /// <summary>
        /// Multi-Cast IP: it will be applied only when IsMulticast Property is true
        /// </summary>
        public string MulticastIP { get; set; } = "239.192.11.12";

        /// <summary>
        /// Camera offset X
        /// </summary>
        public uint OffsetX
        {
            get => offsetX;
            set
            {
                if (value != offsetX)
                {
                    offsetX = value;
                    OnPropertyChanged(nameof(OffsetX));
                }
            }
        }

        /// <summary>
        /// Camera offset Y
        /// </summary>
        public uint OffsetY
        {
            get => offsetY;
            set
            {
                if (value != offsetY)
                {
                    offsetY = value;
                    OnPropertyChanged(nameof(OffsetY));
                }
            }
        }

        /// <summary>
        /// GVSP packet size (GevSCPSPacketSize: IP + UDP + GVSP header + data). 0 = MTU of the receiving interface.
        /// After the stream starts it holds the value the camera accepted.
        /// </summary>
        public uint Payload
        {
            get => payload;
            set
            {
                if (payload != value)
                {
                    payload = value;
                    OnPropertyChanged(nameof(Payload));
                }
            }
        }

        /// <summary>
        /// Camera Pixel Format
        /// </summary>
        public PixelFormat PixelFormat { get; set; }

        /// <summary>
        /// Readable pixel format name: the registered name for a vendor format (see <see cref="PixelFormatRegistry"/>),
        /// the enum name for a standard one, otherwise the hex code.
        /// </summary>
        public string PixelFormatName => PixelFormatInfo.GetName(PixelFormat);

        /// <summary>
        /// Inter packet delay (GevSCPD) written when the stream starts, in device timestamp ticks.
        /// A small delay spreads a frame over time and helps a busy or slow network card. Null keeps the camera value.
        /// </summary>
        public uint? StreamPacketDelay { get; set; }

        /// <summary>
        /// Rx port
        /// </summary>
        public int PortRx
        {
            get => portRx;
            set
            {
                if (portRx != value)
                {
                    portRx = value;
                    OnPropertyChanged(nameof(PortRx));
                }
            }
        }

        public string RxIP
        {
            get => rxIP;
            set
            {
                if (rxIP != value)
                {
                    rxIP = value;
                    OnPropertyChanged(nameof(RxIP));
                }
            }
        }

        /// <summary>
        /// Stream Receiver, replace this receiver with your own if want to receive the packets in application
        /// </summary>
        public IStreamReceiver StreamReceiver { get; set; }

        /// <summary>
        /// Event for general updates
        /// </summary>
        public EventHandler<string> Updates { get; set; }

        /// <summary>
        /// Camera width
        /// </summary>
        public uint Width
        {
            get => width;
            set
            {
                if (value != width)
                {
                    width = value;
                    OnPropertyChanged(nameof(Width));
                }
            }
        }

        public bool IsBitSet<T>(T t, int pos) where T : struct, IConvertible
        {
            var value = t.ToInt64(CultureInfo.CurrentCulture);
            return (value & (1 << pos)) != 0;
        }

        /// <summary>
        /// Bridge Command for motor controller, controls focus/zoom/iris operation
        /// </summary>
        /// <param name="command">Command to set</param>
        /// <param name="value">Value to set (Applicable for ZoomValue/FocusValue)</param>
        /// <returns>Command Status</returns>
        public async Task<bool> MotorControl(LensCommand command, uint value = 1)
        {
            return await MotorController.SendMotorCommand(Gvcp, command, value).ConfigureAwait(false);
        }

        /// <summary>
        /// Read register for camera
        /// </summary>
        /// <returns>Command Status</returns>
        public async Task<bool> ReadRegisters()
        {
            return await SyncParameters().ConfigureAwait(false);
        }

        /// <summary>
        /// Sets the buffer from external source
        /// </summary>
        /// <param name="externalRawBytes"></param>
        public void SetBuffer(byte[] externalRawBytes)
        {
            if (!IsStreaming && externalRawBytes != default)
            {
                if (rawBytes != null)
                {
                    Array.Clear(rawBytes, 0, rawBytes.Length);
                }

                rawBytes = externalRawBytes;
                IsUsingExternalBuffer = true;
            }
        }

        /// <summary>
        /// Sets the offset of camera
        /// </summary>
        /// <param name="offsetX">Offset X to set</param>
        /// <param name="offsetY">Offset Y to set</param>
        /// <returns>Command Status</returns>
        public async Task<bool> SetOffsetAsync(int offsetX, int offsetY)
        {
            return await SetOffsetAsync((uint)offsetX, (uint)offsetY).ConfigureAwait(false);
        }

        /// <summary>
        /// Sets the offset of camera
        /// </summary>
        /// <returns>Command Status</returns>
        public async Task<bool> SetOffsetAsync()
        {
            return await SetOffsetAsync(OffsetX, OffsetY).ConfigureAwait(false);
        }

        //ToDo: Error handle the following method.
        /// <summary>
        /// Sets the offset of camera
        /// </summary>
        /// <param name="offsetX">Offset X to set</param>
        /// <param name="offsetY">Offset Y to set</param>
        /// <returns>Command Status</returns>
        public async Task<bool> SetOffsetAsync(uint offsetX, uint offsetY)
        {
            bool hadControl = Gvcp.IsInControl;
            if (!hadControl)
            {
                await Gvcp.TakeControl(false).ConfigureAwait(false);
            }
            var offsetXRegister = (await Gvcp.GetRegister(nameof(RegisterName.OffsetX))).register;
            var offsetYRegister = (await Gvcp.GetRegister(nameof(RegisterName.OffsetY))).register;
            string[] registers = new string[2];
            registers[0] = string.Format("0x{0:X8}", (await offsetXRegister.GetAddressAsync()));
            registers[1] = string.Format("0x{0:X8}", (await offsetYRegister.GetAddressAsync()));
            uint[] valueToWrite = new uint[] { offsetX, offsetY };
            bool status = (await Gvcp.WriteRegisterAsync(registers, valueToWrite).ConfigureAwait(false)).Status == GvcpStatus.GEV_STATUS_SUCCESS;
            GvcpReply reply = await Gvcp.ReadRegisterAsync(registers).ConfigureAwait(false);
            if (reply.Status == GvcpStatus.GEV_STATUS_SUCCESS)
            {
                OffsetX = reply.RegisterValues[0];
                OffsetY = reply.RegisterValues[1];
            }
            if (!hadControl)
            {
                await Gvcp.LeaveControl().ConfigureAwait(false);
            }
            return status;
        }

        /// <summary>
        /// Sets the resolution of camera
        /// </summary>
        /// <param name="width">Width to set</param>
        /// <param name="height">Height to set</param>
        /// <returns>Command Status</returns>
        public async Task<bool> SetResolutionAsync(uint width, uint height)
        {
            bool hadControl = Gvcp.IsInControl;
            try
            {
                if (!hadControl)
                {
                    await Gvcp.TakeControl(false).ConfigureAwait(false);
                }
                var widthPValue = (await Gvcp.GetRegister(nameof(RegisterName.Width))).pValue;
                var heightPValue = (await Gvcp.GetRegister(nameof(RegisterName.Height))).pValue;
                GvcpReply widthWriteReply = (await widthPValue.SetValueAsync(width).ConfigureAwait(false)) as GvcpReply;
                GvcpReply heightWriteReply = (await heightPValue.SetValueAsync(height).ConfigureAwait(false)) as GvcpReply;
                bool status = (widthWriteReply.Status == GvcpStatus.GEV_STATUS_SUCCESS && heightWriteReply.Status == GvcpStatus.GEV_STATUS_SUCCESS);
                if (status)
                {
                    long newWidth = (long)(await widthPValue.GetValueAsync().ConfigureAwait(false));
                    long newHeight = (long)(await heightPValue.GetValueAsync().ConfigureAwait(false));

                    Width = (uint)newWidth;
                    Height = (uint)newHeight;
                }

                return status;
            }
            catch (Exception)
            {
                return false;
            }
            finally
            {
                if (!hadControl)
                {
                    await Gvcp.LeaveControl().ConfigureAwait(false);
                }
            }
        }

        /// <summary>
        /// Sets the resolution of camera
        /// </summary>
        /// <param name="width">Width to set</param>
        /// <param name="height">Height to set</param>
        /// <returns>Command Status</returns>
        public async Task<bool> SetResolutionAsync(int width, int height)
        {
            return await SetResolutionAsync((uint)width, (uint)height).ConfigureAwait(false);
        }

        /// <summary>
        /// Sets the Resolution of camera
        /// </summary>
        /// <returns>Command Status</returns>
        public async Task<bool> SetResolutionAsync()
        {
            return await SetResolutionAsync(Width, Height).ConfigureAwait(false);
        }

        /// <summary>
        /// Starts the stream.
        /// <para>The stream channel bootstrap registers (SCP, SCDA, SCPS, SCSP) are written directly because they exist on
        /// every device even when the XML does not publish them as features. AcquisitionStart comes from the XML.</para>
        /// </summary>
        /// <param name="rxIP">If rxIP is not provided, the local address used to reach the camera is used</param>
        /// <param name="rxPort">It will set randomly when not provided</param>
        /// <returns>True when the stream started</returns>
        public async Task<bool> StartStreamAsync(string rxIP = null!, int rxPort = 0)
        {
            string ip2Send;
            if (!string.IsNullOrEmpty(rxIP))
            {
                RxIP = rxIP;
            }
            else
            {
                var routeIp = NetworkService.GetLocalIpForDestination(IP, Gvcp.PortGvcp);
                if (!string.IsNullOrEmpty(routeIp) && routeIp != "0.0.0.0")
                {
                    RxIP = routeIp;
                }
                else if (string.IsNullOrEmpty(RxIP) && !SetRxIP())
                {
                    Updates?.Invoke(UpdateType.ConnectionIssue, "No local IP address found to receive the stream");
                    return false;
                }
            }
            ip2Send = IsMulticast ? MulticastIP : RxIP;

            try
            {
                if (!await SyncParameters().ConfigureAwait(false))
                {
                    return false;
                }
            }
            catch (Exception ex)
            {
                Updates?.Invoke(UpdateType.ConnectionIssue, ex.Message);
                return false;
            }

            if (rxPort == 0)
            {
                if (PortRx == 0)
                {
                    using UdpClient udpClient = new(0);
                    PortRx = ((IPEndPoint)udpClient.Client.LocalEndPoint!).Port;
                }
            }
            else
            {
                PortRx = rxPort;
            }

            if (Payload == 0)
            {
                Payload = DefaultPacketSize();
            }

            if (!IsUsingExternalBuffer)
            {
                SetRxBuffer();
            }

            var acquisitionStart = (await Gvcp.GetRegister(nameof(RegisterName.AcquisitionStart)).ConfigureAwait(false)).pValue;
            if (acquisitionStart == null)
            {
                Updates?.Invoke(UpdateType.ConnectionIssue, "AcquisitionStart is not in the camera XML");
                return false;
            }

            if (!await Gvcp.TakeControl(true).ConfigureAwait(false))
            {
                if (IsMulticast)
                {
                    // Another application controls the camera: just listen to the multicast group
                    SetupReceiver();
                    SetupRxThread();
                    IsStreaming = true;
                    return true;
                }
                Updates?.Invoke(UpdateType.ConnectionIssue, "Could not take the control of the camera");
                return false;
            }

            try
            {
                if (!(await Gvcp.WriteRegisterAsync(GvcpRegister.GevSCPHostPort, (uint)PortRx).ConfigureAwait(false)).IsSuccess ||
                    !(await Gvcp.WriteRegisterAsync(GvcpRegister.GevSCDA, Converter.IpToNumber(ip2Send)).ConfigureAwait(false)).IsSuccess)
                {
                    Updates?.Invoke(UpdateType.ConnectionIssue, "Could not configure the stream channel");
                    await Gvcp.LeaveControl().ConfigureAwait(false);
                    return false;
                }

                await ConfigurePacketSizeAsync().ConfigureAwait(false);

                if (StreamPacketDelay is uint delay && !(await Gvcp.WriteRegisterAsync(GvcpRegister.GevSCPD, delay).ConfigureAwait(false)).IsSuccess)
                {
                    Updates?.Invoke(UpdateType.ConnectionIssue, $"Could not set the packet delay (GevSCPD) to {delay}");
                }

                var sourcePort = await Gvcp.ReadRegisterAsync(GvcpRegister.GevSCSP).ConfigureAwait(false);
                SCSPPort = sourcePort.IsSuccess ? (int)(sourcePort.RegisterValue & 0xFFFF) : 0;

                var capabilities = await Gvcp.ReadCapabilitiesAsync().ConfigureAwait(false);
                IsPacketResendSupported = capabilities.HasFlag(GvcpCapability.PacketResend);

                SetupReceiver();
                SetupRxThread();

                await SetFeatureIfPresentAsync("TLParamsLocked", 1).ConfigureAwait(false);
                if (((await acquisitionStart.SetValueAsync(1).ConfigureAwait(false)) as GvcpReply)?.IsSuccess == true)
                {
                    IsStreaming = true;
                }
                else
                {
                    Updates?.Invoke(UpdateType.ConnectionIssue, "AcquisitionStart failed");
                    await StopStream().ConfigureAwait(false);
                }
            }
            catch (Exception ex)
            {
                Updates?.Invoke(UpdateType.ConnectionIssue, ex.Message);
                await StopStream().ConfigureAwait(false);
            }
            return IsStreaming;
        }

        /// <summary>
        /// Stops the camera stream (AcquisitionStop) and leaves the camera control
        /// </summary>
        /// <returns>Is streaming status (false once stopped)</returns>
        public async Task<bool> StopStream()
        {
            try
            {
                if (Gvcp.IsInControl)
                {
                    var acquisitionStop = (await Gvcp.GetRegister(nameof(RegisterName.AcquisitionStop)).ConfigureAwait(false)).pValue;
                    if (acquisitionStop != null)
                    {
                        await acquisitionStop.SetValueAsync(1).ConfigureAwait(false);
                    }
                    await SetFeatureIfPresentAsync("TLParamsLocked", 0).ConfigureAwait(false);
                    await Gvcp.WriteRegisterAsync(GvcpRegister.GevSCDA, 0).ConfigureAwait(false);
                }
            }
            catch (Exception ex)
            {
                Updates?.Invoke(UpdateType.ConnectionIssue, ex.Message);
            }
            StreamReceiver?.StopReception();
            await Gvcp.LeaveControl().ConfigureAwait(false);
            IsStreaming = false;
            return IsStreaming;
        }

        /// <summary>
        /// Packet size for the stream: the MTU of the interface that receives the stream
        /// </summary>
        public uint DefaultPacketSize()
        {
            int mtu = NetworkService.GetMtu(RxIP);
            mtu = Math.Clamp(mtu, 576, 9000);
            return (uint)(mtu & ~3);
        }

        private async Task ConfigurePacketSizeAsync()
        {
            var current = await Gvcp.ReadRegisterAsync(GvcpRegister.GevSCPSPacketSize).ConfigureAwait(false);
            uint flags = current.IsSuccess ? current.RegisterValue & 0x7FFF0000 : 0; // keep do-not-fragment/big endian, never fire a test packet
            await Gvcp.WriteRegisterAsync(GvcpRegister.GevSCPSPacketSize, flags | (Payload & 0xFFFF)).ConfigureAwait(false);
            var readBack = await Gvcp.ReadRegisterAsync(GvcpRegister.GevSCPSPacketSize).ConfigureAwait(false);
            if (readBack.IsSuccess && (readBack.RegisterValue & 0xFFFF) != 0)
            {
                Payload = readBack.RegisterValue & 0xFFFF;
            }
            int mtu = NetworkService.GetMtu(RxIP);
            if (Payload > mtu)
            {
                Updates?.Invoke(UpdateType.ConnectionIssue, $"Packet size {Payload} is bigger than the MTU {mtu}, enable jumbo frames or packets will be fragmented");
            }
        }

        private async Task<bool> SetFeatureIfPresentAsync(string name, long value)
        {
            try
            {
                var pValue = (await Gvcp.GetRegister(name).ConfigureAwait(false)).pValue;
                if (pValue == null) return false;
                return ((await pValue.SetValueAsync(value).ConfigureAwait(false)) as GvcpReply)?.IsSuccess == true;
            }
            catch (Exception)
            {
                return false;
            }
        }

        public async Task<long?> GetParameterValue(string parameterName)
        {
            if (cameraParametersCache == null) 
            {
                cameraParametersCache = new Dictionary<string, ICategory>();
            }
            ICategory parameter = await GetParameter(parameterName).ConfigureAwait(false);
            if (parameter == null)
            {
                return null;
            }
           
            return await parameter.PValue.GetValueAsync().ConfigureAwait(false);
        }
        
        /// <summary>
        /// Load a camera parameter
        /// </summary>
        /// <param name="parameterName"></param>
        /// <returns></returns>
        public async Task<bool> LoadParameter(string parameterName)
        {
            var value = (await Gvcp.GetRegisterCategory(parameterName).ConfigureAwait(false));
            if (value == null)
            {
                return false;
            }

            cameraParametersCache[parameterName] = value;
            return true;
        }

        /// <summary>
        /// Obtain the parameter properties like name, description, tooltip
        /// </summary>
        /// <param name="parameterName">The name of the parameter</param>
        /// <returns></returns>
        public async Task<CategoryProperties> GetParameterProperties(string parameterName)
        {
            ICategory parameter = await GetParameter(parameterName).ConfigureAwait(false);
            if (parameter == null)
            {
                return null;
            }

            return parameter.CategoryProperties;
        }
        
        /// <summary>
        /// Obtain the minimum value allowed for the parameter. 0 if the parameter does not support it.
        /// </summary>
        /// <param name="parameterName">The name of the parameter</param>
        /// <returns></returns>
        public async Task<long> GetParameterMinValue(string parameterName)
        {
            ICategory parameter = await GetParameter(parameterName).ConfigureAwait(false);
            
            if (parameter == null)
            {
                return 0;
            }

            if (parameter.PMin == null)
            {
                return 0;
            }
            
            var result = await parameter.PMin.GetValueAsync().ConfigureAwait(false);
            return result ?? 0;
        }
        
        /// <summary>
        /// Obtain the maximum value allowed for the parameter. 0 if the parameter does not support it.
        /// </summary>
        /// <param name="parameterName">The name of the parameter</param>;
        /// <returns></returns>
        public async Task<long> GetParameterMaxValue(string parameterName)
        {
            ICategory parameter = await GetParameter(parameterName).ConfigureAwait(false);
            
            if (parameter == null)
            {
                return 0;
            }

            if (parameter.PMax == null)
            {
                return 0;
            }
            
            var result = await parameter.PMax.GetValueAsync().ConfigureAwait(false);
            return result ?? 0;
        }
        
        /// <summary>
        /// Get the description of the parameter
        /// </summary>
        /// <param name="parameterName">The name of the parameter</param>
        /// <returns></returns>
        public async Task<ICategory> GetParameter(string parameterName)
        {
            if (!cameraParametersCache.ContainsKey(parameterName) && ! await LoadParameter(parameterName).ConfigureAwait(false))
            {
                return null;
            }

            return cameraParametersCache[parameterName];
        }

        /// <summary>
        /// Set the value of a camera paramter
        /// </summary>
        /// <param name="parameterName">The name of the parameter to change</param>
        /// <param name="value">the new value to set</param>
        /// <returns></returns>
        public async Task<bool> SetCameraParameter(string parameterName, long value)
        {
            if (!cameraParametersCache.ContainsKey(parameterName) && ! await LoadParameter(parameterName).ConfigureAwait(false))
            {
                return false;
            }
            
            var result  = await cameraParametersCache[parameterName].PValue.SetValueAsync(value).ConfigureAwait(false) as GvcpReply;
            return result.Status == GvcpStatus.GEV_STATUS_SUCCESS;
        }

        /// <summary>
        /// Sets a float parameter (or an integer one, rounded). Keeps the fraction for Float, FloatReg and Converter nodes.
        /// </summary>
        /// <param name="parameterName">The parameter name, for example ExposureTime.</param>
        /// <param name="value">The value in the unit of the parameter (see <see cref="GetParameterUnit"/>).</param>
        /// <returns>True when the camera accepted it.</returns>
        public async Task<bool> SetCameraParameter(string parameterName, double value)
        {
            var parameter = await GetParameter(parameterName).ConfigureAwait(false);
            if (parameter == null)
            {
                return false;
            }

            IReplyPacket reply;
            if (parameter is IDoubleValue doubleValue)
            {
                reply = await doubleValue.SetDoubleValueAsync(value).ConfigureAwait(false);
            }
            else if (parameter.PValue != null)
            {
                reply = await DoubleValue.WriteAsync(parameter.PValue, value).ConfigureAwait(false);
            }
            else
            {
                return false;
            }
            return (reply as GvcpReply)?.IsSuccess == true;
        }

        /// <summary>
        /// Sets a boolean parameter.
        /// </summary>
        /// <param name="parameterName">The parameter name, for example ChunkModeActive.</param>
        /// <param name="value">The value.</param>
        /// <returns>True when the camera accepted it.</returns>
        public async Task<bool> SetCameraParameter(string parameterName, bool value)
        {
            var parameter = await GetParameter(parameterName).ConfigureAwait(false);
            if (parameter == null)
            {
                return false;
            }

            IReplyPacket reply;
            if (parameter is IBoolean boolean)
            {
                reply = await boolean.SetValueAsync(value).ConfigureAwait(false);
            }
            else if (parameter.PValue != null)
            {
                reply = await parameter.PValue.SetValueAsync(value ? 1 : 0).ConfigureAwait(false);
            }
            else
            {
                return false;
            }
            return (reply as GvcpReply)?.IsSuccess == true;
        }

        /// <summary>
        /// Sets an enumeration parameter by entry name.
        /// </summary>
        /// <param name="parameterName">The parameter name, for example ChunkSelector.</param>
        /// <param name="entryName">The entry name, for example Timestamp.</param>
        /// <returns>True when the entry exists and the camera accepted it.</returns>
        public async Task<bool> SetCameraParameter(string parameterName, string entryName)
        {
            if (await GetParameter(parameterName).ConfigureAwait(false) is not IEnumeration enumeration)
            {
                return false;
            }

            var entries = enumeration.GetEntries();
            if (entries == null || !entries.TryGetValue(entryName, out var entry))
            {
                return false;
            }
            var reply = await enumeration.SetValueAsync(entry.Value).ConfigureAwait(false);
            return (reply as GvcpReply)?.IsSuccess == true;
        }

        /// <summary>
        /// Reads a parameter as the given type: bool, double, float, an integer type or an enum.
        /// Float parameters keep their fraction when read as double or float.
        /// </summary>
        /// <typeparam name="T">The type to read.</typeparam>
        /// <param name="parameterName">The parameter name.</param>
        /// <returns>The value, or null when the parameter is missing or the camera did not answer.</returns>
        /// <exception cref="NotSupportedException">For other types.</exception>
        /// <exception cref="OverflowException">When the value does not fit the integer type.</exception>
        public async Task<T?> GetParameterValue<T>(string parameterName) where T : struct
        {
            var type = typeof(T);
            if (type == typeof(bool))
            {
                var flag = await GetBooleanAsync(parameterName).ConfigureAwait(false);
                return flag is bool b ? (T)(object)b : null;
            }
            if (type == typeof(double) || type == typeof(float))
            {
                var number = await GetDoubleAsync(parameterName).ConfigureAwait(false);
                if (number is not double d) return null;
                return type == typeof(double) ? (T)(object)d : (T)(object)(float)d;
            }

            var integer = await GetParameterValue(parameterName).ConfigureAwait(false);
            if (integer is not long value)
            {
                return null;
            }
            if (type.IsEnum)
            {
                return (T)Enum.ToObject(type, value);
            }
            object converted = Type.GetTypeCode(type) switch
            {
                TypeCode.Int64 => value,
                TypeCode.Int32 => checked((int)value),
                TypeCode.UInt32 => checked((uint)value),
                TypeCode.UInt64 => checked((ulong)value),
                TypeCode.Int16 => checked((short)value),
                TypeCode.UInt16 => checked((ushort)value),
                TypeCode.Byte => checked((byte)value),
                TypeCode.SByte => checked((sbyte)value),
                _ => throw new NotSupportedException($"GetParameterValue<{type.Name}> is not supported"),
            };
            return (T)converted;
        }

        /// <summary>
        /// Minimum of a float parameter (0 when it has none).
        /// </summary>
        public async Task<double> GetFloatParameterMinValue(string parameterName)
        {
            var parameter = await GetParameter(parameterName).ConfigureAwait(false);
            if (parameter is IFloat floatParameter)
            {
                return await floatParameter.GetMinAsync().ConfigureAwait(false);
            }
            return await DoubleValue.ReadAsync(parameter?.PMin!).ConfigureAwait(false) ?? 0;
        }

        /// <summary>
        /// Maximum of a float parameter (0 when it has none).
        /// </summary>
        public async Task<double> GetFloatParameterMaxValue(string parameterName)
        {
            var parameter = await GetParameter(parameterName).ConfigureAwait(false);
            if (parameter is IFloat floatParameter)
            {
                return await floatParameter.GetMaxAsync().ConfigureAwait(false);
            }
            return await DoubleValue.ReadAsync(parameter?.PMax!).ConfigureAwait(false) ?? 0;
        }

        /// <summary>
        /// Unit of a float or integer parameter from the camera XML, for example "us" or "dB". Null when it has none.
        /// </summary>
        public async Task<string?> GetParameterUnit(string parameterName)
        {
            var parameter = await GetParameter(parameterName).ConfigureAwait(false);
            var unit = parameter switch
            {
                IFloat floatParameter => floatParameter.GetUnit(),
                IInteger integerParameter => integerParameter.GetUnit(),
                _ => null,
            };
            return string.IsNullOrEmpty(unit) ? null : unit;
        }

        private async Task<double?> GetDoubleAsync(string parameterName)
        {
            var parameter = await GetParameter(parameterName).ConfigureAwait(false);
            if (parameter is IDoubleValue doubleValue)
            {
                return await doubleValue.GetDoubleValueAsync().ConfigureAwait(false);
            }
            return await DoubleValue.ReadAsync(parameter?.PValue!).ConfigureAwait(false);
        }

        private async Task<bool?> GetBooleanAsync(string parameterName)
        {
            var parameter = await GetParameter(parameterName).ConfigureAwait(false);
            if (parameter is IBoolean boolean)
            {
                return await boolean.GetValueAsync().ConfigureAwait(false);
            }
            if (parameter?.PValue == null)
            {
                return null;
            }
            var value = await parameter.PValue.GetValueAsync().ConfigureAwait(false);
            return value is long v ? v != 0 : null;
        }

        /// <summary>
        /// It reads all the parameters from the camera
        /// </summary>
        /// <returns></returns>
        public async Task<bool> SyncParameters(int syncAttempts = 1)
        {
            await syncLock.WaitAsync().ConfigureAwait(false);
            try
            {
                if (!await Gvcp.ReadXmlFileAsync(IP))
                    return false;

                Width = (uint)await GetParameterValue(nameof(RegisterName.Width)).ConfigureAwait(false);
                Height = (uint)await GetParameterValue(nameof(RegisterName.Height)).ConfigureAwait(false);
                OffsetX = (uint)await GetParameterValue(nameof(RegisterName.OffsetX)).ConfigureAwait(false);
                OffsetY = (uint)await GetParameterValue(nameof(RegisterName.OffsetY)).ConfigureAwait(false);
                PixelFormat = (PixelFormat)(uint)await GetParameterValue(nameof(RegisterName.PixelFormat)).ConfigureAwait(false);
                bytesPerPixel = (uint)PixelFormatToBytesPerPixel(PixelFormat);
                
                return true;
            }
            catch (Exception ex)
            {
                Updates?.Invoke(UpdateType.ConnectionIssue, ex.Message);
            }
            finally
            {
                syncLock.Release();
            }
            return false;
        }

        private async void CameraIpChanged(object sender, EventArgs e)
        {
            cameraParametersCache.Clear();
            await SyncParameters().ConfigureAwait(false);
        }

        private void Init()
        {
            MotorController = new MotorControl();
            SetRxIP();
            Gvcp.CameraIpChanged += CameraIpChanged;
        }

        private static int PixelFormatToBytesPerPixel(PixelFormat pixelFormat)
        {
            return PixelFormatInfo.BytesPerPixel(pixelFormat);
        }

        private void SetRxBuffer()
        {
            if (rawBytes != null)
            {
                Array.Clear(rawBytes, 0, rawBytes.Length);
            }

            if (!IsRawFrame && PixelFormatInfo.IsBayer(PixelFormat))
            {
                rawBytes = new byte[Width * Height * 3];
            }
            else
            {
                rawBytes = new byte[PixelFormatInfo.FrameSize(PixelFormat, Width, Height)];
            }
        }

        private bool SetRxIP()
        {
            try
            {
                string ip = NetworkService.GetMyIp();
                if (string.IsNullOrEmpty(ip))
                {
                    return false;
                }
                RxIP = ip;
                return true;
            }
            catch (Exception ex)
            {
                Updates?.Invoke(UpdateType.ConnectionIssue, ex.Message);
                return false;
            }
        }

        private void SetupReceiver()
        {
            StreamReceiver ??= new StreamReceiverBufferswap();
            StreamReceiver.PacketSize = (int)Payload;
            StreamReceiver.IsPacketResendEnabled = IsPacketResendEnabled && IsPacketResendSupported;
            StreamReceiver.PacketResendRequested = (block, first, last, extended) => Gvcp.RequestPacketResend(block, first, last, extended);
            StreamReceiver.RxIP = RxIP;
            StreamReceiver.CameraIP = IP;
            StreamReceiver.CameraSourcePort = SCSPPort;
            StreamReceiver.ReceiveTimeoutInMilliseconds = ReceiveTimeoutInMilliseconds;
            StreamReceiver.IsMulticast = IsMulticast;
            StreamReceiver.MulticastIP = MulticastIP;
            StreamReceiver.PortRx = PortRx;
            StreamReceiver.MissingPacketTolerance = MissingPacketTolerance;
            StreamReceiver.Updates = Updates;
            StreamReceiver.FrameReady = FrameReady;
            StreamReceiver.FrameReceived = FrameReceived;
        }

        private void SetupRxThread()
        {
            StreamReceiver.StartRxThread();
        }
    }
}