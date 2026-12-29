static class Passes
{
    // va_list only ever crosses the boundary as a parameter, where every supported ABI passes a
    // pointer. unsigned long is 32-bit on Windows and 64-bit elsewhere; CULong carries that.
    // FILE only appears as FILE* in the dump helpers; callers pass a native C runtime FILE*, so it is
    // opaque here (_iobuf is its Windows spelling, _IO_FILE glibc's).
    public static readonly string[] CommonRemaps =
    [
        "va_list=void*",
        "unsigned long=System.Runtime.InteropServices.CULong",
        "FILE=void",
        "_iobuf=void",
        "_IO_FILE=void",
    ];

    // Macros that expand to compound literals or other expressions ClangSharp cannot lower; each has
    // a hand-written equivalent in src/FFmpeg.Interop.
    //
    // FF_API_* are FFmpeg's internal deprecation switches, not API. AV_CH_* are legacy channel masks
    // built by shifting by an enum value, which C# rejects; AVChannelLayout is the current API.
    // C variadic functions cannot be called with runtime marshalling disabled: format in managed code
    // and use avio_write, and read FFmpeg's log through av_log_set_callback.
    public static readonly string[] CommonExcludes =
    [
        "AV_TIME_BASE_Q",
        "AVStreamGroupLCEVC",
        "FF_API_*",
        "AV_CH_*",
        "AV_CHANNEL_LAYOUT_*",
        "av_log",
        "av_log_once",
        "avio_printf",
    ];

    // Calls that only read static tables or do integer arithmetic: they never block, allocate, take a
    // lock or call back into managed code, so they may skip the GC transition. Several sit on the per
    // frame and per packet path (timestamp rescaling, format lookups).
    public static readonly string[] NoGCTransition =
    [
        "avutil_version",
        "avcodec_version",
        "avformat_version",
        "avdevice_version",
        "swscale_version",
        "swresample_version",
        "av_rescale",
        "av_rescale_q",
        "av_rescale_rnd",
        "av_rescale_q_rnd",
        "av_compare_ts",
        "av_packet_rescale_ts",
        "av_get_bytes_per_sample",
        "av_sample_fmt_is_planar",
        "av_get_sample_fmt_name",
        "av_get_pix_fmt_name",
        "av_pix_fmt_desc_get",
        "av_pix_fmt_count_planes",
        "avcodec_get_name",
        "avcodec_get_type",
        "avcodec_descriptor_get",
        "av_hwdevice_get_type_name",
        "av_codec_is_encoder",
        "av_codec_is_decoder",
        "av_frame_is_writable",
        "av_buffer_is_writable",
    ];

    private const string Util = "ffmpeg:libavutil/";

    public static readonly IReadOnlyList<Pass> All =
    [
        new("helpers", "avutil", "LibAVUtilHelpers", Host.Windows, [], [], [], [], []),
        new(
            "avutil",
            "avutil",
            "LibAVUtil",
            Host.Windows,
            [
                "libavutil/audio_fifo.h",
                "libavutil/avutil.h",
                "libavutil/buffer.h",
                "libavutil/channel_layout.h",
                "libavutil/cpu.h",
                "libavutil/dict.h",
                "libavutil/display.h",
                "libavutil/error.h",
                "libavutil/frame.h",
                "libavutil/hdr_dynamic_metadata.h",
                "libavutil/hwcontext.h",
                "libavutil/imgutils.h",
                "libavutil/log.h",
                "libavutil/mastering_display_metadata.h",
                "libavutil/mathematics.h",
                "libavutil/mem.h",
                "libavutil/opt.h",
                "libavutil/pixdesc.h",
                "libavutil/pixfmt.h",
                "libavutil/rational.h",
                "libavutil/samplefmt.h",
                "libavutil/time.h",
                "libavutil/version.h",
            ],
            [
                Util + "audio_fifo.h",
                Util + "avutil.h",
                Util + "buffer.h",
                Util + "channel_layout.h",
                Util + "cpu.h",
                Util + "dict.h",
                Util + "display.h",
                Util + "error.h",
                Util + "frame.h",
                Util + "hdr_dynamic_metadata.h",
                Util + "hwcontext.h",
                Util + "imgutils.h",
                Util + "log.h",
                Util + "mastering_display_metadata.h",
                Util + "mathematics.h",
                Util + "mem.h",
                Util + "opt.h",
                Util + "pixdesc.h",
                Util + "pixfmt.h",
                Util + "rational.h",
                Util + "samplefmt.h",
                Util + "time.h",
                Util + "version.h",
            ],
            [],
            [],
            []
        ),
        Library(
            "avcodec",
            "LibAVCodec",
            [
                "avcodec.h",
                "bsf.h",
                "codec.h",
                "codec_desc.h",
                "codec_id.h",
                "codec_par.h",
                "defs.h",
                "packet.h",
                "version.h",
                "version_major.h",
            ]
        ),
        Library(
            "avformat",
            "LibAVFormat",
            ["avformat.h", "avio.h", "version.h", "version_major.h"],
            // An anonymous struct reached through a pointer field gets an invalid generated name.
            remaps: ["anonymous:ffmpeg:libavformat/avformat.h:offsets=AVStreamGroupTileGridOffset"]
        ),
        Library("avdevice", "LibAVDevice", ["avdevice.h", "version.h", "version_major.h"]),
        Library("swscale", "LibSwScale", ["swscale.h", "version.h", "version_major.h"]),
        Library("swresample", "LibSwResample", ["swresample.h", "version.h", "version_major.h"]),
        // Only the version: libavfilter is not bound yet, but libavdevice links it, so the loader must load
        // and check it before libavdevice resolves.
        Library(
            "avfilter",
            "LibAVFilter",
            ["avfilter.h", "buffersrc.h", "buffersink.h", "version_major.h"]
        ),
        // Hardware contexts: one pass per API, each traversing only its own hwcontext header. The
        // SDK types they mention stay opaque (remapped to void, so pointers become void*); a
        // consumer holds them as the handles the SDK's own bindings define.
        HwContext("hw_drm", "hwcontext_drm.h", []),
        HwContext("hw_vaapi", "hwcontext_vaapi.h", ["libva"], ["VASurfaceAttrib=void"]),
        VulkanContext(),
        CudaContext(),
        HwContext(
            "hw_d3d11va",
            "hwcontext_d3d11va.h",
            [],
            [
                "ID3D11Device=void",
                "ID3D11DeviceContext=void",
                "ID3D11VideoDevice=void",
                "ID3D11VideoContext=void",
                "ID3D11Texture2D=void",
            ]
        ),
        HwContext(
            "hw_d3d12va",
            "hwcontext_d3d12va.h",
            [],
            [
                "ID3D12Device=void",
                "ID3D12VideoDevice=void",
                "ID3D12Resource=void",
                "ID3D12Fence=void",
                "DXGI_FORMAT=int",
                "D3D12_RESOURCE_FLAGS=int",
                "D3D12_HEAP_FLAGS=int",
            ]
        ),
        Direct3D(),
    ];

    // hwcontext_vulkan.h embeds Vulkan values (enums and VkPhysicalDeviceFeatures2 by value), which are
    // generated from the pinned Vulkan-Headers, restricted to the declarations
    // the context structs use. Vulkan handles stay opaque: on the 64-bit targets these bindings support,
    // dispatchable and non-dispatchable handles alike are pointers to incomplete structs.
    private static Pass VulkanContext() =>
        new(
            "hw_vulkan",
            "avutil",
            "LibAVUtil",
            Host.Windows,
            ["libavutil/hwcontext_vulkan.h"],
            ["ffmpeg:libavutil/hwcontext_vulkan.h", "vulkan:vulkan/vulkan_core.h"],
            ["vulkan"],
            [
                "VkInstance_T=void",
                "VkPhysicalDevice_T=void",
                "VkDevice_T=void",
                "VkImage_T=void",
                "VkSemaphore_T=void",
                "VkDeviceMemory_T=void",
                "VkAllocationCallbacks=void",
                "VkQueue_T=void",
                "VkCommandPool_T=void",
                "VkCommandBuffer_T=void",
                "VkRenderPass_T=void",
                "VkFramebuffer_T=void",
                "VkBuffer_T=void",
            ],
            []
        )
        {
            DeclarationFilter =
            [
                "AV*",
                "av_*",
                "VkPhysicalDeviceFeatures",
                "VkPhysicalDeviceFeatures2",
                "VkStructureType",
                "VkFormat",
                "VkImageTiling",
                "VkImageLayout",
                "VkQueueFlagBits",
                "VkMemoryPropertyFlagBits",
                "VkImageUsageFlagBits",
                "VkVideoCodecOperationFlagBitsKHR",
                // Identifying which GPU a Vulkan device is (its LUID and UUID).
                "VkPhysicalDeviceProperties2",
                "VkPhysicalDeviceProperties",
                "VkPhysicalDeviceLimits",
                "VkPhysicalDeviceSparseProperties",
                "VkPhysicalDeviceType",
                "VkPhysicalDeviceIDProperties",
                // Copying between two frames' images on the GPU: one command buffer, its barriers and
                // copies, and a submission ordered by the frames' timeline semaphores.
                "VkResult",
                "VkCommandPoolCreateInfo",
                "VkCommandPoolCreateFlagBits",
                "VkCommandBufferAllocateInfo",
                "VkCommandBufferLevel",
                "VkCommandBufferBeginInfo",
                "VkCommandBufferUsageFlagBits",
                "VkCommandBufferInheritanceInfo",
                "VkImageMemoryBarrier",
                "VkImageSubresourceRange",
                "VkImageSubresourceLayers",
                "VkImageAspectFlagBits",
                "VkImageCopy",
                "VkOffset3D",
                "VkExtent3D",
                "VkAccessFlagBits",
                "VkPipelineStageFlagBits",
                "VkSubmitInfo",
                "VkTimelineSemaphoreSubmitInfo",
                "VkSemaphoreWaitInfo",
                "VkSemaphoreWaitFlagBits",
                "VkDeviceQueueInfo2",
                // Importing a DMA-BUF as a Vulkan image made for a pool's use (an encoder's video
                // profile), with its own memory and timeline semaphore.
                "av_vk_frame_alloc",
                "VkImageCreateInfo",
                "VkImageCreateFlagBits",
                "VkImageType",
                "VkSharingMode",
                "VkSampleCountFlagBits",
                "VkExternalMemoryImageCreateInfo",
                "VkExternalMemoryHandleTypeFlagBits",
                "VkImageDrmFormatModifierExplicitCreateInfoEXT",
                "VkSubresourceLayout",
                "VkImportMemoryFdInfoKHR",
                "VkMemoryFdPropertiesKHR",
                "VkMemoryAllocateInfo",
                "VkMemoryDedicatedAllocateInfo",
                "VkMemoryRequirements",
                "VkMemoryRequirements2",
                "VkImageMemoryRequirementsInfo2",
                "VkSemaphoreCreateInfo",
                "VkSemaphoreTypeCreateInfo",
                "VkSemaphoreType",
                "VkPhysicalDeviceImageFormatInfo2",
                "VkPhysicalDeviceExternalImageFormatInfo",
                "VkPhysicalDeviceImageDrmFormatModifierInfoEXT",
                "VkImageFormatProperties2",
                "VkImageFormatProperties",
                "VkExternalImageFormatProperties",
                "VkExternalMemoryProperties",
                "VkExternalMemoryFeatureFlagBits",
                "VkFormatProperties2",
                "VkFormatProperties",
                "VkDrmFormatModifierPropertiesListEXT",
                "VkDrmFormatModifierPropertiesEXT",
                "VkFormatFeatureFlagBits",
                "VkImageDrmFormatModifierListCreateInfoEXT",
                "VkImportSemaphoreFdInfoKHR",
                "VkSemaphoreImportFlagBits",
                "VkExternalSemaphoreHandleTypeFlagBits",
                "VkExportSemaphoreCreateInfo",
                "VkSemaphoreGetFdInfoKHR",
                "VkMemoryGetFdInfoKHR",
                "VkImageDrmFormatModifierPropertiesEXT",
                "VkImageSubresource",
            ],
        };

    // The Direct3D and DXGI calls behind the D3D11VA and D3D12VA extensions, from the Windows SDK.
    private static Pass Direct3D() =>
        new(
            "direct3d",
            "d3d12",
            "Direct3DConstants",
            Host.Windows,
            ["d3d11_4.h", "d3d12.h", "d3d12video.h", "dxgi.h"],
            [
                "windows:um/d3d11.h",
                "windows:um/d3d11_3.h",
                "windows:um/d3d11_4.h",
                "windows:um/d3d12.h",
                "windows:um/d3d12video.h",
                "windows:shared/dxgi.h",
                "windows:shared/dxgiformat.h",
                "windows:um/winnt.h",
                "windows:shared/dxgicommon.h",
            ],
            [],
            ["wchar_t=char", "ID3D12PipelineState=void"],
            // Each interface carries its identifier as its [Guid].
            ["IID_*"]
        )
        {
            Namespace = "FFmpeg.Interop.Native.Direct3D",
            Methods = new(StringComparer.Ordinal)
            {
                ["ID3D11DeviceChild"] = ["GetDevice"],
                ["ID3D11Texture2D"] = ["GetDesc"],
                ["ID3D11DeviceContext"] = ["CopySubresourceRegion", "Flush"],
                ["ID3D11DeviceContext4"] = ["Signal", "Wait"],
                ["ID3D12DeviceChild"] = ["GetDevice"],
                ["ID3D12Device"] =
                [
                    "CreateCommandQueue",
                    "CreateCommandAllocator",
                    "CreateCommandList",
                    "CreateFence",
                ],
                ["ID3D11Device"] = [],
                ["ID3D11Resource"] = [],
                ["ID3D11Fence"] = [],
                ["ID3D12Resource"] = ["GetDesc"],
                ["ID3D12Fence"] = ["GetCompletedValue", "SetEventOnCompletion", "Signal"],
                ["ID3D12CommandQueue"] = ["ExecuteCommandLists", "Signal", "Wait"],
                ["ID3D12CommandAllocator"] = ["Reset"],
                ["ID3D12CommandList"] = [],
                ["ID3D12GraphicsCommandList"] = ["Close", "Reset", "CopyTextureRegion"],
                ["ID3D12VideoDevice"] = ["CheckFeatureSupport"],
                ["ID3D12VideoDevice3"] = [],
                ["IDXGIFactory1"] = ["EnumAdapters1"],
                ["IDXGIAdapter1"] = ["GetDesc1"],
            },
            DeclarationFilter =
            [
                "ID3D11Device",
                "ID3D11DeviceChild",
                "ID3D11Resource",
                "ID3D11Fence",
                "ID3D11Texture2D",
                "ID3D11DeviceContext",
                "ID3D11DeviceContext4",
                "D3D11_TEXTURE2D_DESC",
                "D3D11_USAGE",
                "D3D11_BOX",
                "ID3D12DeviceChild",
                "ID3D12Device",
                "ID3D12Resource",
                "ID3D12Fence",
                "ID3D12CommandQueue",
                "ID3D12CommandAllocator",
                "ID3D12CommandList",
                "ID3D12GraphicsCommandList",
                "ID3D12VideoDevice",
                "ID3D12VideoDevice3",
                "D3D12_BOX",
                "D3D12_TEXTURE_COPY_LOCATION",
                "D3D12_TEXTURE_COPY_TYPE",
                "D3D12_PLACED_SUBRESOURCE_FOOTPRINT",
                "D3D12_SUBRESOURCE_FOOTPRINT",
                "D3D12_COMMAND_QUEUE_DESC",
                "D3D12_COMMAND_QUEUE_FLAGS",
                "D3D12_COMMAND_LIST_TYPE",
                "D3D12_FENCE_FLAGS",
                "D3D12_RESOURCE_DESC",
                "D3D12_RESOURCE_DIMENSION",
                "D3D12_RESOURCE_FLAGS",
                "D3D12_TEXTURE_LAYOUT",
                "D3D12_FEATURE_VIDEO",
                "D3D12_FEATURE_DATA_VIDEO_ENCODER_CODEC",
                "D3D12_FEATURE_DATA_VIDEO_ENCODER_RATE_CONTROL_MODE",
                "D3D12_VIDEO_ENCODER_CODEC",
                "D3D12_VIDEO_ENCODER_RATE_CONTROL_MODE",
                "IDXGIFactory1",
                "IDXGIAdapter1",
                "DXGI_ADAPTER_DESC1",
                "_LUID",
                "DXGI_ADAPTER_FLAG",
                "DXGI_FORMAT",
                "DXGI_SAMPLE_DESC",
            ],
        };

    // AVCUDAFramesContext holds a CUDA_ARRAY3D_DESCRIPTOR by value, so that descriptor and its format
    // enum are bound from the CUDA driver header with their layout; the handles stay opaque.
    private static Pass CudaContext() =>
        new(
            "hw_cuda",
            "avutil",
            "LibAVUtil",
            Host.Windows,
            ["ffnvcodec/dynlink_cuda.h", "libavutil/hwcontext_cuda.h"],
            ["ffmpeg:libavutil/hwcontext_cuda.h", "nvcodec:ffnvcodec/dynlink_cuda.h"],
            ["nvcodec"],
            ["CUctx_st=void", "CUstream_st=void", "CUarray_st=void"],
            []
        )
        {
            DeclarationFilter =
            [
                "AV*",
                "av_*",
                "CUDA_ARRAY3D_DESCRIPTOR_st",
                "CUarray_format_enum",
            ],
        };

    private static Pass HwContext(
        string name,
        string header,
        string[] includeRoots,
        string[]? remaps = null,
        string? prelude = null
    ) =>
        new(
            name,
            "avutil",
            "LibAVUtil",
            Host.Windows,
            [.. (prelude is null ? [] : new[] { prelude }), $"libavutil/{header}"],
            [$"ffmpeg:libavutil/{header}"],
            includeRoots,
            remaps ?? [],
            []
        );

    private static Pass Library(
        string library,
        string className,
        string[] headers,
        string[]? remaps = null
    ) =>
        new(
            library,
            library,
            className,
            Host.Windows,
            [.. headers.Select(h => $"lib{library}/{h}")],
            [.. headers.Select(h => $"ffmpeg:lib{library}/{h}")],
            [],
            remaps ?? [],
            []
        );

    // Diagnostics that are expected on every run and carry no information: function-like macros
    // (hand-written where needed) and GCC attributes on inline functions.
    public static bool IsAllowedDiagnostic(string diagnostic) =>
        diagnostic.Contains("Function like macro definition", StringComparison.Ordinal)
        || diagnostic.Contains("Unsupported attribute", StringComparison.Ordinal);
}
