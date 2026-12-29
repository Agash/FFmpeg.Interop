using FFmpeg.Interop.Native;
using static FFmpeg.Interop.Native.LibAVCodec;

namespace FFmpeg.Interop;

/// <summary>
/// Cuts a raw elementary stream into packets of whole frames (<see cref="AVCodecParserContext"/>): H.264,
/// HEVC, AV1, AAC and the like from a pipe, a socket or a capture card, in pieces of any size.
/// </summary>
/// <remarks>
/// A frame ends where the next begins, so the last one comes from <see cref="Drain"/>. Not thread-safe.
/// </remarks>
/// <example>
/// <code>
/// foreach (Packet packet in parser.Parse(piece)) { /* a whole frame */ }
/// foreach (Packet packet in parser.Drain()) { /* the last one, at the end of the stream */ }
/// </code>
/// </example>
public sealed class PacketParser : IDisposable
{
    // SAFETY: the handles keep the parser and its context until disposal; what a parse gives points into the
    // input or the parser's own buffer, and is copied before the next.
    private readonly SafeParserHandle _parser;
    private readonly SafeCodecContextHandle _context;
    private readonly Rational? _timeBase;
    private readonly Packet _packet = new();
    private readonly Func<CancellationToken, bool> _next;

    // The piece being parsed, followed by the zero padding parsers read into.
    private byte[] _input = new byte[Packet.PaddingSize];
    private int _start;
    private int _end;
    private long _position;
    private long _presentationTimestamp = LibAVUtil.AV_NOPTS_VALUE;
    private long _decodeTimestamp = LibAVUtil.AV_NOPTS_VALUE;
    private bool _completed;

    /// <summary>Creates a parser.</summary>
    /// <param name="codec">The coding format of the stream.</param>
    /// <param name="timeBase">The time base of the timestamps given, set on the packets.</param>
    /// <exception cref="NotSupportedException">FFmpeg has no parser for the format.</exception>
    public PacketParser(CodecId codec, Rational? timeBase = null)
    {
        AVCodecParserContext* parser = av_parser_init(codec);
        if (parser is null)
        {
            throw new NotSupportedException($"FFmpeg has no parser for {codec}.");
        }

        _parser = unsafe(SafeParserHandle.Own(parser));
        _timeBase = timeBase;
        _next = _ => TryRead(_packet);
        try
        {
            _context = unsafe(SafeCodecContextHandle.Allocate(null));
        }
        catch
        {
            _parser.Dispose();
            throw;
        }

        unsafe
        {
            _context.Pointer->codec_id = codec;
        }
    }

    /// <summary>The native parser, owned by this instance and invalid after <see cref="Dispose"/>.</summary>
    public AVCodecParserContext* NativePointer
    {
        get
        {
            ObjectDisposedException.ThrowIf(_parser.IsClosed, this);
            return _parser.Pointer;
        }
    }

    /// <summary>Cuts the next piece of the stream, which is copied.</summary>
    /// <param name="data">The bytes, from where the last piece ended.</param>
    /// <param name="presentationTimestamp">The presentation timestamp of the first frame that starts in them.</param>
    /// <param name="decodeTimestamp">The decode timestamp of that frame.</param>
    /// <returns>
    /// The frames that are whole now, for <see langword="foreach"/>, which is run to its end before the next piece. They share one
    /// <see cref="Packet"/> of the parser's; <see cref="Packet.Clone"/> keeps one.
    /// </returns>
    /// <exception cref="InvalidOperationException">
    /// The last piece is not read to its end, or the input is complete.
    /// </exception>
    public OutputSequence<Packet> Parse(
        ReadOnlySpan<byte> data,
        long? presentationTimestamp = null,
        long? decodeTimestamp = null
    )
    {
        Append(data, presentationTimestamp, decodeTimestamp);
        return new(_packet, _next);
    }

