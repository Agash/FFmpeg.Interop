namespace FFmpeg.Interop.Tests;

/// <summary>A scratch directory for one test's media files, removed when the test ends.</summary>
internal sealed class Scratch : IDisposable
{
    private readonly DirectoryInfo _directory = Directory.CreateTempSubdirectory("ffmpeg-interop-");

    public string this[string name] => Path.Combine(_directory.FullName, name);

    public void Dispose() => _directory.Delete(recursive: true);
}
