using System.Collections.Immutable;
using FFmpeg.Interop.Native;

namespace FFmpeg.Interop.Tests;

/// <summary>Pool surfaces with known pictures, and DMA-BUFs as a producer hands them out.</summary>
internal static class TestSurfaces
{
    // DRM_FORMAT_NV12.
    internal const uint Nv12Fourcc = 0x3231564E;

    // The list a DMA-BUF producer's pool allocates from: linear, which every importer reads. Lives as long
    // as the process, as the pools that point at it allocate lazily.
    // SAFETY: made once and never freed, so every pool may point to it.
    private static readonly unsafe VkImageDrmFormatModifierListCreateInfoEXT* _linearOnly =
        unsafe(Linear());

    // A pool that hands its pictures out as DMA-BUFs, the way a producer allocates them: linear images
    // the application uploads into and others read.
    internal static HardwareFramePool DmaBufProducer(
        HardwareDevice device,
        int width,
        int height
    ) =>
        HardwareFramePool.Create(
            device,
            PixelFormat.Vulkan,
            PixelFormat.Nv12,
            width,
            height,
            configure: static pool =>
            {
                // SAFETY: a Vulkan pool's hwctx is this structure, and the pool is not initialised yet.
                unsafe
                {
                    var frames = (AVVulkanFramesContext*)pool.Context->hwctx;
                    frames->tiling = VkImageTiling.VK_IMAGE_TILING_DRM_FORMAT_MODIFIER_EXT;
                    frames->usage =
                        VkImageUsageFlagBits.VK_IMAGE_USAGE_TRANSFER_DST_BIT
                        | VkImageUsageFlagBits.VK_IMAGE_USAGE_TRANSFER_SRC_BIT
                        | VkImageUsageFlagBits.VK_IMAGE_USAGE_SAMPLED_BIT;
                    frames->create_pnext = _linearOnly;

                    // Without flags FFmpeg adds a mutable format, which DRM-modifier tiling would need
                    // a format list for; a producer that writes the picture in its own format needs
                    // neither.
                    frames->img_flags = (uint)VkImageCreateFlagBits.VK_IMAGE_CREATE_ALIAS_BIT;
                }
            }
        );

    // A pool its pictures can be copied out of, to compare them.
    internal static HardwareFramePool Readable(HardwareDevice device, int width, int height) =>
        HardwareFramePool.Create(
            device,
            PixelFormat.Vulkan,
            PixelFormat.Nv12,
            width,
            height,
            configure: static pool =>
            {
                // SAFETY: a Vulkan pool's hwctx is this structure, and the pool is not initialised yet.
                unsafe
                {
                    ((AVVulkanFramesContext*)pool.Context->hwctx)->usage =
                        VkImageUsageFlagBits.VK_IMAGE_USAGE_TRANSFER_SRC_BIT
                        | VkImageUsageFlagBits.VK_IMAGE_USAGE_TRANSFER_DST_BIT
                        | VkImageUsageFlagBits.VK_IMAGE_USAGE_SAMPLED_BIT;
                }
            }
        );

    // A mapped picture as one NV12 layer: FFmpeg's mappings describe each plane as a layer of its own.
    [System.Runtime.Versioning.SupportedOSPlatform("linux")]
    internal static DrmPrimeImage SingleLayer(Frame drm)
    {
        Assert.IsTrue(drm.TryGetDrmFrame(out DrmFrameDescriptor descriptor));
        ImmutableArray<DrmObject>.Builder objects = ImmutableArray.CreateBuilder<DrmObject>();
        for (int i = 0; i < descriptor.ObjectCount; i++)
        {
            objects.Add(descriptor.GetObject(i));
        }

        ImmutableArray<DrmPlane>.Builder planes = ImmutableArray.CreateBuilder<DrmPlane>();
        for (int layer = 0; layer < descriptor.LayerCount; layer++)
        {
            for (int plane = 0; plane < descriptor.GetPlaneCount(layer); plane++)
            {
                planes.Add(descriptor.GetPlane(layer, plane));
            }
        }

        return new DrmPrimeImage(
            objects.ToImmutable(),
            [new DrmLayer(Nv12Fourcc, planes.ToImmutable())]
        );
    }

    internal static void RequireDmaBufSharing(HardwareDevice device)
    {
        if (
            !device.VulkanDeviceExtensions.Contains("VK_EXT_external_memory_dma_buf")
            || !device.VulkanDeviceExtensions.Contains("VK_EXT_image_drm_format_modifier")
        )
        {
            Assert.Inconclusive("This Vulkan driver cannot share images as DMA-BUFs.");
        }
    }

    // A pool surface holding a random picture, and the picture's packed bytes.
    internal static (Frame Surface, byte[] Pixels) Uploaded(HardwareFramePool pool, int seed)
    {
        using Frame picture = new();
        picture.AllocateVideo(pool.Width, pool.Height, pool.SoftwareFormat);
        byte[] pixels = new byte[picture.GetImageSize()];
        new Random(seed).NextBytes(pixels);
        picture.CopyImageFrom(pixels);
        Frame surface = new();
        pool.Upload(picture, surface);
        return (surface, pixels);
    }

    internal static byte[] Downloaded(Frame surface)
    {
        using Frame picture = new();
        surface.TransferTo(picture);
        byte[] pixels = new byte[picture.GetImageSize()];
        _ = picture.CopyImageTo(pixels);
        return pixels;
    }

    private static unsafe VkImageDrmFormatModifierListCreateInfoEXT* Linear()
    {
        ulong* modifiers = (ulong*)
            System.Runtime.InteropServices.NativeMemory.AllocZeroed(sizeof(ulong));
        var list = (VkImageDrmFormatModifierListCreateInfoEXT*)
            System.Runtime.InteropServices.NativeMemory.AllocZeroed(
                (nuint)sizeof(VkImageDrmFormatModifierListCreateInfoEXT)
            );
        // SAFETY: the memory was allocated above for exactly these structures.
        unsafe
        {
            list->sType =
                VkStructureType.VK_STRUCTURE_TYPE_IMAGE_DRM_FORMAT_MODIFIER_LIST_CREATE_INFO_EXT;
            list->drmFormatModifierCount = 1;
            list->pDrmFormatModifiers = modifiers;
        }

        return list;
    }
}
