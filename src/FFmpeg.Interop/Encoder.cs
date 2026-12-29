using FFmpeg.Interop.Native;
using static FFmpeg.Interop.Native.LibAVCodec;

namespace FFmpeg.Interop;

/// <summary>Options shared by video and audio encoders.</summary>
public abstract record EncoderOptions
{
    /// <summary>The target bit rate in bits per second, or null for the codec's default rate control.</summary>
    public long? BitRate { get; init; }

    /// <summary>
    /// The peak bit rate the rate control may reach (<c>maxrate</c>), in bits per second. With
    /// <see cref="BufferSize"/> it caps bursts, which matters when a network path has a fixed capacity.
    /// </summary>
    public long? MaxRate { get; init; }

    /// <summary>The rate control buffer (VBV/HRD) size in bits (<c>bufsize</c>).</summary>
    public int? BufferSize { get; init; }

    /// <summary>
    /// Output each packet as soon as its frame is encoded, without reordering delay
    /// (<c>AV_CODEC_FLAG_LOW_DELAY</c>).
    /// </summary>
    public bool LowDelay { get; init; }

    /// <summary>Encoding threads; 0 lets FFmpeg choose.</summary>
    public int ThreadCount { get; init; }

    /// <summary>
    /// Put codec setup data in <see cref="CodecContext.ExtraData"/> instead of in band, as containers
    /// such as MP4 and Matroska want (<see cref="MediaWriter.RequiresGlobalHeader"/>).
    /// </summary>
    public bool GlobalHeader { get; init; }

    /// <summary>Codec-private options, as <c>ffmpeg -c:v name -option value</c> takes them. Unknown names are an error.</summary>
    public IReadOnlyDictionary<string, string>? CodecOptions { get; init; }
}

/// <summary>Options for a video <see cref="Encoder"/>.</summary>
public sealed record VideoEncoderOptions : EncoderOptions
{
    /// <summary>The picture width.</summary>
    public required int Width { get; init; }

    /// <summary>The picture height.</summary>
    public required int Height { get; init; }

    /// <summary>
    /// The input pixel format; for a hardware encoder the hardware format, with
    /// <see cref="HardwareFrames"/> set.
    /// </summary>
    public required PixelFormat PixelFormat { get; init; }

    /// <summary>The time base of the input frames' timestamps, typically 1/frame rate or 1/90000.</summary>
    public required Rational TimeBase { get; init; }

    /// <summary>The nominal frame rate, which rate control uses; null when variable.</summary>
    public Rational? FrameRate { get; init; }

    /// <summary>Frames between key frames, or null for the codec's default.</summary>
    public int? GopSize { get; init; }

    /// <summary>The maximum number of consecutive B-frames; 0 for low-latency streaming.</summary>
    public int? MaxBFrames { get; init; }

    /// <summary>The pool the input surfaces come from, for encoders that take hardware frames.</summary>
    public HardwareFramePool? HardwareFrames { get; init; }

    /// <summary>
    /// The range the encoded stream signals, and that frames in a YUV format must already be in; for
    /// RGB input to a hardware encoder that converts, the range it converts to.
    /// </summary>
    public ColorRange? ColorRange { get; init; }

    /// <summary>The colour primaries the encoded stream signals.</summary>
    public ColorPrimaries? ColorPrimaries { get; init; }

    /// <summary>The transfer characteristics the encoded stream signals.</summary>
    public ColorTransfer? ColorTransfer { get; init; }

    /// <summary>The matrix the encoded stream signals, and that an RGB-converting encoder applies.</summary>
    public ColorSpace? ColorSpace { get; init; }

    /// <summary>Where the chroma samples sit, signalled in the stream.</summary>
    public ChromaLocation? ChromaLocation { get; init; }

    /// <summary>The pixel aspect ratio signalled in the stream.</summary>
    public Rational? SampleAspectRatio { get; init; }

    /// <summary>The display HDR content was mastered on, for encoders that write it into the stream.</summary>
    public MasteringDisplay? MasteringDisplay { get; init; }

    /// <summary>How bright HDR content gets, for encoders that write it into the stream.</summary>
    public ContentLight? ContentLight { get; init; }

    /// <summary>The device, for hardware encoders that take a device rather than frames.</summary>
    public HardwareDevice? HardwareDevice { get; init; }
}

/// <summary>Options for an audio <see cref="Encoder"/>.</summary>
public sealed record AudioEncoderOptions : EncoderOptions
{
    /// <summary>The sample rate.</summary>
    public required int SampleRate { get; init; }

