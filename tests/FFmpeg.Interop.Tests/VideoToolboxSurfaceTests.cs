namespace FFmpeg.Interop.Tests;

/// <summary>Pixel buffers and surfaces of macOS, shared with FFmpeg without a copy.</summary>
[TestClass]
[TestCategory("Integration")]
[TestCategory("RequiresGpu")]
public sealed class VideoToolboxSurfaceTests
{
    [TestInitialize]
    public void RequireNatives() => TestNatives.Require();

    [TestMethod]
    [TestCategory("RequiresVideoToolbox")]
    [OSCondition(OperatingSystems.OSX)]
    [System.Runtime.Versioning.SupportedOSPlatform("macos")]
    public void WrapCVPixelBuffer_SharesThePixelBufferWithoutACopy()
    {
        using var device = HardwareDevice.CreateForAdapter(
            HardwareDeviceType.VideoToolbox,
            TestGpus.Adapter(GpuVendor.Apple)
        );
        using var pool = HardwareFramePool.Create(
            device,
            PixelFormat.VideoToolbox,
            PixelFormat.Nv12,
            64,
            48
        );
        using Frame source = new();
        source.AllocateVideo(64, 48, PixelFormat.Nv12);
        byte[] pixels = new byte[source.GetImageSize()];
        new Random(9).NextBytes(pixels);
        source.CopyImageFrom(pixels);
        using Frame producer = new();
        pool.Upload(source, producer);
        Assert.IsTrue(producer.TryGetCVPixelBuffer(out nint pixelBuffer));

        using Frame wrapped = new();
        // SAFETY: the pixel buffer belongs to the picture above, which is alive.
        unsafe
        {
            pool.WrapCVPixelBuffer(pixelBuffer, wrapped);
        }

        producer.Reset();

        Assert.IsTrue(wrapped.TryGetCVPixelBuffer(out nint shared));
        Assert.AreEqual(pixelBuffer, shared);
        using Frame downloaded = new();
        wrapped.TransferTo(downloaded);
        byte[] back = new byte[downloaded.GetImageSize()];
        _ = downloaded.CopyImageTo(back);
        Assert.AreSequenceEqual(
            pixels,
            back,
            "The wrapped frame keeps the pixel buffer alive after its producer let go."
        );
    }

    [TestMethod]
    [TestCategory("RequiresVideoToolbox")]
    [OSCondition(OperatingSystems.OSX)]
    [System.Runtime.Versioning.SupportedOSPlatform("macos")]
    [DataRow("nv12", "420v")]
    [DataRow("bgra", "BGRA")]
    public void WrapIOSurface_SharesTheSurfaceWithoutACopy(string format, string code)
    {
        var software = PixelFormat.Parse(format);
        using var device = HardwareDevice.CreateForAdapter(
            HardwareDeviceType.VideoToolbox,
            TestGpus.Adapter(GpuVendor.Apple)
        );
        using var pool = HardwareFramePool.Create(
            device,
            PixelFormat.VideoToolbox,
            software,
            64,
            48
        );
        using Frame source = new();
        source.AllocateVideo(64, 48, software);
        byte[] pixels = new byte[source.GetImageSize()];
        new Random(11).NextBytes(pixels);
        source.CopyImageFrom(pixels);
        using Frame producer = new();
        pool.Upload(source, producer);
        Assert.IsTrue(producer.TryGetCVPixelBuffer(out nint pixelBuffer));
        // SAFETY: the pixel buffer belongs to the picture above, which is alive.
        unsafe
        {
            nint surface = CVPixelBufferGetIOSurface(pixelBuffer);
            Assert.AreNotEqual(0, surface, "VideoToolbox pools are IOSurface-backed.");

            using Frame wrapped = new();
            pool.WrapIOSurface(surface, wrapped);
            Assert.IsTrue(wrapped.TryGetCVPixelBuffer(out nint shared));
            Assert.AreEqual(surface, CVPixelBufferGetIOSurface(shared));
            Assert.IsTrue(wrapped.TryGetIOSurface(out nint wrappedSurface));
            Assert.AreEqual(surface, wrappedSurface);
            using Frame downloaded = new();
            wrapped.TransferTo(downloaded);
            byte[] back = new byte[downloaded.GetImageSize()];
            _ = downloaded.CopyImageTo(back);
            Assert.AreSequenceEqual(pixels, back);

            using var smaller = HardwareFramePool.Create(
                device,
                PixelFormat.VideoToolbox,
                software,
                32,
                32
            );
            using Frame refused = new();
            ArgumentException error = Assert.ThrowsExactly<ArgumentException>(() =>
            {
                smaller.WrapIOSurface(surface, refused);
            });
            Assert.Contains($"64x48 '{code}'", error.Message, StringComparison.Ordinal);
            _ = Assert.ThrowsExactly<ArgumentNullException>(() =>
            {
                pool.WrapIOSurface(0, refused);
            });
        }
    }

    /// <safety>The pixel buffer is alive.</safety>
    [System.Runtime.InteropServices.DllImport(
        "/System/Library/Frameworks/CoreVideo.framework/CoreVideo"
    )]
    private static extern unsafe nint CVPixelBufferGetIOSurface(nint pixelBuffer);
}
