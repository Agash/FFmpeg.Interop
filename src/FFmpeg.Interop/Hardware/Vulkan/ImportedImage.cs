#pragma warning disable IDE0380 // The modifier makes the callers vouch for what they pass (see the safety notes); the rule only looks at the body.
using System.Collections.Immutable;
using System.Numerics;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using FFmpeg.Interop.Native;
using static FFmpeg.Interop.Native.LibAVUtil;

namespace FFmpeg.Interop;

// A DMA-BUF picture as an image of a Vulkan device: the image, the imported memory and the timeline
// semaphore FFmpeg orders its uses by.
internal sealed class ImportedImage : IDisposable
{
    private const VkExternalMemoryHandleTypeFlagBits DmaBuf =
        VkExternalMemoryHandleTypeFlagBits.VK_EXTERNAL_MEMORY_HANDLE_TYPE_DMA_BUF_BIT_EXT;

    private readonly SafeBufferHandle _reference;
    private readonly VulkanDriver _device;
    private readonly void* _image;
    private readonly void* _memory;
    private readonly void* _semaphore;
    private readonly ulong _size;

    /// <safety>The buffer is a reference to the context of the device the format is for.</safety>
    public unsafe ImportedImage(
        AVBufferRef* device,
        VulkanImportFormat format,
        DrmObject dmaBuf,
        ImmutableArray<DrmPlane> planes,
        int width,
        int height
    )
    {
        // SAFETY: the caller's promise; the reference taken here keeps the device.
        unsafe
        {
            _reference = SafeBufferHandle.Own(av_buffer_ref(device), "av_buffer_ref");
            _device = new VulkanDriver((AVHWDeviceContext*)device->data);
        }

        try
        {
            Span<VkSubresourceLayout> layouts = stackalloc VkSubresourceLayout[planes.Length];
            for (int i = 0; i < planes.Length; i++)
            {
                layouts[i] = new()
                {
                    offset = (ulong)planes[i].Offset,
                    rowPitch = (ulong)planes[i].Pitch,
                };
            }

            _image = format.CreateImage(dmaBuf.Modifier, layouts, width, height);
            _memory = ImportMemory(dmaBuf.FileDescriptor, out _size);

            // SAFETY: the image and the memory are this object's, and neither is bound yet.
            VulkanFunctions.Check(
                unsafe(_device.Functions.BindImageMemory(_device.Handle, _image, _memory, 0)),
                "vkBindImageMemory"
            );
            _semaphore = _device.CreateTimeline();
        }
        catch
        {
            Dispose();
            throw;
        }
    }

    // Makes a frame of the pool that owns this image, and disposes it with the frame's last reference.
    // It starts out held by the queue family of the picture's producer.
    public void MoveTo(Frame destination, SafeBufferHandle pool, uint family)
    {
        // SAFETY: the frame allocated here is released by the buffer made for it, or below without one.
        unsafe
        {
            AVVkFrame* native = av_vk_frame_alloc();
            if (native is null)
            {
                Dispose();
                FFmpegError.ThrowOutOfMemory("av_vk_frame_alloc");
            }

            native->img[0] = _image;
            native->tiling = VkImageTiling.VK_IMAGE_TILING_DRM_FORMAT_MODIFIER_EXT;
            native->mem[0] = _memory;
            native->size[0] = (nuint)_size;
            native->layout[0] = VkImageLayout.VK_IMAGE_LAYOUT_GENERAL;
            native->sem[0] = _semaphore;
            native->queue_family[0] = family;

            GCHandle<ImportedImage> self = new(this);
            AVBufferRef* buffer = av_buffer_create(
                (byte*)native,
                (nuint)sizeof(AVVkFrame),
                &OnReleased,
                (void*)GCHandle<ImportedImage>.ToIntPtr(self),
                0
            );
            if (buffer is null)
            {
                self.Dispose();
                Free(native);
                Dispose();
                FFmpegError.ThrowOutOfMemory("av_buffer_create");
            }

            destination.Reset();
            ref AVFrame frame = ref destination.Native;
            frame.format = (int)AVPixelFormat.AV_PIX_FMT_VULKAN;
            frame.data[0] = (byte*)native;
            frame.buf[0] = buffer;
            frame.hw_frames_ctx = av_buffer_ref(pool.Pointer);
            if (frame.hw_frames_ctx is null)
            {
                destination.Reset();
                FFmpegError.ThrowOutOfMemory("av_buffer_ref");
            }
        }
    }

