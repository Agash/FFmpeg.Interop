#pragma warning disable IDE0380 // The modifier makes the callers vouch for what they pass (see the safety notes); the rule only looks at the body.
using System.Collections.Immutable;
using System.Globalization;
using FFmpeg.Interop.Native;
using static FFmpeg.Interop.Native.LibAVFilter;

namespace FFmpeg.Interop;

/// <summary>
/// Builds a <see cref="FilterGraph"/> as fftools/ffmpeg_filter.c does: the description becomes a segment of
/// filters, which get their device before they are initialised, and the pads it leaves open are linked to a
/// buffer source per input and a buffer sink per output.
/// </summary>
internal static class FilterGraphBuilder
{
    // SAFETY: the graph owns every filter made here and is freed on failure; strings live for the call that
    // reads them; lists of open pads are walked before they are freed.
    public static FilterGraph Build(
        string description,
        ReadOnlySpan<FilterInput> inputs,
        ReadOnlySpan<FilterOutput> outputs,
        FilterGraphOptions options
    )
    {
        ArgumentOutOfRangeException.ThrowIfNegative(options.ThreadCount, nameof(options));
        AVFilterGraph* graph = avfilter_graph_alloc();
        if (graph is null)
        {
            FFmpegError.ThrowOutOfMemory("avfilter_graph_alloc");
        }

        AVFilterInOut* openInputs = null;
        AVFilterInOut* openOutputs = null;
        unsafe
        {
            try
            {
                graph->nb_threads = options.ThreadCount;
                Parse(graph, description, options.HardwareDevice, &openInputs, &openOutputs);
                nint[] inputPads = Match(openInputs, inputs.Length, "in", "input");
                nint[] outputPads = Match(openOutputs, outputs.Length, "out", "output");

                ImmutableArray<nint>.Builder sources = ImmutableArray.CreateBuilder<nint>(
                    inputs.Length
                );
                for (int i = 0; i < inputs.Length; i++)
                {
                    AVFilterContext* source = Source(graph, inputs[i], i);
                    AVFilterInOut* pad = (AVFilterInOut*)inputPads[i];
                    FFmpegError.ThrowIfError(
                        avfilter_link(source, 0, pad->filter_ctx, (uint)pad->pad_idx),
                        "avfilter_link"
                    );
                    sources.Add((nint)source);
                }

                ImmutableArray<nint>.Builder sinks = ImmutableArray.CreateBuilder<nint>(
                    outputs.Length
                );
                for (int i = 0; i < outputs.Length; i++)
                {
                    AVFilterContext* sink = Sink(graph, outputs[i], i);
                    AVFilterInOut* pad = (AVFilterInOut*)outputPads[i];
                    FFmpegError.ThrowIfError(
                        avfilter_link(pad->filter_ctx, (uint)pad->pad_idx, sink, 0),
                        "avfilter_link"
                    );
                    sinks.Add((nint)sink);
                }

                FFmpegError.ThrowIfError(
                    avfilter_graph_config(graph, null),
                    "avfilter_graph_config"
                );
                for (int i = 0; i < outputs.Length; i++)
                {
                    if (outputs[i] is AudioFilterOutput { FrameSize: > 0 and int size })
                    {
                        av_buffersink_set_frame_size((AVFilterContext*)sinks[i], (uint)size);
                    }
                }

                return new FilterGraph(graph, sources.MoveToImmutable(), sinks.MoveToImmutable());
            }
            catch
            {
                avfilter_graph_free(&graph);
                throw;
            }
            finally
            {
                avfilter_inout_free(&openInputs);
                avfilter_inout_free(&openOutputs);
            }
        }
    }

