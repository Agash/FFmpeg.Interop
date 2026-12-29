namespace FFmpeg.Interop.Tests;

/// <summary>Every hardware encoder, from system memory and from surfaces on the GPU.</summary>
[TestClass]
[TestCategory("Integration")]
[TestCategory("RequiresGpu")]
public sealed class HardwareEncodeTests(TestContext context)
{
    [TestInitialize]
    public void RequireNatives() => TestNatives.Require();

    // Linux's zero-copy encode: a DMA-BUF from another producer read by Vulkan Video in place.
    [TestMethod]
    [TestCategory("RequiresVaapi")]
    [TestCategory("RequiresVulkan")]
    [OSCondition(OperatingSystems.Linux)]
    [DataRow("h264_vulkan")]
    [DataRow("hevc_vulkan")]
    public async Task VulkanEncode_FromImportedDmaBufs_ProducesAStreamFFmpegReadsBack(
        string encoder
    )
    {
        using var device = HardwareDevice.CreateForAdapter(
            HardwareDeviceType.Vulkan,
            TestGpus.Adapter(GpuVendor.Amd)
        );
        CodecId codec = Codec.FindEncoder(encoder).Id;
        if (!device.CanVulkanEncode(codec))
        {
            Assert.Inconclusive($"The AMD GPU's driver has no Vulkan Video encode for {codec}.");
        }

        await HardwareEncode.OnDeviceAsync(
            encoder,
            device,
            EncoderInput.ImportedDmaBufs,
            cancellationToken: context.CancellationToken
        );
    }

    [TestMethod]
    [TestCategory("RequiresNvidia")]
    [DataRow("h264_nvenc", "cuda", EncoderInput.SystemMemory)]
    [DataRow("hevc_nvenc", "d3d11va", EncoderInput.SystemMemory)]
    [DataRow("h264_nvenc", "cuda", EncoderInput.Surfaces)]
    [DataRow("hevc_nvenc", "cuda", EncoderInput.Surfaces)]
    [DataRow("h264_nvenc", "d3d11va", EncoderInput.Surfaces)]
    [DataRow("hevc_nvenc", "d3d11va", EncoderInput.Surfaces)]
    [DataRow("h264_nvenc", "d3d11va", EncoderInput.WrappedD3D11Textures)]
    [DataRow("hevc_nvenc", "d3d11va", EncoderInput.WrappedD3D11Textures)]
    public Task NvidiaEncode_ProducesAStreamFFmpegReadsBack(
        string encoder,
        string deviceType,
        EncoderInput input
    ) =>
        HardwareEncode.OnGpuAsync(
            encoder,
            GpuVendor.Nvidia,
            deviceType,
            input,
            context.CancellationToken
        );

    // Direct3D 12 Video encodes through every vendor's driver: Windows' own path to each GPU's encoder.
    [TestMethod]
    [OSCondition(OperatingSystems.Windows)]
    [DataRow("h264_d3d12va", GpuVendor.Nvidia)]
    [DataRow("hevc_d3d12va", GpuVendor.Nvidia)]
    [DataRow("h264_d3d12va", GpuVendor.Amd)]
    [DataRow("hevc_d3d12va", GpuVendor.Amd)]
    [DataRow("h264_d3d12va", GpuVendor.Intel)]
    [DataRow("hevc_d3d12va", GpuVendor.Intel)]
    [System.Runtime.Versioning.SupportedOSPlatform("windows10.0.10240")]
    public async Task D3D12Encode_ProducesAStreamFFmpegReadsBack(string encoder, GpuVendor vendor)
    {
        TestGpus.RequireAdapter(vendor);
        using var device = HardwareDevice.CreateForAdapter(
            HardwareDeviceType.D3D12VA,
            TestGpus.Adapter(vendor)
        );
        TestGpus.RequireD3D12Encode(device, encoder, vendor);
        await HardwareEncode.OnDeviceAsync(
            encoder,
            device,
            EncoderInput.Surfaces,
            cancellationToken: context.CancellationToken
        );
    }

    // The query answers no for a codec D3D12 Video has no encoder for, and for a device of another API.
    [TestMethod]
    [OSCondition(OperatingSystems.Windows)]
    [System.Runtime.Versioning.SupportedOSPlatform("windows10.0.10240")]
    public void CanD3D12Encode_AnotherCodecOrDeviceType_IsFalse()
    {
        using var d3d12 = HardwareDevice.Create(HardwareDeviceType.D3D12VA);
        using var d3d11 = HardwareDevice.Create(HardwareDeviceType.D3D11VA);

        Assert.IsFalse(d3d12.CanD3D12Encode(CodecId.Vp8));
        Assert.IsFalse(d3d11.CanD3D12Encode(CodecId.H264));
    }

