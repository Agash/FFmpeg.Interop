# Changelog

## Unreleased

### What to change

| Before | Now |
| --- | --- |
| `decoder.Decode(packet, frame)`, `encoder.Encode(frame, packet)` | `decoder.Decode(packet)`, `encoder.Encode(frame)`: they give frames and packets of their own, and `Clone` keeps one |
| `Decode(null, frame)`, `Encode(null, packet)` at the end | `Drain()` |
| `resampler.Convert(null, frame)`, `Convert([], samples)` at the end | `resampler.Drain(frame)`, `Drain(samples)` |
| `HardwareFramePool.GetFrame(frame)`, `FramePool.Allocate(frame, ...)` | `Rent()`, which gives a new frame, or `RentTo(frame)` |
| `frame.PixelFormat = format; source.MapTo(frame, access)` | `source.MapTo(format, frame, access)` |
| `Encoder.SetRateControl(...)`, which threw where it is not supported | `Encoder.TrySetRateControl(...)`, which returns false |
| `FilterGraph.OutputTimeBase` | `Frame.TimeBase` of what `Receive` gives, or `GetOutputTimeBase()` |
| `MediaReader.Seek` with the container's start time added by hand | `Seek(position)`, counted from the start of the input |
| `Frame.MapTo`, `TransferTo` and `DownloadTo` as members | The same calls as extensions, for files that have `using FFmpeg.Interop;` or `using static FFmpeg.Interop.HardwareFrameExtensions;` |
| 0 for a `Duration` of `Frame` or `Packet` nobody stated, and 0/0 for an unknown `MediaStream.FrameRate` | null |
| FFmpeg 9.0 libraries | FFmpeg 9.1, which `FFmpeg.Interop.Native` has |

A project that turns on C# 15's memory safety rules sees which members are `unsafe`: the ones that take or give a raw
native handle.

### Added

- `MediaReader.ReadPackets`, `FilterGraph.Filter`, `BitstreamFilter.Filter` and `PacketParser.Parse` are read with
  `foreach`, and `Drain` gives what is left at the end.
- `Frame.CreateVideo` and `Frame.CreateAudio`.
- `SampleFormat.Parse` and `HardwareDeviceType.Parse`, as `PixelFormat` has it.
- `Frame.WrapPlanes` lends FFmpeg a picture whose planes have any stride, in one block of memory or several.
- `FFmpeg.Interop.Native` changes the bit rate of NVENC, Direct3D 12, Vulkan, VA-API, AMF, Quick Sync, VideoToolbox
  and OpenH264 encoders while they run. Its packages hold the licences of the libraries linked in and the source
  record of the build.
- `FilterGraph.Create` takes graphs with any number of inputs and several outputs, with video and audio together.
  `FilterGraphOptions.HardwareDevice` runs filters on the GPU, `SendCommand` changes a running filter, and
  `IsAvailable` says whether the loaded FFmpeg has one.
- `SubtitleDecoder` decodes text, styled and bitmap subtitles.
- `PacketParser` cuts a raw stream into packets.
- `MasteringDisplay` and `ContentLight` on `Frame`, `MediaStream` and `VideoEncoderOptions`. `GetSideData` and
  `SetSideData` on `Frame` and `Packet`, and `GetSideData` on `MediaStream`, with `FrameSideDataType` and
  `PacketSideDataType`.
- `MediaReader.Programs`, `FormatName`, `StartTime` and `BitRate`. `MediaStream` has its times, frame count, bit rate,
  profile, formats and rotation, and `IsIgnored` leaves a stream out. `MediaWriter.AddChapter` writes chapters.
- `Frame.BestEffortTimestamp`, `SampleAspectRatio`, `IsInterlaced`, `IsTopFieldFirst` and `Metadata`.
- `MediaReader.OpenDevice` takes a `CancellationToken`.

### Changed

- The assembly no longer brings a second set of Windows bindings, which makes it much smaller.
- The options of `MediaWriter.WriteHeader` reach the protocol as well as the container.

### Fixed

- `Encoder.SendEndOfStream` throws when output waits to be received first; the end of the stream was lost.
- `WrapIOSurface` takes BGRA and full-range surfaces; it refused both.
- `FFmpegLogging.Demote` covers what a codec created in its scope logs from other threads, as VideoToolbox's encoder
  does.
- The Linux and macOS packages of `FFmpeg.Interop.Native` had each library three times, once for each of its names. A
  macOS app loaded all three. They hold it once, under the name `FFmpegLibraries` loads (`libavutil.so.61`,
  `libavutil.61.dylib`).
- `MediaReader.Seek` went to the wrong place in inputs that do not start at zero, such as MPEG-TS.
- `MediaReader.TryReadPacket` threw when a stream appeared while reading.
- `VulkanDmaBufExporter` leaked pictures returned after the decoder changed its pool, lost track of a picture exported
  twice, and let a reader see an unfinished picture when the kernel did not take its fence.
- `VulkanDmaBufImporter` could reuse a reader's semaphore while a wait on it was pending.
- In the native libraries, mapping Vulkan pictures to DMA-BUFs could deadlock, and `scale_d3d11` could not be used on
  NVIDIA and AMD GPUs.
