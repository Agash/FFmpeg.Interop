#pragma warning disable IDE0380 // The modifier makes the callers vouch for what they pass (see the safety notes); the rule only looks at the body.
using System.Runtime.InteropServices;
using FFmpeg.Interop.Native;
using Microsoft.Win32.SafeHandles;

namespace FFmpeg.Interop;

// Ownership of each native object FFmpeg allocates. A SafeHandle rather than a finalizer on the public
// type: release runs exactly once even when disposal races finalization, and a critical finalizer
// still frees the object when the owner is never disposed.
//
// SAFETY: each handle is the only owner of its object, and frees it with the function FFmpeg names for it.
internal sealed class SafeFrameHandle() : SafeHandleZeroOrMinusOneIsInvalid(ownsHandle: true)
{
    public AVFrame* Pointer => (AVFrame*)handle;

    public static SafeFrameHandle Allocate() =>
        unsafe(Wrap(LibAVUtil.av_frame_alloc(), "av_frame_alloc"));

    /// <safety>The frame is null, or one the handle becomes the owner of.</safety>
    public static unsafe SafeFrameHandle Wrap(AVFrame* frame, string function)
    {
        if (frame is null)
        {
            FFmpegError.ThrowOutOfMemory(function);
        }

        SafeFrameHandle owner = new();
        owner.SetHandle((nint)frame);
        return owner;
    }

    protected override bool ReleaseHandle()
    {
        AVFrame* frame = (AVFrame*)handle;
        unsafe
        {
            LibAVUtil.av_frame_free(&frame);
        }

        return true;
    }
}

internal sealed class SafePacketHandle() : SafeHandleZeroOrMinusOneIsInvalid(ownsHandle: true)
{
    public AVPacket* Pointer => (AVPacket*)handle;

    public static SafePacketHandle Allocate()
    {
        AVPacket* packet = LibAVCodec.av_packet_alloc();
        if (packet is null)
        {
            FFmpegError.ThrowOutOfMemory("av_packet_alloc");
        }

        SafePacketHandle owner = new();
        owner.SetHandle((nint)packet);
        return owner;
    }

    protected override bool ReleaseHandle()
    {
        AVPacket* packet = (AVPacket*)handle;
        unsafe
        {
            LibAVCodec.av_packet_free(&packet);
        }

        return true;
    }
}

internal sealed class SafeCodecContextHandle() : SafeHandleZeroOrMinusOneIsInvalid(ownsHandle: true)
{
    // Native memory the context's opaque pointer names, freed with the context: the callbacks that read
    // it can run for as long as the context lives, and no longer.
    private void* _opaque;

    public AVCodecContext* Pointer => (AVCodecContext*)handle;

    // Hands the context native memory from NativeMemory to point its opaque field at, for the
    // context's callbacks.
    /// <safety>The state stays valid for as long as the context calls back.</safety>
    public unsafe void SetOpaque(void* state)
    {
        NativeMemory.Free(_opaque);
        _opaque = state;
        unsafe
        {
            Pointer->opaque = state;
        }
    }

    /// <safety>The codec is null or one libavcodec has registered.</safety>
    public static unsafe SafeCodecContextHandle Allocate(AVCodec* codec)
    {
        AVCodecContext* context = unsafe(LibAVCodec.avcodec_alloc_context3(codec));
        if (context is null)
        {
            FFmpegError.ThrowOutOfMemory("avcodec_alloc_context3");
        }

        SafeCodecContextHandle owner = new();
        owner.SetHandle((nint)context);
        FFmpegLogging.OnCodecContextCreated((nint)context);
        return owner;
    }

    protected override bool ReleaseHandle()
    {
        AVCodecContext* context = (AVCodecContext*)handle;
        using FFmpegLogging.DemotionScope demoted = FFmpegLogging.OnCodecContextFreeing(handle);
        unsafe
        {
            LibAVCodec.avcodec_free_context(&context);
        }

        NativeMemory.Free(_opaque);
        _opaque = null;
        return true;
    }
}

/// <summary>Owns one reference to an <see cref="AVBufferRef"/>.</summary>
internal sealed class SafeBufferHandle() : SafeHandleZeroOrMinusOneIsInvalid(ownsHandle: true)
{
    public AVBufferRef* Pointer => (AVBufferRef*)handle;

    // Takes ownership of an existing reference.
    /// <safety>The buffer is null, or a reference the handle becomes the owner of.</safety>
    public static unsafe SafeBufferHandle Own(AVBufferRef* buffer, string function)
    {
        if (buffer is null)
        {
            FFmpegError.ThrowOutOfMemory(function);
        }

        SafeBufferHandle owner = new();
        owner.SetHandle((nint)buffer);
        return owner;
    }

    // A new reference to the same buffer, for handing to FFmpeg, which takes ownership of it.
    public AVBufferRef* NewReference()
    {
        AVBufferRef* reference = unsafe(LibAVUtil.av_buffer_ref(Pointer));
        if (reference is null)
        {
            FFmpegError.ThrowOutOfMemory("av_buffer_ref");
        }

        return reference;
    }

