using GenICam;
using GigeVision.Core.Enums;
using GigeVision.Core.Models;
using System;
using System.Collections.Generic;
using System.Net.Sockets;
using System.Threading.Tasks;

namespace GigeVision.Core.Interfaces
{
    /// <summary>
    /// General interface for GVCP Protocol
    /// </summary>
    public interface IGvcp
    {
        /// <summary>
        /// It can be used for any thing, to update fps to check devices (library use this for Heartbeat)
        /// </summary>
        EventHandler ElapsedOneSecond { get; set; }

        /// <summary>
        /// This event will be fired when camera IP is changed
        /// </summary>
        EventHandler CameraIpChanged { get; set; }

        /// <summary>
        /// Camera IP
        /// </summary>
        string CameraIp { get; set; }
        
        /// <summary>
        /// The socket read timeout in milliseconds. Set -1 for infinite timeout
        /// </summary>
        int ReceiveTimeoutInMilliseconds { get; set; }

        /// <summary>
        /// Controlling port for GVCP
        /// </summary>
        int PortControl { get; }

        /// <summary>
        /// Flag to keep the heartbeat of Gige Camera alive
        /// </summary>
        bool IsKeepingAlive { get; }

        /// <summary>
        /// Dictionary for registers
        /// </summary>
        public Dictionary<string, (IPValue pValue, IRegister register)> RegistersDictionary { get; set; }

        List<ICategory> CategoryDictionary { get; }

        /// <summary>
        /// Write Register: it will send the GVCP command to the specified socket
        /// </summary>
        /// <param name="socket">Socket already connected with the camera IP</param>
        /// <param name="registerAddress">Address of register [4 hex bytes]</param>
        /// <param name="valueToWrite">Value to write on register</param>
        /// <returns></returns>
        Task<GvcpReply> WriteRegisterAsync(UdpClient socket, byte[] registerAddress, uint valueToWrite);

        /// <summary>
        /// Write Register: it will send the GVCP command to the specified socket
        /// </summary>
        /// <param name="socket">Socket already connected with the camera IP</param>
        /// <param name="registerAddress">
        /// Address of register [Hex string "0x014578a0", "14578a0" both format are valid]
        /// </param>
        /// <param name="valueToWrite">Value to write on register</param>
        Task<GvcpReply> WriteRegisterAsync(UdpClient socket, string registerAddress, uint valueToWrite);

        /// <summary>
        /// Write Register: it will send the GVCP command to the specified IP, take control first
        /// then leave the control
        /// </summary>
        /// <param name="Ip">Camera IP</param>
        /// <param name="registerAddress">Address of register [4 hex bytes]</param>
        /// <param name="valueToWrite">Value to write on register</param>
        Task<GvcpReply> WriteRegisterAsync(string Ip, byte[] registerAddress, uint valueToWrite);

        /// <summary>
        /// Write Register: it will send the GVCP command to the specified IP, take control first
        /// then leave the control
        /// </summary>
        /// <param name="Ip">Camera IP</param>
        /// <param name="registerAddress">
        /// Address of register [Hex string "0x014578a0", "14578a0" both format are valid]
        /// </param>
        /// <param name="valueToWrite">Value to write on register</param>
        Task<GvcpReply> WriteRegisterAsync(string Ip, string registerAddress, uint valueToWrite);

        /// <summary>
        /// Write Register: it will send the GVCP command to the specified IP, take control first
        /// then leave the control
        /// </summary>
        /// <param name="registerAddress">Address of register [4 hex bytes]</param>
        /// <param name="valueToWrite">Value to write on register</param>
        Task<GvcpReply> WriteRegisterAsync(byte[] registerAddress, uint valueToWrite);

        /// <summary>
        /// Write Register: it will send the GVCP command to the IP that is supposed to be already
        /// assigned then leave the control
        /// </summary>
        /// <param name="registerAddress">Address of register [4 hex bytes]</param>
        /// <param name="valueToWrite">Value to write on register</param>
        Task<GvcpReply> WriteRegisterAsync(string registerAddress, uint valueToWrite);

        /// <summary>
        /// Write Register: it will send the GVCP command to the specified socket
        /// </summary>
        /// <param name="socket">Socket already connected with the camera IP</param>
        /// <param name="registerAddress">
        /// Address of register array [Hex string "0x014578a0", "14578a0" both format are valid]
        /// </param>
        /// <param name="valuesToWrite">Values to write on register</param>
        Task<GvcpReply> WriteRegisterAsync(UdpClient socket, string[] registerAddress, uint[] valuesToWrite);