    // Vulkan Video, where the vendor's driver has it.
    [TestMethod]
    [TestCategory("RequiresVulkan")]
    [DataRow("h264_vulkan", GpuVendor.Nvidia)]
    [DataRow("hevc_vulkan", GpuVendor.Nvidia)]
    [DataRow("h264_vulkan", GpuVendor.Amd)]
    [DataRow("hevc_vulkan", GpuVendor.Amd)]
    public async Task VulkanEncode_ProducesAStreamFFmpegReadsBack(string encoder, GpuVendor vendor)
    {
        TestGpus.RequireAdapter(vendor);
        using var device = HardwareDevice.CreateForAdapter(
            HardwareDeviceType.Vulkan,
            TestGpus.Adapter(vendor)
        );
        CodecId codec = Codec.FindEncoder(encoder).Id;
        if (!device.CanVulkanEncode(codec))
        {
            Assert.Inconclusive(
                $"The {vendor} GPU's driver has no Vulkan Video encode for {codec}."
            );
        }

        await HardwareEncode.OnDeviceAsync(
            encoder,
            device,
            EncoderInput.Surfaces,
            cancellationToken: context.CancellationToken
        );
    }

    [TestMethod]
    [TestCategory("RequiresAmf")]
    [DataRow("h264_amf", "d3d11va", EncoderInput.SystemMemory)]
    [DataRow("hevc_amf", "amf", EncoderInput.SystemMemory)]
    [DataRow("h264_amf", "d3d11va", EncoderInput.Surfaces)]
    [DataRow("hevc_amf", "d3d11va", EncoderInput.Surfaces)]
    [DataRow("h264_amf", "d3d11va", EncoderInput.WrappedD3D11Textures)]
    [DataRow("hevc_amf", "d3d11va", EncoderInput.WrappedD3D11Textures)]
    public Task AmfEncode_ProducesAStreamFFmpegReadsBack(
        string encoder,
        string deviceType,
        EncoderInput input
    ) =>
        HardwareEncode.OnGpuAsync(
            encoder,
            GpuVendor.Amd,
            deviceType,
            input,
            context.CancellationToken
        );

    [TestMethod]
    [TestCategory("RequiresVaapi")]
    [OSCondition(OperatingSystems.Linux)]
    [DataRow("h264_vaapi", "vaapi", EncoderInput.Surfaces)]
    [DataRow("hevc_vaapi", "vaapi", EncoderInput.Surfaces)]
    public Task VaapiEncode_ProducesAStreamFFmpegReadsBack(
        string encoder,
        string deviceType,
        EncoderInput input
    ) =>
        HardwareEncode.OnGpuAsync(
            encoder,
            GpuVendor.Amd,
            deviceType,
            input,
            context.CancellationToken
        );

    [TestMethod]
    [TestCategory("RequiresVideoToolbox")]
    [OSCondition(OperatingSystems.OSX)]
    [DataRow("h264_videotoolbox", EncoderInput.SystemMemory)]
    [DataRow("hevc_videotoolbox", EncoderInput.SystemMemory)]
    [DataRow("h264_videotoolbox", EncoderInput.Surfaces)]
    public Task VideoToolboxEncode_ProducesAStreamFFmpegReadsBack(
        string encoder,
        EncoderInput input
    ) =>
        HardwareEncode.OnGpuAsync(
            encoder,
            GpuVendor.Apple,
            "videotoolbox",
            input,
            context.CancellationToken
        );

    // FFmpeg's VA-API encoder crashes when it is flushed before its first frame, which is what ending
    // a pipeline whose first frame failed does.
    [TestMethod]
    [TestCategory("RequiresVaapi")]
    [OSCondition(OperatingSystems.Linux)]
    public void VaapiEncoder_EndedBeforeAnyFrame_FinishesWithNoPackets()
    {
        using var device = HardwareDevice.Create(HardwareDeviceType.Vaapi);
        using var pool = HardwareFramePool.Create(
            device,
            device.SurfaceFormat,
            PixelFormat.Nv12,
            TestMedia.Width,
            TestMedia.Height
        );
        using var encoder = Encoder.Create(
            Codec.FindEncoder("h264_vaapi"),
            new VideoEncoderOptions
            {
                Width = TestMedia.Width,
                Height = TestMedia.Height,
                PixelFormat = pool.Format,
                TimeBase = new(1, TestMedia.FrameRate),
                FrameRate = new(TestMedia.FrameRate, 1),
                BitRate = 4_000_000,
                MaxBFrames = 0,
                HardwareFrames = pool,
            }
        );
        using Packet packet = new();

        int packets = 0;
        foreach (Packet _ in encoder.Encode(frame: null, packet))
        {
            packets++;
        }

        Assert.AreEqual(0, packets);
    }
}
