namespace FFmpeg.Interop.Tests;

/// <summary>One GPU through several APIs, and its surfaces outside FFmpeg.</summary>
[TestClass]
[TestCategory("Integration")]
[TestCategory("RequiresGpu")]
public sealed class GpuInteropTests
{
    [TestInitialize]
    public void RequireNatives() => TestNatives.Require();

    [TestMethod]
    [TestCategory("RequiresNvidia")]
    [System.Runtime.Versioning.SupportedOSPlatform("windows10.0.10240")]
    [OSCondition(OperatingSystems.Windows)]
    public void NvidiaAdapter_ResolvesToTheSameGpuThroughEveryApi()
    {
        GpuAdapter nvidia = TestGpus.Adapter(GpuVendor.Nvidia);
        Assert.IsNotNull(nvidia.Luid);
        Assert.IsGreaterThan(0L, nvidia.DedicatedVideoMemory);

        using var vulkan = HardwareDevice.CreateForAdapter(HardwareDeviceType.Vulkan, nvidia);
        Assert.IsTrue(vulkan.TryGetLuid(out long luid));
        Assert.AreEqual(nvidia.Luid, luid, "Vulkan opened another GPU.");

        using var cuda = HardwareDevice.CreateForAdapter(HardwareDeviceType.Cuda, nvidia);
        Assert.IsTrue(cuda.TryGetCudaContext(out nint context));
        Assert.AreNotEqual(0, context);

        using var d3d12 = HardwareDevice.CreateForAdapter(HardwareDeviceType.D3D12VA, nvidia);
        Assert.IsTrue(d3d12.TryGetD3D12(out D3D12Device d3d12Device));
        Assert.AreNotEqual(0, d3d12Device.Device);
        Assert.AreNotEqual(0, d3d12Device.VideoDevice);
        Assert.AreEqual(PixelFormat.D3D12, d3d12.SurfaceFormat);
    }

    [TestMethod]
    [TestCategory("RequiresNvidia")]
    [System.Runtime.Versioning.SupportedOSPlatform("windows10.0.10240")]
    [OSCondition(OperatingSystems.Windows)]
    public void CudaSurfaces_ExposeDevicePointers()
    {
        using var device = HardwareDevice.CreateForAdapter(
            HardwareDeviceType.Cuda,
            TestGpus.Adapter(GpuVendor.Nvidia)
        );
        using var pool = HardwareFramePool.Create(
            device,
            device.SurfaceFormat,
            PixelFormat.Nv12,
            64,
            32
        );
        using Frame surface = new();
        pool.GetFrame(surface);

        Assert.IsTrue(surface.TryGetCudaPlane(0, out nint luma, out int pitch));
        Assert.IsTrue(surface.TryGetCudaPlane(1, out nint chroma, out _));
        Assert.AreNotEqual(0, luma);
        Assert.AreNotEqual(luma, chroma);
        Assert.IsGreaterThanOrEqualTo(64, pitch);
    }

    [TestMethod]
    [TestCategory("RequiresVaapi")]
    [OSCondition(OperatingSystems.Linux)]
    [System.Runtime.Versioning.SupportedOSPlatform("linux")]
    // FFmpeg derives VA-API and Vulkan from a DRM device, not the reverse: the DRM render node is the
    // Linux identity of a GPU, and everything else is opened from it.
    public void DrmAdapter_DerivesVaapiAndVulkanOnTheSameGpu()
    {
        GpuAdapter amd = TestGpus.Adapter(GpuVendor.Amd);
        Assert.IsNotNull(amd.RenderNode);
        using var drm = HardwareDevice.CreateForAdapter(HardwareDeviceType.Drm, amd);
        using HardwareDevice vaapi = drm.Derive(HardwareDeviceType.Vaapi);
        using var vulkan = HardwareDevice.CreateForAdapter(HardwareDeviceType.Vulkan, amd);

        Assert.IsTrue(vaapi.TryGetVaapiDisplay(out nint display));
        Assert.AreNotEqual(0, display);
        Assert.IsTrue(drm.TryGetDrmFileDescriptor(out int fd));
        Assert.IsGreaterThanOrEqualTo(0, fd);
        Assert.IsTrue(vulkan.TryGetVulkan(out VulkanDevice handles));
        Assert.AreNotEqual(0, handles.Device);
    }

    // A PipeWire screencast hands over DMA-BUFs; they are imported as a DRM PRIME frame and mapped into
    // the encoder's VA-API surfaces without a copy. The DMA-BUFs here come from exporting a VA-API
    // surface, which gives descriptors exactly as a producer's would be.
    [TestMethod]
    [TestCategory("RequiresVaapi")]
    [OSCondition(OperatingSystems.Linux)]
    [System.Runtime.Versioning.SupportedOSPlatform("linux")]
    public void DrmPrimeImport_MapsDmaBufsIntoVaapiSurfaces()
    {
        using var device = HardwareDevice.CreateForAdapter(
            HardwareDeviceType.Vaapi,
            TestGpus.Adapter(GpuVendor.Amd)
        );
        using var pool = HardwareFramePool.Create(
            device,
            PixelFormat.Vaapi,
            PixelFormat.Nv12,
            64,
            48
        );
        using Frame source = new();
        source.AllocateVideo(64, 48, PixelFormat.Nv12);
        byte[] pixels = new byte[source.GetImageSize()];
        new Random(5).NextBytes(pixels);
        source.CopyImageFrom(pixels);
        using Frame producer = new();
        pool.Upload(source, producer);

        using Frame exported = new();
        exported.PixelFormat = PixelFormat.DrmPrime;
        producer.MapTo(exported, HardwareMapAccess.Read);
        Assert.IsTrue(exported.TryGetDrmFrame(out DrmFrameDescriptor descriptor));
        // The descriptor view is a ref struct over FFmpeg's memory, so it is read with plain loops.
        List<DrmObject> objects = [];
        for (int o = 0; o < descriptor.ObjectCount; o++)
        {
            objects.Add(descriptor.GetObject(o));
        }

        List<DrmLayer> layers = [];
        for (int l = 0; l < descriptor.LayerCount; l++)
        {
            List<DrmPlane> planes = [];
            for (int p = 0; p < descriptor.GetPlaneCount(l); p++)
            {
                planes.Add(descriptor.GetPlane(l, p));
            }

            layers.Add(new(descriptor.GetLayerFormat(l), [.. planes]));
        }

        using var imported = Frame.FromDrmPrime(
            new DrmPrimeImage([.. objects], [.. layers]),
            64,
            48
        );
        using Frame surface = new();
        imported.MapTo(pool, surface, HardwareMapAccess.Read);
        Assert.IsTrue(surface.TryGetVaapiSurface(out _));

        using Frame downloaded = new();
        surface.TransferTo(downloaded);
        byte[] back = new byte[downloaded.GetImageSize()];
        _ = downloaded.CopyImageTo(back);
        Assert.AreSequenceEqual(pixels, back);
    }
}
