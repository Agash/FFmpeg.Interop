namespace FFmpeg.Interop.Tests;

/// <summary>
/// Hardware decoders and encoders on real GPUs. No CI runner has one, so each machine's tests carry a
/// category and are run there:
/// <list type="bullet">
/// <item>RequiresNvidia: NVDEC/NVENC through CUDA, D3D11, D3D12 and Vulkan (Windows).</item>
/// <item>RequiresAmf: an AMD GPU through D3D11 and AMF (Windows).</item>
/// <item>RequiresQsv: an Intel GPU through Quick Sync (Windows and Linux).</item>
/// <item>RequiresVaapi: an AMD GPU through VA-API, Vulkan and DRM (Linux).</item>
/// <item>RequiresVideoToolbox: Apple's media engine (macOS).</item>
/// </list>
/// GPUs are chosen by vendor through <see cref="GpuAdapter"/>, never by an API-specific index. A missing
/// GPU is a failure, not a skip: filtering a run to a category states that the hardware is there.
/// Decoding is checked bit-exact against FFmpeg's software decoder, which the H.264, HEVC and AV1
/// specifications make possible; encoding is checked by reading the output back with ffprobe and
/// measuring it against the source with the ffmpeg tool.
/// </summary>
/// <remarks>
/// Left out, with the reason, so a gap is never mistaken for a pass:
/// AV1 encoding on the RTX 3060 (Ampere's NVENC has none, and D3D12 and Vulkan report the same);
/// D3D12 encoding with B-frames on NVIDIA (FFmpeg 9's D3D12 encoder fails the first frame; low-latency
/// encoding has no B-frames, and every encode here disables them);
/// D3D12 and Vulkan video on the Radeon Vega iGPU (its driver exposes neither: FFmpeg reports D3D12
/// decode tier 1 only and no VK_KHR_video_decode_queue).
/// </remarks>
[TestClass]
[TestCategory("Integration")]
[TestCategory("RequiresGpu")]
public sealed class HardwareDecodeTests(TestContext context)
{
    private const ulong LinearModifier = 0;

    [TestInitialize]
    public void RequireNatives() => TestNatives.Require();

    [TestMethod]
    [TestCategory("RequiresHardwareDecoder")]
    [TestCategory("RequiresNvidia")]
    [DataRow("h264", "d3d11va")]
    [DataRow("hevc", "d3d11va")]
    [DataRow("av1", "d3d11va")]
    [DataRow("h264", "d3d12va")]
    [DataRow("hevc", "d3d12va")]
    [DataRow("av1", "d3d12va")]
    [DataRow("hevc-720p-nvenc", "d3d12va")]
    [DataRow("hevc-720p-nvenc", "d3d11va")]
    [DataRow("h264", "cuda")]
    [DataRow("hevc", "cuda")]
    [DataRow("av1", "cuda")]
    [DataRow("h264", "vulkan")]
    [DataRow("hevc", "vulkan")]
    [DataRow("av1", "vulkan")]
    public Task NvidiaDecode_IsBitExactWithSoftwareDecode(string clip, string deviceType) =>
        AssertDecodeMatchesSoftwareAsync(clip, GpuVendor.Nvidia, deviceType, decoder: null);

    [TestMethod]
    [TestCategory("RequiresHardwareDecoder")]
    [TestCategory("RequiresAmf")]
    [DataRow("h264", "d3d11va", null)]
    [DataRow("hevc", "d3d11va", null)]
    [DataRow("h264", "amf", "h264_amf")]
    [DataRow("hevc", "amf", "hevc_amf")]
    public Task AmfDecode_IsBitExactWithSoftwareDecode(
        string clip,
        string deviceType,
        string? decoder
    ) => AssertDecodeMatchesSoftwareAsync(clip, GpuVendor.Amd, deviceType, decoder);

    [TestMethod]
    [TestCategory("RequiresHardwareDecoder")]
    [TestCategory("RequiresVaapi")]
    [OSCondition(OperatingSystems.Linux)]
    [DataRow("h264")]
    [DataRow("hevc")]
    [DataRow("av1")]
    public Task VaapiDecode_IsBitExactWithSoftwareDecode(string clip) =>
        AssertDecodeMatchesSoftwareAsync(clip, GpuVendor.Amd, "vaapi", decoder: null);