    /// <summary>The input sample format; see <see cref="Codec.SampleFormats"/>.</summary>
    public required SampleFormat SampleFormat { get; init; }

    /// <summary>The channel layout.</summary>
    public required ChannelLayout ChannelLayout { get; init; }

    /// <summary>The time base of the input timestamps; null for 1/<see cref="SampleRate"/>.</summary>
    public Rational? TimeBase { get; init; }
}

/// <summary>Turns frames into packets.</summary>
public sealed class Encoder : CodecContext
{
    // SAFETY: the handle keeps the codec context for as long as the encoder is not disposed, and what FFmpeg
    // returns is read before the next call into it.

    // Whether a frame was ever accepted, and whether end of stream came before one was.
    private bool _fed;
    private bool _endedUnfed;

    private Encoder(Codec codec)
        : base(codec) { }

    /// <summary>
    /// The number of samples per channel every audio frame but the last must have, or 0 when the
    /// encoder accepts any.
    /// </summary>
    public int FrameSize => Native.frame_size;

    /// <summary>The current target bit rate in bits per second.</summary>
    public long BitRate => Native.bit_rate;

    /// <summary>
    /// Whether the encoder takes a rate control change while running; see
    /// <see cref="Codec.SupportsRateControlChanges"/>. Its driver or rate control mode may still lack it,
    /// which <see cref="TrySetRateControl"/> tells.
    /// </summary>
    public bool SupportsRateControlChanges => Codec.SupportsRateControlChanges;

    /// <summary>
    /// Changes the rate control for the frames sent from now on, as congestion control needs, where the
    /// encoder can do so while running.
    /// </summary>
    /// <param name="bitRate">The target bit rate in bits per second.</param>
    /// <param name="maxRate">The peak bit rate, or null to leave it.</param>
    /// <param name="bufferSize">The rate control buffer size in bits, or null to leave it.</param>
    /// <returns>
    /// False when the encoder, its driver or its rate control mode takes a rate only when opened: nothing
    /// changed, and a new rate needs a new encoder, opened at a key frame.
    /// </returns>
    /// <exception cref="FFmpegException">The encoder refused the values.</exception>
    public bool TrySetRateControl(long bitRate, long? maxRate = null, int? bufferSize = null)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(bitRate);
        if (maxRate is { } peak)
        {
            ArgumentOutOfRangeException.ThrowIfLessThan(peak, bitRate, nameof(maxRate));
        }

        if (bufferSize is { } size)
        {
            ArgumentOutOfRangeException.ThrowIfNegativeOrZero(size, nameof(bufferSize));
        }

        if (!SupportsRateControlChanges)
        {
            return false;
        }

        AVDictionary* options = null;
        unsafe
        {
            try
            {
                Set(&options, "b"u8, bitRate);
                if (maxRate is { } maximum)
                {
                    Set(&options, "maxrate"u8, maximum);
                }

                if (bufferSize is { } buffer)
                {
                    Set(&options, "bufsize"u8, buffer);
                }

                int result = LibAVCodec.avcodec_encode_reconfigure(NativePointer, &options);
                if (result == LibAVUtil.AVERROR(Errno.ENOSYS))
                {
                    return false;
                }

                FFmpegError.ThrowIfError(result, "avcodec_encode_reconfigure");
                return true;
            }
            finally
            {
                LibAVUtil.av_dict_free(&options);
            }
        }

