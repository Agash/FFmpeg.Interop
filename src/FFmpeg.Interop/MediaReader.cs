using System.Collections.Immutable;
using System.Runtime.InteropServices;
using FFmpeg.Interop.Native;
using static FFmpeg.Interop.Native.LibAVFormat;

namespace FFmpeg.Interop;

/// <summary>Reads packets from a media file or URL (a demuxer, <see cref="AVFormatContext"/>).</summary>
public sealed class MediaReader : IDisposable
{
    private readonly SafeInputFormatHandle _handle;
    private readonly Interruption _interruption;
    private readonly StreamIO? _io;
    private Packet? _packet;
    private Func<CancellationToken, bool>? _next;

    private MediaReader(SafeInputFormatHandle handle, Interruption interruption, StreamIO? io)
    {
        _handle = handle;
        _interruption = interruption;
        _io = io;
        AVFormatContext* context = handle.Pointer;
        unsafe
        {
            Metadata = NativeMetadata.Read(context->metadata);
            ImmutableArray<Chapter>.Builder chapters = ImmutableArray.CreateBuilder<Chapter>(
                (int)context->nb_chapters
            );
            for (int i = 0; i < context->nb_chapters; i++)
            {
                AVChapter* chapter = context->chapters[i];
                Rational timeBase = chapter->time_base;
                chapters.Add(
                    new Chapter(
                        timeBase.ToTimeSpan(chapter->start),
                        timeBase.ToTimeSpan(chapter->end),
                        NativeMetadata.Read(chapter->metadata)
                    )
                );
            }

            Chapters = chapters.MoveToImmutable();
        }

        AddNewStreams();
    }

    /// <summary>The container's tags, such as <c>title</c> or <c>encoder</c>.</summary>
    public ImmutableDictionary<string, string> Metadata { get; }

    /// <summary>The input's chapters, in order.</summary>
    public ImmutableArray<Chapter> Chapters { get; }

    /// <summary>The native context, owned by this instance and invalid after <see cref="Dispose"/>.</summary>
    public AVFormatContext* NativePointer
    {
        get
        {
            ObjectDisposedException.ThrowIf(_handle.IsClosed, this);
            return _handle.Pointer;
        }
    }

    // SAFETY: the pointer is checked above, and this object owns what it points at.
    internal ref AVFormatContext Native => ref unsafe(*NativePointer);

    /// <summary>
    /// The streams in the input. Formats without a header, such as MPEG-TS and FLV, may show more while
    /// packets are read: a stream is in the list by the time its first packet is.
    /// </summary>
    public ImmutableArray<MediaStream> Streams { get; private set; } = [];

    /// <summary>The input's programs: the channels of a broadcast, the variants of an HLS playlist.</summary>
    public ImmutableArray<MediaProgram> Programs
    {
        get
        {
            AVFormatContext* context = NativePointer;
            unsafe
            {
                ImmutableArray<MediaProgram>.Builder programs =
                    ImmutableArray.CreateBuilder<MediaProgram>((int)context->nb_programs);
                for (int i = 0; i < context->nb_programs; i++)
                {
                    AVProgram* program = context->programs[i];
                    ReadOnlySpan<uint> indexes = new(
                        program->stream_index,
                        (int)program->nb_stream_indexes
                    );
                    ImmutableArray<MediaStream>.Builder streams =
                        ImmutableArray.CreateBuilder<MediaStream>(indexes.Length);
                    foreach (uint index in indexes)
                    {
                        streams.Add(Streams[(int)index]);
                    }

                    programs.Add(
                        new MediaProgram(
                            program->id,
                            streams.MoveToImmutable(),
                            NativeMetadata.Read(program->metadata)
                        )
                    );
                }

                return programs.MoveToImmutable();
            }
        }
    }

    /// <summary>The input format's short name, such as <c>mpegts</c>, or the names it goes by, comma-separated.</summary>
    public string FormatName => unsafe(NativeString.Read(Native.iformat->name) ?? string.Empty);

    /// <summary>
    /// The timestamp the input starts at, when known. Broadcasts and live streams rarely start at zero;
    /// packets and frames carry timestamps from it on.
    /// </summary>
    public TimeSpan? StartTime =>
        Native.start_time == LibAVUtil.AV_NOPTS_VALUE
            ? null
            : Rational.Microseconds.ToTimeSpan(Native.start_time);

