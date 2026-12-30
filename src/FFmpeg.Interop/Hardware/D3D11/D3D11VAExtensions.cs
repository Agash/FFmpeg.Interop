#pragma warning disable IDE0380 // The modifier makes the callers vouch for what they pass (see the safety notes); the rule only looks at the body.
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using FFmpeg.Interop.Native;
using FFmpeg.Interop.Native.Direct3D;

namespace FFmpeg.Interop;

/// <summary>
/// Direct3D 11 interop for <see cref="HardwareDeviceType.D3D11VA"/> devices, their pools and frames
/// (FFmpeg's <c>hwcontext_d3d11va.h</c>).
/// </summary>
[SupportedOSPlatform("windows6.1")]
public static class D3D11VAExtensions
{
    // SAFETY: the objects are the ones the caller promises, a pool or device of this library keeps its context,
    // and each reference taken is released by the buffer that holds it.
    extension(HardwareDevice)
    {
        /// <summary>
        /// Wraps a Direct3D 11 device the application already uses, so frames it renders or captures can
        /// be encoded without leaving the GPU. The device should have multithread protection enabled
        /// (<c>ID3D10Multithread::SetMultithreadProtected</c>) if the application uses it concurrently.
        /// </summary>
        /// <param name="device">The <c>ID3D11Device*</c>. It is AddRef'd; FFmpeg releases it when the device is freed.</param>
        /// <returns>The device.</returns>
        /// <safety>The value is a live ID3D11Device.</safety>
        public static unsafe HardwareDevice FromD3D11Device(nint device)
        {
            if (device == 0)
            {
                throw new ArgumentNullException(nameof(device));
            }

            HardwareDevice created = HardwareDevice.Allocate(HardwareDeviceType.D3D11VA);
            try
            {
                // FFmpeg's D3D11 uninit releases the device, also after a failed init.
                unsafe
                {
                    _ = Marshal.AddRef(device);
                    ((AVD3D11VADeviceContext*)created.Context->hwctx)->device = (void*)device;
                }

                created.Initialize();
                return created;
            }
            catch
            {
                created.Dispose();
                throw;
            }
        }

        /// <summary>
        /// Wraps the Direct3D 11 device a texture belongs to, for a caller that holds textures but not
        /// their device: a frame from a capture API or a shared-texture protocol.
        /// </summary>
        /// <param name="texture">The <c>ID3D11Texture2D*</c> or any other <c>ID3D11DeviceChild*</c>.</param>
        /// <returns>The device.</returns>
        /// <safety>The value is a live ID3D11Texture2D.</safety>
        public static unsafe HardwareDevice FromD3D11Texture(nint texture) =>
            unsafe(texture == 0
                ? throw new ArgumentNullException(nameof(texture))
                : HardwareDevice.FromD3D11Device(D3D11.GetDevice(texture)));
    }

    extension(HardwareDevice device)
    {
        /// <summary>The Direct3D 11 objects behind a <see cref="HardwareDeviceType.D3D11VA"/> device.</summary>
        /// <param name="objects">The COM pointers, not AddRef'd: valid while the device is open.</param>
        /// <returns>Whether the device is a D3D11VA device.</returns>
        public bool TryGetD3D11(out D3D11Device objects)
        {
            if (device.Type != HardwareDeviceType.D3D11VA)
            {
                objects = default;
                return false;
            }

            unsafe
            {
                AVD3D11VADeviceContext* context = (AVD3D11VADeviceContext*)device.Context->hwctx;
                objects = new(
                    (nint)context->device,
                    (nint)context->device_context,
                    (nint)context->video_device,
                    (nint)context->video_context
                );
            }

            return true;
        }
    }

