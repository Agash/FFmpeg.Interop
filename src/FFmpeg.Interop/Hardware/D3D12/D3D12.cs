#pragma warning disable IDE0380 // The modifier makes the callers vouch for what they pass (see the safety notes); the rule only looks at the body.
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using FFmpeg.Interop.Native;
using FFmpeg.Interop.Native.Direct3D;
using Microsoft.Win32.SafeHandles;
using static FFmpeg.Interop.Native.LibAVUtil;

namespace FFmpeg.Interop;

// The D3D12 calls behind D3D12VAExtensions.
[SupportedOSPlatform("windows10.0.10240")]
internal static class D3D12
{
    // SAFETY: the objects are the ones the caller promises; an object created here has one reference, which
    // goes to the caller or to the frame that releases it.

    // FFmpeg's D3D12 uninit leaves the device alone; only the free callback it installs on devices it
    // creates releases it. A wrapped device gets this one instead.
    public static delegate* unmanaged[Cdecl]<AVHWDeviceContext*, void> ReleaseDevice =>
        &ReleaseDeviceCallback;

    // The device an object belongs to (not AddRef'd on return: the reference GetDevice takes is dropped).
    /// <safety>The value is a live ID3D12DeviceChild.</safety>
    public static unsafe nint GetDevice(nint deviceChild)
    {
        Guid iid = typeof(ID3D12Device).GUID;
        void* device;
        unsafe
        {
            Marshal.ThrowExceptionForHR(
                ((ID3D12DeviceChild*)deviceChild)->GetDevice(&iid, &device)
            );
            _ = Marshal.Release((nint)device);
        }

        return (nint)device;
    }

    // The D3D12 Video codec FFmpeg's encoder for a codec drives.
    public static D3D12_VIDEO_ENCODER_CODEC? EncoderCodec(CodecId codec) =>
        codec == CodecId.H264 ? D3D12_VIDEO_ENCODER_CODEC.D3D12_VIDEO_ENCODER_CODEC_H264
        : codec == CodecId.Hevc ? D3D12_VIDEO_ENCODER_CODEC.D3D12_VIDEO_ENCODER_CODEC_HEVC
        : codec == CodecId.Av1 ? D3D12_VIDEO_ENCODER_CODEC.D3D12_VIDEO_ENCODER_CODEC_AV1
        : null;

    // Whether the video device encodes the codec under some rate control mode, asked the way FFmpeg's
    // encoder asks when it opens: a driver without D3D12 encoding fails the questions instead of
    // answering no.
    /// <safety>The value is a live ID3D12VideoDevice.</safety>
    public static unsafe bool CanEncode(nint videoDevice, D3D12_VIDEO_ENCODER_CODEC codec)
    {
        if (videoDevice == 0)
        {
            return false;
        }

        Guid iid = typeof(ID3D12VideoDevice3).GUID;
        unsafe
        {
            if (Marshal.QueryInterface(videoDevice, in iid, out nint queried) < 0)
            {
                return false;
            }

            ID3D12VideoDevice* video = (ID3D12VideoDevice*)queried;
            try
            {
                D3D12_FEATURE_DATA_VIDEO_ENCODER_CODEC listed = new() { Codec = codec };
                if (
                    video->CheckFeatureSupport(
                        D3D12_FEATURE_VIDEO.D3D12_FEATURE_VIDEO_ENCODER_CODEC,
                        &listed,
                        (uint)sizeof(D3D12_FEATURE_DATA_VIDEO_ENCODER_CODEC)
                    ) < 0
                    || listed.IsSupported == 0
                )
                {
                    return false;
                }

                foreach (
                    D3D12_VIDEO_ENCODER_RATE_CONTROL_MODE mode in (ReadOnlySpan<D3D12_VIDEO_ENCODER_RATE_CONTROL_MODE>)
                        [
                            D3D12_VIDEO_ENCODER_RATE_CONTROL_MODE.D3D12_VIDEO_ENCODER_RATE_CONTROL_MODE_CQP,
                            D3D12_VIDEO_ENCODER_RATE_CONTROL_MODE.D3D12_VIDEO_ENCODER_RATE_CONTROL_MODE_CBR,
                            D3D12_VIDEO_ENCODER_RATE_CONTROL_MODE.D3D12_VIDEO_ENCODER_RATE_CONTROL_MODE_VBR,
                        ]
                )
                {
                    D3D12_FEATURE_DATA_VIDEO_ENCODER_RATE_CONTROL_MODE rateControl = new()
                    {
                        Codec = codec,
                        RateControlMode = mode,
                    };
                    if (
                        video->CheckFeatureSupport(
                            D3D12_FEATURE_VIDEO.D3D12_FEATURE_VIDEO_ENCODER_RATE_CONTROL_MODE,
                            &rateControl,
                            (uint)sizeof(D3D12_FEATURE_DATA_VIDEO_ENCODER_RATE_CONTROL_MODE)
                        ) >= 0
                        && rateControl.IsSupported != 0
                    )
                    {
                        return true;
                    }
                }

                return false;
            }
            finally
            {
                _ = Marshal.Release(queried);
            }
        }
    }

    /// <safety>The value is a live ID3D12Resource.</safety>
    public static unsafe D3D12_RESOURCE_DESC GetDescription(nint resource) =>
        unsafe(((ID3D12Resource*)resource)->GetDesc());

