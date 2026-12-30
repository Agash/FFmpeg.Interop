#pragma warning disable IDE0380 // The modifier makes the callers vouch for what they pass (see the safety notes); the rule only looks at the body.
using System.Collections.Immutable;
using System.Runtime.CompilerServices;
using System.Runtime.Versioning;
using FFmpeg.Interop.Native;
using static FFmpeg.Interop.Native.LibAVUtil;

namespace FFmpeg.Interop;

/// <summary>
/// Turns DMA-BUF pictures into frames of a <see cref="PixelFormat.Vulkan"/> pool without a copy: each
/// picture's memory is imported as a Vulkan image created for the pool's use, with the pool's image
/// creation chain (a Vulkan encoder's video profile) and its read usages, so the frame goes wherever the
/// pool's own frames go, an encoder's input included.
/// </summary>
/// <remarks>
/// <para>
/// FFmpeg's own DRM PRIME mapping (<see cref="HardwareFrameExtensions.MapTo(Frame, HardwareFramePool, Frame, HardwareMapAccess)"/>)
/// creates images that can only be sampled and copied from, which a Vulkan Video encoder cannot read.
/// </para>
/// <para>
/// A DMA-BUF is shared with whoever produced it, so its images change hands explicitly:
/// <see cref="Acquire"/> takes them before this device uses them, and <see cref="Release"/> gives them
/// back once its work on them is done, before the producer writes them again. An imported frame can be
/// kept and reused for as long as the producer keeps handing back the same buffer.
/// </para>
/// <para>Calls are serialised internally; one importer may serve several threads.</para>
/// </remarks>
[SupportedOSPlatform("linux")]
public sealed class VulkanDmaBufImporter : IDisposable
{
    private readonly Lock _gate = new();
    private readonly SafeBufferHandle _pool;
    private readonly VulkanQueueWork _work;
    private readonly Queue<(ulong Done, nint Semaphore)> _waited = new();
    private readonly VulkanImportFormat _format;
    private readonly uint _otherUser;
    private bool _disposed;

    /// <summary>Creates an importer for a pool's frames.</summary>
    /// <param name="pool">
    /// A <see cref="PixelFormat.Vulkan"/> pool, typically the one a Vulkan encoder takes its input from. The
    /// importer keeps its own reference to the pool.
    /// </param>
    /// <exception cref="ArgumentException">The pool is not a Vulkan pool.</exception>
    /// <exception cref="NotSupportedException">
    /// The pool keeps each plane in an image of its own, or its device cannot import DMA-BUFs.
    /// </exception>
    public VulkanDmaBufImporter(HardwareFramePool pool)
    {
        ArgumentNullException.ThrowIfNull(pool);
        if (pool.Format != PixelFormat.Vulkan)
        {
            throw new ArgumentException($"{pool.Format} is not a Vulkan pool.", nameof(pool));
        }

        // SAFETY: the pool is a Vulkan one, and the reference taken here keeps it and its device.
        unsafe
        {
            _pool = SafeBufferHandle.Own(av_buffer_ref(pool.NativePointer), "av_buffer_ref");
            try
            {
                _work = new VulkanQueueWork(Pool.device_ctx);
                ImmutableArray<string> enabled = _work.Device.EnabledExtensions();
                foreach (
                    string required in (ReadOnlySpan<string>)
                        [
                            "VK_KHR_external_memory_fd",
                            "VK_EXT_external_memory_dma_buf",
                            "VK_EXT_image_drm_format_modifier",
                        ]
                )
                {
                    if (!enabled.Contains(required))
                    {
                        throw new NotSupportedException(
                            $"The Vulkan device does not have {required} enabled."
                        );
                    }
                }

                _otherUser = enabled.Contains("VK_EXT_queue_family_foreign")
                    ? VulkanImages.Foreign
                    : VulkanImages.External;
                _format = new VulkanImportFormat(_work.Device, (AVVulkanFramesContext*)Pool.hwctx);
            }
            catch
            {
                _work?.Dispose();
                _pool.Dispose();
                throw;
            }
        }
    }

    // SAFETY: this object holds a reference to the pool.
    private ref AVHWFramesContext Pool => ref unsafe(*(AVHWFramesContext*)_pool.Pointer->data);

    /// <summary>
    /// The DRM format modifiers of the pool's format that a DMA-BUF can have to be imported for the pool's
    /// use. A producer that allocates its buffers with one of these is read without a copy.
    /// </summary>
    public ImmutableArray<ulong> SupportedModifiers
    {
        get
        {
            lock (_gate)
            {
                ObjectDisposedException.ThrowIf(_disposed, this);
                return _format.SupportedModifiers();
            }
        }
    }