    /// <safety>The graph is allocated, and the lists point at null pointers.</safety>
    private static unsafe void Parse(
        AVFilterGraph* graph,
        string description,
        HardwareDevice? device,
        AVFilterInOut** openInputs,
        AVFilterInOut** openOutputs
    )
    {
        AVFilterGraphSegment* segment = null;
        unsafe
        {
            try
            {
                using (Utf8String native = new(description))
                {
                    FFmpegError.ThrowIfError(
                        avfilter_graph_segment_parse(graph, native, 0, &segment),
                        "avfilter_graph_segment_parse"
                    );
                }

                FFmpegError.ThrowIfError(
                    avfilter_graph_segment_create_filters(segment, 0),
                    "avfilter_graph_segment_create_filters"
                );

                // A filter reads its device when it is initialised, which applying the segment does.
                for (uint i = 0; device is not null && i < graph->nb_filters; i++)
                {
                    AVFilterContext* filter = graph->filters[i];
                    if ((filter->filter->flags & AVFILTER_FLAG_HWDEVICE) != 0)
                    {
                        filter->hw_device_ctx = device.NewReference();
                    }
                }

                FFmpegError.ThrowIfError(
                    avfilter_graph_segment_apply(segment, 0, openInputs, openOutputs),
                    "avfilter_graph_segment_apply"
                );
            }
            finally
            {
                avfilter_graph_segment_free(&segment);
            }
        }
    }

    // The open pad for each input or output: the one with its label, then those without a label in order.
    /// <safety>The list is null or one the graph's parser made.</safety>
    private static unsafe nint[] Match(AVFilterInOut* open, int count, string label, string kind)
    {
        nint[] pads = new nint[count];
        List<nint> unlabelled = [];
        unsafe
        {
            for (AVFilterInOut* pad = open; pad is not null; pad = pad->next)
            {
                string? name = NativeString.Read(pad->name);
                if (name is null)
                {
                    unlabelled.Add((nint)pad);
                    continue;
                }

                int index =
                    count == 1 && string.Equals(name, label, StringComparison.Ordinal) ? 0
                    : name.StartsWith(label, StringComparison.Ordinal)
                    && int.TryParse(
                        name.AsSpan(label.Length),
                        NumberStyles.None,
                        CultureInfo.InvariantCulture,
                        out int number
                    )
                        ? number
                    : -1;
                if ((uint)index >= (uint)count || pads[index] != 0)
                {
                    throw new ArgumentException(
                        $"The graph's {kind} pad [{name}] matches none of the {count} {kind}(s) given."
                    );
                }

                pads[index] = (nint)pad;
            }
        }

        foreach (nint pad in unlabelled)
        {
            int free = Array.IndexOf(pads, 0);
            if (free < 0)
            {
                throw new ArgumentException(
                    $"The graph has more open {kind} pads than the {count} given."
                );
            }

            pads[free] = pad;
        }

        int missing = Array.IndexOf(pads, 0);
        return missing < 0
            ? pads
            : throw new ArgumentException(
                $"The graph has no open {kind} pad for {kind} {missing}."
            );
    }

    /// <safety>The graph is allocated.</safety>
    private static unsafe AVFilterContext* Source(
        AVFilterGraph* graph,
        FilterInput input,
        int index
    )
    {
        AVFilterContext* source =
            unsafe(
            Allocate(graph, input is VideoFilterInput ? "buffer" : "abuffer", $"in{index}")
        );
        AVBufferSrcParameters* parameters = av_buffersrc_parameters_alloc();
        if (parameters is null)
        {
            FFmpegError.ThrowOutOfMemory("av_buffersrc_parameters_alloc");
        }

        unsafe
        {
            try
            {
                switch (input)
                {
                    case VideoFilterInput video:
                        if (video.PixelFormat.IsHardware && video.HardwareFrames is null)
                        {
                            throw new ArgumentException(
                                $"Input {index} takes {video.PixelFormat} frames, so it needs their pool in {nameof(VideoFilterInput.HardwareFrames)}."
                            );
                        }

                        parameters->format = (int)video.PixelFormat.Value;
                        parameters->width = video.Width;
                        parameters->height = video.Height;
                        parameters->time_base = video.TimeBase;
                        parameters->sample_aspect_ratio = video.SampleAspectRatio;
                        parameters->frame_rate = video.FrameRate ?? new(0, 1);
                        parameters->color_range = (AVColorRange)video.ColorRange;
                        parameters->color_space = (AVColorSpace)video.ColorSpace;
                        parameters->chroma_location = (AVChromaLocation)video.ChromaLocation;

                        // The source takes a reference of its own.
                        parameters->hw_frames_ctx = video.HardwareFrames is { } pool
                            ? pool.NativePointer
                            : null;
                        break;
                    case AudioFilterInput audio:
                        parameters->format = (int)audio.SampleFormat.Value;
                        parameters->sample_rate = audio.SampleRate;
                        parameters->ch_layout = audio.ChannelLayout.ToNative();
                        parameters->time_base = audio.TimeBase ?? new(1, audio.SampleRate);
                        break;
                }

                FFmpegError.ThrowIfError(
                    av_buffersrc_parameters_set(source, parameters),
                    "av_buffersrc_parameters_set"
                );
            }
            finally
            {
                LibAVUtil.av_free(parameters);
            }

            FFmpegError.ThrowIfError(avfilter_init_str(source, null), "avfilter_init_str");
        }

        return source;
    }

