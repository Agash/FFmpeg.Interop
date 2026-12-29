using System.Runtime.Versioning;

namespace FFmpeg.Interop.Tests;

/// <summary>The application renders into Direct3D 12 textures.</summary>
[SupportedOSPlatform("windows10.0.10240")]
internal sealed class D3D12TextureFeed(HardwareDevice device, int height)
    : TextureFeed(device, height)
{
    protected override HardwareFramePool Producer { get; } =
        HardwareFramePool.Create(
            device,
            PixelFormat.D3D12,
            PixelFormat.Nv12,
            TestMedia.Width,
            TestMedia.Height
        );

    protected override void Wrap(Frame texture, Frame surface)
    {
        Assert.IsTrue(texture.TryGetD3D12Texture(out D3D12Texture rendered));
        // SAFETY: the resource belongs to the picture above, which is alive.
        unsafe
        {
            Pool.WrapD3D12Texture(rendered.Resource, 0, surface);
        }

        Assert.IsTrue(surface.TryGetD3D12Texture(out D3D12Texture wrapped));
        Assert.AreEqual(rendered.Resource, wrapped.Resource, "The texture was copied.");
    }
}