    // An AVD3D12VAFrame over the resource, the shape FFmpeg's own D3D12 pool gives its surfaces, owned by
    // the returned buffer. The frame gets a fence of its own: FFmpeg's encoder waits on the frame's fence
    // at its value before reading the resource, then signals the next value on that same fence, so the
    // producer's fence would have its timeline advanced by FFmpeg. The fence reaches 1 when the work
    // submitted to producerQueue so far completes, or at once without a queue.
    /// <safety>The device, the resource and the queue are live objects of one ID3D12Device.</safety>
    public static unsafe AVBufferRef* WrapResource(
        nint device,
        nint resource,
        nint producerQueue
    ) => unsafe(WrapResource(device, resource, producerQueue, readyFence: 0, readyValue: 0));

    // As above, ready once readyFence reaches readyValue instead: producerQueue is then a queue of the
    // pool's own that waits for the producer's fence on the GPU and signals the frame's fence, so the
    // producer's timeline is only read, never advanced.
    /// <safety>
    /// The device, the resource, and the queue and the fence where they are not zero, are live objects of one
    /// ID3D12Device.
    /// </safety>
    public static unsafe AVBufferRef* WrapResource(
        nint device,
        nint resource,
        nint producerQueue,
        nint readyFence,
        ulong readyValue
    )
    {
        AVD3D12VAFrame* frame = (AVD3D12VAFrame*)av_mallocz((nuint)sizeof(AVD3D12VAFrame));
        if (frame is null)
        {
            FFmpegError.ThrowOutOfMemory("av_mallocz");
        }

        unsafe
        {
            try
            {
                ID3D12Fence* fence = CreateFence(device);
                frame->sync_ctx.fence = fence;

                // Consumers wait for the fence with SetEventOnCompletion on this event, which the frame owns.
                using (AutoResetEvent completion = new(initialState: false))
                {
                    frame->sync_ctx.@event = (void*)completion.SafeWaitHandle.DangerousGetHandle();
                    completion.SafeWaitHandle.SetHandleAsInvalid();
                }

                frame->sync_ctx.fence_value = 1;
                if (readyFence != 0)
                {
                    Marshal.ThrowExceptionForHR(
                        ((ID3D12CommandQueue*)producerQueue)->Wait(
                            (ID3D12Fence*)readyFence,
                            readyValue
                        )
                    );
                    Marshal.ThrowExceptionForHR(
                        ((ID3D12CommandQueue*)producerQueue)->Signal(fence, 1)
                    );
                }
                else if (producerQueue != 0)
                {
                    Marshal.ThrowExceptionForHR(
                        ((ID3D12CommandQueue*)producerQueue)->Signal(fence, 1)
                    );
                }
                else
                {
                    Marshal.ThrowExceptionForHR(fence->Signal(1));
                }

                _ = Marshal.AddRef(resource);
                frame->texture = (void*)resource;
            }
            catch
            {
                Release(frame);
                throw;
            }

            AVBufferRef* buffer = av_buffer_create(
                (byte*)frame,
                (nuint)sizeof(AVD3D12VAFrame),
                &FreeFrame,
                null,
                0
            );
            if (buffer is null)
            {
                Release(frame);
                FFmpegError.ThrowOutOfMemory("av_buffer_create");
            }

            return buffer;
        }
    }

    // A command queue on a device. One that only waits and signals fences orders one queue's work after
    // another's without the CPU.
    /// <safety>The value is a live ID3D12Device.</safety>
    public static unsafe ID3D12CommandQueue* CreateQueue(nint device, D3D12_COMMAND_LIST_TYPE type)
    {
        D3D12_COMMAND_QUEUE_DESC description = new() { Type = type };
        Guid iid = typeof(ID3D12CommandQueue).GUID;
        void* queue;
        Marshal.ThrowExceptionForHR(
            unsafe(((ID3D12Device*)device)->CreateCommandQueue(&description, &iid, &queue))
        );
        return (ID3D12CommandQueue*)queue;
    }

    /// <safety>The value is a live ID3D12Device.</safety>
    public static unsafe ID3D12Fence* CreateFence(nint device)
    {
        Guid iid = typeof(ID3D12Fence).GUID;
        void* fence;
        Marshal.ThrowExceptionForHR(
            unsafe(((ID3D12Device*)device)->CreateFence(
                0,
                D3D12_FENCE_FLAGS.D3D12_FENCE_FLAG_NONE,
                &iid,
                &fence
            ))
        );
        return (ID3D12Fence*)fence;
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    private static void ReleaseDeviceCallback(AVHWDeviceContext* context)
    {
        unsafe
        {
            AVD3D12VADeviceContext* hwctx = (AVD3D12VADeviceContext*)context->hwctx;
            if (hwctx->device is not null)
            {
                _ = Marshal.Release((nint)hwctx->device);
                hwctx->device = null;
            }
        }
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    private static void FreeFrame(void* opaque, byte* data)
    {
        unsafe
        {
            Release((AVD3D12VAFrame*)data);
        }
    }

    /// <safety>The frame came from WrapResource, and nothing uses it any more.</safety>
    private static unsafe void Release(AVD3D12VAFrame* frame)
    {
        unsafe
        {
            if (frame->texture is not null)
            {
                _ = Marshal.Release((nint)frame->texture);
            }

            if (frame->sync_ctx.fence is not null)
            {
                _ = Marshal.Release((nint)frame->sync_ctx.fence);
            }

            if (frame->sync_ctx.@event is not null)
            {
                new SafeWaitHandle((nint)frame->sync_ctx.@event, ownsHandle: true).Dispose();
            }

            av_free(frame);
        }
    }
}
