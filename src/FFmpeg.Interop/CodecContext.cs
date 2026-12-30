#pragma warning disable IDE0380 // The modifier makes the callers vouch for what they pass (see the safety notes); the rule only looks at the body.
using FFmpeg.Interop.Native;
using static FFmpeg.Interop.Native.LibAVCodec;

namespace FFmpeg.Interop;

/// <summary>An opened encoder or decoder (<see cref="AVCodecContext"/>).</summary>
/// <remarks>Not thread-safe: send and receive from one thread at a time.</remarks>
public abstract class CodecContext : IDisposable
{
    private readonly SafeCodecContextHandle _handle;

    private protected CodecContext(Codec codec)
    {
        Codec = codec;
        _handle = unsafe(SafeCodecContextHandle.Allocate(codec.NativePointer));
    }

    /// <summary>The codec implementation.</summary>
    public Codec Codec { get; }

    /// <summary>The native context, owned by this instance and invalid after <see cref="Dispose"/>.</summary>
    public AVCodecContext* NativePointer
    {
        get
        {
            ObjectDisposedException.ThrowIf(_handle.IsClosed, this);
            return _handle.Pointer;
        }
    }

    // SAFETY: the pointer is checked above, and this object owns what it points at.
    internal ref AVCodecContext Native => ref unsafe(*NativePointer);

    /// <summary>The time base of the timestamps the context works in.</summary>
    public Rational TimeBase => Native.time_base;

    /// <summary>The picture width.</summary>
    public int Width => Native.width;

    /// <summary>The picture height.</summary>
    public int Height => Native.height;

    /// <summary>The pixel format of the pictures (a hardware format when hardware accelerated).</summary>
    public PixelFormat PixelFormat => Native.pix_fmt;

    /// <summary>The range of sample values the stream signals.</summary>
    public ColorRange ColorRange => (ColorRange)Native.color_range;

    /// <summary>The colour primaries the stream signals.</summary>
    public ColorPrimaries ColorPrimaries => (ColorPrimaries)Native.color_primaries;

    /// <summary>The transfer characteristics the stream signals.</summary>
    public ColorTransfer ColorTransfer => (ColorTransfer)Native.color_trc;

    /// <summary>The matrix from RGB to luma and chroma the stream signals.</summary>
    public ColorSpace ColorSpace => (ColorSpace)Native.colorspace;

    /// <summary>The audio sample rate.</summary>
    public int SampleRate => Native.sample_rate;

    /// <summary>The audio sample format.</summary>
    public SampleFormat SampleFormat => Native.sample_fmt;

    /// <summary>The audio channel layout.</summary>
    public ChannelLayout ChannelLayout =>
        unsafe(ChannelLayout.FromNative(&NativePointer->ch_layout));

    /// <summary>
    /// Codec-specific setup data: for H.264 in global-header mode the SPS and PPS, for AV1 the sequence
    /// header OBU. Empty when the codec carries it in band.
    /// </summary>
    public ReadOnlySpan<byte> ExtraData => unsafe(new(Native.extradata, Native.extradata_size));

    /// <summary>
    /// Discards buffered input and output so the context can continue from a new position; after end of
    /// stream it makes a decoder, or an encoder with <see cref="CodecCapabilities.EncoderFlush"/>, reusable.
    /// </summary>
    public void Flush()
    {
        unsafe
        {
            avcodec_flush_buffers(NativePointer);
        }

        ResetOutput();
    }

    /// <inheritdoc/>
    public void Dispose()
    {
        DisposeOutput();
        _handle.Dispose();
        GC.SuppressFinalize(this);
    }

    /// <summary>Forgets what an unfinished loop over the output left to do.</summary>
    private protected virtual void ResetOutput() { }

    /// <summary>Disposes what the codec gives its output in.</summary>
    private protected virtual void DisposeOutput() { }

    // Gives the context state for its callbacks: native memory from NativeMemory, freed with the context.
    /// <safety>The state stays valid for as long as the context calls back.</safety>
    private protected unsafe void SetCallbackState(void* state)
    {
        unsafe
        {
            _handle.SetOpaque(state);
        }
    }

    private protected void Open(IReadOnlyDictionary<string, string>? options)
    {
        AVDictionary* dictionary = NativeOptions.Create(options);
        unsafe
        {
            try
            {
                FFmpegError.ThrowIfError(
                    avcodec_open2(NativePointer, Codec.NativePointer, &dictionary)
                );
                NativeOptions.ThrowIfUnused(dictionary, Codec.Name);
            }
            finally
            {
                LibAVUtil.av_dict_free(&dictionary);
            }
        }
    }

    // Copies setup data into an FFmpeg allocation with the zero padding decoders read into.
    private protected void SetExtraData(ReadOnlySpan<byte> data)
    {
        if (data.IsEmpty)
        {
            return;
        }

        AVCodecContext* context = NativePointer;
        byte* copy = (byte*)LibAVUtil.av_mallocz((nuint)(data.Length + Packet.PaddingSize));
        if (copy is null)
        {
            FFmpegError.ThrowOutOfMemory("av_mallocz");
        }

        unsafe
        {
            data.CopyTo(new Span<byte>(copy, data.Length));
            context->extradata = copy;
            context->extradata_size = data.Length;
        }
    }

    // Maps send/receive return codes to the three outcomes callers act on.
    private protected static CodecStatus Status(int result, string operation) =>
        result switch
        {
            >= 0 => CodecStatus.Available,
            _ when result == LibAVUtil.AVERROR_EAGAIN => CodecStatus.NeedsInput,
            _ when result == LibAVUtil.AVERROR_EOF => CodecStatus.EndOfStream,
            _ => throw FFmpegError.Create(result, operation),
        };
}

/// <summary>The outcome of asking a codec for output.</summary>
public enum CodecStatus
{
    /// <summary>Output was produced.</summary>
    Available,

    /// <summary>No output until more input is sent.</summary>
    NeedsInput,

    /// <summary>The codec has been drained after end of stream; no more output will come.</summary>
    EndOfStream,
}
