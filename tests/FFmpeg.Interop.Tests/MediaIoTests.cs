using System.Globalization;
using System.Text.Json;

namespace FFmpeg.Interop.Tests;

[TestClass]
[TestCategory("Integration")]
public sealed class MediaIoTests(TestContext context)
{
    [TestMethod]
    public async Task MediaReader_DescribesStreamsAsFFprobeDoes()
    {
        TestNatives.Require();
        string path = await TestMedia.ClipAsync("h264", context.CancellationToken);
        JsonElement probed = await FFmpegCli.FFprobeAsync(
            context.CancellationToken,
            "-show_streams",
            "-show_format",
            path
        );
        JsonElement stream = probed.GetProperty("streams")[0];

        using var reader = MediaReader.Open(path, cancellationToken: context.CancellationToken);
        MediaStream video = reader.Streams.Single();

        Assert.AreEqual(0, video.Index);
        Assert.AreEqual(MediaType.Video, video.MediaType);
        Assert.AreEqual(stream.GetProperty("codec_name").GetString(), video.CodecId.Name);
        Assert.AreEqual(stream.GetProperty("width").GetInt32(), video.Width);
        Assert.AreEqual(stream.GetProperty("height").GetInt32(), video.Height);
        Assert.AreEqual(stream.GetProperty("time_base").GetString(), video.TimeBase.ToString());
        Assert.AreEqual(
            stream.GetProperty("avg_frame_rate").GetString(),
            video.FrameRate.ToString()
        );
        Assert.AreEqual(0, video.SampleRate);
        Assert.IsNull(reader.FindBestStream(MediaType.Audio));
        double duration = double.Parse(
            Checks.Required(probed.GetProperty("format").GetProperty("duration").GetString()),
            System.Globalization.CultureInfo.InvariantCulture
        );
        Assert.AreEqual(duration, Checks.Required(reader.Duration).TotalSeconds, 0.001);
    }

    [TestMethod]
    public async Task MediaReader_ReadsEveryPacketFFprobeCounts()
    {
        TestNatives.Require();
        string path = await TestMedia.ClipAsync("av1", context.CancellationToken);
        JsonElement probed = (
            await FFmpegCli.FFprobeAsync(
                context.CancellationToken,
                "-count_packets",
                "-show_entries",
                "stream=nb_read_packets",
                path
            )
        ).GetProperty("streams")[0];

        using var reader = MediaReader.Open(path, cancellationToken: context.CancellationToken);
        using Packet packet = new();
        int packets = 0;
        int keyFrames = 0;
        while (reader.TryReadPacket(packet, context.CancellationToken))
        {
            Assert.AreEqual(reader.Streams[0].TimeBase, packet.TimeBase);
            Assert.IsNotNull(packet.PresentationTimestamp);
            packets++;
            keyFrames += packet.IsKeyFrame ? 1 : 0;
        }

        Assert.AreEqual(
            probed.GetProperty("nb_read_packets").GetString(),
            string.Create(CultureInfo.InvariantCulture, $"{packets}")
        );
        Assert.IsGreaterThanOrEqualTo(1, keyFrames);
        Assert.IsFalse(reader.TryReadPacket(packet, context.CancellationToken));
    }

    [TestMethod]
    public void MediaReader_Failures_AreReported()
    {
        TestNatives.Require();

        FFmpegException missing = Assert.ThrowsExactly<FFmpegException>(() =>
            MediaReader.Open(
                Path.Combine(Path.GetTempPath(), "no-such-file.mkv"),
                cancellationToken: context.CancellationToken
            )
        );
        Assert.AreEqual("avformat_open_input", missing.Operation);
        // ! The missing argument is what the test is about.
        _ = Assert.ThrowsExactly<ArgumentNullException>(() =>
            MediaReader.Open(null!, cancellationToken: context.CancellationToken)
        );
    }

    [TestMethod]
    public async Task MediaReader_UnknownOption_Throws()
    {
        TestNatives.Require();
        string path = await TestMedia.ClipAsync("h264", context.CancellationToken);

        ArgumentException error = Assert.ThrowsExactly<ArgumentException>(() =>
            MediaReader.Open(
                path,
                new Dictionary<string, string> { ["no_such_option"] = "1" },
                cancellationToken: context.CancellationToken
            )
        );

        Assert.Contains("no_such_option", error.Message);
    }

    [TestMethod]
    public void MediaWriter_MisuseOrder_Throws()
    {
        TestNatives.Require();
        using Scratch scratch = new();
        using var writer = MediaWriter.Create(scratch["out.mkv"]);
        using Packet packet = new();
        using var encoder = Encoder.Create(
            Codec.FindEncoder("rawvideo"),
            new VideoEncoderOptions
            {
                Width = 16,
                Height = 16,
                PixelFormat = PixelFormat.Yuv420P,
                TimeBase = new(1, 25),
            }
        );

        _ = Assert.ThrowsExactly<InvalidOperationException>(() =>
            writer.Write(packet, 0, context.CancellationToken)
        );
        _ = Assert.ThrowsExactly<InvalidOperationException>(() =>
            writer.Complete(context.CancellationToken)
        );
        int stream = writer.AddStream(encoder);
        writer.WriteHeader(cancellationToken: context.CancellationToken);
        _ = Assert.ThrowsExactly<InvalidOperationException>(() => writer.AddStream(encoder));
        _ = Assert.ThrowsExactly<ArgumentOutOfRangeException>(() =>
            writer.Write(packet, stream + 1, context.CancellationToken)
        );
        using var other = MediaWriter.Create(scratch["other.mkv"]);
        _ = other.AddStream(encoder);
        _ = Assert.ThrowsExactly<ArgumentException>(() =>
            other.WriteHeader(
                new Dictionary<string, string> { ["no_such_option"] = "1" },
                context.CancellationToken
            )
        );
        _ = Assert.ThrowsExactly<FFmpegException>(() =>
            MediaWriter.Create(scratch["out.unknown-extension"])
        );
        using var empty = MediaWriter.Create(scratch["empty.mkv"]);
        _ = Assert.ThrowsExactly<FFmpegException>(() =>
            empty.WriteHeader(cancellationToken: context.CancellationToken)
        );
    }
}
