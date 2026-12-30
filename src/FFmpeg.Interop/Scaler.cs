#pragma warning disable IDE0380 // The modifier makes the callers vouch for what they pass (see the safety notes); the rule only looks at the body.
using FFmpeg.Interop.Native;
using static FFmpeg.Interop.Native.LibSwScale;

namespace FFmpeg.Interop;

/// <summary>The interpolation a <see cref="Scaler"/> uses when resizing.</summary>
public enum ScaleAlgorithm
{
    /// <summary>Bicubic: the usual trade-off between sharpness and speed.</summary>
    Bicubic = SwsFlags.SWS_BICUBIC,

    /// <summary>Bilinear.</summary>
    Bilinear = SwsFlags.SWS_BILINEAR,

    /// <summary>A faster, lower quality bilinear.</summary>
    FastBilinear = SwsFlags.SWS_FAST_BILINEAR,

    /// <summary>Nearest neighbour.</summary>
    Point = SwsFlags.SWS_POINT,

    /// <summary>Area averaging, good for downscaling.</summary>
    Area = SwsFlags.SWS_AREA,

    /// <summary>Lanczos: sharpest, slowest.</summary>
    Lanczos = SwsFlags.SWS_LANCZOS,

    /// <summary>Natural bicubic spline.</summary>
    Spline = SwsFlags.SWS_SPLINE,
}

/// <summary>Options for a <see cref="Scaler"/>.</summary>
public sealed record ScalerOptions
{
    /// <summary>The interpolation when the size changes.</summary>
    public ScaleAlgorithm Algorithm { get; init; } = ScaleAlgorithm.Bicubic;

    /// <summary>Round accurately rather than fast; needed for bit-exact comparisons.</summary>
    public bool AccurateRounding { get; init; }

    /// <summary>Interpolate chroma at full resolution when converting to RGB.</summary>
    public bool FullChromaInterpolation { get; init; }

    /// <summary>Worker threads; 0 lets FFmpeg choose.</summary>
    public int ThreadCount { get; init; } = 1;
}

/// <summary>
/// Converts pictures between sizes and pixel formats (<see cref="SwsContext"/>). The conversion is set up
/// from the frames themselves, on first use and again whenever their sizes or formats change.
/// </summary>
public sealed class Scaler : IDisposable
{
    private readonly SafeScalerHandle _handle;

    /// <summary>Creates a scaler.</summary>
    /// <param name="options">Options, or null for the defaults.</param>
    public Scaler(ScalerOptions? options = null)
    {
        options ??= new();
        _handle = SafeScalerHandle.Allocate();
        SwsContext* context = _handle.Pointer;
        SwsFlags flags = (SwsFlags)options.Algorithm;
        if (options.AccurateRounding)
        {
            flags |= SwsFlags.SWS_ACCURATE_RND;
        }

        if (options.FullChromaInterpolation)
        {
            flags |= SwsFlags.SWS_FULL_CHR_H_INT;
        }

        unsafe
        {
            context->flags = (uint)flags;
            context->threads = options.ThreadCount;
        }
    }

    /// <summary>The native context, owned by this instance and invalid after <see cref="Dispose"/>.</summary>
    public SwsContext* NativePointer
    {
        get
        {
            ObjectDisposedException.ThrowIf(_handle.IsClosed, this);
            return _handle.Pointer;
        }
    }

    // SAFETY: the pointer is checked above, and this object owns what it points at.
    internal ref SwsContext Native => ref unsafe(*NativePointer);

    /// <summary>Whether the scaler can read a pixel format.</summary>
    /// <param name="format">The format.</param>
    /// <returns>Whether it is supported as input.</returns>
    public static bool IsSupportedInput(PixelFormat format) => sws_test_format(format, 0) != 0;

    /// <summary>Whether the scaler can write a pixel format.</summary>
    /// <param name="format">The format.</param>
    /// <returns>Whether it is supported as output.</returns>
    public static bool IsSupportedOutput(PixelFormat format) => sws_test_format(format, 1) != 0;

    /// <summary>
    /// Converts <paramref name="source"/> into <paramref name="destination"/>, whose width, height,
    /// pixel format and colour (range, matrix, primaries, transfer, chroma siting) say what to produce;
    /// colour fields left unspecified take the source's. The destination's previous data is released and
    /// replaced with a buffer from the scaler's pool, so a loop that reuses one destination frame allocates
    /// nothing once the pool is warm. Timestamps and other properties are copied from the source.
    /// </summary>
    /// <param name="source">The picture to convert.</param>
    /// <param name="destination">The frame to write, with its size and format set.</param>
    public void Scale(Frame source, Frame destination)
    {
        ArgumentNullException.ThrowIfNull(source);
        ArgumentNullException.ThrowIfNull(destination);
        int width = destination.Width;
        int height = destination.Height;
        PixelFormat format = destination.PixelFormat;
        if (width <= 0 || height <= 0 || format == PixelFormat.None)
        {
            throw new ArgumentException(
                "Set the destination's width, height and pixel format first.",
                nameof(destination)
            );
        }

        // Existing buffers are never reused in place: their strides were computed for whatever geometry
        // they were allocated with, and writing a larger picture through them would overrun them.
        AVFrame* frame = destination.NativePointer;
        AVFrame* input = source.NativePointer;
        unsafe
        {
            TargetColor color = new(
                frame->color_range == AVColorRange.AVCOL_RANGE_UNSPECIFIED
                    ? input->color_range
                    : frame->color_range,
                frame->colorspace == AVColorSpace.AVCOL_SPC_UNSPECIFIED
                    ? input->colorspace
                    : frame->colorspace,
                frame->color_primaries == AVColorPrimaries.AVCOL_PRI_UNSPECIFIED
                    ? input->color_primaries
                    : frame->color_primaries,
                frame->color_trc == AVColorTransferCharacteristic.AVCOL_TRC_UNSPECIFIED
                    ? input->color_trc
                    : frame->color_trc,
                frame->chroma_location == AVChromaLocation.AVCHROMA_LOC_UNSPECIFIED
                    ? input->chroma_location
                    : frame->chroma_location
            );
            _pictures.RentTo(destination, width, height, format);
            color.ApplyTo(frame);
            FFmpegError.ThrowIfError(sws_scale_frame(NativePointer, frame, input));
            destination.CopyPropertiesFrom(source);
            color.ApplyTo(frame);
        }
    }

    // The colour a conversion produces, which copying the source's properties would otherwise overwrite.
    private readonly record struct TargetColor(
        AVColorRange Range,
        AVColorSpace Space,
        AVColorPrimaries Primaries,
        AVColorTransferCharacteristic Transfer,
        AVChromaLocation ChromaLocation
    )
    {
        /// <safety>The frame is valid.</safety>
        public unsafe void ApplyTo(AVFrame* frame)
        {
            unsafe
            {
                frame->color_range = Range;
                frame->colorspace = Space;
                frame->color_primaries = Primaries;
                frame->color_trc = Transfer;
                frame->chroma_location = ChromaLocation;
            }
        }
    }

    /// <inheritdoc/>
    public void Dispose()
    {
        _handle.Dispose();
        _pictures.Dispose();
    }

    private readonly FramePool _pictures = new();
}
