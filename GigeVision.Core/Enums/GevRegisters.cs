using System;

namespace GigeVision.Core.Enums
{
    /// <summary>
    /// GigE Vision bootstrap registers. These exist on every compliant device, whatever its GenICam XML says.
    /// Several names share one address because they are bit fields of the same 32 bit register.
    /// </summary>
    public enum GvcpRegister
    {
        VersionMajor = 0x0000,
        VersionMinor = 0x0000,
        DeviceModeIsBigEndian = 0x0004,
        DeviceModeCharacterSet = 0x0004,
        MACAddressHigh = 0x0008,
        MACAddressLow = 0x000C,
        SupportedIPConfigurationLLA = 0x0010,
        SupportedIPConfigurationDHCP = 0x0010,
        SupportedIPConfigurationPersistentIP = 0x0010,
        CurrentIPConfigurationLLA = 0x0014,
        CurrentIPConfigurationDHCP = 0x0014,
        CurrentIPConfigurationPersistentIP = 0x0014,
        CurrentIPAddress = 0x0024,
        CurrentSubnetMask = 0x0034,
        CurrentDefaultGateway = 0x0044,
        ManufacturerName = 0x0048,
        ModelName = 0x0068,
        DeviceVersion = 0x0088,
        ManufacturerInfo = 0x00A8,
        SerialNumber = 0x00D8,
        UserDefinedName = 0x00E8,
        FirstURL = 0x0200,
        SecondURL = 0x0400,
        NumberOfInterfaces = 0x0600,
        PersistentIPAddress = 0x064C,
        PersistentSubnetMask = 0x065C,
        PersistentDefaultGateway = 0x066C,
        LinkSpeed = 0x0670,
        MessageChannelCount = 0x0900,
        StreamChannelCount = 0x0904,
        NumberOfActionSignals = 0x0908,
        ActionDeviceKey = 0x090C,
        NumberOfActiveLinks = 0x0910,
        GvspCapability = 0x092C,
        MessageChannelCapability = 0x0930,
        GvcpCapability = 0x0934,
        SupportedOptionalCommandsUserDefinedName = 0x0934,
        SupportedOptionalCommandsSerialNumber = 0x0934,
        SupportedOptionalCommandsEVENTDATA = 0x0934,
        SupportedOptionalCommandsEVENT = 0x0934,
        SupportedOptionalCommandsPACKETRESEND = 0x0934,
        SupportedOptionalCommandsWRITEMEM = 0x0934,
        SupportedOptionalCommandsConcatenation = 0x0934,
        HeartbeatTimeout = 0x0938,
        TimestampTickFrequencyHigh = 0x093C,
        TimestampTickFrequencyLow = 0x0940,
        TimestampControl = 0x0944,
        TimestampValueHigh = 0x0948,
        TimestampValueLow = 0x094C,
        DiscoveryAckDelay = 0x0950,
        GvcpConfiguration = 0x0954,
        PendingTimeout = 0x0958,
        ControlSwitchoverKey = 0x095C,
        GvspConfiguration = 0x0960,
        PhysicalLinkConfigurationCapability = 0x0964,
        PhysicalLinkConfiguration = 0x0968,
        IeeE1588Status = 0x096C,
        ScheduledActionCommandQueueSize = 0x0970,
        GevCCP = 0x0A00,
        PrimaryApplicationPort = 0x0A04,
        PrimaryApplicationIPAddress = 0x0A14,
        MCPHostPort = 0x0B00,
        MCDA = 0x0B10,
        MCTT = 0x0B14,
        MCRC = 0x0B18,
        MCSP = 0x0B1C,

        /// <summary>Stream channel 0 port register (host port in the low 16 bits)</summary>
        GevSCPHostPort = 0x0D00,
        SCPInterfaceIndex = 0x0D00,
        SCPSFireTestPacket = 0x0D04,
        SCPSDoNotFragment = 0x0D04,
        SCPSBigEndian = 0x0D04,

        /// <summary>Stream channel 0 packet size register (packet size in the low 16 bits)</summary>
        GevSCPSPacketSize = 0x0D04,

        /// <summary>Stream channel 0 packet delay</summary>
        GevSCPD = 0x0D08,

        /// <summary>Stream channel 0 destination address</summary>
        GevSCDA = 0x0D18,

        /// <summary>Stream channel 0 source port (read only)</summary>
        GevSCSP = 0x0D1C,

        /// <summary>Stream channel 0 capability</summary>
        GevSCCFG = 0x0D20,
        GevSCC = 0x0D20,

        /// <summary>Stream channel 0 configuration (extended chunk, extended IDs...)</summary>
        GevSCConfiguration = 0x0D24,

        [Obsolete("Vendor specific address, not a GigE Vision bootstrap register. Use the GenICam feature instead")]
        IPConfigurationStatus = 0xA030,

        [Obsolete("Vendor specific address, not a GigE Vision bootstrap register. Use the GenICam feature instead")]
        TimestampCounterSelector = 0xB8DC,

        [Obsolete("Vendor specific address, not a GigE Vision bootstrap register. Use the GenICam feature instead")]
        TimestampSetSource = 0xB8DC,

        [Obsolete("Vendor specific address, not a GigE Vision bootstrap register. Use the GenICam feature instead")]
        TimestampSetActivation = 0xB8DC,

        [Obsolete("Vendor specific address, not a GigE Vision bootstrap register. Use the GenICam feature instead")]
        TimestampResetSource = 0xB8DC,

        [Obsolete("Vendor specific address, not a GigE Vision bootstrap register. Use the GenICam feature instead")]
        TimestampResetActivation = 0xB8DC,

        [Obsolete("Vendor specific address, not a GigE Vision bootstrap register. Use the GenICam feature instead")]
        TimestampValueAtSet = 0xB8E0,

        [Obsolete("Vendor specific address, not a GigE Vision bootstrap register. Use the GenICam feature instead")]
        UserSetLoadUserSet1 = 0xD368,
    }
}