    // A GPU whose driver lacks Vulkan Video for the codec is skipped; one that has it must decode.
    [TestMethod]
    [TestCategory("RequiresHardwareDecoder")]
    [TestCategory("RequiresVulkan")]
    [DataRow("h264", GpuVendor.Nvidia)]
    [DataRow("hevc", GpuVendor.Nvidia)]
    [DataRow("av1", GpuVendor.Nvidia)]
    [DataRow("h264", GpuVendor.Amd)]
    [DataRow("hevc", GpuVendor.Amd)]
    [DataRow("av1", GpuVendor.Amd)]
    public Task VulkanDecode_IsBitExactWithSoftwareDecode(string clip, GpuVendor vendor) =>
        AssertDecodeMatchesSoftwareAsync(clip, vendor, "vulkan", decoder: null);

    // Linux's zero-copy decode: pictures decoded into DMA-BUFs another device reads in place.
    [TestMethod]
    [TestCategory("RequiresHardwareDecoder")]
    [TestCategory("RequiresVulkan")]
    [OSCondition(OperatingSystems.Linux)]
    [DataRow("h264", GpuVendor.Nvidia)]
    [DataRow("hevc", GpuVendor.Nvidia)]
    [DataRow("av1", GpuVendor.Nvidia)]
    [DataRow("h264", GpuVendor.Amd)]
    [DataRow("hevc", GpuVendor.Amd)]
    [DataRow("av1", GpuVendor.Amd)]
    public Task VulkanDecode_IntoDmaBufs_IsBitExactWhereShared(string clip, GpuVendor vendor) =>
        AssertDecodeMatchesSoftwareAsync(
            clip,
            vendor,
            "vulkan",
            decoder: null,
            sharedAsDmaBufs: true
        );

    // The same pictures shared through VulkanDmaBufExporter: one submission a frame, images taken back
    // from the reader in the next frame's submission.
    [TestMethod]
    [TestCategory("RequiresHardwareDecoder")]
    [TestCategory("RequiresVulkan")]
    [OSCondition(OperatingSystems.Linux)]
    [DataRow("h264", GpuVendor.Nvidia)]
    [DataRow("hevc", GpuVendor.Nvidia)]
    [DataRow("av1", GpuVendor.Nvidia)]
    [DataRow("h264", GpuVendor.Amd)]
    [DataRow("hevc", GpuVendor.Amd)]
    [DataRow("av1", GpuVendor.Amd)]
    public Task VulkanDmaBufExporter_DecodedPictures_AreBitExactWhereShared(
        string clip,
        GpuVendor vendor
    ) =>
        AssertDecodeMatchesSoftwareAsync(
            clip,
            vendor,
            "vulkan",
            decoder: null,
            sharedAsDmaBufs: true,
            exported: true
        );

    [TestMethod]
    [TestCategory("RequiresHardwareDecoder")]
    [TestCategory("RequiresVideoToolbox")]
    [OSCondition(OperatingSystems.OSX)]
    [DataRow("h264")]
    [DataRow("hevc")]
    public Task VideoToolboxDecode_IsBitExactWithSoftwareDecode(string clip) =>
        AssertDecodeMatchesSoftwareAsync(clip, GpuVendor.Apple, "videotoolbox", decoder: null);

    private static CodecId ClipCodec(string clip) =>
        clip switch
        {
            "h264" => CodecId.H264,
            "hevc" or "hevc-720p-nvenc" => CodecId.Hevc,
            _ => CodecId.Av1,
        };