    extension(HardwareFramePool pool)
    {
        /// <summary>
        /// Makes an application's Direct3D 11 texture a frame of this pool without a copy, for the encoders
        /// that read any texture on their device (NVENC and AMF register what they are given). The frame
        /// holds a reference to the texture until the encoder has let go of it.
        /// </summary>
        /// <param name="texture">
        /// The <c>ID3D11Texture2D*</c>: on this pool's device, in the pool's DXGI format, and exactly the
        /// pool's size, since an encoder reads the whole texture. A larger one is copied with
        /// <see cref="CopyFromD3D11Texture(HardwareFramePool, nint, int, Frame)"/>.
        /// </param>
        /// <param name="subresource">The array slice the picture is in; zero for a single texture.</param>
        /// <param name="destination">
        /// The frame to receive the texture; its previous content is released. The texture must not be
        /// written again until the encoder has emitted the frame's packet.
        /// </param>
        /// <safety>The value is a live ID3D11Texture2D.</safety>
        public unsafe void WrapD3D11Texture(nint texture, int subresource, Frame destination)
        {
            D3D11_TEXTURE2D_DESC source =
                unsafe(CheckD3D11Texture(
                pool,
                texture,
                subresource,
                destination
            ));
            if (source.Width != (uint)pool.Width || source.Height != (uint)pool.Height)
            {
                throw new ArgumentException(
                    $"The texture is {source.Width}x{source.Height}; a wrapped texture is exactly the pool's {pool.Width}x{pool.Height}.",
                    nameof(texture)
                );
            }

            if (DxgiFormat(pool.SoftwareFormat) is not { } expected || source.Format != expected)
            {
                throw new ArgumentException(
                    $"The texture is in DXGI format {source.Format}; the pool holds {pool.SoftwareFormat}.",
                    nameof(texture)
                );
            }

            unsafe
            {
                _ = Marshal.AddRef(texture);
                AVBufferRef* buffer = LibAVUtil.av_buffer_create(
                    (byte*)texture,
                    0,
                    D3D11.TextureRelease,
                    null,
                    0
                );
                if (buffer is null)
                {
                    _ = Marshal.Release(texture);
                    FFmpegError.ThrowOutOfMemory("av_buffer_create");
                }

                // data[0] is the texture, data[1] the array slice, as FFmpeg's own D3D11 surfaces are.
                pool.Adopt(destination, buffer, 0, (void*)texture);
            }

            destination.Native.data[1] = (byte*)(nint)subresource;
        }

        /// <summary>
        /// Copies a Direct3D 11 texture into a surface from this pool on the GPU, the zero-readback way to
        /// hand an encoder a texture the application rendered or captured (a Windows Graphics Capture
        /// frame): encoders only take surfaces from their own pool.
        /// </summary>
        /// <param name="texture">
        /// The <c>ID3D11Texture2D*</c>. It must be on this pool's device (create the pool's device with
        /// <see cref="FromD3D11Device"/> from the application's), in the pool's DXGI format, and at least
        /// the pool's size; the top-left pool-sized region is copied.
        /// </param>
        /// <param name="subresource">The source subresource: the array slice, for a texture array.</param>
        /// <param name="destination">The frame to receive the surface; its previous content is released.</param>
        /// <safety>The value is a live ID3D11Texture2D.</safety>
        public unsafe void CopyFromD3D11Texture(nint texture, int subresource, Frame destination)
        {
            unsafe
            {
                pool.CopyFromD3D11Texture(texture, subresource, destination, default);
            }
        }

        /// <summary>
        /// Copies a Direct3D 11 texture another queue writes into a surface from this pool, ordered on the
        /// GPU on both sides: the device's context waits for the producer's fence before the copy and
        /// signals the consumer's fence after it, so the producer reuses the texture only once it is read,
        /// and no one waits on the CPU. The way to take a texture another API rendered into, shared with
        /// fences (a Direct3D 12 queue's work, opened on this device with <c>OpenSharedResource1</c> and
        /// <c>OpenSharedFence</c>), as OBS takes its Direct3D 11 textures into NVENC.
        /// </summary>
        /// <param name="texture">The <c>ID3D11Texture2D*</c>, on this pool's device, as for the copy above.</param>
        /// <param name="subresource">The source subresource.</param>
        /// <param name="destination">The frame to receive the surface; its previous content is released.</param>
        /// <param name="sync">The fences to wait for and to signal; either may be zero.</param>
        /// <safety>The texture is a live ID3D11Texture2D, and the fence a live ID3D11Fence.</safety>
        public unsafe void CopyFromD3D11Texture(
            nint texture,
            int subresource,
            Frame destination,
            D3D11FenceSync sync
        )
        {
            _ = unsafe(CheckD3D11Texture(pool, texture, subresource, destination));
            unsafe
            {
                AVD3D11VADeviceContext* device = (AVD3D11VADeviceContext*)
                    pool.Context->device_ctx->hwctx;
                pool.RentTo(destination);
                if (!destination.TryGetD3D11Texture(out D3D11Texture surface))
                {
                    throw new InvalidOperationException(
                        "The pool did not produce a D3D11 surface."
                    );
                }

                D3D11_TEXTURE2D_DESC source = D3D11.GetDescription(texture);
                D3D11_TEXTURE2D_DESC target = D3D11.GetDescription(surface.Texture);
                if (
                    source.Format != target.Format
                    || source.Width < (uint)pool.Width
                    || source.Height < (uint)pool.Height
                )
                {
                    throw new ArgumentException(
                        $"The texture is {source.Width}x{source.Height} in DXGI format {source.Format}; the pool needs at least {pool.Width}x{pool.Height} in format {target.Format}.",
                        nameof(texture)
                    );
                }

                // The device's immediate context is shared with FFmpeg's encoders and transfers, which take
                // this lock around it.
                device->@lock(device->lock_ctx);
                try
                {
                    if (sync.Wait != 0)
                    {
                        D3D11.Wait((nint)device->device_context, sync.Wait, sync.WaitValue);
                    }

                    D3D11.CopySubresourceRegion(
                        (nint)device->device_context,
                        surface.Texture,
                        (uint)surface.ArraySlice,
                        texture,
                        (uint)subresource,
                        (uint)pool.Width,
                        (uint)pool.Height
                    );
                    if (sync.Signal != 0)
                    {
                        D3D11.Signal((nint)device->device_context, sync.Signal, sync.SignalValue);
                    }
                }
                finally
                {
                    device->unlock(device->lock_ctx);
                }
            }
        }
    }

