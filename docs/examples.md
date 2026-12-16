# Examples

Short examples for the camera API. Feature names (ExposureTime, ReverseX, ChunkSelector...) come from the camera XML,
so check the names your camera uses. The software camera in `GigeVision.Tests/Simulator` has Width, Height, PixelFormat,
ExposureTime, Gain, ReverseX and TestPattern, and the tests in `CameraApiTests.cs` run the same calls against it.

Thanks to the onitgroup team (PR #135) for the first version of these examples and of the features below.

```csharp
using GigeVision.Core.Enums;
using GigeVision.Core.Models;
using GigeVision.Core.Services;
```

## Open a camera

```csharp
var camera = new Camera();
var devices = await camera.Gvcp.GetAllGigeDevicesInNetworkAsnyc();
var device = devices.FirstOrDefault() ?? throw new InvalidOperationException("No camera found");
camera.IP = device.IP;
camera.RxIP = device.NetworkIP;           // the network card that sees the camera
await camera.SyncParameters();            // loads the XML and reads Width, Height, PixelFormat...
Console.WriteLine($"{camera.Width} x {camera.Height} {camera.PixelFormatName}");
```

Writes need the camera control. `StartStreamAsync` takes it for you; to change features before streaming call
`await camera.Gvcp.TakeControl()` first and `await camera.Gvcp.LeaveControl()` when done.

## Read and write features

`GetParameterValue<T>` reads a feature as `bool`, `double`, `float`, any integer type or an enum.
`SetCameraParameter` has overloads for `long`, `double`, `bool` and enumeration entry names.

```csharp
// Integer
long? width = await camera.GetParameterValue<long>("Width");
long min = await camera.GetParameterMinValue("Width");
long max = await camera.GetParameterMaxValue("Width");
await camera.SetCameraParameter("Width", Math.Clamp(1280, min, max));

// Float, with its unit. Float, FloatReg, Converter and SwissKnife nodes keep the fraction,
// so 1234.5 us stays 1234.5 (it used to come back as 1234).
double? exposure = await camera.GetParameterValue<double>("ExposureTime");
string? unit = await camera.GetParameterUnit("ExposureTime");        // "us"
double maxExposure = await camera.GetFloatParameterMaxValue("ExposureTime");
await camera.SetCameraParameter("ExposureTime", 5000.0);              // note the .0: the double overload

// Boolean
bool? reverse = await camera.GetParameterValue<bool>("ReverseX");
await camera.SetCameraParameter("ReverseX", true);

// Enumeration, by entry name
await camera.SetCameraParameter("TestPattern", "Checkerboard");
```

Without a `Camera`, any GenICam value node can be read as a double with `DoubleValue.ReadAsync(node)`,
and `IDoubleValue` tells you that a node has a real floating point value.

## Frames with their details

`FrameReady` gives the raw bytes. `FrameReceived` gives a `GvspFrame` with the block id, the device timestamp,
pixel format, size, offsets, missing and resent packets. Both are raised on the delivery thread. The frame buffer is
pooled: it is only valid during the event, call `frame.ToArray()` to keep it.

```csharp
camera.FrameReceived += (sender, frame) =>
{
    Console.WriteLine($"Block {frame.BlockId} at {frame.Timestamp} ticks, {frame.Width} x {frame.Height} {frame.PixelFormat}, " +
                      $"missing {frame.MissingPackets}, resent {frame.ResentPackets}");
    byte[] copy = frame.ToArray();
};
await camera.StartStreamAsync();
```

The timestamp counts ticks of the camera clock. `GevTimestampTickFrequency` in the camera XML tells how many ticks per second
(many cameras use 1 GHz, so one tick is 1 ns).

Gaps in `BlockId` mean frames that never arrived. The receiver also reports them through `Updates`.

## Chunk data

In chunk mode the camera adds data after the image (timestamp, exposure, gain, line status...). The receiver keeps the whole
block and `frame.HasChunkData` is true. Each chunk is followed by an 8 byte tag (ChunkID and length, big endian), and the
image itself is the first chunk.

```csharp
await camera.Gvcp.TakeControl();
await camera.SetCameraParameter("ChunkModeActive", true);
await camera.SetCameraParameter("ChunkSelector", "ExposureTime");
await camera.SetCameraParameter("ChunkEnable", true);
await camera.Gvcp.LeaveControl();

camera.FrameReceived += (sender, frame) =>
{
    if (!frame.TryGetChunks(out var chunks)) return;
    foreach (var chunk in chunks)
    {
        Console.WriteLine($"Chunk 0x{chunk.Id:X8}: {chunk.Length} bytes at {chunk.Offset}");
    }
    // The ChunkID and the data type of each chunk are in the camera XML (ChunkDataControl category)
    if (ChunkParser.TryGetChunk(frame.Data, 0x00010006, out var data))
    {
        double exposure = BitConverter.ToDouble(data);   // check the XML for the endianness of the chunk feature
    }
};
```

With chunk data `FrameReady` also gets the whole block, so the image is only the first `chunks[0].Length` bytes.

## Vendor pixel formats

Some cameras send formats that are not in the PFNC list, for example compressed formats. Register them once before streaming.
The code below is only an example, use the value your camera reports in its PixelFormat enumeration.

```csharp
PixelFormatRegistry.Register(0x81080B99, new CustomPixelFormat("QOI_BayerRG8", bitsPerPixel: 8, isBayer: true, isCompressed: true));

Console.WriteLine(camera.PixelFormatName);                 // "QOI_BayerRG8" instead of a number
Console.WriteLine(PixelFormatInfo.GetName(0x81080B99));    // same thing without a camera
```

- `bitsPerPixel` sizes the buffers. For a compressed format give the uncompressed size, it is the worst case.
- `isBayer` makes `IsRawFrame = false` allocate a color buffer.
- `isCompressed` tells the receiver that the frame size changes from frame to frame, so it takes the size from the trailer
  instead of width x height. Decoding the data is up to you.

Unknown codes show as hex, for example `0x81080B99`.

## Packet delay

When the network card drops packets in bursts (a slow PC, or a long pause between frames at a low frame rate),
spread the packets of a frame with an inter packet delay. The value is written to GevSCPD when the stream starts,
in camera timestamp ticks.

```csharp
camera.StreamPacketDelay = 100_000;   // 100 us between packets on a 1 GHz camera clock
await camera.StartStreamAsync();
```

Keep the delay small enough that one frame still fits in the frame period: delay x packets per frame must be less than
the time between frames, otherwise the camera falls behind. Leave it null to keep the value the camera has.
Packet resend (on by default when the camera supports it) usually fixes random losses without any delay.
