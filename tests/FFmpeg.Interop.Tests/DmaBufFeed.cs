using System.Runtime.Versioning;

namespace FFmpeg.Interop.Tests;

/// <summary>
/// Another producer of DMA-BUFs on the GPU, VA-API surfaces here, whose pictures are imported into the encoder's
/// Vulkan pool and handed over and back.
/// </summary>
[SupportedOSPlatform("linux")]
internal sealed class DmaBufFeed : PoolFeed
{
    private readonly HardwareDevice _vaapi;
    private readonly HardwareFramePool _surfaces;
    private readonly VulkanDmaBufImporter _importer;
    private readonly List<Frame> _produced = [];
    private readonly List<Frame> _imported = [];

    public DmaBufFeed(HardwareDevice device, int height)
        : base(device, height)
    {
        _vaapi = HardwareDevice.CreateForAdapter(
            HardwareDeviceType.Vaapi,
            TestGpus.Adapter(GpuVendor.Amd)
        );
        _surfaces = HardwareFramePool.Create(
            _vaapi,
            PixelFormat.Vaapi,
            PixelFormat.Nv12,
            TestMedia.Width,
            TestMedia.Height
        );
        _importer = new VulkanDmaBufImporter(Pool);
    }

    public override Frame Feed(Frame picture)
    {
        Frame surface = new();
        _produced.Add(surface);
        _surfaces.Upload(picture, surface);
        using Frame drm = new();
        drm.PixelFormat = PixelFormat.DrmPrime;
        surface.MapTo(drm, HardwareMapAccess.Read);
        DrmPrimeImage image = TestSurfaces.SingleLayer(drm);
        Assert.IsTrue(
            _importer.Supports(image.Objects[0].Modifier),
            $"Modifier 0x{image.Objects[0].Modifier:x16} is not importable for encoding."
        );
        Frame vulkan = new();
        _imported.Add(vulkan);
        _importer.Import(image, TestMedia.Width, TestMedia.Height, vulkan);
        _importer.Acquire(vulkan);
        return vulkan;
    }

    // Every imported picture goes back to its producer.
    public override void Drained()
    {
        foreach (Frame vulkan in _imported)
        {
            _importer.Release(vulkan);
        }
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            foreach (Frame frame in _imported.Concat(_produced))
            {
                frame.Dispose();
            }

            _importer.Dispose();
            _surfaces.Dispose();
            _vaapi.Dispose();
        }

        base.Dispose(disposing);
    }
}
