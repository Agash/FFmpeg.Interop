#pragma warning disable IDE0380 // The modifier makes the callers vouch for what they pass (see the safety notes); the rule only looks at the body.
using System.Collections.Immutable;
using System.Runtime.InteropServices;
using FFmpeg.Interop.Native;
using static FFmpeg.Interop.Native.LibAVFilter;

namespace FFmpeg.Interop;

/// <summary>Options for a <see cref="FilterGraph"/>.</summary>
public sealed record FilterGraphOptions
{
    /// <summary>
    /// The device for the filters that need one of their own, such as <c>hwupload</c>. Filters between
    /// hardware frames take the device from the frames.
    /// </summary>
    public HardwareDevice? HardwareDevice { get; init; }

    /// <summary>Threads the graph's filters may use; 0 lets FFmpeg choose.</summary>
    public int ThreadCount { get; init; }
}

/// <summary>
/// A libavfilter graph from FFmpeg's filter syntax, between buffer sources and buffer sinks: scale, crop,
/// overlay, deinterlace, tone-map, aresample, amix and the rest. <see cref="Filter"/> runs a graph of one input and
/// one output; with several, send frames to each input and receive from each output.
/// </summary>
/// <remarks>
/// One input is labelled <c>[in]</c>, several <c>[in0]</c>, <c>[in1]</c> and so on; one output <c>[out]</c>,
/// several <c>[out0]</c>, <c>[out1]</c>. Pads without a label take the inputs and outputs in order, so
/// <c>scale=1280:720,format=nv12</c> is a whole graph. Not thread-safe.
/// </remarks>
public sealed class FilterGraph : IDisposable
{
    // SAFETY: the graph owns its filters, so the sources and sinks are valid until it is freed.
    private readonly ImmutableArray<nint> _sources;
    private readonly ImmutableArray<nint> _sinks;
    private readonly SendReceiveLoop<Frame, Frame> _loop;
    private AVFilterGraph* _graph;

    /// <safety>The graph is configured, the filters are its own, and this object becomes its owner.</safety>
    internal unsafe FilterGraph(
        AVFilterGraph* graph,
        ImmutableArray<nint> sources,
        ImmutableArray<nint> sinks
    )
    {
        _graph = graph;
        _sources = sources;
        _sinks = sinks;
        _loop = new(new(), TrySend, frame => Receive(frame), static input => input.Clone());
    }

    /// <summary>The native graph, owned by this instance and invalid after <see cref="Dispose"/>.</summary>
    public AVFilterGraph* NativePointer
    {
        get
        {
            ObjectDisposedException.ThrowIf(_graph is null, this);
            return _graph;
        }
    }

    /// <summary>How many inputs the graph takes.</summary>
    public int InputCount => _sources.Length;

    /// <summary>How many outputs the graph has.</summary>
    public int OutputCount => _sinks.Length;

    /// <summary>Whether this FFmpeg has a filter.</summary>
    /// <param name="name">The filter's name, such as <c>scale_vulkan</c>.</param>
    /// <returns>True when a graph can use it.</returns>
    public static bool IsAvailable(string name)
    {
        ArgumentException.ThrowIfNullOrEmpty(name);
        using Utf8String native = new(name);
        return unsafe(avfilter_get_by_name(native)) is not null;
    }

    /// <summary>A video graph with one output.</summary>
    /// <param name="description">The graph, in FFmpeg's filter syntax.</param>
    /// <param name="inputs">What each input takes, in label order.</param>
    /// <param name="outputFormats">The pixel formats the output may come in, most preferred first; any when empty.</param>
    /// <param name="options">Options, or null for the defaults.</param>
    /// <returns>The graph.</returns>
    public static FilterGraph Video(
        string description,
        ReadOnlySpan<VideoFilterInput> inputs,
        ReadOnlySpan<PixelFormat> outputFormats = default,
        FilterGraphOptions? options = null
    ) =>
        Create(
            description,
            ReadOnlySpan<FilterInput>.CastUp(inputs),
            [new VideoFilterOutput { PixelFormats = [.. outputFormats] }],
            options
        );

