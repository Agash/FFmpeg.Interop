using System.Globalization;
using System.Text.Json;

namespace FFmpeg.Interop.Tests;

/// <summary>
/// What a reader says about streams beyond their codec, and what a writer puts there: start times, programs,
/// rotation, HDR and chapters, each against ffprobe or a file ffmpeg wrote.
/// </summary>
[TestClass]
[TestCategory("Integration")]
public sealed class MediaDescriptionTests(TestContext context) : IDisposable
{
    private readonly Scratch _scratch = new();

    [TestInitialize]
    public void RequireNatives() => TestNatives.Require();

    public void Dispose() => _scratch.Dispose();

    [TestMethod]
    public async Task Streams_SayWhatFFprobeSays()
    {
        string path = await TransportStreamAsync();
        JsonElement probe = await FFmpegCli.FFprobeAsync(
            context.CancellationToken,
            "-show_streams",
            "-show_programs",
            "-show_format",
            path
        );
        using var reader = MediaReader.Open(path, cancellationToken: context.CancellationToken);
        MediaStream video = Checks.Required(reader.FindBestStream(MediaType.Video));
        MediaStream audio = Checks.Required(reader.FindBestStream(MediaType.Audio));
        JsonElement format = probe.GetProperty("format");
        JsonElement expected = probe.GetProperty("streams")[audio.Index];

        Assert.AreEqual(format.GetProperty("format_name").GetString(), reader.FormatName);
        Assert.AreEqual(Seconds(format, "start_time"), Of(reader.StartTime), 0.001);
        Assert.AreEqual(format.GetProperty("bit_rate").GetString(), Text(reader.BitRate));
        Assert.AreEqual(PixelFormat.Yuv420P, video.PixelFormat);
        Assert.AreEqual(new Rational(1, 1), video.SampleAspectRatio);
        Assert.AreEqual(0, video.Rotation);
        Assert.IsNull(video.MasteringDisplay);
        Assert.IsNull(video.ContentLight);
        Assert.AreEqual(expected.GetProperty("sample_fmt").GetString(), audio.SampleFormat.Name);
        Assert.AreEqual(expected.GetProperty("bit_rate").GetString(), Text(audio.BitRate));
        Assert.AreEqual(ChannelLayout.Mono, audio.ChannelLayout);
        Assert.AreEqual(Seconds(expected, "start_time"), Of(audio.StartTime), 0.001);
        Assert.AreEqual(Seconds(expected, "duration"), Of(audio.Duration), 0.001);

        MediaProgram program = reader.Programs.Single();
        Assert.HasCount(2, program.Streams);
        Assert.AreEqual("Test service", program.Metadata["service_name"]);
        Assert.AreSame(video, program.Streams[video.Index]);

        static double Seconds(JsonElement element, string name) =>
            double.Parse(
                Checks.Required(element.GetProperty(name).GetString()),
                CultureInfo.InvariantCulture
            );
        static double Of(TimeSpan? time) => Checks.Required(time).TotalSeconds;
        static string Text(long value) => value.ToString(CultureInfo.InvariantCulture);
    }

    [TestMethod]
    public async Task Seek_InputThatStartsLate_CountsFromItsStart()
    {
        // MPEG-TS starts well above zero, so a position taken as a timestamp would land at the first picture.
        // It has no index of its keyframes: a seek lands at the position.
        string path = await TransportStreamAsync();
        using var reader = MediaReader.Open(path, cancellationToken: context.CancellationToken);
        MediaStream video = Checks.Required(reader.FindBestStream(MediaType.Video));
        TimeSpan start = Checks.Required(reader.StartTime);
        Assert.IsGreaterThan(TimeSpan.FromSeconds(1), start);

        reader.Seek(TimeSpan.FromSeconds(1.2), video, context.CancellationToken);

        using Packet packet = new();
        do
        {
            Assert.IsTrue(reader.TryReadPacket(packet, context.CancellationToken));
        } while (packet.StreamIndex != video.Index);

        TimeSpan landed =
            video.TimeBase.ToTimeSpan(Checks.Required(packet.PresentationTimestamp)) - start;
        Assert.AreEqual(1.2, landed.TotalSeconds, 0.1);
    }