    /// <summary>The bit rate of the whole input in bits per second, or null when unknown.</summary>
    public long? BitRate => Native.bit_rate > 0 ? Native.bit_rate : null;

    /// <summary>The duration of the input, when known.</summary>
    public TimeSpan? Duration =>
        Native.duration == LibAVUtil.AV_NOPTS_VALUE
            ? null
            : Rational.Microseconds.ToTimeSpan(Native.duration);

    /// <summary>Opens a file or URL and reads enough of it to describe its streams.</summary>
    /// <param name="url">A path or a URL of a protocol FFmpeg supports.</param>
    /// <param name="options">Demuxer and protocol options. Unknown names are an error.</param>
    /// <param name="format">
    /// The input format's short name (<c>matroska</c>, <c>h264</c>, <c>lavfi</c>), or null to probe for
    /// it. Needed for inputs that carry no signature of their own, such as raw elementary streams.
    /// </param>
    /// <param name="cancellationToken">Ends the open, which can block on a network input.</param>
    /// <returns>The reader.</returns>
    /// <exception cref="OperationCanceledException">The open was cancelled.</exception>
    public static MediaReader Open(
        string url,
        IReadOnlyDictionary<string, string>? options = null,
        string? format = null,
        CancellationToken cancellationToken = default
    )
    {
        ArgumentNullException.ThrowIfNull(url);
        return OpenCore(url, null, options, format, cancellationToken);
    }

    /// <summary>
    /// Opens a stream and reads enough of it to describe its streams: a demuxer over any readable
    /// <see cref="Stream"/>, seeking where the stream can. The stream stays the caller's.
    /// </summary>
    /// <param name="stream">The input, readable; read from its current position.</param>
    /// <param name="options">Demuxer options. Unknown names are an error.</param>
    /// <param name="format">The input format's short name, or null to probe for it.</param>
    /// <param name="cancellationToken">Ends the open.</param>
    /// <returns>The reader.</returns>
    /// <exception cref="OperationCanceledException">The open was cancelled.</exception>
    public static MediaReader OpenStream(
        Stream stream,
        IReadOnlyDictionary<string, string>? options = null,
        string? format = null,
        CancellationToken cancellationToken = default
    )
    {
        ArgumentNullException.ThrowIfNull(stream);
        return OpenCore(null, stream, options, format, cancellationToken);
    }

    private static MediaReader OpenCore(
        string? url,
        Stream? stream,
        IReadOnlyDictionary<string, string>? options,
        string? format,
        CancellationToken cancellationToken
    )
    {
        AVInputFormat* inputFormat = format is null ? null : FindInputFormat(format);
        Interruption interruption = new();
        StreamIO? io = null;
        AVDictionary* dictionary = NativeOptions.Create(options);
        unsafe
        {
            try
            {
                // Allocated here rather than by avformat_open_input, so the interrupt callback and a stream's
                // I/O context are in place before anything blocks.
                AVFormatContext* context = avformat_alloc_context();
                if (context is null)
                {
                    FFmpegError.ThrowOutOfMemory("avformat_alloc_context");
                }

                context->interrupt_callback = interruption.Callback;
                if (stream is not null)
                {
                    io = new StreamIO(stream, write: false);
                    context->pb = io.Context;
                    context->flags |= AVFMT_FLAG_CUSTOM_IO;
                }

                // avformat_open_input frees the context when it fails.
                using (interruption.During(cancellationToken))
                using (Utf8String native = new(url ?? string.Empty))
                {
                    FFmpegError.ThrowIfError(
                        interruption.Checked(
                            avformat_open_input(&context, native, inputFormat, &dictionary)
                        ),
                        "avformat_open_input"
                    );
                }

                SafeInputFormatHandle handle = SafeInputFormatHandle.Own(context);
                try
                {
                    NativeOptions.ThrowIfUnused(dictionary, "The demuxer");
                    using (interruption.During(cancellationToken))
                    {
                        FFmpegError.ThrowIfError(
                            interruption.Checked(avformat_find_stream_info(context, null)),
                            "avformat_find_stream_info"
                        );
                    }

                    return new MediaReader(handle, interruption, io);
                }
                catch
                {
                    handle.Dispose();
                    throw;
                }
            }
            catch
            {
                io?.Dispose();
                interruption.Dispose();
                throw;
            }
            finally
            {
                LibAVUtil.av_dict_free(&dictionary);
            }
        }
    }

