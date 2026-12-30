#pragma warning disable IDE0380 // The modifier makes the callers vouch for what they pass (see the safety notes); the rule only looks at the body.
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using FFmpeg.Interop.Native;
using static FFmpeg.Interop.Native.LibAVCodec;
using static FFmpeg.Interop.Native.LibAVUtil;

namespace FFmpeg.Interop;

// Builds a Vulkan decoder's frames context with DRM-modifier tiling on exportable memory, the shape
// FFmpeg 9's Vulkan decoder takes for output it can share as DMA-BUFs: the modifier list goes ahead of the
// decoder's video profile in the image creation chain. Only modifiers the driver can decode into and
// export with the decoder's usage are listed, so it picks among those.
internal static class VulkanDecodeExport
{
    // SAFETY: the context is the one the caller promises, and the frames context made here is freed or handed
    // to it.

    // The usages a shared decode picture needs: decoded into (and kept as a reference when the driver
    // decodes in place), and read by whoever it is shared with.
    private const VkImageUsageFlagBits KeptUsages =
        VkImageUsageFlagBits.VK_IMAGE_USAGE_VIDEO_DECODE_DST_BIT_KHR
        | VkImageUsageFlagBits.VK_IMAGE_USAGE_VIDEO_DECODE_DPB_BIT_KHR
        | VkImageUsageFlagBits.VK_IMAGE_USAGE_SAMPLED_BIT
        | VkImageUsageFlagBits.VK_IMAGE_USAGE_TRANSFER_SRC_BIT;

    // Builds and sets the decoder's frames context; false when no modifier suits the stream, which
    // fails it.
    /// <safety>The context is one its get_format callback was called with, on a Vulkan device.</safety>
    public static unsafe bool Configure(AVCodecContext* context, ReadOnlySpan<ulong> requested)
    {
        unsafe
        {
            if (context->hw_frames_ctx is not null)
            {
                av_buffer_unref(&context->hw_frames_ctx);
            }

            AVBufferRef* frames = null;
            if (
                avcodec_get_hw_frames_parameters(
                    context,
                    context->hw_device_ctx,
                    AVPixelFormat.AV_PIX_FMT_VULKAN,
                    &frames
                ) < 0
            )
            {
                return false;
            }

            AVHWFramesContext* parameters = (AVHWFramesContext*)frames->data;
            AVVulkanFramesContext* vulkan = (AVVulkanFramesContext*)parameters->hwctx;
            VkImageUsageFlagBits usage = vulkan->usage & KeptUsages;

            ExportChain* chain = ExportChain.Allocate(requested.Length);
            int count = 0;
            try
            {
                VulkanDriver device = new((AVHWDeviceContext*)context->hw_device_ctx->data);
                foreach (ulong modifier in requested)
                {
                    if (
                        VulkanImages
                            .DmaBufFeatures(
                                device,
                                (vulkan->format[0], (uint)usage, vulkan->img_flags),
                                [],
                                vulkan->create_pnext,
                                modifier
                            )
                            .HasFlag(
                                VkExternalMemoryFeatureFlagBits.VK_EXTERNAL_MEMORY_FEATURE_EXPORTABLE_BIT
                            )
                    )
                    {
                        chain->Modifiers[count++] = modifier;
                    }
                }
            }
            catch (NotSupportedException)
            {
                // Deliberately not logged: a device without the entry points has no modifier to offer, which
                // the empty list below reports by failing the stream.
                count = 0;
            }

            if (count == 0)
            {
                NativeMemory.Free(chain);
                av_buffer_unref(&frames);
                return false;
            }

            chain->List = new VkImageDrmFormatModifierListCreateInfoEXT
            {
                sType =
                    VkStructureType.VK_STRUCTURE_TYPE_IMAGE_DRM_FORMAT_MODIFIER_LIST_CREATE_INFO_EXT,
                pNext = vulkan->create_pnext,
                drmFormatModifierCount = (uint)count,
                pDrmFormatModifiers = chain->Modifiers,
            };
            chain->PreviousFree = parameters->free;
            chain->PreviousOpaque = parameters->user_opaque;
            parameters->user_opaque = chain;
            parameters->free = &Free;
            vulkan->tiling = VkImageTiling.VK_IMAGE_TILING_DRM_FORMAT_MODIFIER_EXT;
            vulkan->usage = usage;
            vulkan->create_pnext = &chain->List;

            if (av_hwframe_ctx_init(frames) < 0)
            {
                av_buffer_unref(&frames);
                return false;
            }

            context->hw_frames_ctx = frames;
        }

        return true;
    }

    // The frames context's own free, then the chain the decoder's profile came after.
    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    private static void Free(AVHWFramesContext* frames)
    {
        unsafe
        {
            ExportChain* chain = (ExportChain*)frames->user_opaque;
            frames->user_opaque = chain->PreviousOpaque;
            if (chain->PreviousFree is not null)
            {
                chain->PreviousFree(frames);
            }

            NativeMemory.Free(chain);
        }
    }

    // The modifier list in the image creation chain, as long as the frames context lives, with the
    // modifiers following the struct.
    private struct ExportChain
    {
        public VkImageDrmFormatModifierListCreateInfoEXT List;
        public delegate* unmanaged[Cdecl]<AVHWFramesContext*, void> PreviousFree;
        public void* PreviousOpaque;

        public ulong* Modifiers
        {
            get
            {
                fixed (ExportChain* self = &this)
                {
                    return (ulong*)(self + 1);
                }
            }
        }

        public static ExportChain* Allocate(int modifiers) =>
            (ExportChain*)
                NativeMemory.AllocZeroed(
                    (nuint)(sizeof(ExportChain) + (Math.Max(modifiers, 1) * sizeof(ulong)))
                );
    }
}