    /// <summary>Ends the stream and gives its last frame.</summary>
    /// <returns>The frame, as <see cref="Parse"/> gives it.</returns>
    public OutputSequence<Packet> Drain()
    {
        CompleteInput();
        return new(_packet, _next);
    }

    /// <summary>Gives the parser the next piece of the stream, copied, for <see cref="TryRead"/>.</summary>
    /// <param name="data">The bytes, from where the last piece ended.</param>
    /// <param name="presentationTimestamp">The presentation timestamp of the first frame that starts in them.</param>
    /// <param name="decodeTimestamp">The decode timestamp of that frame.</param>
    /// <exception cref="InvalidOperationException">
    /// The last piece is not read to its end, or the input is complete.
    /// </exception>
    public void Append(
        ReadOnlySpan<byte> data,
        long? presentationTimestamp = null,
        long? decodeTimestamp = null
    )
    {
        ObjectDisposedException.ThrowIf(_parser.IsClosed, this);
        if (_start < _end || _completed)
        {
            throw new InvalidOperationException(
                _completed ? "The input is complete." : "Read the packets of the last piece first."
            );
        }

        int needed = checked(data.Length + Packet.PaddingSize);
        if (_input.Length < needed)
        {
            _input = new byte[needed];
        }

        data.CopyTo(_input);
        _input.AsSpan(data.Length, Packet.PaddingSize).Clear();
        _start = 0;
        _end = data.Length;
        _presentationTimestamp = presentationTimestamp ?? LibAVUtil.AV_NOPTS_VALUE;
        _decodeTimestamp = decodeTimestamp ?? LibAVUtil.AV_NOPTS_VALUE;
    }

    /// <summary>Says the stream ends here, so <see cref="TryRead"/> gives the last frame too.</summary>
    public void CompleteInput()
    {
        ObjectDisposedException.ThrowIf(_parser.IsClosed, this);
        _completed = true;
    }

    /// <summary>Reads the next whole frame.</summary>
    /// <param name="packet">The packet to fill with a copy of it; its previous content is released.</param>
    /// <returns>False when the parser needs the next piece, or after <see cref="CompleteInput"/> at the end.</returns>
    public bool TryRead(Packet packet)
    {
        ArgumentNullException.ThrowIfNull(packet);
        AVCodecParserContext* parser = NativePointer;
        while (_start < _end || _completed)
        {
            bool flushing = _start == _end;
            byte* data = null;
            int size = 0;
            unsafe
            {
                fixed (byte* input = _input)
                {
                    int used = av_parser_parse2(
                        parser,
                        _context.Pointer,
                        &data,
                        &size,
                        flushing ? null : input + _start,
                        _end - _start,
                        _presentationTimestamp,
                        _decodeTimestamp,
                        _position
                    );
                    FFmpegError.ThrowIfError(used, "av_parser_parse2");
                    _start += used;
                    _position += used;

                    // The timestamps belong to the piece's first frame; the parser keeps them from here on.
                    _presentationTimestamp = LibAVUtil.AV_NOPTS_VALUE;
                    _decodeTimestamp = LibAVUtil.AV_NOPTS_VALUE;
                    if (size > 0)
                    {
                        packet.CopyFrom(new ReadOnlySpan<byte>(data, size));
                        ref AVPacket native = ref packet.Native;
                        native.pts = parser->pts;
                        native.dts = parser->dts;
                        packet.TimeBase = _timeBase ?? packet.TimeBase;

                        // As libavformat marks parsed packets: the parser's word, or else an intra picture.
                        packet.IsKeyFrame =
                            parser->key_frame == 1
                            || (
                                parser->key_frame == -1
                                && parser->pict_type == (int)AVPictureType.AV_PICTURE_TYPE_I
                            );
                        return true;
                    }
                }
            }

            if (flushing)
            {
                break;
            }
        }

        packet.Reset();
        return false;
    }

    /// <inheritdoc/>
    public void Dispose()
    {
        _packet.Dispose();
        _parser.Dispose();
        _context.Dispose();
    }
}
