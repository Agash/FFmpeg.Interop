# FFmpeg.Interop

.NET 11 bindings for FFmpeg 9: a managed API for encoding, decoding, hardware acceleration, scaling
and resampling, over complete source-generated bindings to the native libraries. Native AOT clean.

- **Managed layer** (`FFmpeg.Interop`): frames and packets as reusable, SafeHandle-owned containers;
  planes and samples as spans; zero-copy wrapping of managed memory in both directions; allocation-free
  send/receive loops; hardware devices chosen by GPU, typed views of D3D11, D3D12, VA-API, DRM PRIME,
  Vulkan, CUDA and VideoToolbox surfaces; options checked by name.
- **Native layer** (`FFmpeg.Interop.Native`): libavutil, libavcodec, libavformat, libavfilter,
  libavdevice, libswscale and libswresample, plus the hardware context headers, generated with ClangSharp from the
  pinned FFmpeg release. Every managed type exposes its native pointer, so anything the managed layer
  does not cover is one step away.

## Installing

```bash
dotnet add package FFmpeg.Interop
dotnet add package FFmpeg.Interop.Native
```

`FFmpeg.Interop.Native` holds this repository's build of the FFmpeg 9.1 shared libraries for Windows, Linux
(glibc 2.39 or later) and macOS (14 or later), on x64 and arm64. `FFmpeg.Interop.Native.<rid>`, such as
`FFmpeg.Interop.Native.win-x64`, holds one runtime's. The
[package's README](https://github.com/Agash/FFmpeg.Interop/blob/main/src/FFmpeg.Interop.Native/README.md) lists
its codecs and hardware APIs.

Any other shared build of FFmpeg 9 (`avcodec-63`, `libavcodec.so.63`) works in its place: a distribution's
package, Homebrew's `ffmpeg`, or an LGPL or GPL build of your own. The loader looks in
`FFmpegLibraries.SearchDirectory`, `runtimes/<rid>/native`, the application's directory and the system's search
path, and refuses a library of another major version. `Encoder.TrySetRateControl` on hardware encoders needs this
repository's build.

On Linux, libraries loaded from a private directory find each other without `LD_LIBRARY_PATH`: they are
loaded in link order, so each dependency is already in the process.

## Decoding

```csharp
using FFmpeg.Interop;

using var reader = MediaReader.Open("clip.mkv");
MediaStream video =
    reader.FindBestStream(MediaType.Video)
    ?? throw new InvalidDataException("clip.mkv has no video.");
using Decoder decoder = video.CreateDecoder();

foreach (Packet packet in reader.ReadPackets())
{
    foreach (Frame frame in decoder.Decode(packet))
    {
        Show(frame);
    }
}

// The decoder still holds the last pictures.
foreach (Frame frame in decoder.Drain())
{
    Show(frame);
}

static void Show(Frame frame)
{
    // A row is a ReadOnlySpan<byte> into FFmpeg's buffer.
    ReadOnlySpan<byte> firstRow = frame.GetPlane(0).GetRow(0);
    Console.WriteLine(firstRow[0]);
}
```

Every `foreach` gives its frames or packets in one object that is filled again and again, so a loop allocates
nothing; `Clone` keeps one, sharing its data. `TrySend` and `Receive` are the calls underneath, for code that
brings its own frames and packets.

## Remuxing and tags

Stream copy moves packets between containers without decoding. A copied stream keeps its tags and
disposition, as ffmpeg's does, and the writer's own tags go out with the header:

```csharp
using var reader = MediaReader.Open("in.mp4");
using var writer = MediaWriter.Create("out.mkv");
int[] streams = [.. reader.Streams.Select(writer.AddStream)];
writer.SetMetadata("title", "Remuxed");
writer.WriteHeader();

foreach (Packet packet in reader.ReadPackets())
{
    writer.Write(packet, streams[packet.StreamIndex]);
}

writer.Complete();
```

`MediaReader.OpenStream` and `MediaWriter.CreateStream` do the same over any `Stream`, every open and read takes a
`CancellationToken` that interrupts a blocked network input, and `MediaReader.Seek` lands on the keyframe at or
before a time, counted from the start of the input. `Chapters` and `Programs` list what the container has of them,
and `MediaWriter.AddChapter` writes chapters. `BitstreamFilter` rewrites packets on the way (`h264_mp4toannexb` for
a raw or MPEG-TS output), `AudioFifo` turns any frame sizes into the fixed size an encoder takes, and
`PacketParser.Parse` cuts a raw stream, such as H.264 from a socket, into the packets a decoder takes.

## Subtitles

A subtitle is text, styled text (ASS) or a picture with a palette:

```csharp
using SubtitleDecoder decoder = stream.CreateSubtitleDecoder();
if (decoder.Decode(packet) is { } subtitle)
{
    foreach (SubtitleContent content in subtitle.Contents)
    {
        string line = content switch
        {
            PlainSubtitle plain => plain.Text,
            StyledSubtitle styled => styled.Text,
            BitmapSubtitle => "(a picture)",
        };
        Console.WriteLine(line);
    }
}
```

## Filtering

`FilterGraph` runs FFmpeg's filter syntax and converts into the formats it is given:

```csharp
using var graph = FilterGraph.Video(
    "yadif,scale=1280:720",
    [new VideoFilterInput(1920, 1080, PixelFormat.Yuv420P, new Rational(1, 30))],
    [PixelFormat.Nv12]
);

foreach (Frame scaled in graph.Filter(decoded))
{
    // scaled is deinterlaced 1280x720 NV12, timed in its own TimeBase.
    Console.WriteLine(scaled.PresentationTimestamp);
}
```

Several inputs are labelled `[in0]`, `[in1]` and so on, as in `[in0][in1]overlay=8:8`; `Send` and `Receive` name the
input and the output then. `FilterGraph.Audio` does the same for `aresample`, `amix` and the other audio filters.
`FilterGraph.Create` takes graphs of any shape, with several outputs (`[out0]`, `[out1]`) and with video and audio
together, and `SendCommand` changes a running filter.

With a `HardwareDevice` a graph runs on the GPU, uploads and downloads included:

```csharp
using var graph = FilterGraph.Video(
    "scale_cuda=1280:720",
    [VideoFilterInput.Of(decoded, HardwareFramePool.Of(decoded))],
    options: new FilterGraphOptions { HardwareDevice = cuda }
);
```

## HDR

`Frame.MasteringDisplay` and `Frame.ContentLight` are the HDR10 metadata of a picture, `MediaStream` has the
container's, and `VideoEncoderOptions` writes them into a new stream. `GetSideData` and `SetSideData` on frames and
packets reach every other kind, such as Dolby Vision, captions and film grain.

## Hardware

FFmpeg picks a GPU differently for every API (a DXGI index, a Vulkan index, a CUDA index, a render
node, or the default adapter). `GpuAdapter` is one identity for all of them:

```csharp
GpuAdapter gpu = GpuAdapter.Enumerate().First(a => a.Vendor == GpuVendor.Nvidia);

using var cuda = HardwareDevice.CreateForAdapter(HardwareDeviceType.Cuda, gpu);
using Decoder decoder = video.CreateDecoder(options: new DecoderOptions { HardwareDevice = cuda });
```

An application that already owns a device (a capture session, a renderer) hands it over with
`HardwareDevice.FromD3D11Device` or `FromD3D12Device`, so its textures and the encoder share the GPU.
`HardwareFramePool.Of(frame)` lets an encoder take a hardware decoder's surfaces directly.

Each hardware API's interop lives in its own extension class, named after FFmpeg's `hwcontext_*.h`:
`D3D11VAExtensions`, `D3D12VAExtensions`, `VaapiExtensions`, `DrmExtensions`, `VulkanExtensions`,
`CudaExtensions` and `VideoToolboxExtensions`. Each adds the typed native views and imports that API
has to `HardwareDevice`, `HardwareFramePool` and `Frame`, and carries the platforms it runs on.

## Real-time encoding

What a sender needs from an encoder is there without dropping to the native layer:

- **Key frames on demand:** `frame.PictureType = PictureType.I` makes the next frame intra, the answer to
  a receiver's PLI.
- **Rate control:** `BitRate`, `MaxRate`, `BufferSize` and `LowDelay` on open, and
  `Encoder.TrySetRateControl` mid-stream for congestion control, through FFmpeg 9.1's
  `avcodec_encode_reconfigure` and without a key frame. FFmpeg itself has it on libx264 and libaom;
  `FFmpeg.Interop.Native` adds NVENC, Direct3D 12, Vulkan, VA-API, AMF, Quick Sync, VideoToolbox and
  OpenH264. It returns false where the encoder or its driver takes a rate only when opened.
- **GPU inputs:** without a copy, `Frame.FromDrmPrime` imports DMA-BUFs (a PipeWire screencast, a V4L2 camera) for
  `Frame.MapTo(pool, ...)` into VA-API surfaces, and `VulkanDmaBufImporter` imports them as images a Vulkan Video
  encoder reads in place (FFmpeg's own Vulkan mapping cannot be encoder input), with `Acquire` and `Release`
  handing each buffer between its producer and the encoder; a producer that synchronises explicitly (PipeWire's DRM
  syncobj timelines) passes its `DrmSyncPoint` to `Acquire`, and the GPU waits for it, so the CPU never does
  (`WaitsForSyncPoints` says whether the device can); `SupportedModifiers` lists the layouts a producer can
  allocate to be read in place. `HardwareFramePool.WrapD3D12Texture` hands an application's D3D12 texture to a
  D3D12 encoder, ordered after the producer's queue on the GPU, and `HardwareFramePool.WrapCVPixelBuffer` and
  `WrapIOSurface` hand a pixel buffer or a bare IOSurface (a Syphon frame) to VideoToolbox.
  `HardwareFramePool.WrapD3D11Texture` hands an application's D3D11 texture to NVENC or AMF as it is;
  `CopyFromD3D11Texture` copies one that is larger than the picture or in another format on the GPU. `Frame.CopyTo`
  copies a picture between two Vulkan frames of one device on the GPU, or between system-memory frames.
- **GPU outputs:** `DecoderOptions.DrmModifiers` makes a Vulkan decoder decode into images with those
  DRM format modifiers on exportable memory, so `Frame.MapTo` to `PixelFormat.DrmPrime` shares each
  picture as a DMA-BUF without a copy (VA-API surfaces map the same way as they are).
  `DecoderOptions.ExtraHardwareFrames` grows a hardware decoder's fixed surface pool for the frames the
  application keeps (a playout queue, an encoder reading decoded surfaces), which would otherwise stall
  decoding.
- **Defined pictures:** `Frame.AllocateVideo` leaves the picture undefined, as FFmpeg does; `FillBlack`
  sets it to black at the frame's colour range.
- **Capture devices:** `MediaReader.ListDevices("dshow")` lists a format's devices; `MediaReader.OpenDevice("v4l2",
  "/dev/video0")` opens one (`dshow`, `v4l2`, `avfoundation`, `lavfi`).
- **Logging:** `FFmpegLogging.UseLoggerFactory(loggerFactory)` routes `av_log` to `ILogger`, one
  category per FFmpeg component class with the codec or format name as a property. `RouteTo` does
  the same until the returned route is disposed, for a container that owns its factory.
  `FFmpegLogging.Demote()` caps a thread's messages at Debug while it probes, for failures the caller
  expects and reports itself.

## Samples

- `samples/FFmpeg.Interop.Thumbnail`: the first picture of a video, scaled and written as a PNG.
- `samples/FFmpeg.Interop.Smoke`: encodes a clip to a file, reads it back and decodes it; CI publishes
  it with native AOT and runs it.

## Building

```bash
dotnet tool restore --disable-parallel
dotnet run eng/FetchFFmpeg.cs   # this repository's FFmpeg build for this machine into native/<rid>
dotnet build FFmpeg.Interop.slnx
dotnet test --solution FFmpeg.Interop.slnx --filter "TestCategory!=RequiresGpu"
dotnet run eng/TestMachine.cs   # everything this machine's GPUs can run, with coverage
```

`generate/Generate.cs` regenerates the bindings from the pinned headers in `generate/inputs.json`;
see [CONTRIBUTING.md](https://github.com/Agash/FFmpeg.Interop/blob/main/CONTRIBUTING.md).

## License

MIT for this repository. FFmpeg itself is LGPL 2.1 or later (GPL when built with GPL components);
the libraries you ship with your application carry their own license.