    [TestMethod]
    public async Task IsIgnored_LeavesTheStreamOut()
    {
        string path = await TransportStreamAsync();
        using var reader = MediaReader.Open(path, cancellationToken: context.CancellationToken);
        MediaStream video = Checks.Required(reader.FindBestStream(MediaType.Video));
        Assert.IsFalse(video.IsIgnored);
        video.IsIgnored = true;
        Assert.IsTrue(video.IsIgnored);

        using Packet packet = new();
        int packets = 0;
        while (reader.TryReadPacket(packet, context.CancellationToken))
        {
            // What was read to probe the streams is queued already.
            packets += packet.StreamIndex == video.Index ? 1 : 0;
        }

        Assert.IsLessThan(3 * TestMedia.FrameRate, packets, "not every picture came");
    }

    [TestMethod]
    public async Task TryReadPacket_StreamThatAppearsLater_JoinsTheList()
    {
        string path = _scratch["late.flv"];
        _ = await FFmpegCli.FFmpegAsync(
            context.CancellationToken,
            [
                "-f",
                "lavfi",
                "-i",
                "testsrc2=size=64x48:rate=30:duration=4",
                "-itsoffset",
                "3",
                "-f",
                "lavfi",
                "-i",
                "sine=duration=1",
                "-c:v",
                "flv",
                "-c:a",
                "pcm_s16le",
                "-ar",
                "44100",
                path,
            ]
        );
        using var reader = MediaReader.Open(
            path,
            new Dictionary<string, string>(StringComparer.Ordinal)
            {
                ["probesize"] = "5000",
                ["analyzeduration"] = "100000",
            },
            cancellationToken: context.CancellationToken
        );
        Assert.HasCount(1, reader.Streams, "the sound is not there yet");
        MediaStream first = reader.Streams[0];

        using Packet packet = new();
        HashSet<int> seen = [];
        while (reader.TryReadPacket(packet, context.CancellationToken))
        {
            seen.Add(packet.StreamIndex);
            Assert.AreEqual(reader.Streams[packet.StreamIndex].TimeBase, packet.TimeBase);
        }

        Assert.HasCount(2, seen);
        Assert.HasCount(2, reader.Streams);
        Assert.AreSame(first, reader.Streams[0]);
        Assert.AreEqual(MediaType.Audio, reader.Streams[1].MediaType);
    }

    [TestMethod]
    [DataRow("90", 270.0)]
    [DataRow("-90", 90.0)]
    [DataRow("180", 180.0)]
    public async Task Rotation_IsClockwise(string counterclockwise, double clockwise)
    {
        string clip = await TestMedia.ClipAsync("h264", context.CancellationToken);
        string path = _scratch["turned.mp4"];
        _ = await FFmpegCli.FFmpegAsync(
            context.CancellationToken,
            ["-display_rotation", counterclockwise, "-i", clip, "-c", "copy", path]
        );
        using var reader = MediaReader.Open(path, cancellationToken: context.CancellationToken);

        Assert.AreEqual(clockwise, reader.Streams.Single().Rotation, 0.001);
    }

    [TestMethod]
    public void Encoder_HdrMetadata_ReachesTheStreamAndItsFrames()
    {
        MasteringDisplay display = new()
        {
            Primaries = new(
                new(new(34000, 50000), new(16000, 50000)),
                new(new(13250, 50000), new(34500, 50000)),
                new(new(7500, 50000), new(3000, 50000)),
                new(new(15635, 50000), new(16450, 50000))
            ),
            Luminance = new(new(50, 10000), new(1000, 1)),
        };
        ContentLight light = new(1000, 400);
        using MemoryStream file = new();
        using (var writer = MediaWriter.CreateStream(file, "matroska"))
        {
            using var encoder = Encoder.Create(
                Codec.FindEncoder("libsvtav1"),
                new VideoEncoderOptions
                {
                    Width = 128,
                    Height = 128,
                    PixelFormat = PixelFormat.Yuv420P10,
                    TimeBase = new(1, 30),
                    ColorPrimaries = ColorPrimaries.Bt2020,
                    ColorTransfer = ColorTransfer.Pq,
                    ColorSpace = ColorSpace.Bt2020Ncl,
                    MasteringDisplay = display,
                    ContentLight = light,
                    GlobalHeader = writer.RequiresGlobalHeader,
                }
            );
            int stream = writer.AddStream(encoder);
            writer.WriteHeader(cancellationToken: context.CancellationToken);
            using Frame frame = new();
            frame.AllocateVideo(128, 128, PixelFormat.Yuv420P10);
            frame.FillBlack();
            frame.PresentationTimestamp = 0;
            using Packet packet = new();
            foreach (Packet encoded in encoder.Encode(frame, packet))
            {
                writer.Write(encoded, stream, context.CancellationToken);
            }

            foreach (Packet encoded in encoder.Encode(frame: null, packet))
            {
                writer.Write(encoded, stream, context.CancellationToken);
            }

            writer.Complete(context.CancellationToken);
        }

        file.Position = 0;
        using var reader = MediaReader.OpenStream(
            file,
            cancellationToken: context.CancellationToken
        );
        MediaStream video = reader.Streams.Single();
        AssertSame(display, video.MasteringDisplay);
        Assert.AreEqual(light, video.ContentLight);

        using Decoder decoder = video.CreateDecoder();
        using Packet read = new();
        using Frame picture = new();
        Assert.IsTrue(reader.TryReadPacket(read, context.CancellationToken));
        int pictures = 0;
        foreach (Packet? next in new[] { read, null })
        {
            foreach (Frame decoded in decoder.Decode(next, picture))
            {
                AssertSame(display, decoded.MasteringDisplay);
                Assert.AreEqual(light, decoded.ContentLight);
                pictures++;
            }
        }

        Assert.AreEqual(1, pictures);
    }

