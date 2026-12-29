namespace FFmpeg.Interop.Tests;

/// <summary>Uploads each picture into a surface of the encoder's pool.</summary>
internal sealed class UploadFeed(HardwareDevice device, int height) : PoolFeed(device, height)
{
    private readonly Frame _surface = new();

    public override Frame Feed(Frame picture)
    {
        Pool.Upload(picture, _surface);
        return _surface;
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            _surface.Dispose();
        }

        base.Dispose(disposing);
    }
}