    /// <summary>
    /// Opens a capture device through libavdevice: a camera or screen (<c>v4l2</c>, <c>dshow</c>,
    /// <c>avfoundation</c>, <c>gdigrab</c>), a sound card (<c>alsa</c>, <c>pulse</c>), or a filter graph
    /// source (<c>lavfi</c>).
    /// </summary>
    /// <param name="format">The device format's short name.</param>
    /// <param name="device">The device, in the format's own terms: <c>/dev/video0</c>, <c>video=Camera</c>, <c>0:0</c>.</param>
    /// <param name="options">Device options such as <c>video_size</c>, <c>framerate</c> or <c>input_format</c>.</param>
    /// <param name="cancellationToken">Ends the open.</param>
    /// <returns>The reader.</returns>
    /// <exception cref="OperationCanceledException">The open was cancelled.</exception>
    public static MediaReader OpenDevice(
        string format,
        string device,
        IReadOnlyDictionary<string, string>? options = null,
        CancellationToken cancellationToken = default
    )
    {
        ArgumentNullException.ThrowIfNull(format);
        _ = _devicesRegistered.Value;
        return Open(device, options, format, cancellationToken);
    }

    /// <summary>
    /// The devices a capture format finds (<c>avdevice_list_input_sources</c>): cameras for <c>v4l2</c> or
    /// <c>dshow</c>, sound cards for <c>alsa</c> or <c>pulse</c>. Formats that cannot list their devices,
    /// such as <c>avfoundation</c>, list none.
    /// </summary>
    /// <param name="format">The device format's short name.</param>
    /// <returns>The devices: the name to open each by, and its description.</returns>
    public static ImmutableArray<CaptureDevice> ListDevices(string format)
    {
        ArgumentNullException.ThrowIfNull(format);
        _ = _devicesRegistered.Value;
        AVInputFormat* input = FindInputFormat(format);
        AVDeviceInfoList* list = null;
        unsafe
        {
            int result = LibAVDevice.avdevice_list_input_sources(input, null, null, &list);
            try
            {
                if (result < 0)
                {
                    return [];
                }

                ImmutableArray<CaptureDevice>.Builder devices =
                    ImmutableArray.CreateBuilder<CaptureDevice>(list->nb_devices);
                for (int i = 0; i < list->nb_devices; i++)
                {
                    AVDeviceInfo* device = list->devices[i];
                    ImmutableArray<MediaType>.Builder types =
                        ImmutableArray.CreateBuilder<MediaType>(device->nb_media_types);
                    for (int t = 0; t < device->nb_media_types; t++)
                    {
                        types.Add((MediaType)device->media_types[t]);
                    }

                    devices.Add(
                        new CaptureDevice(
                            Marshal.PtrToStringUTF8((nint)device->device_name) ?? string.Empty,
                            Marshal.PtrToStringUTF8((nint)device->device_description)
                                ?? string.Empty,
                            types.ToImmutable()
                        )
                    );
                }

                return devices.ToImmutable();
            }
            finally
            {
                LibAVDevice.avdevice_free_list_devices(&list);
            }
        }
    }

    // libavdevice's formats are found by name only once registered, which is process-wide and idempotent.
    private static readonly Lazy<bool> _devicesRegistered = new(() =>
    {
        LibAVDevice.avdevice_register_all();
        return true;
    });

    // Streams only ever join the list, and a stream's own memory stays where it is.
    private void AddNewStreams()
    {
        AVFormatContext* context = NativePointer;
        unsafe
        {
            int count = (int)context->nb_streams;
            if (count == Streams.Length)
            {
                return;
            }

            ImmutableArray<MediaStream>.Builder streams = ImmutableArray.CreateBuilder<MediaStream>(
                count
            );
            streams.AddRange(Streams);
            for (int i = streams.Count; i < count; i++)
            {
                streams.Add(new MediaStream(this, context->streams[i]));
            }

            Streams = streams.MoveToImmutable();
        }
    }

