using FFmpeg.Interop.Native;
using static FFmpeg.Interop.Native.LibAVUtil;

namespace FFmpeg.Interop;

/// <summary>Moves pictures between GPU surfaces and system memory, and between the APIs of one GPU.</summary>
public static class HardwareFrameExtensions
{
    // SAFETY: both frames are kept by their handles for the call.
    extension(Frame frame)
    {
        /// <summary>
        /// Copies between a hardware frame and a system-memory frame: downloads when this frame is in
        /// hardware, uploads when <paramref name="destination"/> is.
        /// </summary>
        /// <param name="destination">
        /// The target. A system-memory target may be empty, which picks the surface's own format; a hardware
        /// target must already have a surface from a <see cref="HardwareFramePool"/>.
        /// </param>
        public void TransferTo(Frame destination)
        {
            ArgumentNullException.ThrowIfNull(destination);
            unsafe
            {
                FFmpegError.ThrowIfError(
                    av_hwframe_transfer_data(destination.NativePointer, frame.NativePointer, 0)
                );
                FFmpegError.ThrowIfError(
                    av_frame_copy_props(destination.NativePointer, frame.NativePointer)
                );
            }
        }

        /// <summary>
        /// Downloads this hardware frame into <paramref name="destination"/>, a picture from
        /// <paramref name="pool"/> in the first format the surface transfers to, at the surface pool's size, as
        /// <see cref="TransferTo"/> with an empty target allocates it, so that downloading every frame
        /// allocates nothing once warm.
        /// </summary>
        /// <param name="destination">The system-memory target; any picture it held is released.</param>
        /// <param name="pool">Where the picture comes from.</param>
        public void DownloadTo(Frame destination, FramePool pool)
        {
            ArgumentNullException.ThrowIfNull(destination);
            ArgumentNullException.ThrowIfNull(pool);
            AVFrame* source = frame.NativePointer;
            unsafe
            {
                if (source->hw_frames_ctx is null)
                {
                    throw new InvalidOperationException("Only a hardware frame is downloaded.");
                }

                var frames = (AVHWFramesContext*)source->hw_frames_ctx->data;
                AVPixelFormat* formats = null;
                FFmpegError.ThrowIfError(
                    av_hwframe_transfer_get_formats(
                        source->hw_frames_ctx,
                        AVHWFrameTransferDirection.AV_HWFRAME_TRANSFER_DIRECTION_FROM,
                        &formats,
                        0
                    )
                );
                AVPixelFormat format = formats[0];
                av_freep(&formats);

                pool.RentTo(destination, frames->width, frames->height, new PixelFormat(format));
                AVFrame* target = destination.NativePointer;
                FFmpegError.ThrowIfError(av_hwframe_transfer_data(target, source, 0));
                FFmpegError.ThrowIfError(av_frame_copy_props(target, source));
                target->width = source->width;
                target->height = source->height;
            }
        }

        /// <summary>
        /// Maps this hardware frame into another representation without copying, for example a VA-API
        /// surface to DRM PRIME descriptors, or a hardware surface into system memory.
        /// </summary>
        /// <param name="format">The format to map to.</param>
        /// <param name="destination">The frame to receive the mapping; its previous content is released.</param>
        /// <param name="access">How the mapping will be used.</param>
        public void MapTo(PixelFormat format, Frame destination, HardwareMapAccess access)
        {
            ArgumentNullException.ThrowIfNull(destination);
            AVFrame* target = destination.NativePointer;
            unsafe
            {
                av_frame_unref(target);
                target->format = (int)format.Value;
                FFmpegError.ThrowIfError(av_hwframe_map(target, frame.NativePointer, (int)access));
            }
        }

        /// <summary>
        /// Maps this frame into a surface of <paramref name="pool"/>'s device without copying: a DMA-BUF
        /// imported with <see cref="DrmExtensions.FromDrmPrime"/> into a VA-API or Vulkan surface an encoder takes, or a
        /// D3D11 surface into QSV.
        /// </summary>
        /// <param name="pool">The pool whose device and format the mapping is for.</param>
        /// <param name="destination">The frame to receive the mapping; its previous content is released.</param>
        /// <param name="access">How the mapping will be used.</param>
        public void MapTo(HardwareFramePool pool, Frame destination, HardwareMapAccess access)
        {
            ArgumentNullException.ThrowIfNull(pool);
            ArgumentNullException.ThrowIfNull(destination);
            AVFrame* target = destination.NativePointer;
            unsafe
            {
                av_frame_unref(target);
                target->format = (int)pool.Format.Value;
                target->hw_frames_ctx = pool.NewReference();
                FFmpegError.ThrowIfError(av_hwframe_map(target, frame.NativePointer, (int)access));
                FFmpegError.ThrowIfError(av_frame_copy_props(target, frame.NativePointer));
            }
        }
    }
}
