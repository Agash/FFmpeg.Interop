#pragma warning disable IDE0380 // The modifier makes the callers vouch for what they pass (see the safety notes); the rule only looks at the body.
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using FFmpeg.Interop.Native;
using static FFmpeg.Interop.Native.LibAVUtil;

namespace FFmpeg.Interop;

// One picture of FFmpeg's pool as its readers see it: the exported memory and its descriptor, the
// semaphores that order the hand-overs, and the frame reference a shared copy holds.
internal sealed class ExportedImage
{
    private const VkAccessFlagBits ReadWrite =
        VkAccessFlagBits.VK_ACCESS_MEMORY_READ_BIT | VkAccessFlagBits.VK_ACCESS_MEMORY_WRITE_BIT;

    // AV_DRM_MAX_PLANES, the most objects a descriptor has.
    private const int MaxObjects = 4;

    private readonly VulkanDriver _device;
    private readonly ReturnedImages _returns;
    private readonly AVVkFrame* _frame;
    private readonly AVDRMFrameDescriptor* _descriptor;
    private readonly SafeFrameHandle _source;

    // The family each image belonged to before its release, which its acquire returns it to.
    private readonly uint[] _families = new uint[8];

    // Signalled by each release, and given to the readers as a sync file.
    private readonly void* _released;
    private readonly nint[] _readers = new nint[MaxObjects];
    private int _readerCount;

    /// <safety>
    /// The source is a Vulkan frame of the device, whose pool stays as long as this object is in use.
    /// </safety>
    public unsafe ExportedImage(Frame source, VulkanDriver device, ReturnedImages returns)
    {
        _device = device;
        _returns = returns;
        _frame = (AVVkFrame*)source.Native.data[0];
        _source = SafeFrameHandle.Allocate();
        _descriptor = (AVDRMFrameDescriptor*)
            NativeMemory.AllocZeroed((nuint)sizeof(AVDRMFrameDescriptor));
        try
        {
            Describe(source);
            _released = device.CreateBinary(exportable: true);
            for (int i = 0; i < MaxObjects; i++)
            {
                _readers[i] = (nint)device.CreateBinary(exportable: false);
            }
        }
        catch
        {
            DestroySemaphores();
            Free();
            throw;
        }
    }

    // SAFETY: the pool the frame belongs to outlives this object's use, by the constructor's contract.
    public ref AVVkFrame Frame => ref unsafe(*_frame);

    public AVVkFrame* NativePointer => _frame;

    public int ImageCount => VulkanImages.Count(ref Frame);

    // With its readers, or returned by them and not taken back yet.
    public bool IsShared { get; set; }

    // The submission that last waited for the readers.
    public ulong TakenBackAt { get; set; }

    // What the readers left to wait for, once taken.
    public ReadOnlySpan<nint> ReaderFences => _readers.AsSpan(0, _readerCount);

    // SAFETY: this object owns the descriptor until it is freed.
    private ref AVDRMFrameDescriptor Descriptor => ref unsafe(*_descriptor);

    public void* Released => _released;

    // Vulkan spec, "Queue Family Ownership Transfer": an image shared with another API is released to
    // VK_QUEUE_FAMILY_EXTERNAL, in GENERAL as FFmpeg's export leaves it.
    public VkImageMemoryBarrier Release(int index)
    {
        ref AVVkFrame frame = ref Frame;
        _families[index] = frame.queue_family[index];
        VkImageMemoryBarrier barrier = VulkanImages.Barrier(
            ref frame,
            index,
            (frame.layout[index], (VkAccessFlagBits)frame.access[index], _families[index]),
            (VkImageLayout.VK_IMAGE_LAYOUT_GENERAL, 0, VulkanImages.External)
        );
        frame.layout[index] = VkImageLayout.VK_IMAGE_LAYOUT_GENERAL;
        frame.access[index] = (ulong)ReadWrite;
        frame.queue_family[index] = VulkanImages.External;
        return barrier;
    }

    // Takes an image back from its readers. False when FFmpeg has done so, to decode from the picture.
    public bool TryAcquire(int index, out VkImageMemoryBarrier barrier)
    {
        ref AVVkFrame frame = ref Frame;
        if (frame.queue_family[index] != VulkanImages.External)
        {
            barrier = default;
            return false;
        }

        barrier = VulkanImages.Barrier(
            ref frame,
            index,
            (VkImageLayout.VK_IMAGE_LAYOUT_GENERAL, 0, VulkanImages.External),
            (VkImageLayout.VK_IMAGE_LAYOUT_GENERAL, ReadWrite, _families[index])
        );

        // The submission's semaphore signal makes the memory available to whatever waits on it next.
        frame.access[index] = 0;
        frame.queue_family[index] = _families[index];
        return true;
    }

    // Puts the release's signal into every DMA-BUF, so a reader waiting on those waits for the decode.
    public void Fence()
    {
        // SAFETY: the semaphore is this object's, and the release that signals it is queued.
        int signalled = unsafe(_device.ExportSyncFile(_released));
        if (signalled < 0)
        {
            return;
        }

        foreach (ref readonly AVDRMObjectDescriptor dmaBuf in Objects)
        {
            DmaBufFence.Add(dmaBuf.fd, signalled);
        }

        _ = Libc.Close(signalled);
    }