    [TestMethod]
    public void AddChapter_IsReadBack()
    {
        using MemoryStream file = new();
        using (var writer = MediaWriter.CreateStream(file, "matroska"))
        {
            using var encoder = Encoder.Create(
                Codec.FindEncoder(CodecId.PcmS16LE),
                new AudioEncoderOptions
                {
                    SampleRate = 8000,
                    SampleFormat = SampleFormat.S16,
                    ChannelLayout = ChannelLayout.Mono,
                }
            );
            int stream = writer.AddStream(encoder);
            writer.AddChapter(new(TimeSpan.Zero, TimeSpan.FromSeconds(1), "Opening"));
            writer.AddChapter(new(TimeSpan.FromSeconds(1), TimeSpan.FromSeconds(2.5), "Rest"));
            writer.WriteHeader(cancellationToken: context.CancellationToken);
            using Frame silence = new();
            silence.AllocateAudio(20000, SampleFormat.S16, ChannelLayout.Mono, 8000);
            silence.GetWritableSamples<short>().Clear();
            silence.PresentationTimestamp = 0;
            using Packet packet = new();
            foreach (Packet encoded in encoder.Encode(silence, packet))
            {
                writer.Write(encoded, stream, context.CancellationToken);
            }

            writer.Complete(context.CancellationToken);
            _ = Assert.ThrowsExactly<InvalidOperationException>(() =>
                writer.AddChapter(new(TimeSpan.Zero, TimeSpan.Zero, "late"))
            );
        }

        file.Position = 0;
        using var reader = MediaReader.OpenStream(
            file,
            cancellationToken: context.CancellationToken
        );
        Assert.AreSequenceEqual(["Opening", "Rest"], reader.Chapters.Select(c => c.Title));
        Assert.AreEqual(TimeSpan.FromSeconds(1), reader.Chapters[1].Start);
        Assert.AreEqual(TimeSpan.FromSeconds(2.5), reader.Chapters[1].End);
    }

    [TestMethod]
    public void WriteHeader_ProtocolOptions_ReachTheProtocol()
    {
        // "truncate" is an option of the file protocol: without it, what the file held stays behind the output.
        string path = _scratch["kept.wav"];
        File.WriteAllBytes(path, new byte[10_000]);
        using var writer = MediaWriter.Create(path);
        using var encoder = Encoder.Create(
            Codec.FindEncoder(CodecId.PcmS16LE),
            new AudioEncoderOptions
            {
                SampleRate = 8000,
                SampleFormat = SampleFormat.S16,
                ChannelLayout = ChannelLayout.Mono,
            }
        );
        _ = writer.AddStream(encoder);
        writer.WriteHeader(
            new Dictionary<string, string>(StringComparer.Ordinal) { ["truncate"] = "0" },
            context.CancellationToken
        );
        writer.Complete(context.CancellationToken);

        Assert.AreEqual(10_000, new FileInfo(path).Length);
    }

