using System.Runtime.Versioning;
using FFmpeg.Interop.Native;

namespace FFmpeg.Interop.Tests;

/// <summary>The application renders into Direct3D 11 textures.</summary>
[SupportedOSPlatform("windows6.1")]
internal sealed class D3D11TextureFeed(HardwareDevice device, int height)
    : TextureFeed(device, height)
{
    protected override HardwareFramePool Producer { get; } =
        HardwareFramePool.Create(
            device,
            PixelFormat.D3D11,
            PixelFormat.Nv12,
            TestMedia.Width,
            TestMedia.Height,
            configure: static pool =>
            {
                // An application's textures: single textures it samples and renders to, not the encoder's pool.
                const uint ShaderResource = 0x8;
                const uint RenderTarget = 0x20;
                // SAFETY: a D3D11 pool's hwctx is this structure, and the pool is not initialised yet.
                unsafe
                {
                    ((AVD3D11VAFramesContext*)pool.Context->hwctx)->BindFlags =
                        ShaderResource | RenderTarget;
                }
            }
        );

    protected override void Wrap(Frame texture, Frame surface)
    {
        Assert.IsTrue(texture.TryGetD3D11Texture(out D3D11Texture rendered));
        // SAFETY: the texture belongs to the picture above, which is alive.
        unsafe
        {
            Pool.WrapD3D11Texture(rendered.Texture, rendered.ArraySlice, surface);
        }

        Assert.IsTrue(surface.TryGetD3D11Texture(out D3D11Texture wrapped));
        Assert.AreEqual(rendered.Texture, wrapped.Texture, "The texture was copied.");
    }
}
