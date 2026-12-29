namespace FFmpeg.Interop.Tests;

/// <summary>Hands the encoder the pictures as they are.</summary>
internal sealed class SystemMemoryFeed : EncoderFeed
{
    public override HardwareFramePool? Pool => null;

    public override Frame Feed(Frame picture) => picture;
}
