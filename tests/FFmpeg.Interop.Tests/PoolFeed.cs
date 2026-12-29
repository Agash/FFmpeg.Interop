namespace FFmpeg.Interop.Tests;

/// <summary>Feeds surfaces of a pool the encoder is opened on.</summary>
internal abstract class PoolFeed(HardwareDevice device, int height) : EncoderFeed
{
    public sealed override HardwareFramePool Pool { get; } =
        HardwareFramePool.Create(
            device,
            device.SurfaceFormat,
            PixelFormat.Nv12,
            TestMedia.Width,
            height
        );

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            Pool.Dispose();
        }

        base.Dispose(disposing);
    }
}
