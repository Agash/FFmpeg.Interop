# Changelog

## Unreleased

### What to change

| Before | Now |
| --- | --- |
| `Encoder.SetRateControl(...)`, which threw where it is not supported | `Encoder.TrySetRateControl(...)`, which returns false |
| `FilterGraph.OutputTimeBase` | `Frame.TimeBase` of what `Receive` gives, or `GetOutputTimeBase()` |
| `MediaReader.Seek` with the container's start time added by hand | `Seek(position)`, counted from the start of the input |
| `Frame.MapTo`, `TransferTo` and `DownloadTo` as members | The same calls as extensions, for files that have `using FFmpeg.Interop;` or `using static FFmpeg.Interop.HardwareFrameExtensions;` |
| FFmpeg 9.0 libraries | FFmpeg 9.1, which `FFmpeg.Interop.Native` has |

A project that turns on C# 15's memory safety rules sees which members are `unsafe`: the ones that take or give a raw
native handle.

### Added

- `FFmpeg.Interop.Native` changes the bit rate of NVENC, Direct3D 12, Vulkan, VA-API, AMF, Quick Sync, VideoToolbox
  and OpenH264 encoders while they run. Its packages hold the licences of the libraries linked in and the source
  record of the build.
- `FilterGraph.Create` takes graphs with any number of inputs and several outputs, with video and audio together.
  `FilterGraphOptions.HardwareDevice` runs filters on the GPU, `SendCommand` changes a running filter, and
  `IsAvailable` says whether the loaded FFmpeg has one.
- `SubtitleDecoder` decodes text, styled and bitmap subtitles.
- `PacketParser` cuts a raw stream into packets.
- `MasteringDisplay` and `ContentLight` on `Frame`, `MediaStream` and `VideoEncoderOptions`. `GetSideData` and
  `SetSideData` on `Frame` and `Packet`, and `GetSideData` on `MediaStream`.
- `MediaReader.Programs`, `FormatName`, `StartTime` and `BitRate`. `MediaStream` has its times, frame count, bit rate,
  profile, formats and rotation, and `IsIgnored` leaves a stream out. `MediaWriter.AddChapter` writes chapters.
- `Frame.BestEffortTimestamp`, `SampleAspectRatio`, `IsInterlaced`, `IsTopFieldFirst` and `Metadata`.
- `MediaReader.OpenDevice` takes a `CancellationToken`.

### Changed

- The assembly no longer brings a second set of Windows bindings, which makes it much smaller.
- The options of `MediaWriter.WriteHeader` reach the protocol as well as the container.

### Fixed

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
