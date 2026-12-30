#pragma warning disable IDE0380 // The modifier makes the callers vouch for what they pass (see the safety notes); the rule only looks at the body.
using System.Collections.Immutable;
using FFmpeg.Interop.Native;

namespace FFmpeg.Interop;

// How a DMA-BUF picture is made into an image that serves where a pool's own images do: with the pool's
// format, its creation chain (a Vulkan encoder's video profile) and its read usages.
internal sealed class VulkanImportFormat
{
    // An encoder's input is read only by the encoder: a video picture's usages must stay within those the
    // driver lists for its profile, which need not include sampling or transfers. Other pools' pictures
    // are read by shaders and copies.
    private const VkImageUsageFlagBits EncoderUsages =
        VkImageUsageFlagBits.VK_IMAGE_USAGE_VIDEO_ENCODE_SRC_BIT_KHR;

    private const VkImageUsageFlagBits ReadUsages =
        VkImageUsageFlagBits.VK_IMAGE_USAGE_SAMPLED_BIT
        | VkImageUsageFlagBits.VK_IMAGE_USAGE_TRANSFER_SRC_BIT;

    // A pool's images are created profile-independent when the encoder may use any profile, which an
    // imported image must be too to be encoder input. Views in other formats are not needed: the
    // encoder reads the picture in its own format, and with DRM-modifier tiling a mutable format would
    // have to list every view format.
    private const uint KeptCreateFlags = (uint)
        VkImageCreateFlagBits.VK_IMAGE_CREATE_VIDEO_PROFILE_INDEPENDENT_BIT_KHR;

    private readonly VulkanDriver _device;
    private readonly void* _chain;
    private readonly VkFormat _format;
    private readonly uint _usage;
    private readonly uint _flags;

    // Every queue family FFmpeg opened, when there are several: the images are then shared by all the
    // queues it uses.
    private readonly uint[] _families;

    /// <safety>The pool is one of the device's, and outlives this object.</safety>
    public unsafe VulkanImportFormat(VulkanDriver device, AVVulkanFramesContext* pool)
    {
        // SAFETY: the caller's promise.
        ref readonly AVVulkanFramesContext frames = ref unsafe(*pool);
        if (frames.format[1] != VkFormat.VK_FORMAT_UNDEFINED)
        {
            throw new NotSupportedException(
                "The pool keeps each plane in an image of its own; a DMA-BUF picture is imported as one multi-planar image."
            );
        }

        _device = device;
        _chain = frames.create_pnext;
        _format = frames.format[0];
        _usage = (uint)(
            frames.usage & (frames.usage.HasFlag(EncoderUsages) ? EncoderUsages : ReadUsages)
        );
        _flags = frames.img_flags & KeptCreateFlags;
        uint[] families = Families(in device.Native);
        _families = families.Length > 1 ? families : [];
    }

    // SAFETY: the chain is the pool's, which outlives this object.
    public bool Supports(ulong modifier) =>
        unsafe(
            VulkanImages.DmaBufFeatures(
                _device,
                (_format, _usage, _flags),
                _families,
                _chain,
                modifier
            )
        ).HasFlag(
            VkExternalMemoryFeatureFlagBits.VK_EXTERNAL_MEMORY_FEATURE_IMPORTABLE_BIT
        );

    public ImmutableArray<ulong> SupportedModifiers()
    {
        VkDrmFormatModifierPropertiesListEXT list = new()
        {
            sType = VkStructureType.VK_STRUCTURE_TYPE_DRM_FORMAT_MODIFIER_PROPERTIES_LIST_EXT,
        };
        VkFormatProperties2 properties = new()
        {
            sType = VkStructureType.VK_STRUCTURE_TYPE_FORMAT_PROPERTIES_2,
            pNext = &list,
        };
        VkDrmFormatModifierPropertiesEXT[] modifiers;

        // SAFETY: the structs are on this stack; the second call fills the array whose length the first one
        // gave.
        unsafe
        {
            _device.Functions.GetPhysicalDeviceFormatProperties2(
                _device.Native.phys_dev,
                _format,
                &properties
            );
            modifiers = new VkDrmFormatModifierPropertiesEXT[list.drmFormatModifierCount];
            fixed (VkDrmFormatModifierPropertiesEXT* entries = modifiers)
            {
                list.pDrmFormatModifierProperties = entries;
                _device.Functions.GetPhysicalDeviceFormatProperties2(
                    _device.Native.phys_dev,
                    _format,
                    &properties
                );
            }
        }

        return [.. modifiers.Select(modifier => modifier.drmFormatModifier).Where(Supports)];
    }

    // An image laid out as the DMA-BUF is, without memory; the caller destroys it.
    public void* CreateImage(
        ulong modifier,
        ReadOnlySpan<VkSubresourceLayout> planes,
        int width,
        int height
    )
    {
        void* image;

        // SAFETY: what the infos point at is pinned or on this stack for the length of the call, and the
        // chain is the pool's.
        unsafe
        {
            fixed (VkSubresourceLayout* layouts = planes)
            fixed (uint* families = _families)
            {
                VkImageDrmFormatModifierExplicitCreateInfoEXT layout = new()
                {
                    sType =
                        VkStructureType.VK_STRUCTURE_TYPE_IMAGE_DRM_FORMAT_MODIFIER_EXPLICIT_CREATE_INFO_EXT,
                    pNext = _chain,
                    drmFormatModifier = modifier,
                    drmFormatModifierPlaneCount = (uint)planes.Length,
                    pPlaneLayouts = layouts,
                };
                VkExternalMemoryImageCreateInfo external = new()
                {
                    sType = VkStructureType.VK_STRUCTURE_TYPE_EXTERNAL_MEMORY_IMAGE_CREATE_INFO,
                    pNext = &layout,
                    handleTypes = (uint)
                        VkExternalMemoryHandleTypeFlagBits.VK_EXTERNAL_MEMORY_HANDLE_TYPE_DMA_BUF_BIT_EXT,
                };
                VkImageCreateInfo create = new()
                {
                    sType = VkStructureType.VK_STRUCTURE_TYPE_IMAGE_CREATE_INFO,
                    pNext = &external,
                    flags = _flags,
                    imageType = VkImageType.VK_IMAGE_TYPE_2D,
                    format = _format,
                    extent = new()
                    {
                        width = (uint)width,
                        height = (uint)height,
                        depth = 1,
                    },
                    mipLevels = 1,
                    arrayLayers = 1,
                    samples = VkSampleCountFlagBits.VK_SAMPLE_COUNT_1_BIT,
                    tiling = VkImageTiling.VK_IMAGE_TILING_DRM_FORMAT_MODIFIER_EXT,
                    usage = _usage,
                    sharingMode = VulkanImages.Sharing(_families),
                    queueFamilyIndexCount = (uint)_families.Length,
                    pQueueFamilyIndices = families,
                    initialLayout = VkImageLayout.VK_IMAGE_LAYOUT_UNDEFINED,
                };
                VulkanFunctions.Check(
                    _device.Functions.CreateImage(
                        _device.Handle,
                        &create,
                        _device.Allocator,
                        &image
                    ),
                    "vkCreateImage"
                );
            }
        }

        return image;
    }

    private static uint[] Families(ref readonly AVVulkanDeviceContext device)
    {
        SortedSet<uint> families = [];
        for (int i = 0; i < device.nb_qf; i++)
        {
            if (device.qf[i].num > 0)
            {
                _ = families.Add((uint)device.qf[i].idx);
            }
        }

        return [.. families];
    }
}
