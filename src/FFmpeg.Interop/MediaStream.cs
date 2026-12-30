#pragma warning disable IDE0380 // The modifier makes the callers vouch for what they pass (see the safety notes); the rule only looks at the body.
using System.Collections.Immutable;
using FFmpeg.Interop.Native;

namespace FFmpeg.Interop;

/// <summary>One stream of a <see cref="MediaReader"/>; valid while the reader is open.</summary>
public sealed class MediaStream
{
    private readonly MediaReader _reader;
    private readonly AVStream* _stream;

    /// <safety>The stream is one of the reader's.</safety>
    internal unsafe MediaStream(MediaReader reader, AVStream* stream)
    {
        _reader = reader;
        _stream = stream;
    }

    /// <summary>The native stream.</summary>
    public AVStream* NativePointer
    {
        get
        {
            _ = _reader.NativePointer;
            return _stream;
        }
    }

    // SAFETY: the pointer is checked above, and the reader owns what it points at.
    internal ref AVStream Native => ref unsafe(*NativePointer);

    /// <summary>The stream's index in the input.</summary>
    public int Index => Native.index;

    /// <summary>The kind of data.</summary>
    public MediaType MediaType => unsafe((MediaType)Native.codecpar->codec_type);

    /// <summary>The coding format.</summary>
    public CodecId CodecId => unsafe(Native.codecpar->codec_id);

    /// <summary>The time base of the stream's packet timestamps.</summary>
    public Rational TimeBase => Native.time_base;

    /// <summary>The timestamp the stream starts at, when known.</summary>
    public TimeSpan? StartTime =>
        Native.start_time == LibAVUtil.AV_NOPTS_VALUE
            ? null
            : TimeBase.ToTimeSpan(Native.start_time);

    /// <summary>The stream's duration, when known.</summary>
    public TimeSpan? Duration =>
        Native.duration == LibAVUtil.AV_NOPTS_VALUE ? null : TimeBase.ToTimeSpan(Native.duration);

    /// <summary>How many frames the container says the stream has, or null when it does not say.</summary>
    public long? FrameCount => Native.nb_frames > 0 ? Native.nb_frames : null;

    /// <summary>The bit rate in bits per second, or null when unknown.</summary>
    public long? BitRate => unsafe(Native.codecpar->bit_rate) is > 0 and long rate ? rate : null;

    /// <summary>The codec profile's name, such as <c>High</c> or <c>Main 10</c>, when known.</summary>
    public string? Profile =>
        unsafe(NativeString.Read(
            LibAVCodec.avcodec_profile_name(
                Native.codecpar->codec_id,
                Native.codecpar->profile
            )
        ));

    /// <summary>The average frame rate, for video, when known.</summary>
    public Rational? FrameRate =>
        Native.avg_frame_rate is { num: > 0, den: > 0 } rate ? rate : null;

    /// <summary>The picture width, for video.</summary>
    public int Width => unsafe(Native.codecpar->width);

    /// <summary>The picture height, for video.</summary>
    public int Height => unsafe(Native.codecpar->height);

    /// <summary>The pixel format, for video.</summary>
    public PixelFormat PixelFormat => unsafe((AVPixelFormat)Native.codecpar->format);

    /// <summary>The pixel aspect ratio, for video, when the container or the codec states one.</summary>
    public Rational? SampleAspectRatio
    {
        get
        {
            Rational ratio =
                unsafe(
                LibAVFormat.av_guess_sample_aspect_ratio(_reader.NativePointer, NativePointer, null)
            );
            return ratio.Numerator == 0 ? null : ratio;
        }
    }

    /// <summary>
    /// How many degrees to turn the pictures clockwise to show them upright, from 0 up to 360, as phones
    /// record video held upright.
    /// </summary>
    public double Rotation
    {
        get
        {
            ReadOnlySpan<byte> matrix = GetSideData(PacketSideDataType.DisplayMatrix);
            if (matrix.IsEmpty)
            {
                return 0;
            }

            unsafe
            {
                fixed (byte* first = matrix)
                {
                    // The matrix turns counterclockwise; it holds nothing to turn by when it is singular.
                    double turn = -LibAVUtil.av_display_rotation_get((int*)first);
                    return double.IsNaN(turn) ? 0 : (turn + 360) % 360;
                }
            }
        }
    }

