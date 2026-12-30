#pragma warning disable IDE0380 // The modifier makes the callers vouch for what they pass (see the safety notes); the rule only looks at the body.
using FFmpeg.Interop.Native;
using static FFmpeg.Interop.Native.LibAVCodec;

namespace FFmpeg.Interop;

/// <summary>
/// A bitstream filter (<see cref="AVBSFContext"/>): rewrites encoded packets without decoding them, such as
/// <c>h264_mp4toannexb</c> turning MP4's length-prefixed H.264 into Annex B start codes for a raw or MPEG-TS
/// output.
/// </summary>
public sealed class BitstreamFilter : IDisposable
{
    private readonly SendReceiveLoop<Packet, Packet> _loop;
    private AVBSFContext* _context;

    /// <safety>The context is allocated, and this object becomes its owner.</safety>
    private unsafe BitstreamFilter(AVBSFContext* context)
    {
        _context = context;
        _loop = new(
            new(),
            packet => unsafe(Send(packet is null ? null : packet.NativePointer)),
            Receive,
            static input => input.Clone()
        );
    }

    /// <summary>The native context, owned by this instance and invalid after <see cref="Dispose"/>.</summary>
    public AVBSFContext* NativePointer
    {
        get
        {
            ObjectDisposedException.ThrowIf(_context is null, this);
            return _context;
        }
    }

    // SAFETY: the pointer is checked above, and this object owns what it points at.
    internal ref AVBSFContext Native => ref unsafe(*NativePointer);

    /// <summary>The codec parameters of what comes out, for a writer's stream.</summary>
    public AVCodecParameters* OutputParameters => Native.par_out;

    /// <summary>The time base of what comes out.</summary>
    public Rational OutputTimeBase => Native.time_base_out;

    /// <summary>A filter for a reader's stream.</summary>
    /// <param name="name">The filter's name, with options as FFmpeg writes them after an <c>=</c>.</param>
    /// <param name="input">The stream whose packets it takes.</param>
    /// <returns>The filter.</returns>
    public static BitstreamFilter Create(string name, MediaStream input)
    {
        ArgumentNullException.ThrowIfNull(input);
        return unsafe(Create(name, input.CodecParameters, input.TimeBase));
    }

    /// <summary>A filter for packets of the given parameters.</summary>
    /// <param name="name">The filter's name.</param>
    /// <param name="parameters">The codec parameters of the packets it takes.</param>
    /// <param name="timeBase">Their time base.</param>
    /// <returns>The filter.</returns>
    /// <safety>The parameters are null or valid for the call.</safety>
    public static unsafe BitstreamFilter Create(
        string name,
        AVCodecParameters* parameters,
        Rational timeBase
    )
    {
        ArgumentException.ThrowIfNullOrEmpty(name);
        AVBSFContext* context = null;
        unsafe
        {
            using (Utf8String native = new(name))
            {
                FFmpegError.ThrowIfError(
                    av_bsf_list_parse_str(native, &context),
                    "av_bsf_list_parse_str"
                );
            }

            BitstreamFilter filter = new(context);
            try
            {
                FFmpegError.ThrowIfError(avcodec_parameters_copy(context->par_in, parameters));
                context->time_base_in = timeBase;
                FFmpegError.ThrowIfError(av_bsf_init(context));
                return filter;
            }
            catch
            {
                filter.Dispose();
                throw;
            }
        }
    }

    /// <summary>Filters a packet; the filter takes its data, leaving it empty.</summary>
    /// <param name="packet">The packet, in the input's time base.</param>
    /// <returns>
    /// The packets that come out, in <see cref="OutputTimeBase"/>, for <see langword="foreach"/>. They share one
    /// <see cref="Packet"/> of the filter's; <see cref="Packet.Clone"/> keeps one.
    /// </returns>
    public OutputSequence<Packet> Filter(Packet packet)
    {
        ArgumentNullException.ThrowIfNull(packet);
        return _loop.Run(packet);
    }

    /// <summary>Ends the stream and gives the packets the filter still holds.</summary>
    /// <returns>The packets, as <see cref="Filter"/> gives them.</returns>
    public OutputSequence<Packet> Drain() => _loop.Run(null);

    /// <summary>Sends a packet; the filter takes its data, leaving it empty.</summary>
    /// <param name="packet">The packet, in the input's time base.</param>
    /// <returns>False when the filter takes nothing until its output is received.</returns>
    public bool TrySend(Packet packet)
    {
        ArgumentNullException.ThrowIfNull(packet);
        return unsafe(Send(packet.NativePointer));
    }

    /// <summary>Signals end of stream, so the filter puts out what it still holds.</summary>
    public void SendEndOfStream()
    {
        unsafe
        {
            // The end of the stream is never refused.
            _ = Send(null);
        }
    }

    /// <summary>Receives the next filtered packet, if there is one.</summary>
    /// <param name="packet">The packet to fill, in <see cref="OutputTimeBase"/>.</param>
    /// <returns>Whether a packet was produced, more input is needed, or the stream is finished.</returns>
    public CodecStatus Receive(Packet packet)
    {
        ArgumentNullException.ThrowIfNull(packet);
        AVPacket* native = packet.NativePointer;
        unsafe
        {
            av_packet_unref(native);
            int result = av_bsf_receive_packet(NativePointer, native);
            if (result >= 0)
            {
                native->time_base = OutputTimeBase;
            }

            return result switch
            {
                >= 0 => CodecStatus.Available,
                _ when result == LibAVUtil.AVERROR_EAGAIN => CodecStatus.NeedsInput,
                _ when result == LibAVUtil.AVERROR_EOF => CodecStatus.EndOfStream,
                _ => throw FFmpegError.Create(result, "av_bsf_receive_packet"),
            };
        }
    }

    /// <inheritdoc/>
    public void Dispose()
    {
        _loop.Dispose();
        AVBSFContext* context = _context;
        _context = null;
        if (context is not null)
        {
            unsafe
            {
                av_bsf_free(&context);
            }
        }
    }

    /// <safety>The packet is null or valid.</safety>
    private unsafe bool Send(AVPacket* packet)
    {
        int result = unsafe(av_bsf_send_packet(NativePointer, packet));
        if (result == LibAVUtil.AVERROR_EAGAIN)
        {
            return false;
        }

        FFmpegError.ThrowIfError(result, "av_bsf_send_packet");
        return true;
    }
}