    protected override bool ReleaseHandle()
    {
        AVBufferRef* buffer = (AVBufferRef*)handle;
        unsafe
        {
            LibAVUtil.av_buffer_unref(&buffer);
        }

        return true;
    }
}

internal sealed class SafeScalerHandle() : SafeHandleZeroOrMinusOneIsInvalid(ownsHandle: true)
{
    public SwsContext* Pointer => (SwsContext*)handle;

    public static SafeScalerHandle Allocate()
    {
        SwsContext* context = LibSwScale.sws_alloc_context();
        if (context is null)
        {
            FFmpegError.ThrowOutOfMemory("sws_alloc_context");
        }

        SafeScalerHandle owner = new();
        owner.SetHandle((nint)context);
        return owner;
    }

    protected override bool ReleaseHandle()
    {
        SwsContext* context = (SwsContext*)handle;
        unsafe
        {
            LibSwScale.sws_free_context(&context);
        }

        return true;
    }
}

internal sealed class SafeBufferPoolHandle() : SafeHandleZeroOrMinusOneIsInvalid(ownsHandle: true)
{
    public AVBufferPool* Pointer => (AVBufferPool*)handle;

    public static SafeBufferPoolHandle Create(int size)
    {
        AVBufferPool* pool = unsafe(LibAVUtil.av_buffer_pool_init((nuint)size, null));
        if (pool is null)
        {
            FFmpegError.ThrowOutOfMemory("av_buffer_pool_init");
        }

        SafeBufferPoolHandle owner = new();
        owner.SetHandle((nint)pool);
        return owner;
    }

    // Uninit only marks the pool: it is freed when the last buffer taken from it is returned, so frames
    // still holding pooled buffers stay valid.
    protected override bool ReleaseHandle()
    {
        AVBufferPool* pool = (AVBufferPool*)handle;
        unsafe
        {
            LibAVUtil.av_buffer_pool_uninit(&pool);
        }

        return true;
    }
}

internal sealed class SafeResamplerHandle() : SafeHandleZeroOrMinusOneIsInvalid(ownsHandle: true)
{
    public SwrContext* Pointer => (SwrContext*)handle;

    /// <safety>The context is one the handle becomes the owner of.</safety>
    public static unsafe SafeResamplerHandle Own(SwrContext* context)
    {
        SafeResamplerHandle owner = new();
        owner.SetHandle((nint)context);
        return owner;
    }

    protected override bool ReleaseHandle()
    {
        SwrContext* context = (SwrContext*)handle;
        unsafe
        {
            LibSwResample.swr_free(&context);
        }

        return true;
    }
}

internal sealed class SafeInputFormatHandle() : SafeHandleZeroOrMinusOneIsInvalid(ownsHandle: true)
{
    public AVFormatContext* Pointer => (AVFormatContext*)handle;

    /// <safety>The context is one the handle becomes the owner of.</safety>
    public static unsafe SafeInputFormatHandle Own(AVFormatContext* context)
    {
        SafeInputFormatHandle owner = new();
        owner.SetHandle((nint)context);
        return owner;
    }

    protected override bool ReleaseHandle()
    {
        AVFormatContext* context = (AVFormatContext*)handle;
        unsafe
        {
            LibAVFormat.avformat_close_input(&context);
        }

        return true;
    }
}

internal sealed class SafeOutputFormatHandle() : SafeHandleZeroOrMinusOneIsInvalid(ownsHandle: true)
{
    public AVFormatContext* Pointer => (AVFormatContext*)handle;

    /// <safety>The context is one the handle becomes the owner of.</safety>
    public static unsafe SafeOutputFormatHandle Own(AVFormatContext* context)
    {
        SafeOutputFormatHandle owner = new();
        owner.SetHandle((nint)context);
        return owner;
    }

    // The muxer opened the I/O context itself unless the format has no file or the caller supplied one
    // (AVFMT_FLAG_CUSTOM_IO, freed by its owner); closing it is ours.
    protected override bool ReleaseHandle()
    {
        AVFormatContext* context = (AVFormatContext*)handle;
        unsafe
        {
            if (
                (context->oformat->flags & LibAVFormat.AVFMT_NOFILE) == 0
                && (context->flags & LibAVFormat.AVFMT_FLAG_CUSTOM_IO) == 0
            )
            {
                _ = LibAVFormat.avio_closep(&context->pb);
            }

            LibAVFormat.avformat_free_context(context);
        }

        return true;
    }
}

internal sealed class SafeParserHandle() : SafeHandleZeroOrMinusOneIsInvalid(ownsHandle: true)
{
    public AVCodecParserContext* Pointer => (AVCodecParserContext*)handle;

    /// <safety>The parser is one the handle becomes the owner of.</safety>
    public static unsafe SafeParserHandle Own(AVCodecParserContext* parser)
    {
        SafeParserHandle owner = new();
        owner.SetHandle((nint)parser);
        return owner;
    }

    protected override bool ReleaseHandle()
    {
        unsafe
        {
            LibAVCodec.av_parser_close((AVCodecParserContext*)handle);
        }

        return true;
    }
}