        static void Set(AVDictionary** options, ReadOnlySpan<byte> key, long value)
        {
            unsafe
            {
                fixed (byte* name = key)
                {
                    FFmpegError.ThrowIfError(
                        LibAVUtil.av_dict_set_int(options, (sbyte*)name, value, 0),
                        "av_dict_set_int"
                    );
                }
            }
        }
    }

    /// <summary>Opens a video encoder.</summary>
    /// <param name="codec">A video encoder implementation.</param>
    /// <param name="options">The options.</param>
    /// <returns>The encoder.</returns>
    public static Encoder Create(Codec codec, VideoEncoderOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        return Create(codec, MediaType.Video, options, context =>
        {
            unsafe
            {
                context->width = options.Width;
                context->height = options.Height;
                context->pix_fmt = options.PixelFormat;
                context->time_base = options.TimeBase;
                if (options.FrameRate is { } rate)
                {
                    context->framerate = rate;
                }

                if (options.GopSize is { } gop)
                {
                    context->gop_size = gop;
                }

                if (options.MaxBFrames is { } bFrames)
                {
                    context->max_b_frames = bFrames;
                }

                if (options.ColorRange is { } range)
                {
                    context->color_range = (AVColorRange)range;
                }

                if (options.ColorPrimaries is { } primaries)
                {
                    context->color_primaries = (AVColorPrimaries)primaries;
                }

                if (options.ColorTransfer is { } transfer)
                {
                    context->color_trc = (AVColorTransferCharacteristic)transfer;
                }

                if (options.ColorSpace is { } space)
                {
                    context->colorspace = (AVColorSpace)space;
                }

                if (options.ChromaLocation is { } location)
                {
                    context->chroma_sample_location = (AVChromaLocation)location;
                }

                if (options.SampleAspectRatio is { } aspect)
                {
                    context->sample_aspect_ratio = aspect;
                }

                if (options.MasteringDisplay is { } display)
                {
                    nuint size = 0;
                    LibAVUtil.av_free(LibAVUtil.av_mastering_display_metadata_alloc_size(&size));
                    display.Write(
                        ref *(AVMasteringDisplayMetadata*)AddSideData(
                            context,
                            AVFrameSideDataType.AV_FRAME_DATA_MASTERING_DISPLAY_METADATA,
                            size
                        )
                    );
                }

                if (options.ContentLight is { } light)
                {
                    nuint size = 0;
                    LibAVUtil.av_free(LibAVUtil.av_content_light_metadata_alloc(&size));
                    light.Write(
                        ref *(AVContentLightMetadata*)AddSideData(
                            context,
                            AVFrameSideDataType.AV_FRAME_DATA_CONTENT_LIGHT_LEVEL,
                            size
                        )
                    );
                }

                if (options.HardwareFrames is { } pool)
                {
                    context->hw_frames_ctx = pool.NewReference();
                }

                if (options.HardwareDevice is { } device)
                {
                    context->hw_device_ctx = device.NewReference();
                }
            }
        });
    }

    /// <summary>Opens an audio encoder.</summary>
    /// <param name="codec">An audio encoder implementation.</param>
    /// <param name="options">The options.</param>
    /// <returns>The encoder.</returns>
    public static Encoder Create(Codec codec, AudioEncoderOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        return Create(codec, MediaType.Audio, options, context =>
        {
            unsafe
            {
                context->sample_rate = options.SampleRate;
                context->sample_fmt = options.SampleFormat;
                LibAVUtil.av_channel_layout_uninit(&context->ch_layout);
                context->ch_layout = options.ChannelLayout.ToNative();
                context->time_base = options.TimeBase ?? new Rational(1, options.SampleRate);
            }
        });
    }

    /// <summary>Sends a frame to encode.</summary>
    /// <param name="frame">The frame, with a timestamp in the encoder's <see cref="CodecContext.TimeBase"/>.</param>
    /// <returns>
    /// False when the encoder will not take input until its output is received: call
    /// <see cref="Receive"/> until it returns <see cref="CodecStatus.NeedsInput"/>, then send again.
    /// </returns>
    public bool TrySend(Frame frame)
    {
        ArgumentNullException.ThrowIfNull(frame);
        return unsafe(Send(frame.NativePointer));
    }

    /// <summary>Signals end of stream, so the encoder outputs the packets it still holds.</summary>
    public void SendEndOfStream()
    {
        unsafe
        {
            _ = Send(null);
        }
    }

    /// <summary>Receives the next encoded packet, if there is one.</summary>
    /// <param name="packet">The packet to fill; its previous content is released.</param>
    /// <returns>Whether a packet was produced, more input is needed, or the stream is finished.</returns>
    public CodecStatus Receive(Packet packet)
    {
        ArgumentNullException.ThrowIfNull(packet);
        if (_endedUnfed)
        {
            return CodecStatus.EndOfStream;
        }

        AVCodecContext* context = NativePointer;
        unsafe
        {
            CodecStatus status = Status(
                avcodec_receive_packet(context, packet.NativePointer),
                "avcodec_receive_packet"
            );
            if (status == CodecStatus.Available)
            {
                packet.Native.time_base = context->time_base;
            }

            return status;
        }
    }

    /// <summary>
    /// Sends a frame and enumerates the packets that become available, reusing <paramref name="packet"/>
    /// for each. Pass null at end of stream to drain the remaining packets.
    /// </summary>
    /// <param name="frame">The frame, or null for end of stream.</param>
    /// <param name="packet">The packet each result is written into; valid until the next iteration.</param>
    /// <returns>An allocation-free enumerable of the encoded packets.</returns>
    public EncodeEnumerable Encode(Frame? frame, Packet packet)
    {
        ArgumentNullException.ThrowIfNull(packet);
        return new(this, frame, packet);
    }

    // Data of the whole stream, which the encoder reads when it is opened. The struct sizes are libavutil's to
    // say, so a caller asks for them.
    /// <safety>The context is allocated and not open yet.</safety>
    private static unsafe byte* AddSideData(
        AVCodecContext* context,
        AVFrameSideDataType type,
        nuint size
    )
    {
        unsafe
        {
            AVFrameSideData* added = LibAVUtil.av_frame_side_data_new(
                &context->decoded_side_data,
                &context->nb_decoded_side_data,
                type,
                size,
                0
            );
            if (added is null)
            {
                FFmpegError.ThrowOutOfMemory("av_frame_side_data_new");
            }

            new Span<byte>(added->data, checked((int)size)).Clear();
            return added->data;
        }
    }

    private static Encoder Create(
        Codec codec,
        MediaType type,
        EncoderOptions options,
        ConfigureContext configure
    )
    {
        if (!codec.IsEncoder || codec.MediaType != type)
        {
            throw new ArgumentException(
                $"{codec} is not a {type.ToString().ToLowerInvariant()} encoder.",
                nameof(codec)
            );
        }

        Encoder encoder = new(codec);
        try
        {
            AVCodecContext* context = encoder.NativePointer;
            configure(context);
            unsafe
            {
                context->thread_count = options.ThreadCount;
                if (options.BitRate is { } bitRate)
                {
                    context->bit_rate = bitRate;
                }

                if (options.MaxRate is { } maxRate)
                {
                    context->rc_max_rate = maxRate;
                }

                if (options.BufferSize is { } bufferSize)
                {
                    context->rc_buffer_size = bufferSize;
                }

                if (options.GlobalHeader)
                {
                    context->flags |= AV_CODEC_FLAG_GLOBAL_HEADER;
                }

                if (options.LowDelay)
                {
                    context->flags |= AV_CODEC_FLAG_LOW_DELAY;
                }
            }

            encoder.Open(options.CodecOptions);
            return encoder;
        }
        catch
        {
            encoder.Dispose();
            throw;
        }
    }

    /// <safety>The frame is null or valid.</safety>
    private unsafe bool Send(AVFrame* frame)
    {
        // End of stream for an encoder that never took a frame ends here: there is nothing to drain,
        // and hardware encoders (VA-API among them) dereference state their first frame sets up.
        if (frame is null && !_fed)
        {
            _endedUnfed = true;
            return true;
        }

        int result = unsafe(avcodec_send_frame(NativePointer, frame));
        if (result == LibAVUtil.AVERROR_EAGAIN)
        {
            return false;
        }

        if (frame is null && result == LibAVUtil.AVERROR_EOF)
        {
            return true;
        }

        FFmpegError.ThrowIfError(result, "avcodec_send_frame");
        _fed |= frame is not null;
        return true;
    }

    private delegate void ConfigureContext(AVCodecContext* context);

    /// <summary>The packets produced by one <see cref="Encode"/> call.</summary>
    public ref struct EncodeEnumerable
    {
        private readonly Encoder _encoder;
        private readonly Frame? _frame;
        private readonly Packet _packet;
        private bool _sent;

        internal EncodeEnumerable(Encoder encoder, Frame? frame, Packet packet)
        {
            _encoder = encoder;
            _frame = frame;
            _packet = packet;
        }

        /// <summary>The current packet.</summary>
        public readonly Packet Current => _packet;

        /// <summary>Returns this instance; the enumerable is its own enumerator.</summary>
        /// <returns>The enumerator.</returns>
        public readonly EncodeEnumerable GetEnumerator() => this;

        /// <summary>Advances to the next packet.</summary>
        /// <returns>Whether a packet is available.</returns>
        public bool MoveNext()
        {
            unsafe
            {
                while (true)
                {
                    if (!_sent)
                    {
                        _sent = _frame is null
                            ? _encoder.Send(null)
                            : _encoder.Send(_frame.NativePointer);
                    }

                    switch (_encoder.Receive(_packet))
                    {
                        case CodecStatus.Available:
                            return true;
                        case CodecStatus.EndOfStream:
                            return false;
                        case CodecStatus.NeedsInput when _sent:
                            return false;
                        default:
                            throw new InvalidOperationException(
                                "The encoder neither accepted input nor produced output."
                            );
                    }
                }
            }
        }
    }
}