    // What a texture handed to a pool is checked for: a texture on the pool's device, for a D3D11 pool.
    /// <safety>The value is a live ID3D11Texture2D.</safety>
    private static unsafe D3D11_TEXTURE2D_DESC CheckD3D11Texture(
        HardwareFramePool pool,
        nint texture,
        int subresource,
        Frame destination
    )
    {
        if (texture == 0)
        {
            throw new ArgumentNullException(nameof(texture));
        }

        ArgumentOutOfRangeException.ThrowIfNegative(subresource);
        ArgumentNullException.ThrowIfNull(destination);
        if (pool.Format != PixelFormat.D3D11)
        {
            throw new InvalidOperationException(
                $"The pool holds {pool.Format} surfaces; a D3D11 texture needs a D3D11 pool."
            );
        }

        unsafe
        {
            AVD3D11VADeviceContext* device = (AVD3D11VADeviceContext*)
                pool.Context->device_ctx->hwctx;
            if (D3D11.GetDevice(texture) != (nint)device->device)
            {
                throw new ArgumentException(
                    "The texture belongs to another D3D11 device; open the pool's device from the application's device.",
                    nameof(texture)
                );
            }
        }

        return unsafe(D3D11.GetDescription(texture));
    }

    // The DXGI format FFmpeg's D3D11 pools allocate a software format in.
    private static DXGI_FORMAT? DxgiFormat(PixelFormat format) =>
        format == PixelFormat.Nv12 ? DXGI_FORMAT.DXGI_FORMAT_NV12
        : format == PixelFormat.P010 ? DXGI_FORMAT.DXGI_FORMAT_P010
        : format == PixelFormat.Bgra ? DXGI_FORMAT.DXGI_FORMAT_B8G8R8A8_UNORM
        : format == PixelFormat.Rgba ? DXGI_FORMAT.DXGI_FORMAT_R8G8B8A8_UNORM
        : null;

    extension(Frame frame)
    {
        /// <summary>The Direct3D 11 texture behind a <see cref="PixelFormat.D3D11"/> frame.</summary>
        /// <param name="texture">The surface.</param>
        /// <returns>Whether the frame is a D3D11 frame.</returns>
        public bool TryGetD3D11Texture(out D3D11Texture texture)
        {
            AVFrame* native = frame.NativePointer;
            unsafe
            {
                if (frame.PixelFormat != PixelFormat.D3D11 || native->data[0] is null)
                {
                    texture = default;
                    return false;
                }

                // data[0] is the ID3D11Texture2D (usually a texture array), data[1] the slice index.
                texture = new((nint)native->data[0], (int)(nint)native->data[1]);
            }

            return true;
        }
    }
}

/// <summary>The Direct3D 11 objects of a D3D11VA device.</summary>
/// <param name="Device">The <c>ID3D11Device*</c>.</param>
/// <param name="DeviceContext">The <c>ID3D11DeviceContext*</c>.</param>
/// <param name="VideoDevice">The <c>ID3D11VideoDevice*</c>.</param>
/// <param name="VideoContext">The <c>ID3D11VideoContext*</c>.</param>
public readonly record struct D3D11Device(
    nint Device,
    nint DeviceContext,
    nint VideoDevice,
    nint VideoContext
);

/// <summary>A Direct3D 11 texture holding a decoded or to-be-encoded picture.</summary>
/// <param name="Texture">The <c>ID3D11Texture2D*</c>, not AddRef'd: valid while the frame holds it.</param>
/// <param name="ArraySlice">The slice of the texture array the picture is in.</param>
public readonly record struct D3D11Texture(nint Texture, int ArraySlice);

/// <summary>
/// The fences a copy of a shared Direct3D 11 texture is ordered by on the GPU: the producer's, waited for
/// before the copy, and the consumer's, signalled after it so the producer knows when the texture is free.
/// </summary>
/// <param name="Wait">The producer's <c>ID3D11Fence*</c> on the copying device; zero for none.</param>
/// <param name="WaitValue">The value it reaches once the texture is written.</param>
/// <param name="Signal">The <c>ID3D11Fence*</c> to signal once the copy has read the texture; zero for none.</param>
/// <param name="SignalValue">The value to signal.</param>
public readonly record struct D3D11FenceSync(
    nint Wait,
    ulong WaitValue,
    nint Signal = 0,
    ulong SignalValue = 0
);
