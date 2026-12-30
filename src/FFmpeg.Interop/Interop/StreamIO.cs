#pragma warning disable IDE0380 // The modifier makes the callers vouch for what they pass (see the safety notes); the rule only looks at the body.
using System.Diagnostics.CodeAnalysis;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using FFmpeg.Interop.Native;
using static FFmpeg.Interop.Native.LibAVFormat;

namespace FFmpeg.Interop;

/// <summary>
/// An I/O context over a <see cref="System.IO.Stream"/> (<c>avio_alloc_context</c>): FFmpeg reads,
/// writes and seeks through it, so a demuxer or muxer works on any stream, not only files and URLs. The
/// format context is marked <c>AVFMT_FLAG_CUSTOM_IO</c>, so freeing the context is this owner's job.
/// </summary>
internal sealed class StreamIO : IDisposable
{
    // SAFETY: this object owns the context and its buffer; the handle in the context names it until Dispose has
    // freed both.

    // libavformat's own default buffer size for protocols.
    private const int BufferSize = 64 * 1024;

    [SuppressMessage(
        "Usage",
        "CA2213:Disposable fields should be disposed",
        Justification = "The stream stays the caller's."
    )]
    private readonly Stream _stream;
    private GCHandle<StreamIO> _self;
    private AVIOContext* _context;

    public StreamIO(Stream stream, bool write)
    {
        ArgumentNullException.ThrowIfNull(stream);
        if (write ? !stream.CanWrite : !stream.CanRead)
        {
            throw new ArgumentException(
                write ? "The stream cannot be written." : "The stream cannot be read.",
                nameof(stream)
            );
        }

        _stream = stream;
        _self = unsafe(new(this));
        byte* buffer = (byte*)LibAVUtil.av_malloc(BufferSize);
        unsafe
        {
            if (buffer is null)
            {
                _self.Dispose();
                FFmpegError.ThrowOutOfMemory("av_malloc");
            }

            _context = avio_alloc_context(
                buffer,
                BufferSize,
                write ? 1 : 0,
                (void*)GCHandle<StreamIO>.ToIntPtr(_self),
                write ? null : &Read,
                write ? &Write : null,
                stream.CanSeek ? &Seek : null
            );
            if (_context is null)
            {
                LibAVUtil.av_free(buffer);
                _self.Dispose();
                FFmpegError.ThrowOutOfMemory("avio_alloc_context");
            }
        }
    }

    /// <summary>The I/O context, to set as a format context's <c>pb</c>.</summary>
    public AVIOContext* Context => _context;

    public void Dispose()
    {
        unsafe
        {
            if (_context is not null)
            {
                // The buffer may have been replaced by FFmpeg since; the context holds the current one.
                AVIOContext* context = _context;
                LibAVUtil.av_freep(&context->buffer);
                avio_context_free(&context);
                _context = null;
            }

            _self.Dispose();
        }
    }

    /// <safety>The value is the opaque pointer this type gave its context.</safety>
    private static unsafe StreamIO Of(void* opaque) =>
        unsafe(GCHandle<StreamIO>.FromIntPtr((nint)opaque).Target);

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    private static int Read(void* opaque, byte* buffer, int size)
    {
        try
        {
            int read = unsafe(Of(opaque)._stream.Read(new Span<byte>(buffer, size)));
            return read == 0 ? LibAVUtil.AVERROR_EOF : read;
        }
        catch (Exception exception) when (exception is IOException or ObjectDisposedException)
        {
            // Deliberately not rethrown: an exception cannot cross back into FFmpeg; the failure ends
            // the call that is reading, which reports it.
            return LibAVUtil.AVERROR_EXTERNAL;
        }
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    private static int Write(void* opaque, byte* buffer, int size)
    {
        try
        {
            unsafe
            {
                Of(opaque)._stream.Write(new ReadOnlySpan<byte>(buffer, size));
            }

            return size;
        }
        catch (Exception exception) when (exception is IOException or ObjectDisposedException)
        {
            // Deliberately not rethrown: an exception cannot cross back into FFmpeg; the failure ends
            // the call that is writing, which reports it.
            return LibAVUtil.AVERROR_EXTERNAL;
        }
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    private static long Seek(void* opaque, long offset, int whence)
    {
        try
        {
            Stream stream = unsafe(Of(opaque)._stream);

            // AVSEEK_SIZE asks for the stream's size without moving; AVSEEK_FORCE is only a hint.
            if ((whence & AVSEEK_SIZE) != 0)
            {
                return stream.Length;
            }

            return stream.Seek(
                offset,
                (whence & ~AVSEEK_FORCE) switch
                {
                    1 => SeekOrigin.Current,
                    2 => SeekOrigin.End,
                    _ => SeekOrigin.Begin,
                }
            );
        }
        catch (Exception exception)
            when (exception is IOException or NotSupportedException or ObjectDisposedException)
        {
            // Deliberately not rethrown: an exception cannot cross back into FFmpeg; a failed seek is
            // reported to the caller as an error, which FFmpeg handles.
            return LibAVUtil.AVERROR_EXTERNAL;
        }
    }
}
