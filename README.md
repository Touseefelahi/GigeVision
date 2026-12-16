# GigeVision

[![GigeVision.Core](https://img.shields.io/nuget/v/GigeVision.Core?label=GigeVision.Core)](https://www.nuget.org/packages/GigeVision.Core)
[![GenICam](https://img.shields.io/nuget/v/GenICam?label=GenICam)](https://www.nuget.org/packages/GenICam)
[![Build](https://github.com/Touseefelahi/GigeVision/actions/workflows/nuget.yml/badge.svg)](https://github.com/Touseefelahi/GigeVision/actions/workflows/nuget.yml)
[![License](https://img.shields.io/badge/license-Apache--2.0-blue)](https://github.com/Touseefelahi/GigeVision/blob/master/LICENSE)

A GigE Vision library for .NET, written in plain C# with no vendor SDK. It finds cameras on the network,
reads and writes their registers and GenICam features, and receives the image stream.

- **GVCP** (control): discovery, ForceIP, read and write registers and memory, control and heartbeat.
  Replies are matched by acknowledge id, lost commands are retried, and PENDING_ACK is handled.
- **GVSP** (streaming): standard and extended ids (64 bit block ids), packets out of order, packet resend,
  a large socket buffer, and frames delivered on their own thread so a slow handler does not make the receiver lose packets.
- **GenICam**: reads the camera XML and gives you every feature (integer, float, enumeration, command, string, boolean).
  Float features keep their fraction and unit, also through Converter and SwissKnife nodes.
- **Extras**: chunk data, vendor and compressed pixel formats with readable names, inter packet delay.
- **PixelConverter**: mono, Bayer, packed 10/12 bit, RGB and YUV to BGRA for display.
- Optional packages for OpenCV (Emgu CV), Avalonia and WPF.

## Install

| Package | What it is | Targets |
| --- | --- | --- |
| [GigeVision.Core](https://www.nuget.org/packages/GigeVision.Core) | The library: GVCP, GVSP, camera class, pixel conversion | .NET 6, 8, 10 |
| [GenICam](https://www.nuget.org/packages/GenICam) | GenICam XML and features (Core already depends on it) | .NET 6, 8, 10 |
| [GigeVision.OpenCV](https://www.nuget.org/packages/GigeVision.OpenCV) | Stream receiver that fills Emgu CV `Mat`s, with demosaic | .NET 6, 8, 10 |
| [GigeVision.Avalonia](https://www.nuget.org/packages/GigeVision.Avalonia) | Avalonia image viewer and device control panel | .NET 8, 10 |
| [Gige.DeviceControl.Wpf](https://www.nuget.org/packages/Gige.DeviceControl.Wpf) | WPF device feature tree | .NET 6, 8, 10 (Windows) |

```
dotnet add package GigeVision.Core
dotnet add package GigeVision.OpenCV
dotnet add package GigeVision.Avalonia
dotnet add package Gige.DeviceControl.Wpf
```

Most apps only need `GigeVision.Core`. Add the others if you use OpenCV, Avalonia or WPF.
For OpenCV you also need an Emgu CV runtime package for your platform, for example `Emgu.CV.runtime.windows`.

## Quick start

Find the first camera, stream for 5 seconds, then stop.

```csharp
using GigeVision.Core.Services;

using var gvcp = new Gvcp();
var cameras = await gvcp.GetAllGigeDevicesInNetworkAsnyc();
if (cameras.Count == 0) return;

gvcp.CameraIp = cameras[0].IP;
var camera = new Camera(gvcp);
camera.FrameReady += (sender, rawFrame) =>
{
    // One full frame. The buffer is reused, so copy it if you keep it.
    Console.WriteLine($"Frame of {rawFrame.Length} bytes");
};

if (await camera.StartStreamAsync())
{
    await Task.Delay(5000);
    await camera.StopStream();
}
```

`StartStreamAsync` reads the camera XML, takes control, picks the packet size from the network MTU,
turns on packet resend when the camera supports it, and starts acquisition.
`StopStream` sends AcquisitionStop and gives control back.

## Examples

All examples below are also in [GigeVision.Tests/ReadmeExamples.cs](https://github.com/Touseefelahi/GigeVision/blob/master/GigeVision.Tests/ReadmeExamples.cs),
so they are compiled on every build. Most of them use these namespaces:

```csharp
using GenICam;
using GigeVision.Core.Enums;
using GigeVision.Core.Imaging;
using GigeVision.Core.Services;
using System.Text;
```

The OpenCV example also needs `using Emgu.CV;` and `using GigeVision.OpenCV;`.

### Find cameras

```csharp
using var gvcp = new Gvcp();
var cameras = await gvcp.GetAllGigeDevicesInNetworkAsnyc();
foreach (var info in cameras)
{
    Console.WriteLine($"{info.ManufacturerName} {info.Model} ({info.SerialNumber}) at {info.IP}, found on PC address {info.NetworkIP}");
}

// A camera behind a router, or one you already know the IP of
var one = await gvcp.DiscoverAsync("192.168.10.99");
```

Discovery is a broadcast on every network card. The method name has a typo (`Asnyc`); it is kept so existing code still builds.

### Read a register

```csharp
using var gvcp = new Gvcp { CameraIp = "192.168.10.99" };

var reply = await gvcp.ReadRegisterAsync(GvcpRegister.GevSCPSPacketSize);
if (reply.IsSuccess)
{
    Console.WriteLine($"0x0D04 = 0x{reply.RegisterValue:X8}");
}

// The same register by address
var sameReply = await gvcp.ReadRegisterAsync("0x0D04");
```

### Take control and write a register

A camera accepts writes only from the application that has control. `TakeControl()` gets it and keeps it
alive with a heartbeat until you call `LeaveControl()`. Pass `false` if you do not want the heartbeat.

```csharp
using var gvcp = new Gvcp { CameraIp = "192.168.10.99" };

if (!await gvcp.TakeControl())
{
    throw new Exception("Another application has control of the camera");
}

var reply = await gvcp.WriteRegisterAsync(GvcpRegister.GevSCPD, 1000);
Console.WriteLine(reply.IsSuccess ? "Written" : $"Failed: {reply.Status}");

await gvcp.LeaveControl();
```

### Read memory

```csharp
using var gvcp = new Gvcp { CameraIp = "192.168.10.99" };

// 32 bytes from 0x0048, the manufacturer name in the bootstrap registers
var reply = await gvcp.ReadMemoryAsync(gvcp.CameraIp, 0x0048, 32);
if (reply.IsSuccess)
{
    Console.WriteLine(Encoding.ASCII.GetString(reply.MemoryValue).TrimEnd('\0'));
}
```

Long reads are split into several commands for you. `WriteMemoryAsync(address, bytes)` works the same way.

### Get and set GenICam features

Feature names come from the camera XML. Most cameras use the standard names (`ExposureTime`, `Gain`, `Width`...),
but some older ones use others, for example `ExposureTimeAbs`.

```csharp
using var gvcp = new Gvcp { CameraIp = "192.168.10.99" };

// Downloads the GenICam XML from the camera and reads it
if (!await gvcp.ReadXmlFileAsync())
{
    return;
}

// Float feature
if (await gvcp.GetRegisterCategory("ExposureTime") is IFloat exposure)
{
    Console.WriteLine($"Exposure {await exposure.GetValueAsync()} {exposure.GetUnit()}, max {await exposure.GetMaxAsync()}");

    if (await gvcp.TakeControl())
    {
        await exposure.SetValueAsync(5000);
        await gvcp.LeaveControl();
    }
}

// Integer feature
if (await gvcp.GetRegisterCategory("Width") is IInteger width)
{
    Console.WriteLine($"Width {await width.GetValueAsync()} (min {await width.GetMinAsync()}, max {await width.GetMaxAsync()})");
}

// Enumeration feature: list the choices
if (await gvcp.GetRegisterCategory("PixelFormat") is IEnumeration pixelFormat)
{
    foreach (var name in pixelFormat.GetEntries().Keys)
    {
        Console.WriteLine(name);
    }
}

// Any feature by name, value as a number
var (pValue, _) = await gvcp.GetRegister("Height");
long? height = await pValue.GetValueAsync();
```

Commands such as `AcquisitionStart` are `ICommand` and have `Execute()`. To see every feature, look at
`gvcp.CategoryDictionary` after `ReadXmlFileAsync`, or use the Avalonia or WPF device control.

### Features by type through the camera

`Camera` can read a feature as the type you want and write it with the matching overload.

```csharp
using var gvcp = new Gvcp { CameraIp = "192.168.10.99" };
var camera = new Camera(gvcp);
if (!await camera.SyncParameters() || !await gvcp.TakeControl())
{
    return;
}

double? exposure = await camera.GetParameterValue<double>("ExposureTime");
string? unit = await camera.GetParameterUnit("ExposureTime");
await camera.SetCameraParameter("ExposureTime", 5000.0);       // double
await camera.SetCameraParameter("ReverseX", true);              // bool
await camera.SetCameraParameter("PixelFormat", "Mono8");       // enumeration entry by name
int? width = await camera.GetParameterValue<int>("Width");

await gvcp.LeaveControl();
```

More examples (chunk data, vendor pixel formats, packet delay, frame timestamps) are in
[docs/examples.md](https://github.com/Touseefelahi/GigeVision/blob/master/docs/examples.md).

### Streaming with frame details

`Camera.FrameReady` gives you only the bytes. For the block id, size, pixel format and lost packets,
use a receiver and its `FrameReceived` event.

```csharp
using var gvcp = new Gvcp { CameraIp = "192.168.10.99" };
var receiver = new StreamReceiverBufferswap();
var camera = new Camera(gvcp) { StreamReceiver = receiver };

receiver.FrameReceived += (sender, frame) =>
{
    // Runs on the library's delivery thread. frame.Buffer is reused after this returns.
    Console.WriteLine($"Block {frame.BlockId}: {frame.Width}x{frame.Height} {frame.PixelFormat}, " +
                      $"missing {frame.MissingPackets}, resent {frame.ResentPackets}");

    if (frame.IsComplete)
    {
        var bgra = new byte[frame.Width * frame.Height * 4];
        PixelConverter.ToBgra32(frame, bgra);
    }
};

// Leave the PC address out and the library picks the network card that routes to the camera
bool started = await camera.StartStreamAsync("192.168.10.221");
await Task.Delay(5000);
await camera.StopStream();
```

Keep the handler short. If it is slower than the camera, frames are dropped (see `receiver.FramesDroppedByConsumer`),
but the receiver does not lose packets because of it.
`Camera.FrameReceived` gives the same frames without creating the receiver yourself.

### Streaming to OpenCV

```csharp
using var gvcp = new Gvcp { CameraIp = "192.168.10.99" };
var receiver = new StreamReceiverOpenCv { Demosaic = true };
var camera = new Camera(gvcp) { StreamReceiver = receiver };

receiver.MatReady += (sender, e) =>
{
    // e.Mat is one of the receiver's ring buffers. Clone it if you keep it.
    using Mat copy = e.Mat.Clone();
};

await camera.StartStreamAsync();
```

### Force IP

Gives a camera a new IP, found by its MAC address. Useful when the camera is on another subnet and you cannot reach it.
The IP is lost when the camera restarts; set the persistent IP features to keep it.

```csharp
using var gvcp = new Gvcp();
var cameras = await gvcp.GetAllGigeDevicesInNetworkAsnyc();
if (cameras.Count > 0)
{
    bool done = await gvcp.ForceIPAsync(cameras[0].MacAddress, "192.168.10.243", "255.255.255.0");
    Console.WriteLine(done ? "IP changed" : "Camera did not answer");
}
```

## Samples and projects

| Project | What it is |
| --- | --- |
| [GigeVision.Core](https://github.com/Touseefelahi/GigeVision/tree/master/GigeVision.Core), [GenICam](https://github.com/Touseefelahi/GigeVision/tree/master/GenICam) | The library |
| [GigeVision.OpenCV](https://github.com/Touseefelahi/GigeVision/tree/master/GigeVision.OpenCV) | OpenCV (Emgu CV) receiver and `Mat` conversion |
| [GigeVision.Avalonia](https://github.com/Touseefelahi/GigeVision/tree/master/GigeVision.Avalonia) | Avalonia image viewer (zoom, pan, pixel value) and device control panel with raw register access |
| [DeviceControl.Wpf](https://github.com/Touseefelahi/GigeVision/tree/master/DeviceControl.Wpf) | WPF device feature tree |
| [GigeVisionLibrary.Test.Console](https://github.com/Touseefelahi/GigeVision/tree/master/GigeVisionLibrary.Test.Console) | Console sample: receives the stream and prints fps and losses |
| [GigeVisionLibrary.Avalonia](https://github.com/Touseefelahi/GigeVision/tree/master/GigeVisionLibrary.Avalonia) | Avalonia sample app: discovery, stream, record, snapshot, features |
| [GigeVisionLibrary.Test.Wpf](https://github.com/Touseefelahi/GigeVision/tree/master/GigeVisionLibrary.Test.Wpf) | WPF sample app (Windows) |
| [GigeVision.Tests](https://github.com/Touseefelahi/GigeVision/tree/master/GigeVision.Tests), [GenICam.Tests](https://github.com/Touseefelahi/GigeVision/tree/master/GenICam.Tests) | Unit tests, and end to end tests against a software camera |

Run the samples from the repository folder:

```
dotnet run --project GigeVisionLibrary.Test.Console -- 192.168.10.99 10
dotnet run --project GigeVisionLibrary.Avalonia
```

The console sample takes `[camera ip] [seconds] [gvcp port]`. Without an IP it uses the first camera it finds.

## Network tips

Most streaming problems are network settings, not code. Check these first.

- **Jumbo frames.** Set the MTU of the network card that the camera is on to 9000 (on Windows: adapter properties,
  "Jumbo Packet"; on Linux: `sudo ip link set eth0 mtu 9000`). The library reads the MTU and sets the packet size to match.
  Bigger packets mean far fewer packets per frame and less CPU.
- **Firewall.** The stream comes in as UDP on a port the PC opened, and firewalls often drop it. If discovery works but no
  frames arrive, allow your app through the firewall, or turn it off for the camera network card to test.
  The receiver also sends a small packet to the camera every 30 seconds so the firewall keeps the port open.
- **Receive buffer.** The receiver asks for a 64 MB socket buffer. Linux and macOS give less unless you raise the limit:
  `sudo sysctl -w net.core.rmem_max=67108864` on Linux, `sudo sysctl -w kern.ipc.maxsockbuf=67108864` on macOS.
  `receiver.ActualSocketBufferSize` shows what you really got. On Windows, also raise "Receive Buffers" in the
  network card driver settings.
- **Multiple network cards.** Put each camera on its own subnet, different from your office network. To use one card only,
  pass its IP: `GetAllGigeDevicesInNetworkAsnyc("192.168.10.221")` for discovery and `StartStreamAsync("192.168.10.221")`
  for the stream. If you leave it out, the library picks the card that routes to the camera.
- **No camera found.** If the camera is on a different subnet than the PC, discovery may still find it but you cannot talk
  to it. Use [Force IP](#force-ip) to move it into your subnet.

## Simulator

You do not need a real camera to run the tests. [GigeVision.Tests/Simulator](https://github.com/Touseefelahi/GigeVision/tree/master/GigeVision.Tests/Simulator)
is a small software camera (GVCP, GVSP, GenICam XML, test patterns) that the end to end tests start on loopback.

A standalone simulator app, with its own UI and support for loading a camera XML and streaming images or video,
is being built in a separate repository (GigeVision.Simulator). It is not public yet; a link will be added here when it is.

## Contributing

Issues and pull requests are welcome. See [CONTRIBUTING.md](https://github.com/Touseefelahi/GigeVision/blob/master/CONTRIBUTING.md)
for how to build and test. Releases to NuGet are described in [RELEASING.md](https://github.com/Touseefelahi/GigeVision/blob/master/RELEASING.md).

## License

The repository is under the [Apache License 2.0](https://github.com/Touseefelahi/GigeVision/blob/master/LICENSE).
The `GenICam` and `Gige.DeviceControl.Wpf` packages are published under MIT, as set in their package files.