    /// <safety>The graph is allocated.</safety>
    private static unsafe AVFilterContext* Sink(
        AVFilterGraph* graph,
        FilterOutput output,
        int index
    )
    {
        AVFilterContext* sink =
            unsafe(
            Allocate(graph, output is VideoFilterOutput ? "buffersink" : "abuffersink", $"out{index}")
        );
        unsafe
        {
            switch (output)
            {
                case VideoFilterOutput video:
                    SetArray<PixelFormat>(
                        sink,
                        "pixel_formats",
                        AVOptionType.AV_OPT_TYPE_PIXEL_FMT,
                        video.PixelFormats.AsSpan()
                    );
                    break;
                case AudioFilterOutput audio:
                    ArgumentOutOfRangeException.ThrowIfNegative(audio.FrameSize, nameof(output));
                    SetArray<SampleFormat>(
                        sink,
                        "sample_formats",
                        AVOptionType.AV_OPT_TYPE_SAMPLE_FMT,
                        audio.SampleFormats.AsSpan()
                    );
                    SetArray<int>(
                        sink,
                        "samplerates",
                        AVOptionType.AV_OPT_TYPE_INT,
                        audio.SampleRates.AsSpan()
                    );
                    AVChannelLayout[] layouts = [.. audio.ChannelLayouts.Select(l => l.ToNative())];
                    SetArray<AVChannelLayout>(
                        sink,
                        "channel_layouts",
                        AVOptionType.AV_OPT_TYPE_CHLAYOUT,
                        layouts
                    );
                    break;
            }

            FFmpegError.ThrowIfError(avfilter_init_str(sink, null), "avfilter_init_str");
        }

        return sink;
    }

    /// <safety>The filter is allocated, and the option an array of the element's type.</safety>
    private static unsafe void SetArray<T>(
        AVFilterContext* filter,
        string option,
        AVOptionType type,
        ReadOnlySpan<T> values
    )
        where T : unmanaged
    {
        if (values.IsEmpty)
        {
            return;
        }

        using Utf8String name = new(option);
        unsafe
        {
            fixed (T* first = values)
            {
                FFmpegError.ThrowIfError(
                    LibAVUtil.av_opt_set_array(
                        filter,
                        name,
                        LibAVUtil.AV_OPT_SEARCH_CHILDREN,
                        0,
                        (uint)values.Length,
                        type,
                        first
                    ),
                    "av_opt_set_array"
                );
            }
        }
    }

    /// <safety>The graph is allocated.</safety>
    private static unsafe AVFilterContext* Allocate(
        AVFilterGraph* graph,
        string filter,
        string name
    )
    {
        using Utf8String nativeFilter = new(filter);
        using Utf8String nativeName = new(name);
        unsafe
        {
            AVFilter* found = avfilter_get_by_name(nativeFilter);
            if (found is null)
            {
                throw new InvalidOperationException($"FFmpeg has no {filter} filter.");
            }

            AVFilterContext* context = avfilter_graph_alloc_filter(graph, found, nativeName);
            if (context is null)
            {
                FFmpegError.ThrowOutOfMemory("avfilter_graph_alloc_filter");
            }

            return context;
        }
    }
}
