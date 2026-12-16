# GigeVision
GigE Vision implementation in C#: GVCP (control), GVSP (streaming) and GenICam (camera features), for .NET 6, 8 and 10 (GigeVision.Avalonia needs .NET 8 or newer).

## What is in version 3

- GVCP: acknowledge ids are matched, lost commands are retried, PENDING_ACK is honoured, one locked control channel (no heartbeat races)
- GVSP: standard and extended ids (GVSP 2.0, 64 bit block ids), out of order packets, **packet resend**, several receive threads,
  big socket buffer, frames delivered on their own thread so a slow consumer never makes the receiver lose packets
- GenICam: float features with units (Float, FloatReg, Converter and SwissKnife keep the fraction), typed feature access
  (`GetParameterValue<double>`, `SetCameraParameter` for long, double, bool and enum entries), safe writes of 8 and 16 bit
  or unaligned registers, vendor XML files that do not follow Basler naming (Cognex...), no Prism dependency
- GVSP extras: chunk data (`GvspFrame.TryGetChunks`), vendor and compressed pixel formats with readable names
  (`PixelFormatRegistry`), inter packet delay (`StreamPacketDelay`)
- `PixelConverter`: any common pixel format (mono, Bayer, packed 10/12 bit, RGB, YUV) to BGRA for display
- `GigeVision.Avalonia`: image viewer control (wheel zoom, fit, 1:1, pan, pixel position and value) and a device control panel
  that lists every feature of the camera XML with an editor, plus raw register read and write
- `DeviceControl.Wpf`: WPF device feature tree
- `GigeVision.OpenCV`: receiver that fills OpenCV (Emgu CV) Mats, with demosaic

## Projects

| Project | What it is |
| --- | --- |
| GigeVision.Core, GenICam | the library |
| DeviceControl.Wpf, GigeVision.Avalonia | device feature tree (WPF) and viewer + device control (Avalonia) |
| GigeVision.OpenCV | OpenCV (Emgu CV) receiver and Mat conversion |
| GigeVisionLibrary.Test.Wpf | WPF sample app |
| GigeVisionLibrary.Avalonia | Avalonia sample app (discovery, stream, record, snapshot, features) |
| GigeVisionLibrary.Test.Console | console sample: receives the stream and prints fps and losses |
| GigeVision.Tests, GenICam.Tests | unit tests, and end to end tests against a software camera (GigeVision.Tests/Simulator) |

Run the tests with `dotnet test GigeVision.Tests` (add `-p:TestAllFrameworks=true` to run them on .NET 6, 8 and 10). The console sample takes `[camera ip] [seconds] [gvcp port]`.

## Streaming in a few lines

    var gvcp = new Gvcp { CameraIp = "192.168.10.224" };
    var camera = new Camera(gvcp);
    camera.FrameReady += (sender, raw) => { /* raw bytes of one frame, copy them if you keep them */ };
    // or, with all the frame details (block id, timestamp, pixel format, missing packets, chunk data):
    // camera.FrameReceived += (sender, frame) => { ... };
    bool started = await camera.StartStreamAsync();   // packet size from the network MTU, resend on when the camera supports it
    ...
    await camera.StopStream();                         // AcquisitionStop, releases the camera

More examples (typed feature access with units, frame details, chunk data, vendor pixel formats, packet delay)
are in [docs/examples.md](docs/examples.md).

## How to use:

### Get all cameras in the network

    var camera = new Camera();
    var listOfDevices = await camera.Gvcp.GetAllGigeDevicesInNetworkAsnyc().ConfigureAwait();    

### Read Register   
        
    var gvcp = new Gvcp();
    gvcp.CameraIP = "192.168.10.99";
    var reply = await gvcp.ReadRegisterAsync("0x0D04");
    
### Write Register
To write register you must take the control by Writing 0x02 to CCP register, you can write it manually or use the TakeControl Method from library.
If succeeded it will give you control for the time that is set in Heartbeat Register, send True as a parameter to keep the control status alive

    var gvcp = new Gvcp
    {
        CameraIp = "192.168.10.99"
    };
    if (await gvcp.TakeControl()) //Send True as a parameter to keep alive
    {
        var reply = await gvcp.WriteRegisterAsync("0x0D04", 1000);
    }
    else
    {
        throw new Exception("Camera is already in control");
    }
                       
### Read Memory

    var gvcp = new Gvcp();
    gvcp.CameraIP = "192.168.10.99";
    var reply = await gvcp.ReadMemoryAsync("0x0D04", 500); //To read 500 bytes from memory address 0x0D04

Above mentioned samples are very basic, and in the Gvcp class there are too many method overloads for each function. Link here: https://github.com/Touseefelahi/GigeVision/blob/master/GigeVision.Core/Services/Gvcp.cs




## Direct Use for Streaming, For a camera of ip  192.168.10.224 we need to initialize the camera objects as below:

    var camera = new Camera { IP = "192.168.10.224" };
    
To Receive the stream raw bytes we need to subscribe to the frame ready event, Make sure to have the same interface as the camera, if you have multiple interfaces you need to define it explicitly when starting the stream 

    camera.FrameReady += FrameReady;

To start the stream we need to call the method StartStream as:

    //For multiple interfaces you can define the Rx IP as: (In this example 192.168.10.221 is the PC IP)    
    bool isStarted = await camera.StartStreamAsync("192.168.10.221").ConfigureAwait(false);

Once the frame is fully received the FrameReady event will be invoked

    private void FrameReady(object sender, byte[] e)
    {
      // e contains the raw data in bytes
    }
    

 ### Force IP - In this example we are setting the IP for first detected camera to fix IP to 192.168.10.243

    var camera = new Camera();
    var listOfDevices = await camera.Gvcp.GetAllGigeDevicesInNetworkAsnyc().ConfigureAwait(true);
    if (listOfDevices.Count > 0)
    {
        camera.Gvcp.ForceIPAsync(listOfDevices[0].MacAddress, "192.168.10.243");
    }


Simple WPF app example is here https://github.com/Touseefelahi/GigeVision/blob/master/GigeVisionLibrary.Test.Wpf/MainWindow.xaml.cs

There are some issues with the namespaces it is conflicting Services and Models, it will be fixed someday

## Releasing to NuGet

The `NuGet` GitHub Action builds, tests and packs GigeVision.Core, GenICam, GigeVision.OpenCV, GigeVision.Avalonia
and Gige.DeviceControl.Wpf. It publishes to nuget.org with Trusted Publishing:
a nuget.org policy for this repository and the workflow file `nuget.yml`, and the `NUGET_USER` secret (the nuget.org
profile name). No API key is stored.

- Tag a release: `git tag v3.0.1 && git push origin v3.0.1` publishes every package as 3.0.1.
- Or run the workflow by hand (Actions > NuGet > Run workflow) with a version, or with no version to use the
  `<Version>` in each .csproj. Versions that are already on the feed are skipped.
