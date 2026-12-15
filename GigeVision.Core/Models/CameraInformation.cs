using GigeVision.Core.Enums;

namespace GigeVision.Core.Models
{
    /// <summary>
    /// Discovery Packet Information for GigeCamera
    /// </summary>
    
    public class CameraInformation : BaseNotifyPropertyChanged
    {
        private string iP, networkIP;
        private CameraStatus status;

        /// <summary>
        /// Discovery Packet Information for GigeCamera
        /// </summary>
        public CameraInformation()
        {
            MacAddress = new byte[6];
        }

        /// <summary>
        /// Camera IP
        /// </summary>
        public string IP
        {
            get { return iP; }
            set
            {
                if (iP != value)
                {
                    iP = value;
                    OnPropertyChanged(nameof(IP));
                }
            }
        }

        /// <summary>
        /// Camera MAC address
        /// </summary>
        public string MAC { get; set; }

        /// <summary>
        /// Camera MAC address
        /// </summary>
        public byte[] MacAddress { get; set; }

        /// <summary>
        /// Device Manufacturer Name
        /// </summary>
        public string ManufacturerName { get; set; }

        /// <summary>
        /// Device Manufacture Specific Information
        /// </summary>
        public string ManufacturerSpecificInformation { get; set; }

        /// <summary>
        /// Camera Model
        /// </summary>
        public string Model { get; set; }

        /// <summary>
        /// Network IP
        /// </summary>
        public string NetworkIP
        {
            get { return networkIP; }
            set
            {
                if (networkIP != value)
                {
                    networkIP = value;
                    OnPropertyChanged(nameof(NetworkIP));
                }
            }
        }

        /// <summary>
        /// Device Serial number
        /// </summary>
        public string SerialNumber { get; set; }

        /// <summary>
        /// Device Status
        /// </summary>
        public CameraStatus Status
        {
            get { return status; }
            set
            {
                if (status != value)
                {
                    status = value;
                    OnPropertyChanged(nameof(Status));
                }
            }
        }

        /// <summary>
        /// Device User Defined Name
        /// </summary>
        public string UserDefinedName { get; set; }

        /// <summary>
        /// Device Version
        /// </summary>
        public string Version { get; set; }

        /// <summary>
        /// Subnet mask of the device
        /// </summary>
        public string SubnetMask { get; set; } = string.Empty;

        /// <summary>
        /// Default gateway of the device
        /// </summary>
        public string Gateway { get; set; } = string.Empty;

        /// <summary>
        /// GVCP port the device answered from (3956 for real devices)
        /// </summary>
        public int Port { get; set; } = 3956;

        /// <summary>
        /// GigE Vision specification version reported by the device (major.minor)
        /// </summary>
        public string SpecVersion { get; set; } = string.Empty;

        public override string ToString()
        {
            return IP;
        }
    }
}