    /// <summary>An audio graph with one output.</summary>
    /// <param name="description">The graph, in FFmpeg's filter syntax.</param>
    /// <param name="inputs">What each input takes, in label order.</param>
    /// <param name="outputFormats">The sample formats the output may come in; any when empty.</param>
    /// <param name="options">Options, or null for the defaults.</param>
    /// <returns>The graph.</returns>
    public static FilterGraph Audio(
        string description,
        ReadOnlySpan<AudioFilterInput> inputs,
        ReadOnlySpan<SampleFormat> outputFormats = default,
        FilterGraphOptions? options = null
    ) =>
        Create(
            description,
            ReadOnlySpan<FilterInput>.CastUp(inputs),
            [new AudioFilterOutput { SampleFormats = [.. outputFormats] }],
            options
        );

    /// <summary>
    /// A graph of any shape: none, one or several inputs and outputs, video and audio together. Without
    /// inputs the graph makes its own frames, as <c>testsrc2</c> and <c>sine</c> do.
    /// </summary>
    /// <param name="description">The graph, in FFmpeg's filter syntax.</param>
    /// <param name="inputs">What each input takes, in label order.</param>
    /// <param name="outputs">What each output gives, in label order.</param>
    /// <param name="options">Options, or null for the defaults.</param>
    /// <returns>The graph.</returns>
    /// <exception cref="ArgumentException">The description's open pads and the inputs and outputs do not match.</exception>
    public static FilterGraph Create(
        string description,
        ReadOnlySpan<FilterInput> inputs,
        ReadOnlySpan<FilterOutput> outputs,
        FilterGraphOptions? options = null
    )
    {
        ArgumentException.ThrowIfNullOrEmpty(description);
        if (outputs.IsEmpty)
        {
            throw new ArgumentException("A graph needs at least one output.", nameof(outputs));
        }

        return FilterGraphBuilder.Build(description, inputs, outputs, options ?? new());
    }

    /// <summary>
    /// Filters a frame through a graph of one input and one output. The graph keeps its own reference, so the frame stays
    /// the caller's.
    /// </summary>
    /// <param name="frame">The frame.</param>
    /// <returns>
    /// The frames that come out, with their <see cref="Frame.TimeBase"/> set, for <see langword="foreach"/>. They share one
    /// <see cref="Frame"/> of the graph's; <see cref="Frame.Clone"/> keeps one.
    /// </returns>
    /// <exception cref="InvalidOperationException">The graph has several inputs or outputs.</exception>
    public OutputSequence<Frame> Filter(Frame frame)
    {
        ArgumentNullException.ThrowIfNull(frame);
        ThrowIfNotSingle();
        return _loop.Run(frame);
    }

    /// <summary>Ends the stream and gives the frames a graph of one input and one output still holds.</summary>
    /// <returns>The frames, as <see cref="Filter"/> gives them.</returns>
    /// <exception cref="InvalidOperationException">The graph has several inputs or outputs.</exception>
    public OutputSequence<Frame> Drain()
    {
        ThrowIfNotSingle();
        return _loop.Run(null);
    }

    /// <summary>
    /// Sends a frame to an input. The graph keeps its own reference, so the frame stays the caller's.
    /// </summary>
    /// <param name="frame">The frame.</param>
    /// <param name="input">The input, in label order.</param>
    public void Send(Frame frame, int input = 0)
    {
        ArgumentNullException.ThrowIfNull(frame);
        unsafe
        {
            FFmpegError.ThrowIfError(
                av_buffersrc_add_frame_flags(
                    FilterAt(_sources, input),
                    frame.NativePointer,
                    AV_BUFFERSRC_FLAG_KEEP_REF
                ),
                "av_buffersrc_add_frame_flags"
            );
        }
    }

    /// <summary>Signals end of stream on an input, so the graph puts out what it still holds.</summary>
    /// <param name="input">The input, in label order.</param>
    public void SendEndOfStream(int input = 0)
    {
        unsafe
        {
            FFmpegError.ThrowIfError(
                av_buffersrc_add_frame_flags(FilterAt(_sources, input), null, 0),
                "av_buffersrc_add_frame_flags"
            );
        }
    }

