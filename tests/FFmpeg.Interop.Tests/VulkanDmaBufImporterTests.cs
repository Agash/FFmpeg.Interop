namespace FFmpeg.Interop.Tests;

/// <summary>A producer's DMA-BUFs read in place by a Vulkan device.</summary>
[TestClass]
[TestCategory("Integration")]
public sealed class VulkanDmaBufImporterTests(TestContext context)
{
    [TestInitialize]
    public void RequireNatives() => TestNatives.Require();

    // A DMA-BUF imported for a pool's use is the producer's picture, read in place: copying it out of the
    // imported frame gives back what the producer wrote.
    [TestMethod]
    [TestCategory("RequiresVulkan")]
    [OSCondition(OperatingSystems.Linux)]
    [System.Runtime.Versioning.SupportedOSPlatform("linux")]
    public void VulkanDmaBufImporter_ImportedPicture_IsTheProducersPicture()
    {
        using var device = HardwareDevice.Create(HardwareDeviceType.Vulkan);
        TestSurfaces.RequireDmaBufSharing(device);
        using HardwareFramePool producer = TestSurfaces.DmaBufProducer(device, 64, 48);

        using HardwareFramePool pool = TestSurfaces.Readable(device, 64, 48);
        using VulkanDmaBufImporter importer = new(pool);
        (Frame source, byte[] pixels) = TestSurfaces.Uploaded(producer, seed: 29);
        using (source)
        {
            using Frame drm = new();
            drm.PixelFormat = PixelFormat.DrmPrime;
            source.MapTo(drm, HardwareMapAccess.Read);
            DrmPrimeImage image = TestSurfaces.SingleLayer(drm);
            Assert.Contains(image.Objects[0].Modifier, importer.SupportedModifiers);
            Assert.IsTrue(importer.Supports(image.Objects[0].Modifier));

            using Frame imported = new();
            importer.Import(image, 64, 48, imported);
            Assert.IsTrue(imported.TryGetVulkanFrame(out VulkanFrame view));
            Assert.AreEqual(1, view.ImageCount);
            _ = Assert.ThrowsExactly<InvalidOperationException>(() => importer.Release(imported));

            importer.Acquire(imported);
            _ = Assert.ThrowsExactly<InvalidOperationException>(() => importer.Acquire(imported));
            using Frame copy = new();
            pool.GetFrame(copy);
            imported.CopyTo(copy);
            importer.Release(imported);

            Assert.AreSequenceEqual(pixels, TestSurfaces.Downloaded(copy));
        }
    }

    // A producer that synchronises explicitly hands its picture over before the GPU has written it: the
    // importer's GPU work waits for the producer's sync point, with no thread blocked on it.
    [TestMethod]
    [TestCategory("RequiresVulkan")]
    [OSCondition(OperatingSystems.Linux)]
    [System.Runtime.Versioning.SupportedOSPlatform("linux")]
    public async Task VulkanDmaBufImporter_Acquire_WaitsOnTheGpuForTheProducersSyncPoint()
    {
        using var device = HardwareDevice.Create(HardwareDeviceType.Vulkan);
        TestSurfaces.RequireDmaBufSharing(device);
        using HardwareFramePool producer = TestSurfaces.DmaBufProducer(device, 64, 48);
        using HardwareFramePool pool = TestSurfaces.Readable(device, 64, 48);
        using VulkanDmaBufImporter importer = new(pool);
        Assert.IsTrue(importer.WaitsForSyncPoints);
        using DrmTimeline timeline = new();
        (Frame source, byte[] pixels) = TestSurfaces.Uploaded(producer, seed: 31);
        using (source)
        {
            using Frame drm = new();
            drm.PixelFormat = PixelFormat.DrmPrime;
            source.MapTo(drm, HardwareMapAccess.Read);
            using Frame imported = new();
            importer.Import(TestSurfaces.SingleLayer(drm), 64, 48, imported);

            // Acquiring queues the wait and returns; giving the frame back waits for that hand-over.
            importer.Acquire(imported, new DrmSyncPoint(timeline.Fd, 1));
            var released = Task.Run(() => importer.Release(imported), context.CancellationToken);
            await Assert.ThrowsExactlyAsync<TimeoutException>(() =>
                released.WaitAsync(
                    TimeSpan.FromMilliseconds(300),
                    TimeProvider.System,
                    context.CancellationToken
                )
            );

            timeline.Signal(1);
            await released.WaitAsync(
                TimeSpan.FromSeconds(10),
                TimeProvider.System,
                context.CancellationToken
            );

            importer.Acquire(imported, new DrmSyncPoint(timeline.Fd, 1));
            using Frame copy = new();
            pool.GetFrame(copy);
            imported.CopyTo(copy);
            importer.Release(imported);
            Assert.AreSequenceEqual(pixels, TestSurfaces.Downloaded(copy));
        }
    }

    [TestMethod]
    [TestCategory("RequiresVulkan")]
    [OSCondition(OperatingSystems.Linux)]
    [System.Runtime.Versioning.SupportedOSPlatform("linux")]
    public void VulkanDmaBufImporter_PictureOfSeveralObjectsOrAnUnknownModifier_IsRefused()
    {
        using var device = HardwareDevice.Create(HardwareDeviceType.Vulkan);
        TestSurfaces.RequireDmaBufSharing(device);
        using var pool = HardwareFramePool.Create(
            device,
            PixelFormat.Vulkan,
            PixelFormat.Nv12,
            64,
            48
        );
        using VulkanDmaBufImporter importer = new(pool);
        using Frame frame = new();
        DrmLayer layer = new(
            TestSurfaces.Nv12Fourcc,
            [new DrmPlane(0, 0, 64), new DrmPlane(1, 0, 64)]
        );
        DrmPrimeImage twoObjects = new(
            [new DrmObject(0, 4096, 0), new DrmObject(1, 4096, 0)],
            [layer]
        );
        DrmPrimeImage unknown = new(
            [new DrmObject(0, 8192, 0x00ffffffffffffff)],
            [
                new DrmLayer(
                    TestSurfaces.Nv12Fourcc,
                    [new DrmPlane(0, 0, 64), new DrmPlane(0, 4096, 64)]
                ),
            ]
        );

        Assert.IsFalse(importer.Supports(0x00ffffffffffffff));
        _ = Assert.ThrowsExactly<NotSupportedException>(() =>
            importer.Import(twoObjects, 64, 48, frame)
        );
        _ = Assert.ThrowsExactly<NotSupportedException>(() =>
            importer.Import(unknown, 64, 48, frame)
        );
        _ = Assert.ThrowsExactly<ArgumentException>(() => importer.Acquire(frame));
    }
}
