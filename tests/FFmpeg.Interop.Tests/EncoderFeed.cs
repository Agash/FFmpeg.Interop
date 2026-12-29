namespace FFmpeg.Interop.Tests;

/// <summary>
/// Gets an encode test's pictures into the encoder the way one kind of application does, and keeps what the encoder
/// still reads until it is drained.
/// </summary>
internal abstract class EncoderFeed : IDisposable
{
    /// <summary>Gets the pool the encoder is opened on, or null when it takes system memory.</summary>
    public abstract HardwareFramePool? Pool { get; }

    public static EncoderFeed Create(EncoderInput input, HardwareDevice device, int height) =>
        input switch
        {
            EncoderInput.SystemMemory => new SystemMemoryFeed(),
            EncoderInput.Surfaces => new UploadFeed(device, height),
            EncoderInput.WrappedD3D11Textures when OperatingSystem.IsWindowsVersionAtLeast(6, 1) =>
                new D3D11TextureFeed(device, height),
            EncoderInput.WrappedD3D12Textures
                when OperatingSystem.IsWindowsVersionAtLeast(10, 0, 10240) => new D3D12TextureFeed(
                device,
                height
            ),
            EncoderInput.ImportedDmaBufs when OperatingSystem.IsLinux() => new DmaBufFeed(
                device,
                height
            ),
            _ => throw new PlatformNotSupportedException($"No {input} on this operating system."),
        };

    /// <summary>The frame to encode for a picture in system memory; valid until the next call.</summary>
    public abstract Frame Feed(Frame picture);

    /// <summary>The encoder has read everything it was given and is closed.</summary>
    public virtual void Drained() { }

    public void Dispose()
    {
        Dispose(disposing: true);
        GC.SuppressFinalize(this);
    }

    protected virtual void Dispose(bool disposing) { }
}
