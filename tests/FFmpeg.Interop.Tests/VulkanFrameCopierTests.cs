using FFmpeg.Interop.Native;

namespace FFmpeg.Interop.Tests;

/// <summary>Copies between surfaces on the GPU, ordered by the frames' semaphores.</summary>
[TestClass]
[TestCategory("Integration")]
public sealed class VulkanFrameCopierTests
{
    [TestInitialize]
    public void RequireNatives() => TestNatives.Require();

    [TestMethod]
    [TestCategory("RequiresVulkan")]
    [DataRow("nv12")]
    [DataRow("yuv420p")]
    [DataRow("bgra")]
    public void VulkanFrames_CopyTo_CopiesThePictureOnTheGpu(string format)
    {
        using var device = HardwareDevice.Create(HardwareDeviceType.Vulkan);
        using var pool = HardwareFramePool.Create(
            device,
            PixelFormat.Vulkan,
            PixelFormat.Parse(format),
            64,
            48
        );
        (Frame source, byte[] pixels) = TestSurfaces.Uploaded(pool, seed: 21);
        using (source)
        {
            using Frame copy = new();
            pool.GetFrame(copy);
            source.PresentationTimestamp = 42;

            source.CopyTo(copy);

            Assert.AreEqual(42, copy.PresentationTimestamp);
            Assert.AreSequenceEqual(pixels, TestSurfaces.Downloaded(copy));
            Assert.AreSequenceEqual(
                pixels,
                TestSurfaces.Downloaded(source),
                "the source is left as it was"
            );
        }
    }

    // Copies queue without waiting and stay ordered by the frames' semaphores: FFmpeg's download of the
    // destination waits for each one, across several copies through one queue.
    [TestMethod]
    [TestCategory("RequiresVulkan")]
    [DataRow("nv12")]
    [DataRow("bgra")]
    public void VulkanFrameCopier_QueuedCopies_ReachTheDestinationInOrder(string format)
    {
        using var device = HardwareDevice.Create(HardwareDeviceType.Vulkan);
        using var pool = HardwareFramePool.Create(
            device,
            PixelFormat.Vulkan,
            PixelFormat.Parse(format),
            64,
            48
        );
        using VulkanFrameCopier copier = new(device);
        (Frame first, _) = TestSurfaces.Uploaded(pool, seed: 31);
        (Frame second, byte[] pixels) = TestSurfaces.Uploaded(pool, seed: 37);
        using (first)
        using (second)
        {
            using Frame copy = new();
            pool.GetFrame(copy);
            second.PresentationTimestamp = 7;

            ulong a = copier.Copy(first, copy);
            ulong b = copier.Copy(second, copy);

            Assert.IsGreaterThan(a, b);
            Assert.AreSequenceEqual(
                pixels,
                TestSurfaces.Downloaded(copy),
                "the later copy lands last"
            );
            Assert.AreEqual(7, copy.PresentationTimestamp);
            Assert.IsTrue(copier.IsComplete(b), "the download waited for the copy");
        }
    }

    [TestMethod]
    public void VulkanFrameCopier_AnotherDeviceType_Throws()
    {
        HardwareDevice? device = null;
        foreach (
            HardwareDeviceType type in new[]
            {
                HardwareDeviceType.D3D11VA,
                HardwareDeviceType.Vaapi,
                HardwareDeviceType.VideoToolbox,
            }
        )
        {
            if (HardwareDevice.TryCreate(type, out device))
            {
                break;
            }
        }

        if (device is null)
        {
            Assert.Inconclusive("No hardware device other than Vulkan opens here.");
        }

        using (device)
        {
            _ = Assert.ThrowsExactly<ArgumentException>(() => new VulkanFrameCopier(device));
        }
    }