    // Collects what the readers left in the DMA-BUFs for the next user to wait for. The submission that
    // waited for the last readers has run.
    public void TakeReaderFences()
    {
        _readerCount = 0;
        foreach (ref readonly AVDRMObjectDescriptor dmaBuf in Objects)
        {
            int fence = DmaBufFence.Take(dmaBuf.fd);
            if (fence < 0)
            {
                continue;
            }

            // SAFETY: the semaphore is this object's, and its last wait has run, as the caller
            // promises.
            VkResult result =
                unsafe(
                _device.ImportSemaphore(
                    (void*)_readers[_readerCount],
                    fence,
                    VkExternalSemaphoreHandleTypeFlagBits.VK_EXTERNAL_SEMAPHORE_HANDLE_TYPE_SYNC_FD_BIT,
                    VkSemaphoreImportFlagBits.VK_SEMAPHORE_IMPORT_TEMPORARY_BIT
                )
            );
            if (result == VkResult.VK_SUCCESS)
            {
                _readerCount++;
                continue;
            }

            Libc.WaitToRead(fence);
            _ = Libc.Close(fence);
        }
    }

    // Makes the destination a DRM PRIME frame of the picture, which stays its readers' until the last
    // reference to that frame is gone.
    public void Share(Frame source, Frame destination)
    {
        IsShared = true;

        // SAFETY: the frames are live objects of the caller's; the descriptor and the handle stay until the
        // buffer's release has run.
        unsafe
        {
            FFmpegError.ThrowIfError(av_frame_ref(_source.Pointer, source.NativePointer));
            GCHandle<ExportedImage> self = new(this);
            AVBufferRef* buffer = av_buffer_create(
                (byte*)_descriptor,
                (nuint)sizeof(AVDRMFrameDescriptor),
                &OnReleased,
                (void*)GCHandle<ExportedImage>.ToIntPtr(self),
                AV_BUFFER_FLAG_READONLY
            );
            if (buffer is null)
            {
                self.Dispose();
                Return();
                FFmpegError.ThrowOutOfMemory("av_buffer_create");
            }

            destination.Reset();
            ref AVFrame shared = ref destination.Native;
            shared.buf[0] = buffer;
            shared.data[0] = (byte*)_descriptor;
            shared.format = (int)AVPixelFormat.AV_PIX_FMT_DRM_PRIME;
            shared.width = source.Native.width;
            shared.height = source.Native.height;
            shared.pts = source.Native.pts;
            shared.hw_frames_ctx = av_buffer_ref(source.Native.hw_frames_ctx);
            if (shared.hw_frames_ctx is null)
            {
                destination.Reset();
                FFmpegError.ThrowOutOfMemory("av_buffer_ref");
            }
        }
    }

    // Gives the picture back to FFmpeg's pool, its acquire being queued ahead of any decode into it.
    public void ReturnToPool()
    {
        _readerCount = 0;
        IsShared = false;

        // SAFETY: this object owns the frame.
        unsafe
        {
            av_frame_unref(_source.Pointer);
        }
    }

    // Once no queued work uses them.
    public void DestroySemaphores()
    {
        // SAFETY: the semaphores are this object's, and the caller has waited for the work that used them.
        unsafe
        {
            _device.DestroySemaphore(_released);
            foreach (nint reader in _readers)
            {
                _device.DestroySemaphore((void*)reader);
            }
        }
    }

    // Closes the exported memory; the last thing done with this object.
    public void Free()
    {
        foreach (ref readonly AVDRMObjectDescriptor dmaBuf in Objects)
        {
            _ = Libc.Close(dmaBuf.fd);
        }

        _source.Dispose();

        // SAFETY: this object allocated the descriptor, and nothing reads it any more.
        unsafe
        {
            NativeMemory.Free(_descriptor);
        }
    }

    private Span<AVDRMObjectDescriptor> Objects => Descriptor.objects[..Descriptor.nb_objects];

    // FFmpeg maps the picture once, for its descriptor (objects, layers, planes, modifier) and the exported
    // memory, whose descriptors are kept.
    private void Describe(Frame source)
    {
        using Frame mapped = new();
        source.MapTo(PixelFormat.DrmPrime, mapped, HardwareMapAccess.Read);

        // SAFETY: a mapped DRM PRIME frame's data is its descriptor, which lives as long as the frame.
        ref readonly AVDRMFrameDescriptor found =
            ref unsafe(
            *(AVDRMFrameDescriptor*)mapped.Native.data[0]
        );
        ref AVDRMFrameDescriptor kept = ref Descriptor;
        kept = found;
        kept.nb_objects = 0;
        for (int i = 0; i < found.nb_objects; i++)
        {
            kept.objects[i].fd = VulkanDriver.Duplicate(found.objects[i].fd);
            kept.nb_objects++;
        }
    }

    // On whatever thread dropped the last reference to the shared frame.
    private void Return()
    {
        if (!_returns.TryAdd(this))
        {
            // The exporter has left the pool. FFmpeg takes the picture back from its readers before using it.
            Free();
        }
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    private static void OnReleased(void* opaque, byte* data)
    {
        // SAFETY: the opaque is the handle Share gave the buffer, whose release runs once.
        GCHandle<ExportedImage> self = unsafe(GCHandle<ExportedImage>.FromIntPtr((nint)opaque));
        ExportedImage image = self.Target;
        self.Dispose();
        image.Return();
    }
}