    /// <summary>Whether a DMA-BUF with a DRM format modifier can be imported for the pool's use.</summary>
    /// <param name="modifier">The modifier.</param>
    /// <returns>Whether it can.</returns>
    public bool Supports(ulong modifier)
    {
        lock (_gate)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            return _format.Supports(modifier);
        }
    }

    /// <summary>
    /// Imports a DMA-BUF picture as a frame of the pool. The frame keeps its own duplicate of each file
    /// descriptor and its images until it is released, and starts out held by the picture's producer:
    /// <see cref="Acquire"/> it before use.
    /// </summary>
    /// <param name="image">
    /// The picture: one layer of the pool's format, its planes in one DMA-BUF object.
    /// </param>
    /// <param name="width">The picture's width in pixels.</param>
    /// <param name="height">The picture's height in pixels.</param>
    /// <param name="destination">The frame to make; anything it held is released first.</param>
    /// <exception cref="NotSupportedException">
    /// The picture has several layers or objects, or its modifier is not one of
    /// <see cref="SupportedModifiers"/>.
    /// </exception>
    public void Import(DrmPrimeImage image, int width, int height, Frame destination)
    {
        ArgumentNullException.ThrowIfNull(image);
        ArgumentNullException.ThrowIfNull(destination);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(width);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(height);
        if (image.Layers.Length != 1 || image.Objects.Length != 1)
        {
            throw new NotSupportedException(
                $"A picture of {image.Layers.Length} layers in {image.Objects.Length} objects cannot be imported as one image: give one layer in one DMA-BUF."
            );
        }

        DrmObject dmaBuf = image.Objects[0];
        lock (_gate)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            if (!_format.Supports(dmaBuf.Modifier))
            {
                throw new NotSupportedException(
                    $"DRM modifier 0x{dmaBuf.Modifier:x16} cannot be imported for this pool's use on this GPU."
                );
            }

            // SAFETY: the pool is alive, and with it the device its context names.
            ImportedImage imported =
                unsafe(
                new ImportedImage(
                    Pool.device_ref,
                    _format,
                    dmaBuf,
                    image.Layers[0].Planes,
                    width,
                    height
                )
            );
            imported.MoveTo(destination, _pool, _otherUser);
            destination.Native.width = width;
            destination.Native.height = height;
        }
    }

    /// <summary>
    /// Takes an imported frame's images from their producer, contents kept, before this device uses
    /// them. The hand-over is queued on the GPU ahead of the frame's next use; it does not block.
    /// </summary>
    /// <param name="frame">A frame from <see cref="Import"/>, held by its producer.</param>
    /// <param name="ready">
    /// The point the producer signals once the picture is written, for a producer that synchronises
    /// explicitly: the GPU waits for it before the frame's next use. Null when the picture is finished.
    /// </param>
    /// <exception cref="NotSupportedException">
    /// A sync point was given and the device was made without VK_KHR_external_semaphore_fd
    /// (<see cref="WaitsForSyncPoints"/>).
    /// </exception>
    public void Acquire(Frame frame, DrmSyncPoint? ready = null) =>
        HandOver(frame, acquire: true, ready);

    /// <summary>Whether <see cref="Acquire"/> can wait for a producer's sync point on the GPU.</summary>
    public bool WaitsForSyncPoints => _work.Device.Functions.ImportSemaphoreFd is not null;

    /// <summary>
    /// Gives an imported frame's images back to their producer once the work already queued on them is
    /// done, leaving them in the general layout producers write in. Returns when the hand-over has run,
    /// so the producer may reuse the buffer straight after.
    /// </summary>
    /// <param name="frame">A frame from <see cref="Import"/>, acquired.</param>
    public void Release(Frame frame) => HandOver(frame, acquire: false, null);

    /// <inheritdoc/>
    public void Dispose()
    {
        lock (_gate)
        {
            if (_disposed)
            {
                return;
            }

            _disposed = true;
            _work.Dispose();
            DestroyWaited(ulong.MaxValue);
            _pool.Dispose();
        }
    }

    private void HandOver(Frame frame, bool acquire, DrmSyncPoint? ready)
    {
        ArgumentNullException.ThrowIfNull(frame);
        ref AVFrame native = ref frame.Native;

        // SAFETY: a Vulkan frame of this pool has its AVVkFrame first; the pool's lock functions take the pool
        // and the frame; the semaphore is one made here for this hand-over.
        unsafe
        {
            AVHWFramesContext* pool = (AVHWFramesContext*)_pool.Pointer->data;
            if (
                native.format != (int)AVPixelFormat.AV_PIX_FMT_VULKAN
                || native.data[0] is null
                || native.hw_frames_ctx is null
                || (AVHWFramesContext*)native.hw_frames_ctx->data != pool
            )
            {
                throw new ArgumentException(
                    "The frame is not a Vulkan frame of this importer's pool.",
                    nameof(frame)
                );
            }

            AVVkFrame* picture = (AVVkFrame*)native.data[0];
            AVVulkanFramesContext* vulkan = (AVVulkanFramesContext*)pool->hwctx;
            lock (_gate)
            {
                ObjectDisposedException.ThrowIf(_disposed, this);
                DestroyWaited(_work.Completed);
                void* waited = ready is { } point ? ImportSyncPoint(point) : null;
                ulong done;
                vulkan->lock_frame(pool, picture);
                try
                {
                    done = Submit(ref *picture, acquire, waited, ready?.Value ?? 0);
                }
                catch
                {
                    _work.Device.DestroySemaphore(waited);
                    throw;
                }
                finally
                {
                    vulkan->unlock_frame(pool, picture);
                }

                if (waited is not null)
                {
                    _waited.Enqueue((done, (nint)waited));
                }

                if (!acquire)
                {
                    _work.Wait(done);
                }
            }
        }
    }

    // Queues the hand-over of a locked picture, after a sync point when there is one.
    /// <safety>The semaphore is a timeline one of the pool's device, or null.</safety>
    private unsafe ulong Submit(ref AVVkFrame picture, bool acquire, void* after, ulong point)
    {
        bool held = picture.queue_family[0] == _otherUser;
        if (acquire != held)
        {
            throw new InvalidOperationException(
                acquire
                    ? "The frame is not held by its producer; it was acquired already."
                    : "The frame is held by its producer; acquire it before releasing it."
            );
        }

        VkImageLayout layout = acquire ? VkImageLayout.VK_IMAGE_LAYOUT_GENERAL : picture.layout[0];
        (uint from, uint to) = acquire ? (_otherUser, _work.Family) : (_work.Family, _otherUser);
        VkImageMemoryBarrier barrier = VulkanImages.Barrier(
            in picture,
            0,
            (layout, 0, from),
            (VkImageLayout.VK_IMAGE_LAYOUT_GENERAL, 0, to)
        );
        ulong done;

        // SAFETY: the caller's promise; the command buffer is the work's own, begun here, and the picture
        // lives in FFmpeg's memory.
        unsafe
        {
            void* commands = _work.Begin();
            _work.Barriers(
                commands,
                [barrier],
                VkPipelineStageFlagBits.VK_PIPELINE_STAGE_ALL_COMMANDS_BIT
            );
            done = _work.Submit(
                commands,
                [(nint)Unsafe.AsPointer(ref picture)],
                after is null ? [] : [((nint)after, point)]
            );
        }

        // Acquired images are shared by every queue family of the device; FFmpeg's own barriers then need no
        // further transfer.
        picture.layout[0] = VkImageLayout.VK_IMAGE_LAYOUT_GENERAL;
        picture.access[0] = 0;
        picture.queue_family[0] = acquire ? VulkanImages.Unowned : _otherUser;
        return done;
    }

    // A producer's sync point as a timeline semaphore of this device, waited on by one hand-over.
    private void* ImportSyncPoint(DrmSyncPoint point)
    {
        if (!WaitsForSyncPoints)
        {
            throw new NotSupportedException(
                "The Vulkan device was made without VK_KHR_external_semaphore_fd, so a sync point cannot be waited on the GPU."
            );
        }

        // The import takes over the descriptor; the caller keeps its own.
        int descriptor = VulkanDriver.Duplicate(point.Syncobj);

        // SAFETY: the semaphore is made here, and no work uses it yet.
        unsafe
        {
            void* semaphore = null;
            try
            {
                semaphore = _work.Device.CreateTimeline();
                VulkanFunctions.Check(
                    _work.Device.ImportSemaphore(
                        semaphore,
                        descriptor,
                        VkExternalSemaphoreHandleTypeFlagBits.VK_EXTERNAL_SEMAPHORE_HANDLE_TYPE_OPAQUE_FD_BIT
                    ),
                    "vkImportSemaphoreFdKHR"
                );
                return semaphore;
            }
            catch
            {
                _ = Libc.Close(descriptor);
                _work.Device.DestroySemaphore(semaphore);
                throw;
            }
        }
    }

    // Destroys the semaphores of sync points whose hand-overs have run.
    private void DestroyWaited(ulong completed)
    {
        while (_waited.TryPeek(out (ulong Done, nint Semaphore) oldest) && oldest.Done <= completed)
        {
            _ = _waited.Dequeue();

            // SAFETY: the semaphore was made for the hand-over that has run.
            unsafe
            {
                _work.Device.DestroySemaphore((void*)oldest.Semaphore);
            }
        }
    }
}