    // The encoder input's copy path for a modifier the encoder cannot read: the DMA-BUF imported once for
    // reads, copied into an encoder surface without a CPU wait, then handed back after the copy.
    [TestMethod]
    [TestCategory("RequiresVulkan")]
    [OSCondition(OperatingSystems.Linux)]
    [System.Runtime.Versioning.SupportedOSPlatform("linux")]
    public void VulkanFrameCopier_FromAnImportedDmaBuf_CopiesBeforeTheHandBack()
    {
        using var device = HardwareDevice.Create(HardwareDeviceType.Vulkan);
        TestSurfaces.RequireDmaBufSharing(device);
        using HardwareFramePool producer = TestSurfaces.DmaBufProducer(device, 64, 48);
        using var reads = HardwareFramePool.Create(
            device,
            PixelFormat.Vulkan,
            PixelFormat.Nv12,
            64,
            48,
            configure: static pool =>
            {
                // SAFETY: a Vulkan pool's hwctx is this structure, and the pool is not initialised yet.
                unsafe
                {
                    ((AVVulkanFramesContext*)pool.Context->hwctx)->usage =
                        VkImageUsageFlagBits.VK_IMAGE_USAGE_TRANSFER_SRC_BIT
                        | VkImageUsageFlagBits.VK_IMAGE_USAGE_SAMPLED_BIT;
                }
            }
        );
        using var encoder = HardwareFramePool.Create(
            device,
            PixelFormat.Vulkan,
            PixelFormat.Nv12,
            64,
            48
        );
        using VulkanDmaBufImporter importer = new(reads);
        using VulkanFrameCopier copier = new(device);
        (Frame source, byte[] pixels) = TestSurfaces.Uploaded(producer, seed: 41);
        using (source)
        {
            using Frame drm = new();
            drm.PixelFormat = PixelFormat.DrmPrime;
            source.MapTo(drm, HardwareMapAccess.Read);
            using Frame imported = new();
            importer.Import(TestSurfaces.SingleLayer(drm), 64, 48, imported);
            using Frame copy = new();
            encoder.GetFrame(copy);

            importer.Acquire(imported);
            ulong done = copier.Copy(imported, copy);
            importer.Release(imported);

            Assert.IsTrue(copier.IsComplete(done), "the hand-back ran after the copy");
            Assert.AreSequenceEqual(pixels, TestSurfaces.Downloaded(copy));
        }
    }

    // The path a DMA-BUF takes into a Vulkan encoder: mapped into Vulkan (an image the encoder cannot
    // read from directly), then copied into a surface of the encoder's own pool.
    [TestMethod]
    [TestCategory("RequiresVulkan")]
    [OSCondition(OperatingSystems.Linux)]
    public void VulkanCopyTo_FromAMappedDmaBuf_CopiesThePicture()
    {
        using var device = HardwareDevice.Create(HardwareDeviceType.Vulkan);
        TestSurfaces.RequireDmaBufSharing(device);

        using HardwareFramePool producer = TestSurfaces.DmaBufProducer(device, 64, 48);
        using var pool = HardwareFramePool.Create(
            device,
            PixelFormat.Vulkan,
            PixelFormat.Nv12,
            64,
            48
        );
        using var imports = HardwareFramePool.Create(
            device,
            PixelFormat.Vulkan,
            PixelFormat.Nv12,
            64,
            48
        );
        (Frame source, byte[] pixels) = TestSurfaces.Uploaded(producer, seed: 23);
        using (source)
        {
            using Frame drm = new();
            drm.PixelFormat = PixelFormat.DrmPrime;
            source.MapTo(drm, HardwareMapAccess.Read);
            using Frame mapped = new();
            drm.MapTo(imports, mapped, HardwareMapAccess.Read);
            using Frame copy = new();
            pool.GetFrame(copy);

            mapped.CopyTo(copy);

            Assert.AreSequenceEqual(pixels, TestSurfaces.Downloaded(copy));
        }
    }

    [TestMethod]
    [TestCategory("RequiresVulkan")]
    public void VulkanFrames_CopyToAnotherSizeOrSystemMemory_Throws()
    {
        using var device = HardwareDevice.Create(HardwareDeviceType.Vulkan);
        using var small = HardwareFramePool.Create(
            device,
            PixelFormat.Vulkan,
            PixelFormat.Nv12,
            64,
            48
        );
        using var large = HardwareFramePool.Create(
            device,
            PixelFormat.Vulkan,
            PixelFormat.Nv12,
            128,
            96
        );
        using Frame from = new();
        small.GetFrame(from);
        using Frame to = new();
        large.GetFrame(to);
        using Frame system = new();
        system.AllocateVideo(64, 48, PixelFormat.Nv12);

        _ = Assert.ThrowsExactly<ArgumentException>(() => from.CopyTo(to));
        _ = Assert.ThrowsExactly<NotSupportedException>(() => from.CopyTo(system));
        _ = Assert.ThrowsExactly<NotSupportedException>(() => system.CopyTo(from));
    }
}