    // Once the GPU is done with the image, or before it has been used.
    public void Dispose()
    {
        // SAFETY: the objects are this one's or null, which Vulkan ignores.
        unsafe
        {
            ref readonly VulkanFunctions vk = ref _device.Functions;
            _device.DestroySemaphore(_semaphore);
            vk.DestroyImage(_device.Handle, _image, _device.Allocator);
            vk.FreeMemory(_device.Handle, _memory, _device.Allocator);
        }

        _reference.Dispose();
    }

    // The DMA-BUF as memory of the image, which it is dedicated to.
    private void* ImportMemory(int dmaBuf, out ulong size)
    {
        // The import takes over the descriptor it is given, so it gets one of its own.
        int descriptor = VulkanDriver.Duplicate(dmaBuf);
        ref readonly VulkanFunctions vk = ref _device.Functions;
        void* memory;

        // SAFETY: the structs are on this stack for the length of each call, and the image is this object's.
        unsafe
        {
            try
            {
                VkMemoryFdPropertiesKHR properties = new()
                {
                    sType = VkStructureType.VK_STRUCTURE_TYPE_MEMORY_FD_PROPERTIES_KHR,
                };
                VulkanFunctions.Check(
                    vk.GetMemoryFdProperties(_device.Handle, DmaBuf, descriptor, &properties),
                    "vkGetMemoryFdPropertiesKHR"
                );
                VkImageMemoryRequirementsInfo2 query = new()
                {
                    sType = VkStructureType.VK_STRUCTURE_TYPE_IMAGE_MEMORY_REQUIREMENTS_INFO_2,
                    image = _image,
                };
                VkMemoryRequirements2 requirements = new()
                {
                    sType = VkStructureType.VK_STRUCTURE_TYPE_MEMORY_REQUIREMENTS_2,
                };
                vk.GetImageMemoryRequirements2(_device.Handle, &query, &requirements);
                size = requirements.memoryRequirements.size;
                uint types =
                    requirements.memoryRequirements.memoryTypeBits & properties.memoryTypeBits;
                if (types == 0)
                {
                    throw new NotSupportedException(
                        "No memory type of this GPU can hold both the image and the DMA-BUF."
                    );
                }

                VkImportMemoryFdInfoKHR import = new()
                {
                    sType = VkStructureType.VK_STRUCTURE_TYPE_IMPORT_MEMORY_FD_INFO_KHR,
                    handleType = DmaBuf,
                    fd = descriptor,
                };
                VkMemoryDedicatedAllocateInfo dedicated = new()
                {
                    sType = VkStructureType.VK_STRUCTURE_TYPE_MEMORY_DEDICATED_ALLOCATE_INFO,
                    pNext = &import,
                    image = _image,
                };
                VkMemoryAllocateInfo allocate = new()
                {
                    sType = VkStructureType.VK_STRUCTURE_TYPE_MEMORY_ALLOCATE_INFO,
                    pNext = &dedicated,
                    allocationSize = size,
                    memoryTypeIndex = (uint)BitOperations.TrailingZeroCount(types),
                };
                VulkanFunctions.Check(
                    vk.AllocateMemory(_device.Handle, &allocate, _device.Allocator, &memory),
                    "vkAllocateMemory"
                );
            }
            catch
            {
                _ = Libc.Close(descriptor);
                throw;
            }
        }

        return memory;
    }

    // av_vk_frame_alloc's frame: its private part starts with the mutex FFmpeg locks the frame with.
    // Frames made here are never mapped elsewhere, so the private part holds nothing else to free.
    /// <safety>The frame is one from av_vk_frame_alloc that nothing uses any more.</safety>
    private static unsafe void Free(AVVkFrame* frame)
    {
        // SAFETY: the caller's promise.
        unsafe
        {
            _ = Libc.DestroyMutex(frame->@internal);
            av_free(frame->@internal);
            av_free(frame);
        }
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    private static void OnReleased(void* opaque, byte* data)
    {
        // SAFETY: the opaque is the handle MoveTo gave the buffer and the data its frame; a buffer is
        // released once.
        unsafe
        {
            GCHandle<ImportedImage> self = GCHandle<ImportedImage>.FromIntPtr((nint)opaque);
            ImportedImage image = self.Target;
            self.Dispose();
            AVVkFrame* frame = (AVVkFrame*)data;

            // The GPU may still be reading the image. Deliberately not checked: a callback from FFmpeg cannot
            // throw, and a lost device leaves nothing to wait for.
            _ = image._device.TryWait(frame->sem[0], frame->sem_value[0]);
            Free(frame);
            image.Dispose();
        }
    }
}