    [TestMethod]
    public void SideData_OfFramesAndPackets_IsKeptUntilRemoved()
    {
        byte[] captions = [1, 2, 3, 4];
        using Frame frame = new();
        frame.AllocateVideo(16, 16, PixelFormat.Yuv420P);
        frame.SetSideData(Native.AVFrameSideDataType.AV_FRAME_DATA_A53_CC, [9]);
        frame.SetSideData(Native.AVFrameSideDataType.AV_FRAME_DATA_A53_CC, captions);
        frame.IsInterlaced = true;
        frame.IsTopFieldFirst = true;
        using Frame copy = frame.Clone();

        Assert.IsTrue(
            captions
                .AsSpan()
                .SequenceEqual(copy.GetSideData(Native.AVFrameSideDataType.AV_FRAME_DATA_A53_CC))
        );
        Assert.IsTrue(copy.IsInterlaced && copy.IsTopFieldFirst);
        frame.SetSideData(Native.AVFrameSideDataType.AV_FRAME_DATA_A53_CC, []);
        Assert.IsTrue(frame.GetSideData(Native.AVFrameSideDataType.AV_FRAME_DATA_A53_CC).IsEmpty);
        frame.ContentLight = new(1000, 400);
        Assert.AreEqual(new ContentLight(1000, 400), frame.ContentLight);
        frame.ContentLight = null;
        Assert.IsNull(frame.ContentLight);
        frame.MasteringDisplay = new() { Luminance = new(new(1, 1000), new(600, 1)) };
        Assert.IsNull(Checks.Required(frame.MasteringDisplay).Primaries);
        Assert.AreEqual(
            new LuminanceRange(new(1, 1000), new(600, 1)),
            Checks.Required(frame.MasteringDisplay).Luminance
        );
        frame.MasteringDisplay = null;
        Assert.IsNull(frame.MasteringDisplay);

        using Packet packet = new();
        packet.CopyFrom([0]);
        Assert.IsTrue(packet.GetSideData(Native.AVPacketSideDataType.AV_PKT_DATA_A53_CC).IsEmpty);
        packet.SetSideData(Native.AVPacketSideDataType.AV_PKT_DATA_A53_CC, captions);
        Assert.IsTrue(
            captions
                .AsSpan()
                .SequenceEqual(packet.GetSideData(Native.AVPacketSideDataType.AV_PKT_DATA_A53_CC))
        );
    }

    private static void AssertSame(MasteringDisplay expected, MasteringDisplay? actual)
    {
        // A stream stores the values as fixed-point numbers of its own.
        MasteringDisplay read = Checks.Required(actual);
        DisplayPrimaries wanted = Checks.Required(expected.Primaries);
        DisplayPrimaries got = Checks.Required(read.Primaries);
        (Chromaticity, Chromaticity)[] pairs =
        [
            (wanted.Red, got.Red),
            (wanted.Green, got.Green),
            (wanted.Blue, got.Blue),
            (wanted.White, got.White),
        ];
        foreach ((Chromaticity a, Chromaticity b) in pairs)
        {
            Assert.AreEqual(a.X.ToDouble(), b.X.ToDouble(), 0.0001);
            Assert.AreEqual(a.Y.ToDouble(), b.Y.ToDouble(), 0.0001);
        }

        LuminanceRange range = Checks.Required(expected.Luminance);
        LuminanceRange gotRange = Checks.Required(read.Luminance);
        Assert.AreEqual(range.Minimum.ToDouble(), gotRange.Minimum.ToDouble(), 0.0001);
        Assert.AreEqual(range.Maximum.ToDouble(), gotRange.Maximum.ToDouble(), 0.01);
    }

    private async Task<string> TransportStreamAsync()
    {
        string path = _scratch["program.ts"];
        _ = await FFmpegCli.FFmpegAsync(
            context.CancellationToken,
            [
                "-f",
                "lavfi",
                "-i",
                $"testsrc2=size=320x240:rate={TestMedia.FrameRate}:duration=3",
                "-f",
                "lavfi",
                "-i",
                "sine=duration=3",
                "-c:v",
                "mpeg2video",
                "-pix_fmt",
                "yuv420p",
                "-g",
                "15",
                "-c:a",
                "mp2",
                "-b:a",
                "128k",
                "-metadata",
                "service_name=Test service",
                path,
            ]
        );
        return path;
    }
}
