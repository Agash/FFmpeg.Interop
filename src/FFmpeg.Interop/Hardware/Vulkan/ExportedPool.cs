#pragma warning disable IDE0380 // The modifier makes the callers vouch for what they pass (see the safety notes); the rule only looks at the body.
using FFmpeg.Interop.Native;
using static FFmpeg.Interop.Native.LibAVUtil;

namespace FFmpeg.Interop;

// The pictures of one frame pool shared as DMA-BUFs, and the queue their hand-overs run on.
internal sealed class ExportedPool : IDisposable
{
    private readonly SafeBufferHandle _pool;
    private readonly VulkanQueueWork _work;
    private readonly Dictionary<nint, ExportedImage> _images = [];
    private readonly ReturnedImages _returns = new();

    // The pictures of the next submission: those to take back, and the one to share.
    private readonly List<ExportedImage> _batch = [];

    /// <safety>The pool is a Vulkan frames context.</safety>
    public unsafe ExportedPool(AVBufferRef* pool)
    {
        // SAFETY: the caller's promise; the reference taken here keeps the pool and its device.
        _pool = unsafe(SafeBufferHandle.Own(av_buffer_ref(pool), "av_buffer_ref"));
        try
        {
            _work = unsafe(new VulkanQueueWork(Context.device_ctx));
        }
        catch
        {
            _pool.Dispose();
            throw;
        }
    }

    // SAFETY: this object holds a reference to the pool.
    private ref AVHWFramesContext Context => ref unsafe(*(AVHWFramesContext*)_pool.Pointer->data);

    /// <safety>The pool is a frames context.</safety>
    public unsafe bool Is(AVBufferRef* pool) => unsafe(_pool.Pointer->data == pool->data);

    // False when the picture's images belong to another queue family, or are with their readers still.
    public bool TryExport(Frame source, Frame destination)
    {
        Collect();
        ref AVVkFrame frame = ref unsafe(*(AVVkFrame*)source.Native.data[0]);
        nint key = (nint)source.Native.data[0];
        if (_images.TryGetValue(key, out ExportedImage? image) && _batch.Contains(image))
        {
            // A stream shows one picture again: it comes back before it goes out.
            Submit(share: null);
        }

        if (image is { IsShared: true } || !Owns(ref frame))
        {
            return false;
        }

        if (image is null)
        {
            // SAFETY: the frame is of this pool, which this object keeps.
            image = unsafe(new ExportedImage(source, _work.Device, _returns));
            _images.Add(key, image);
        }

        Submit(image);
        image.Fence();
        image.Share(source, destination);
        return true;
    }

    // Gives the pictures the readers have returned back to FFmpeg's pool.
    public void TakeBack()
    {
        Collect();
        if (_batch.Count > 0)
        {
            Submit(share: null);
        }
    }

    // The pictures still with their readers stay valid, and free themselves when they are released.
    public void Dispose()
    {
        TakeBack();
        _returns.Close();
        while (_returns.TryTake(out ExportedImage? late))
        {
            late.IsShared = false;
        }

        _work.Dispose();
        foreach (ExportedImage image in _images.Values)
        {
            image.DestroySemaphores();
            if (!image.IsShared)
            {
                image.Free();
            }
        }

        _pool.Dispose();
    }

    // Whether this object's queue can release the images: each is shared between FFmpeg's queue families,
    // or owned by the one the queue is of.
    private bool Owns(ref readonly AVVkFrame frame)
    {
        for (int i = 0; i < VulkanImages.Count(in frame); i++)
        {
            uint owner = frame.queue_family[i];
            if (owner != VulkanImages.Unowned && owner != _work.Family)
            {
                return false;
            }
        }

        return true;
    }

    private void Collect()
    {
        while (_returns.TryTake(out ExportedImage? image))
        {
            _work.Wait(image.TakenBackAt);
            image.TakeReaderFences();
            _batch.Add(image);
        }
    }

    // One submission takes back the pictures in the batch, waiting for their readers on the GPU, and
    // releases the one to share.
    private void Submit(ExportedImage? share)
    {
        if (share is not null)
        {
            _batch.Add(share);
        }

        int images = 0;
        int fences = 0;
        foreach (ExportedImage image in _batch)
        {
            images += image.ImageCount;
            fences += image.ReaderFences.Length;
        }

        Span<nint> frames = stackalloc nint[_batch.Count];
        Span<(nint, ulong)> readers = stackalloc (nint, ulong)[fences];
        Span<VkImageMemoryBarrier> barriers = stackalloc VkImageMemoryBarrier[images];
        images = fences = 0;
        ulong done;

        // SAFETY: the pictures are of this object's pool, whose lock functions take it and them; the command
        // buffer is this work's own, begun here.
        unsafe
        {
            AVHWFramesContext* pool = (AVHWFramesContext*)_pool.Pointer->data;
            AVVulkanFramesContext* vulkan = (AVVulkanFramesContext*)pool->hwctx;
            void* commands = _work.Begin();
            foreach (ExportedImage image in _batch)
            {
                vulkan->lock_frame(pool, image.NativePointer);
            }

            try
            {
                for (int b = 0; b < _batch.Count; b++)
                {
                    ExportedImage image = _batch[b];
                    frames[b] = (nint)image.NativePointer;
                    foreach (nint fence in image.ReaderFences)
                    {
                        readers[fences++] = (fence, 0);
                    }

                    for (int i = 0; i < image.ImageCount; i++)
                    {
                        if (image == share)
                        {
                            barriers[images++] = image.Release(i);
                        }
                        else if (image.TryAcquire(i, out VkImageMemoryBarrier acquire))
                        {
                            barriers[images++] = acquire;
                        }
                    }
                }

                _work.Barriers(
                    commands,
                    barriers[..images],
                    VkPipelineStageFlagBits.VK_PIPELINE_STAGE_ALL_COMMANDS_BIT
                );
                done = _work.Submit(
                    commands,
                    frames,
                    readers,
                    share is null ? null : share.Released
                );
            }
            finally
            {
                foreach (ExportedImage image in _batch)
                {
                    vulkan->unlock_frame(pool, image.NativePointer);
                }
            }
        }

        foreach (ExportedImage image in _batch)
        {
            if (image != share)
            {
                image.TakenBackAt = done;
                image.ReturnToPool();
            }
        }

        _batch.Clear();
    }
}
