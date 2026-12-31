using System.Runtime.InteropServices;
using FFmpeg.Interop.Native;

namespace FFmpeg.Interop.Tests;

/// <summary>
/// Points the bindings at the FFmpeg 9 build that <c>eng/FetchFFmpeg.cs</c> puts in
/// <c>native/&lt;rid&gt;</c>, and locates the ffmpeg and ffprobe tools that came with it.
/// </summary>
[TestClass]
public static class TestNatives
{
    /// <summary>Gets the <c>native/&lt;rid&gt;</c> directory, or null when nothing was fetched.</summary>
    public static string? Root { get; private set; }

    /// <summary>Gets where the shared libraries are: <c>bin</c> on Windows, <c>lib</c> elsewhere.</summary>
    public static string LibraryDirectory =>
        Path.Combine(RequireRoot(), OperatingSystem.IsWindows() ? "bin" : "lib");

    /// <summary>Gets the ffmpeg command-line tool from the same build.</summary>
    public static string FFmpegTool => Tool("ffmpeg");

    /// <summary>Gets the ffprobe command-line tool from the same build.</summary>
    public static string FFprobeTool => Tool("ffprobe");

    /// <summary>
    /// Gets the video API the FFmpeg build has for its platform: D3D11VA on Windows,
    /// VideoToolbox on macOS, VA-API on Linux x64 and Vulkan on Linux arm64.
    /// </summary>
    public static HardwareDeviceType PlatformVideoApi
    {
        get
        {
            if (OperatingSystem.IsWindows())
            {
                return HardwareDeviceType.D3D11VA;
            }

            if (OperatingSystem.IsMacOS())
            {
                return HardwareDeviceType.VideoToolbox;
            }

            return RuntimeInformation.OSArchitecture == Architecture.Arm64
                ? HardwareDeviceType.Vulkan
                : HardwareDeviceType.Vaapi;
        }
    }

    [AssemblyInitialize]
    public static void Initialize(TestContext context)
    {
        _ = context;
        for (DirectoryInfo? dir = new(AppContext.BaseDirectory); dir is not null; dir = dir.Parent)
        {
            string candidate = Path.Combine(
                dir.FullName,
                "native",
                RuntimeInformation.RuntimeIdentifier
            );
            if (Directory.Exists(candidate))
            {
                Root = candidate;
                FFmpegLibraries.SearchDirectory = LibraryDirectory;
                LibAVUtil.av_log_set_level(LibAVUtil.AV_LOG_ERROR);
                return;
            }
        }
    }

    /// <summary>
    /// Fails a test that needs a decoder the FFmpeg build lacks: the repository's builds carry every decoder
    /// the tests name.
    /// </summary>
    public static void RequireDecoder(string name)
    {
        if (Codec.TryFindDecoder(name, out _))
        {
            return;
        }

        Assert.Fail($"This FFmpeg build has no {name} decoder.");
    }

    /// <summary>Fails the calling test with a clear reason when no FFmpeg build was fetched.</summary>
    public static void Require() => _ = RequireRoot();

    private static string RequireRoot()
    {
        if (Root is null)
        {
            Assert.Fail(
                $"No FFmpeg build under native/{RuntimeInformation.RuntimeIdentifier}. Run dotnet run eng/FetchFFmpeg.cs first."
            );
        }

        return Root;
    }

    private static string Tool(string name) =>
        Path.Combine(RequireRoot(), "bin", OperatingSystem.IsWindows() ? name + ".exe" : name);
}
