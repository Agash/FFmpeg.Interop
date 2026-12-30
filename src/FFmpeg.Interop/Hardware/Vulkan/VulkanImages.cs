#pragma warning disable IDE0380 // The modifier makes the callers vouch for what they pass (see the safety notes); the rule only looks at the body.
using FFmpeg.Interop.Native;

namespace FFmpeg.Interop;

// The images of FFmpeg's Vulkan frames: how many a frame has, who owns them, and the barriers that hand
// them over.
internal static class VulkanImages
{
    // VK_QUEUE_FAMILY_IGNORED: shared between the device's queue families, so no family owns the image.
    public const uint Unowned = ~0u;

    // VK_QUEUE_FAMILY_EXTERNAL: another device of the same driver, or another API.
    public const uint External = ~1u;

    // VK_QUEUE_FAMILY_FOREIGN_EXT: anything at all, for a device that can name it.
    public const uint Foreign = ~2u;

    // One image for all planes, or one for each.
    public static int Count(ref readonly AVVkFrame frame)
    {
        int count = 0;
        while (count < 8 && frame.img[count] is not null)
        {
            count++;
        }

        return count;
    }

    // Moves an image between layouts and queue families. The frame's record of them is the caller's.
    public static VkImageMemoryBarrier Barrier(
        ref readonly AVVkFrame frame,
        int index,
        (VkImageLayout Layout, VkAccessFlagBits Access, uint Family) from,
        (VkImageLayout Layout, VkAccessFlagBits Access, uint Family) to
    ) =>
        new()
        {
            sType = VkStructureType.VK_STRUCTURE_TYPE_IMAGE_MEMORY_BARRIER,
            srcAccessMask = (uint)from.Access,
            dstAccessMask = (uint)to.Access,
            oldLayout = from.Layout,
            newLayout = to.Layout,
            srcQueueFamilyIndex = from.Family,
            dstQueueFamilyIndex = to.Family,
            image = frame.img[index],
            subresourceRange = new()
            {
                aspectMask = (uint)VkImageAspectFlagBits.VK_IMAGE_ASPECT_COLOR_BIT,
                levelCount = 1,
                layerCount = 1,
            },
        };

    // What the memory of images with a DRM format modifier can do as DMA-BUFs; nothing when the driver
    // makes no such images.
    /// <safety>The chain is the image creation chain of a frames context of the device.</safety>
    public static unsafe VkExternalMemoryFeatureFlagBits DmaBufFeatures(
        VulkanDriver device,
        (VkFormat Format, uint Usage, uint Flags) image,
        ReadOnlySpan<uint> families,
        void* chain,
        ulong modifier
    )
    {
        // SAFETY: the caller's promise; everything else pointed to is on this stack or pinned here.
        unsafe
        {
            fixed (uint* shared = families)
            {
                VkPhysicalDeviceImageDrmFormatModifierInfoEXT drm = new()
                {
                    sType =
                        VkStructureType.VK_STRUCTURE_TYPE_PHYSICAL_DEVICE_IMAGE_DRM_FORMAT_MODIFIER_INFO_EXT,
                    pNext = chain,
                    drmFormatModifier = modifier,
                    sharingMode = Sharing(families),
                    queueFamilyIndexCount = (uint)families.Length,
                    pQueueFamilyIndices = shared,
                };
                VkPhysicalDeviceExternalImageFormatInfo external = new()
                {
                    sType =
                        VkStructureType.VK_STRUCTURE_TYPE_PHYSICAL_DEVICE_EXTERNAL_IMAGE_FORMAT_INFO,
                    pNext = &drm,
                    handleType =
                        VkExternalMemoryHandleTypeFlagBits.VK_EXTERNAL_MEMORY_HANDLE_TYPE_DMA_BUF_BIT_EXT,
                };
                VkPhysicalDeviceImageFormatInfo2 info = new()
                {
                    sType = VkStructureType.VK_STRUCTURE_TYPE_PHYSICAL_DEVICE_IMAGE_FORMAT_INFO_2,
                    pNext = &external,
                    format = image.Format,
                    type = VkImageType.VK_IMAGE_TYPE_2D,
                    tiling = VkImageTiling.VK_IMAGE_TILING_DRM_FORMAT_MODIFIER_EXT,
                    usage = image.Usage,
                    flags = image.Flags,
                };
                VkExternalImageFormatProperties found = new()
                {
                    sType = VkStructureType.VK_STRUCTURE_TYPE_EXTERNAL_IMAGE_FORMAT_PROPERTIES,
                };
                VkImageFormatProperties2 properties = new()
                {
                    sType = VkStructureType.VK_STRUCTURE_TYPE_IMAGE_FORMAT_PROPERTIES_2,
                    pNext = &found,
                };
                VkResult result = device.Functions.GetPhysicalDeviceImageFormatProperties2(
                    device.Native.phys_dev,
                    &info,
                    &properties
                );
                return result == VkResult.VK_SUCCESS
                    ? (VkExternalMemoryFeatureFlagBits)
                        found.externalMemoryProperties.externalMemoryFeatures
                    : 0;
            }
        }
    }

    // Images are shared by the queue families they are listed with, or owned by one at a time.
    public static VkSharingMode Sharing(ReadOnlySpan<uint> families) =>
        families.IsEmpty
            ? VkSharingMode.VK_SHARING_MODE_EXCLUSIVE
            : VkSharingMode.VK_SHARING_MODE_CONCURRENT;
}
