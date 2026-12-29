using System.Runtime.Versioning;
using FFmpeg.Interop.Native;

namespace FFmpeg.Interop;

/// <summary>
/// Shares the pictures of a Vulkan decoder (or any <see cref="PixelFormat.Vulkan"/> frames with exportable
/// DRM-modifier images) as DMA-BUFs, as <see cref="HardwareFrameExtensions.MapTo(Frame, PixelFormat, Frame, HardwareMapAccess)"/> to
/// <see cref="PixelFormat.DrmPrime"/> does, with one GPU submission a frame and no CPU waits.
/// </summary>
/// <remarks>
/// <para>
/// FFmpeg's map makes three submissions a frame on a small pool of command buffers, each waiting on the CPU
/// for the buffer's last use: the image's release to an external user, the semaphore whose sync file goes
/// into the DMA-BUFs, and at unmap the image taken back with its readers' fences. Here each image's memory
/// is exported and its descriptor read once, the release and the semaphore signal share one submission, and
/// an image returned by its readers is taken back in the next frame's submission, waiting on the readers'
/// fences on the GPU. Command buffers are reused once the GPU has passed them.
/// </para>
/// <para>
/// <see cref="Export"/>, <see cref="Flush"/> and <see cref="Dispose"/> are called from one thread at a time.
/// The frames they produce may be released from any thread.
/// </para>
/// </remarks>
[SupportedOSPlatform("linux")]
public sealed class VulkanDmaBufExporter : IDisposable
{
    private ExportedPool? _pool;
    private bool _disposed;

    /// <summary>
    /// Makes <paramref name="destination"/> a <see cref="PixelFormat.DrmPrime"/> frame sharing
    /// <paramref name="source"/>'s picture: its DMA-BUFs carry the decode's completion as an implicit fence,
    /// and the picture stays the readers' until every reference to the destination is gone.
    /// </summary>
    /// <param name="source">A Vulkan frame with DRM-modifier tiling on exportable memory.</param>
    /// <param name="destination">An empty frame, which receives the DRM PRIME frame.</param>
    /// <returns>
    /// False when this frame cannot be exported here (another tiling, an image owned by a queue family the
    /// exporter does not submit on, or a picture still with the readers of an earlier export); <see cref="HardwareFrameExtensions.MapTo(Frame, PixelFormat, Frame, HardwareMapAccess)"/> shares it then.
    /// </returns>
    public bool Export(Frame source, Frame destination)
    {
        ArgumentNullException.ThrowIfNull(source);
        ArgumentNullException.ThrowIfNull(destination);
        ObjectDisposedException.ThrowIf(_disposed, this);
        ref AVFrame from = ref source.Native;
        if (
            from.format != (int)AVPixelFormat.AV_PIX_FMT_VULKAN
            || from.hw_frames_ctx is null
            || from.data[0] is null
        )
        {
            return false;
        }

        // SAFETY: a Vulkan frame's first data pointer is its AVVkFrame, and its frames context a Vulkan one.
        unsafe
        {
            if (
                ((AVVkFrame*)from.data[0])->tiling
                != VkImageTiling.VK_IMAGE_TILING_DRM_FORMAT_MODIFIER_EXT
            )
            {
                return false;
            }

            if (_pool?.Is(from.hw_frames_ctx) != true)
            {
                // A stream that changed size decodes into another pool.
                _pool?.Dispose();
                _pool = null;
                _pool = new ExportedPool(from.hw_frames_ctx);
            }
        }

        return _pool.TryExport(source, destination);
    }

    /// <summary>
    /// Gives the pictures the readers have returned since the last <see cref="Export"/> back to FFmpeg's pool;
    /// a decoder about to be drained or closed calls this, since nothing else would.
    /// </summary>
    public void Flush()
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        _pool?.TakeBack();
    }

    /// <summary>
    /// Returns the outstanding pictures and releases the exported memory. Frames still holding a shared
    /// picture keep it valid; they are returned to FFmpeg without the exporter when released.
    /// </summary>
    public void Dispose()
    {
        _disposed = true;
        _pool?.Dispose();
        _pool = null;
    }
}
