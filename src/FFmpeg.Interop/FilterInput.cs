namespace FFmpeg.Interop;

/// <summary>What frames one input of a <see cref="FilterGraph"/> takes: video or audio.</summary>
public closed record FilterInput;

/// <summary>What frames a video filter graph input takes.</summary>
/// <remarks>
/// The colour properties are what the filters convert from, and frames that differ from them are a change
/// in the middle of the stream, which not every filter follows. <see cref="Of"/> takes them all from a frame.
/// </remarks>
/// <param name="Width">The picture width.</param>
/// <param name="Height">The picture height.</param>
/// <param name="PixelFormat">The pixel format; a hardware format needs <see cref="HardwareFrames"/> too.</param>
/// <param name="TimeBase">The frames' time base.</param>
public sealed record VideoFilterInput(
    int Width,
    int Height,
    PixelFormat PixelFormat,
    Rational TimeBase
) : FilterInput
{
    /// <summary>The pixel aspect ratio; square by default.</summary>
    public Rational SampleAspectRatio { get; init; } = new(1, 1);

    /// <summary>The frame rate, when it is known and constant.</summary>
    public Rational? FrameRate { get; init; }

    /// <summary>The range of the sample values.</summary>
    public ColorRange ColorRange { get; init; }

    /// <summary>The matrix from RGB to luma and chroma.</summary>
    public ColorSpace ColorSpace { get; init; } = ColorSpace.Unspecified;

    /// <summary>Where the chroma samples sit.</summary>
    public ChromaLocation ChromaLocation { get; init; }

    /// <summary>
    /// The pool the frames' surfaces come from, for hardware frames; <see cref="HardwareFramePool.Of"/> gives
    /// a decoder's. The graph keeps its own reference.
    /// </summary>
    public HardwareFramePool? HardwareFrames { get; init; }

    /// <summary>An input for frames like this one, for a graph built at the first decoded frame.</summary>
    /// <param name="frame">The frame, with its <see cref="Frame.TimeBase"/> set.</param>
    /// <param name="hardwareFrames">The frame's pool, when it is a hardware frame.</param>
    /// <returns>The input.</returns>
    public static VideoFilterInput Of(Frame frame, HardwareFramePool? hardwareFrames = null)
    {
        ArgumentNullException.ThrowIfNull(frame);
        return new(frame.Width, frame.Height, frame.PixelFormat, frame.TimeBase)
        {
            SampleAspectRatio = frame.SampleAspectRatio ?? new(1, 1),
            ColorRange = frame.ColorRange,
            ColorSpace = frame.ColorSpace,
            ChromaLocation = frame.ChromaLocation,
            HardwareFrames = hardwareFrames,
        };
    }
}

/// <summary>What frames an audio filter graph input takes.</summary>
/// <param name="SampleRate">The sample rate.</param>
/// <param name="SampleFormat">The sample format.</param>
/// <param name="ChannelLayout">The channel layout.</param>
public sealed record AudioFilterInput(
    int SampleRate,
    SampleFormat SampleFormat,
    ChannelLayout ChannelLayout
) : FilterInput
{
    /// <summary>The frames' time base; one sample by default.</summary>
    public Rational? TimeBase { get; init; }

    /// <summary>An input for frames like this one, for a graph built at the first decoded frame.</summary>
    /// <param name="frame">The frame, with its <see cref="Frame.TimeBase"/> set.</param>
    /// <returns>The input.</returns>
    public static AudioFilterInput Of(Frame frame)
    {
        ArgumentNullException.ThrowIfNull(frame);
        return new(frame.SampleRate, frame.SampleFormat, frame.ChannelLayout)
        {
            TimeBase = frame.TimeBase,
        };
    }
}