    /// <summary>The display HDR video was mastered on, when the container states it.</summary>
    public MasteringDisplay? MasteringDisplay
    {
        get =>
            FFmpeg.Interop.MasteringDisplay.Read(GetSideData(PacketSideDataType.MasteringDisplay));
    }

    /// <summary>How bright HDR video gets, when the container states it.</summary>
    public ContentLight? ContentLight
    {
        get => FFmpeg.Interop.ContentLight.Read(GetSideData(PacketSideDataType.ContentLight));
    }

    /// <summary>The sample rate, for audio.</summary>
    public int SampleRate => unsafe(Native.codecpar->sample_rate);

    /// <summary>The sample format, for audio.</summary>
    public SampleFormat SampleFormat => unsafe((AVSampleFormat)Native.codecpar->format);

    /// <summary>The channel layout, for audio.</summary>
    public ChannelLayout ChannelLayout =>
        unsafe(ChannelLayout.FromNative(&NativePointer->codecpar->ch_layout));

    /// <summary>
    /// Whether the reader leaves this stream's packets out, which saves reading them where the format
    /// allows it. Off by default.
    /// </summary>
    public bool IsIgnored
    {
        get => Native.discard >= AVDiscard.AVDISCARD_ALL;
        set => Native.discard = value ? AVDiscard.AVDISCARD_ALL : AVDiscard.AVDISCARD_DEFAULT;
    }

    /// <summary>The stream's tags, such as <c>language</c> or <c>title</c>.</summary>
    public ImmutableDictionary<string, string> Metadata =>
        unsafe(NativeMetadata.Read(Native.metadata));

    /// <summary>How the stream is meant to be used.</summary>
    public StreamDisposition Disposition => (StreamDisposition)Native.disposition;

    /// <summary>The codec parameters, for a writer copying the stream as it is.</summary>
    public AVCodecParameters* CodecParameters => Native.codecpar;

    /// <summary>The codec setup data the container holds for the stream.</summary>
    public ReadOnlySpan<byte> ExtraData =>
        unsafe(new(Native.codecpar->extradata, Native.codecpar->extradata_size));

    /// <summary>A piece of data the container holds beside the stream (<see cref="AVPacketSideData"/>).</summary>
    /// <param name="type">The kind of data.</param>
    /// <returns>The data, valid while the reader is open; empty when there is none.</returns>
    public ReadOnlySpan<byte> GetSideData(PacketSideDataType type)
    {
        AVCodecParameters* parameters = CodecParameters;
        unsafe
        {
            AVPacketSideData* found = LibAVCodec.av_packet_side_data_get(
                parameters->coded_side_data,
                parameters->nb_coded_side_data,
                (AVPacketSideDataType)type
            );
            return found is null ? default : new(found->data, checked((int)found->size));
        }
    }

    /// <summary>Opens a decoder for a subtitle stream.</summary>
    /// <param name="codecOptions">Codec-private options. Unknown names are an error.</param>
    /// <returns>The decoder.</returns>
    public SubtitleDecoder CreateSubtitleDecoder(
        IReadOnlyDictionary<string, string>? codecOptions = null
    ) =>
        unsafe(SubtitleDecoder.Create(
            Codec.FindDecoder(CodecId),
            Native.codecpar,
            TimeBase,
            codecOptions
        ));

    /// <summary>Opens a decoder configured from the stream's parameters.</summary>
    /// <param name="codec">
    /// The decoder, or null for FFmpeg's preferred one for the stream; with a hardware device in the
    /// options, the preferred one that can decode on it.
    /// </param>
    /// <param name="options">Options, or null for the defaults. The packet time base is the stream's.</param>
    /// <returns>The decoder.</returns>
    public Decoder CreateDecoder(Codec? codec = null, DecoderOptions? options = null) =>
        unsafe(Decoder.Create(
            codec
                ?? (
                    options?.HardwareDevice is { } device
                        ? Codec.FindDecoder(CodecId, device.Type)
                        : Codec.FindDecoder(CodecId)
                ),
            Native.codecpar,
            (options ?? new()) with
            {
                PacketTimeBase = options?.PacketTimeBase ?? TimeBase,
            }
        ));
}