    /// <summary>Receives the next filtered frame of an output, if there is one.</summary>
    /// <param name="frame">
    /// The frame to fill, with its <see cref="Frame.TimeBase"/> set to the output's; its previous content is
    /// released.
    /// </param>
    /// <param name="output">The output, in label order.</param>
    /// <returns>Whether a frame was produced, more input is needed, or the stream is finished.</returns>
    public CodecStatus Receive(Frame frame, int output = 0)
    {
        ArgumentNullException.ThrowIfNull(frame);
        AVFilterContext* sink = FilterAt(_sinks, output);
        AVFrame* native = frame.NativePointer;
        unsafe
        {
            LibAVUtil.av_frame_unref(native);
            int result = av_buffersink_get_frame(sink, native);
            if (result >= 0)
            {
                native->time_base = av_buffersink_get_time_base(sink);
            }

            return result switch
            {
                >= 0 => CodecStatus.Available,
                _ when result == LibAVUtil.AVERROR_EAGAIN => CodecStatus.NeedsInput,
                _ when result == LibAVUtil.AVERROR_EOF => CodecStatus.EndOfStream,
                _ => throw FFmpegError.Create(result, "av_buffersink_get_frame"),
            };
        }
    }

    /// <summary>The time base of the frames an output gives.</summary>
    /// <param name="output">The output, in label order.</param>
    /// <returns>The time base.</returns>
    public Rational GetOutputTimeBase(int output = 0) =>
        unsafe(av_buffersink_get_time_base(FilterAt(_sinks, output)));

    /// <summary>
    /// Changes a running filter, as <c>zmq</c> and <c>sendcmd</c> do: the volume, a text, a crop position.
    /// FFmpeg's filter documentation lists the commands of each filter.
    /// </summary>
    /// <param name="target">The filter: its name, its instance name (<c>volume@mic</c>), or <c>all</c>.</param>
    /// <param name="command">The command, for most filters the name of the option to change.</param>
    /// <param name="argument">The value.</param>
    /// <returns>What the filter answered; empty for most.</returns>
    /// <exception cref="FFmpegException">No such filter, or it refused the command.</exception>
    public string SendCommand(string target, string command, string argument)
    {
        ArgumentException.ThrowIfNullOrEmpty(target);
        ArgumentException.ThrowIfNullOrEmpty(command);
        ArgumentNullException.ThrowIfNull(argument);
        const int ResponseSize = 4096;
        Span<byte> response = stackalloc byte[ResponseSize];
        response[0] = 0;
        using Utf8String nativeTarget = new(target);
        using Utf8String nativeCommand = new(command);
        using Utf8String nativeArgument = new(argument);
        unsafe
        {
            fixed (byte* answer = response)
            {
                FFmpegError.ThrowIfError(
                    avfilter_graph_send_command(
                        NativePointer,
                        nativeTarget,
                        nativeCommand,
                        nativeArgument,
                        (sbyte*)answer,
                        ResponseSize,
                        0
                    ),
                    "avfilter_graph_send_command"
                );
                return Marshal.PtrToStringUTF8((nint)answer) ?? string.Empty;
            }
        }
    }

    /// <inheritdoc/>
    public void Dispose()
    {
        _loop.Dispose();
        AVFilterGraph* graph = _graph;
        _graph = null;
        if (graph is not null)
        {
            unsafe
            {
                avfilter_graph_free(&graph);
            }
        }
    }

    private AVFilterContext* FilterAt(ImmutableArray<nint> filters, int index)
    {
        ObjectDisposedException.ThrowIf(_graph is null, this);
        ArgumentOutOfRangeException.ThrowIfGreaterThanOrEqual(
            (uint)index,
            (uint)filters.Length,
            nameof(index)
        );
        return (AVFilterContext*)filters[index];
    }

    private void ThrowIfNotSingle()
    {
        if (InputCount != 1 || OutputCount != 1)
        {
            throw new InvalidOperationException(
                "With several inputs or outputs, frames are sent to one and received from one."
            );
        }
    }

    // A graph takes every frame.
    private bool TrySend(Frame? frame)
    {
        if (frame is null)
        {
            SendEndOfStream();
        }
        else
        {
            Send(frame);
        }

        return true;
    }
}