    private async Task AssertDecodeMatchesSoftwareAsync(
        string clip,
        GpuVendor vendor,
        string deviceType,
        string? decoder,
        bool sharedAsDmaBufs = false,
        bool exported = false
    )
    {
        string path = await TestMedia.ClipAsync(clip, context.CancellationToken);
        List<string> software = CodingTests.DecodeFrameMd5s(
            path,
            Codec.FindDecoder(ClipCodec(clip)).Name,
            PixelFormat.Yuv420P
        );
        Assert.HasCount(TestMedia.FrameCount, software);

        if (deviceType == "vulkan")
        {
            TestGpus.RequireAdapter(vendor);
        }

        using var device = HardwareDevice.CreateForAdapter(
            TestGpus.DeviceType(deviceType),
            TestGpus.Adapter(vendor)
        );
        if (device.Type == HardwareDeviceType.Vulkan && !device.CanVulkanDecode(ClipCodec(clip)))
        {
            Assert.Inconclusive(
                $"The {vendor} GPU's driver has no Vulkan Video decode for {clip}."
            );
        }

        // A consumer of the shared pictures: another Vulkan device, reading each one from its DMA-BUF.
        using HardwareDevice? consumer = sharedAsDmaBufs
            ? HardwareDevice.CreateForAdapter(HardwareDeviceType.Vulkan, TestGpus.Adapter(vendor))
            : null;
        using VulkanDmaBufExporter? exporter =
            exported && OperatingSystem.IsLinux() ? new VulkanDmaBufExporter() : null;
        List<string> hardware = [];
        using (var reader = MediaReader.Open(path, cancellationToken: context.CancellationToken))
        using (
            Decoder hardwareDecoder = reader
                .Streams[0]
                .CreateDecoder(
                    decoder is null ? null : Codec.FindDecoder(decoder),
                    new DecoderOptions
                    {
                        HardwareDevice = device,
                        DrmModifiers = sharedAsDmaBufs ? [LinearModifier] : [],
                    }
                )
        )
        using (Packet packet = new())
        using (Frame frame = new())
        using (Frame downloaded = new())
        using (Frame planar = new())
        using (
            Scaler scaler = new(
                new ScalerOptions { Algorithm = ScaleAlgorithm.Point, AccurateRounding = true }
            )
        )
        {
            using HardwareFramePool? imports = consumer is null
                ? null
                : HardwareFramePool.Create(
                    consumer,
                    PixelFormat.Vulkan,
                    PixelFormat.Nv12,
                    reader.Streams[0].Width,
                    reader.Streams[0].Height
                );

            void Collect(Frame decoded)
            {
                Assert.IsTrue(decoded.IsHardwareFrame, $"{deviceType} produced a software frame.");
                downloaded.Reset();
                if (imports is not null && OperatingSystem.IsLinux())
                {
                    using Frame drm = new();
                    if (exporter is not null)
                    {
                        Assert.IsTrue(
                            exporter.Export(decoded, drm),
                            "The exporter declined the picture."
                        );
                    }
                    else
                    {
                        drm.PixelFormat = PixelFormat.DrmPrime;
                        decoded.MapTo(drm, HardwareMapAccess.Read);
                    }

                    DrmPrimeImage image = TestSurfaces.SingleLayer(drm);
                    Assert.AreEqual(LinearModifier, image.Objects[0].Modifier);
                    using Frame mapped = new();
                    drm.MapTo(imports, mapped, HardwareMapAccess.Read);
                    mapped.TransferTo(downloaded);
                }
                else
                {
                    decoded.TransferTo(downloaded);
                }

                // Surfaces come back as NV12; rearranging chroma planes is lossless.
                planar.Width = downloaded.Width;
                planar.Height = downloaded.Height;
                planar.PixelFormat = PixelFormat.Yuv420P;
                scaler.Scale(downloaded, planar);
                hardware.Add(FrameMd5.Of(planar));
            }

            while (reader.TryReadPacket(packet, context.CancellationToken))
            {
                foreach (Frame decoded in hardwareDecoder.Decode(packet, frame))
                {
                    Collect(decoded);
                }
            }

            foreach (Frame decoded in hardwareDecoder.Decode(packet: null, frame))
            {
                Collect(decoded);
            }
        }

        Assert.AreSequenceEqual(
            software,
            hardware,
            $"{clip} on {deviceType} differs from the software decoder."
        );
    }
}