    private static AVInputFormat* FindInputFormat(string format)
    {
        using Utf8String name = new(format);
        AVInputFormat* found = unsafe(av_find_input_format(name));
        return found is not null
            ? found
            : throw new ArgumentException(
                $"FFmpeg has no input format '{format}'.",
                nameof(format)
            );
    }

    /// <summary>The best stream of a kind, as FFmpeg ranks them.</summary>
    /// <param name="type">The kind of stream.</param>
    /// <returns>The stream, or null when there is none.</returns>
    public MediaStream? FindBestStream(MediaType type)
    {
        int index = unsafe(av_find_best_stream(NativePointer, (AVMediaType)type, -1, -1, null, 0));
        return index < 0 ? null : Streams[index];
    }

    /// <summary>Reads the packets of every stream to the end of the input.</summary>
    /// <param name="cancellationToken">Ends a read that blocks on a network input.</param>
    /// <returns>
    /// The packets, with their time base set to their stream's, for <see langword="foreach"/>. They share one <see cref="Packet"/>
    /// of the reader's; <see cref="Packet.Clone"/> keeps one.
    /// </returns>
    public OutputSequence<Packet> ReadPackets(CancellationToken cancellationToken = default)
    {
        Packet packet = _packet ??= new();
        return new(packet, _next ??= token => TryReadPacket(packet, token), cancellationToken);
    }

    /// <summary>Reads the next packet of any stream.</summary>
    /// <param name="packet">The packet to fill, with its time base set to its stream's.</param>
    /// <param name="cancellationToken">Ends a read that blocks on a network input.</param>
    /// <returns>False at end of input.</returns>
    /// <exception cref="OperationCanceledException">The read was cancelled.</exception>
    public bool TryReadPacket(Packet packet, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(packet);
        AVPacket* native = packet.NativePointer;

        // av_read_frame fills a blank packet; it does not release what a reused one still holds.
        unsafe
        {
            LibAVCodec.av_packet_unref(native);
            int result;
            using (_interruption.During(cancellationToken))
            {
                result = _interruption.Checked(av_read_frame(NativePointer, native));
            }

            if (result == LibAVUtil.AVERROR_EOF)
            {
                return false;
            }

            FFmpegError.ThrowIfError(result, "av_read_frame");
            AddNewStreams();
            native->time_base = Streams[native->stream_index].TimeBase;
        }

        return true;
    }

    /// <summary>
    /// Moves to the keyframe at or before a position, so decoding from there shows the picture at the
    /// position once frames before it are dropped. Decoders reading the input are flushed by the caller.
    /// Formats without an index of their keyframes, such as MPEG-TS, land at the position itself.
    /// </summary>
    /// <param name="position">Where to go, from the start of the input (<see cref="StartTime"/>).</param>
    /// <param name="stream">The stream whose keyframes count; null for the input's default.</param>
    /// <param name="cancellationToken">Ends a seek that blocks on a network input.</param>
    /// <exception cref="OperationCanceledException">The seek was cancelled.</exception>
    public void Seek(
        TimeSpan position,
        MediaStream? stream = null,
        CancellationToken cancellationToken = default
    )
    {
        // avformat_seek_file takes a range: anything up to the position, the position preferred.
        Rational timeBase = stream?.TimeBase ?? Rational.Microseconds;
        long target = timeBase.FromTimeSpan(position + (StartTime ?? TimeSpan.Zero));
        using (_interruption.During(cancellationToken))
        {
            unsafe
            {
                FFmpegError.ThrowIfError(
                    _interruption.Checked(
                        avformat_seek_file(
                            NativePointer,
                            stream?.Index ?? -1,
                            long.MinValue,
                            target,
                            target,
                            0
                        )
                    ),
                    "avformat_seek_file"
                );
            }
        }
    }

    /// <inheritdoc/>
    public void Dispose()
    {
        _packet?.Dispose();
        _handle.Dispose();
        _io?.Dispose();
        _interruption.Dispose();
    }
}

/// <summary>A device a capture format found.</summary>
/// <param name="Name">The name to open it by with <see cref="MediaReader.OpenDevice"/>.</param>
/// <param name="Description">What people call it.</param>
/// <param name="MediaTypes">The kinds of media it captures; empty when the format does not say.</param>
public sealed record CaptureDevice(
    string Name,
    string Description,
    ImmutableArray<MediaType> MediaTypes
);
