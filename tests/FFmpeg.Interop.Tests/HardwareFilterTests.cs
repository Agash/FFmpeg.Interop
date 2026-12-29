namespace FFmpeg.Interop.Tests;

/// <summary>Filter graphs that work on the GPU: frames of a pool in and out, and uploads inside the graph.</summary>
[TestClass]
[TestCategory("Integration")]
public sealed class HardwareFilterTests
{
    private const int Width = 320;
    private const int Height = 240;

    private static string PlatformScaler =>
        Checks.Required(TestNatives.PlatformVideoApi.Name) switch
        {
            "d3d11va" => "scale_d3d11=160:120:nv12",
            "videotoolbox" => "scale_vt=160:120",
            { } api => $"scale_{api}=160:120",
        };

    [TestInitialize]
    public void RequireNatives() => TestNatives.Require();

    [TestMethod]
    [TestCategory("RequiresVulkan")]
    public void Vulkan_FramesOfAPool_StayOnTheGpu() =>
        ScalesHardwareFrames(HardwareDeviceType.Vulkan, "scale_vulkan=160:120");

    [TestMethod]
    [TestCategory("RequiresGpu")]
    public void PlatformApi_FramesOfAPool_StayOnTheGpu() =>
        ScalesHardwareFrames(TestNatives.PlatformVideoApi, PlatformScaler);

    [TestMethod]
    [TestCategory("RequiresVulkan")]
    public void Vulkan_GraphWithADevice_UploadsAndDownloads() =>
        UploadsInsideTheGraph(HardwareDeviceType.Vulkan, "scale_vulkan=160:120");

    [TestMethod]
    [TestCategory("RequiresGpu")]
    public void PlatformApi_GraphWithADevice_UploadsAndDownloads() =>
        UploadsInsideTheGraph(TestNatives.PlatformVideoApi, PlatformScaler);

    private static void ScalesHardwareFrames(HardwareDeviceType type, string scaler)
    {
        RequireFilter(scaler);
        using var device = HardwareDevice.Create(type);
        using var pool = HardwareFramePool.Create(
            device,
            device.SurfaceFormat,
            PixelFormat.Nv12,
            Width,
            Height
        );
        using Frame picture = Grey();
        using Frame surface = new();
        pool.Upload(picture, surface);
        surface.TimeBase = new(1, 30);
        surface.PresentationTimestamp = 3;

        using var graph = FilterGraph.Video(scaler, [VideoFilterInput.Of(surface, pool)]);
        using Frame scaled = new();
        graph.Send(surface);
        graph.SendEndOfStream();
        Assert.AreEqual(CodecStatus.Available, graph.Receive(scaled));

        Assert.IsTrue(scaled.IsHardwareFrame, "the picture stays in a surface");
        Assert.AreEqual(3, scaled.PresentationTimestamp);
        using Frame downloaded = new();
        scaled.TransferTo(downloaded);
        AssertGrey(downloaded);
    }

    private static void UploadsInsideTheGraph(HardwareDeviceType type, string scaler)
    {
        RequireFilter(scaler);
        using var device = HardwareDevice.Create(type);
        using Frame picture = Grey();
        picture.TimeBase = new(1, 30);

        using var graph = FilterGraph.Video(
            $"hwupload,{scaler},hwdownload,format=nv12",
            [VideoFilterInput.Of(picture)],
            options: new FilterGraphOptions { HardwareDevice = device }
        );
        using Frame scaled = new();
        graph.Send(picture);
        graph.SendEndOfStream();
        Assert.AreEqual(CodecStatus.Available, graph.Receive(scaled));

        AssertGrey(scaled);
    }

    private static void RequireFilter(string scaler)
    {
        if (!FilterGraph.IsAvailable(scaler.Split('=')[0]))
        {
            Assert.Inconclusive($"This FFmpeg build has no {scaler} filter.");
        }
    }

    private static Frame Grey()
    {
        Frame frame = new();
        frame.AllocateVideo(Width, Height, PixelFormat.Nv12);
        for (int plane = 0; plane < 2; plane++)
        {
            ImagePlane rows = frame.GetWritablePlane(plane);
            for (int row = 0; row < Height >> plane; row++)
            {
                rows.GetRow(row).Fill(plane == 0 ? (byte)120 : (byte)128);
            }
        }

        return frame;
    }

    private static void AssertGrey(Frame frame)
    {
        Assert.AreEqual(Width / 2, frame.Width);
        Assert.AreEqual(Height / 2, frame.Height);
        ReadOnlySpan<byte> row = frame.GetPlane(0).GetRow(Height / 4)[..(Width / 2)];
        foreach (byte sample in row)
        {
            Assert.AreEqual(120, sample, 1, "a flat picture stays flat when scaled");
        }
    }
}
