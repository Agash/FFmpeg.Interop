namespace FFmpeg.Interop.Tests;

/// <summary>
/// Stands in for the application's renderer: each picture is in a texture of its own on the encoder's device, which
/// stays alive, unwritten, until the encoder is done with it.
/// </summary>
internal abstract class TextureFeed(HardwareDevice device, int height) : PoolFeed(device, height)
{
    private readonly List<Frame> _produced = [];
    private readonly Frame _surface = new();

    /// <summary>Gets the pool of the application's own textures.</summary>
    protected abstract HardwareFramePool Producer { get; }

    public sealed override Frame Feed(Frame picture)
    {
        Frame texture = new();
        _produced.Add(texture);
        Producer.Upload(picture, texture);
        Wrap(texture, _surface);
        return _surface;
    }

    /// <summary>Puts the produced texture into a frame of the encoder's pool, without a copy.</summary>
    protected abstract void Wrap(Frame texture, Frame surface);

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            _surface.Dispose();
            foreach (Frame texture in _produced)
            {
                texture.Dispose();
            }

            Producer.Dispose();
        }

        base.Dispose(disposing);
    }
}