        /// <summary>
        /// Write Register: it will send the GVCP command to the specified IP, take control first
        /// then leave the control
        /// </summary>
        /// <param name="Ip">Camera IP</param>
        /// <param name="registerAddress">
        /// Address of register [Hex string "0x014578a0", "14578a0" both format are valid]
        /// </param>
        /// <param name="valuesToWrite">Value to write on register</param>
        Task<GvcpReply> WriteRegisterAsync(string Ip, string[] registerAddress, uint[] valuesToWrite);

        /// <summary>
        /// Write Register: it will send the GVCP command to the IP that is supposed to be already
        /// assigned then leave the control
        /// </summary>
        /// <param name="registerAddress">Address of register [4 hex bytes]</param>
        /// <param name="valuesToWrite">Value to write on register</param>
        Task<GvcpReply> WriteRegisterAsync(string[] registerAddress, uint[] valuesToWrite);

        /// <summary>
        /// Write Register: it will send the GVCP command to the IP that is supposed to be already
        /// assigned then leave the control
        /// </summary>
        /// <param name="register">Fixed GigE registers</param>
        /// <param name="valueToWrite">Value to write on register</param>
        Task<GvcpReply> WriteRegisterAsync(GvcpRegister register, uint valueToWrite);

        /// <summary>
        /// Write Register: it will send the GVCP command to the specified IP, take control first
        /// assigned then leave the control
        /// </summary>
        /// <param name="Ip">Camera IP</param>
        /// <param name="register">Fixed GigE registers</param>
        /// <param name="valueToWrite">Value to write on register</param>
        Task<GvcpReply> WriteRegisterAsync(string Ip, GvcpRegister register, uint valueToWrite);

        /// <summary>
        /// Write Register: it will send the GVCP command to the specified IP, take control first
        /// assigned then leave the control
        /// </summary>
        /// <returns>Command Status</returns>
        Task<GvcpReply> WriteRegisterAsync(UdpClient socket, GvcpRegister register, uint valueToWrite);

        /// <summary>
        /// Read Register
        /// </summary>
        /// <returns>Acknowledgment</returns>
        Task<GvcpReply> ReadRegisterAsync(GvcpRegister register);

        /// <summary>
        /// Read Register
        /// </summary>
        /// <returns>Acknowledgment</returns>
        Task<GvcpReply> ReadRegisterAsync(string Ip, GvcpRegister register);

        /// <summary>
        /// Read Register
        /// </summary>
        /// <returns>Acknowledgment</returns>
        Task<GvcpReply> ReadRegisterAsync(string Ip, byte[] registerAddress);

        /// <summary>
        /// Read Register
        /// </summary>
        /// <returns>Acknowledgment</returns>
        Task<GvcpReply> ReadRegisterAsync(string Ip, string registerAddress);

        /// <summary>
        /// Read Register
        /// </summary>
        /// <returns>Acknowledgment</returns>
        Task<GvcpReply> ReadRegisterAsync(byte[] registerAddressOrKey);

        /// <summary>
        /// Read Register
        /// </summary>
        /// <returns>Acknowledgment</returns>
        Task<GvcpReply> ReadRegisterAsync(string registerAddressOrKey);

        /// <summary>
        /// Read Register
        /// </summary>
        /// <returns>Acknowledgment</returns>
        Task<GvcpReply> ReadRegisterAsync(string Ip, string[] registerAddresses);

        /// <summary>
        /// Read Register
        /// </summary>
        /// <returns>Acknowledgment</returns>
        Task<GvcpReply> ReadRegisterAsync(string[] registerAddresses);

        /// <summary>
        /// Read Memory Address
        /// </summary>
        /// <param name="ip"></param>
        /// <param name="memoryAddress"></param>
        /// <returns></returns>
        Task<GvcpReply> ReadMemoryAsync(string ip, byte[] memoryAddress, ushort count);

        /// <summary>
        /// Read Memory Address
        /// </summary>
        /// <param name="memoryAddressOrKey"></param>
        /// <returns></returns>
        Task<GvcpReply> ReadMemoryAsync(string memoryAddressOrKey, ushort count);

        /// <summary>
        /// Write Memory
        /// </summary>
        /// <param name="registerAddress"></param>
        /// <param name="valueToWrite"></param>
        /// <returns></returns>
        Task<GvcpReply> WriteMemoryAsync(string memoryAddress, uint valueToWrite);

        /// <summary>
        /// Read all Register
        /// </summary>
        /// <returns>Dictionary of registers</returns>
        Task ReadAllRegisterAddressFromCameraAsync(string cameraIp);

        /// <summary>
        /// Read all Register
        /// </summary>
        /// <returns>Dictionary of registers</returns>
        Task ReadAllRegisterAddressFromCameraAsync();

        /// <summary>
        /// Read all Register
        /// </summary>
        /// <param name="gvcp"></param>
        /// <returns></returns>
        Task ReadAllRegisterAddressFromCameraAsync(IGvcp gvcp);

        /// <summary>
        /// Forces the IP of camera to be changed to the given IP
        /// </summary>
        /// <param name="macAddress">MAC address of the camera</param>
        /// <param name="iPToSet">IP of camera that needs to be set</param>
        /// <returns>Success Status</returns>
        Task<bool> ForceIPAsync(byte[] macAddress, string iPToSet, string netmask);

        /// <summary>
        /// Forces the IP of camera to be changed to the given IP
        /// </summary>
        /// <param name="macAddress">MAC address of the camera</param>
        /// <param name="iPToSet">IP of camera that needs to be set</param>
        /// <returns>Success Status</returns>
        Task<bool> ForceIPAsync(string macAddress, string iPToSet, string netmask);

        /// <summary>
        /// It will get all the devices from the network and then fires the event for updated list
        /// </summary>
        /// <param name="listUpdated">Event that will be fired once list is ready</param>
        /// <param name="networkIP">Network IP to listen to</param>
        void GetAllGigeDevicesInNetworkAsnyc(Action<List<CameraInformation>> listUpdated, string networkIP = "");

        /// <summary>
        /// It will broadcast discovery command and get all the available devices in the network
        /// </summary>
        /// <param name="networkIP">Network IP to listen to</param>
        /// <returns>List of Camera Information</returns>
        Task<List<CameraInformation>> GetAllGigeDevicesInNetworkAsnyc(string networkIP = "");

        /// <summary>
        /// Check camera status
        /// </summary>
        /// <param name="ip">IP Camera</param>
        /// <returns>Camera Status: Available/InControl or Unavailable</returns>
        Task<CameraStatus> CheckCameraStatusAsync(string ip);

        /// <summary>
        /// Check camera status
        /// </summary>
        /// <returns>Camera Status: Available/InControl or Unavailable</returns>
        Task<CameraStatus> CheckCameraStatusAsync();

        /// <summary>
        /// Take control of camera
        /// </summary>
        /// <param name="KeepAlive">If true it will keep the heartbeat alive</param>
        /// <returns>Control Status</returns>
        Task<bool> TakeControl(bool KeepAlive = true);

        /// <summary>
        /// It will leave the control of the camera CCP=0
        /// </summary>
        /// <returns>Leave Status</returns>
        Task<bool> LeaveControl();

        /// <summary>
        /// Get register
        /// </summary>
        /// <param name="name"></param>
        /// <returns></returns>
        Task<(IPValue pValue, IRegister register)> GetRegister(string name);

        /// <summary>
        /// Get paramter descriptor
        /// </summary>
        /// <param name="name"></param>
        /// <returns></returns>
        Task<ICategory> GetRegisterCategory(string name);

        /// <summary>
        /// Reads xml file
        /// </summary>
        /// <param name="ip">Camera IP</param>
        /// <returns></returns>
        Task<bool> ReadXmlFileAsync(string ip = null);

        /// <summary>
        /// Reads xml file
        /// </summary>
        /// <param name="path">path</param>
        /// <param name="ip">Camera IP</param>
        /// <returns></returns>
        Task SaveXmlFileFromCamera(string path, string ip = null);

        /// <summary>
        /// Sycnronization check for xml file loading
        /// </summary>
        bool IsLoadingXml { get; }

        /// <summary>
        /// Xml file loaded check
        /// </summary>
        bool IsXmlFileLoaded { get; }
    
        /// <summary>
        /// GVCP port of the device, 3956 by default
        /// </summary>
        int PortGvcp { get; set; }

        /// <summary>
        /// True when this application holds the control privilege
        /// </summary>
        bool IsInControl { get; }

        /// <summary>
        /// Write one or more 32 bit registers on the current camera
        /// </summary>
        Task<GvcpReply> WriteRegistersAsync(uint[] addresses, uint[] values);

        /// <summary>
        /// Read one or more 32 bit registers on the current camera
        /// </summary>
        Task<GvcpReply> ReadRegistersAsync(params uint[] addresses);

        /// <summary>
        /// Read device memory of any length
        /// </summary>
        Task<GvcpReply> ReadMemoryAsync(string ip, uint address, int count);

        /// <summary>
        /// Write device memory of any length
        /// </summary>
        Task<GvcpReply> WriteMemoryAsync(uint address, byte[] data);

        /// <summary>
        /// Sends PACKETRESEND for a range of GVSP packets
        /// </summary>
        void RequestPacketResend(ulong blockId, uint firstPacketId, uint lastPacketId, bool extendedId, ushort streamChannel = 0);

        /// <summary>
        /// Reads the GVCP capability register
        /// </summary>
        Task<GvcpCapability> ReadCapabilitiesAsync();

        /// <summary>
        /// Unicast discovery of one device
        /// </summary>
        Task<CameraInformation?> DiscoverAsync(string ip, int port = 3956, int timeoutInMilliseconds = 500);
    }
}
