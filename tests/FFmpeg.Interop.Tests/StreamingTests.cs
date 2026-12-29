using System.Collections.Concurrent;
using FFmpeg.Interop.Native;
using Microsoft.Extensions.Logging;

namespace FFmpeg.Interop.Tests;

/// <summary>What a real-time sender needs from an encoder and its inputs, on the CPU paths CI can run.</summary>
[TestClass]
[TestCategory("Integration")]
public sealed class StreamingTests(TestContext context)
{
    [TestInitialize]
    public void RequireNatives() => TestNatives.Require();

    // A receiver that lost a packet asks for a key frame (RTCP PLI); the sender answers by marking the
    // next frame intra. With a long GOP, only the forced frames may be key frames.
    // The receiver's side is checked too: decoding the stream reports the picture types it was sent.
    [TestMethod]
    public void PictureTypeI_ForcesAKeyFrameWhereAsked()
    {
        using var encoder = Encoder.Create(
            Codec.FindEncoder(Media.FirstEncoder(Media.H264Encoders)),
            new VideoEncoderOptions
            {
                Width = 64,
                Height = 64,
                PixelFormat = PixelFormat.Yuv420P,
                TimeBase = new(1, 30),
                GopSize = 1000,
                MaxBFrames = 0,
                ThreadCount = 1,
                LowDelay = true,
            }
        );
        using var decoder = Decoder.Create(Codec.FindDecoder(CodecId.H264));
        using Frame frame = new();
        using Frame decoded = new();
        using Packet packet = new();
        HashSet<long> keyFrames = [];
        Dictionary<long, PictureType> decodedTypes = [];

        void Received(Packet encoded)
        {
            if (encoded.IsKeyFrame)
            {
                _ = keyFrames.Add(Checks.Required(encoded.PresentationTimestamp));
            }

            foreach (Frame picture in decoder.Decode(encoded, decoded))
            {
                decodedTypes[Checks.Required(picture.PresentationTimestamp)] = picture.PictureType;
            }
        }

        for (int i = 0; i < 12; i++)
        {
            frame.AllocateVideo(64, 64, PixelFormat.Yuv420P);
            frame.FillBlack();
            frame.GetWritablePlane(0).GetRow(i % 64).Fill(0xFF);
            frame.PresentationTimestamp = i;
            frame.PictureType = i is 5 or 9 ? PictureType.I : PictureType.None;
            foreach (Packet encoded in encoder.Encode(frame, packet))
            {
                Received(encoded);
            }
        }

        foreach (Packet encoded in encoder.Encode(frame: null, packet))
        {
            Received(encoded);
        }

        foreach (Frame picture in decoder.Decode(packet: null, decoded))
        {
            decodedTypes[Checks.Required(picture.PresentationTimestamp)] = picture.PictureType;
        }

        Assert.AreSequenceEqual(
            [0L, 5, 9],
            keyFrames,
            Microsoft.VisualStudio.TestTools.UnitTesting.SequenceOrder.InAnyOrder
        );
        Assert.HasCount(12, decodedTypes);
        foreach ((long timestamp, PictureType type) in decodedTypes)
        {
            Assert.AreEqual(
                timestamp is 0 or 5 or 9 ? PictureType.I : PictureType.P,
                type,
                $"Frame {timestamp}"
            );
        }
    }

    [TestMethod]
    public unsafe void RateControlOptions_ReachTheCodecContext()
    {
        using var encoder = Encoder.Create(
            Codec.FindEncoder(Media.FirstEncoder(Media.H264Encoders)),
            new VideoEncoderOptions
            {
                Width = 64,
                Height = 64,
                PixelFormat = PixelFormat.Yuv420P,
                TimeBase = new(1, 30),
                BitRate = 500_000,
                MaxRate = 750_000,
                BufferSize = 250_000,
                LowDelay = true,
            }
        );

        Assert.AreEqual(500_000, encoder.BitRate);
        // SAFETY: the native object belongs to the wrapper above, which is alive.
        unsafe
        {
            Assert.AreEqual(750_000, encoder.NativePointer->rc_max_rate);
            Assert.AreEqual(250_000, encoder.NativePointer->rc_buffer_size);
            Assert.AreNotEqual(
                0,
                encoder.NativePointer->flags & LibAVCodec.AV_CODEC_FLAG_LOW_DELAY
            );
        }
    }

    [TestMethod]
    [OSCondition(OperatingSystems.Linux)]
    [System.Runtime.Versioning.SupportedOSPlatform("linux")]
    public void DrmPrimeImage_BuildsTheDescriptorFFmpegMapsFrom()
    {
        DrmPrimeImage image = new(
            [new DrmObject(17, 4096 * 3 / 2, 0)],
            [new DrmLayer(0x3231564E, [new DrmPlane(0, 0, 64), new DrmPlane(0, 4096, 64)])]
        );

        using var frame = Frame.FromDrmPrime(image, 64, 64);

        Assert.AreEqual(PixelFormat.DrmPrime, frame.PixelFormat);
        Assert.IsTrue(frame.HasData);
        // SAFETY: the first data pointer of a DRM frame is its descriptor.
        unsafe
        {
            DrmFrameDescriptor view = new((AVDRMFrameDescriptor*)frame.NativePointer->data[0]);
            Assert.AreEqual(new DrmObject(17, 6144, 0), view.GetObject(0));
            Assert.AreEqual(0x3231564Eu, view.GetLayerFormat(0));
            Assert.AreEqual(new DrmPlane(0, 4096, 64), view.GetPlane(0, 1));
        }
    }

    [TestMethod]
    [OSCondition(OperatingSystems.Linux)]
    [System.Runtime.Versioning.SupportedOSPlatform("linux")]
    public void DrmPrimeImage_OutsideTheDescriptorsLimits_IsRefused()
    {
        DrmObject dmaBuf = new(3, 100, 0);
        DrmLayer layer = new(1, [new DrmPlane(0, 0, 16)]);

        _ = Assert.ThrowsExactly<ArgumentException>(() =>
            Frame.FromDrmPrime(new([], [layer]), 16, 16)
        );
        _ = Assert.ThrowsExactly<ArgumentException>(() =>
            Frame.FromDrmPrime(new([.. Enumerable.Repeat(dmaBuf, 5)], [layer]), 16, 16)
        );
        _ = Assert.ThrowsExactly<ArgumentException>(() =>
            Frame.FromDrmPrime(new([dmaBuf], [new DrmLayer(1, [])]), 16, 16)
        );
        _ = Assert.ThrowsExactly<ArgumentException>(() =>
            Frame.FromDrmPrime(new([dmaBuf], [new DrmLayer(1, [new DrmPlane(1, 0, 16)])]), 16, 16)
        );
        _ = Assert.ThrowsExactly<ArgumentOutOfRangeException>(() =>
            Frame.FromDrmPrime(new([dmaBuf], [layer]), 0, 16)
        );
        // ! The missing argument is what the test is about.
        _ = Assert.ThrowsExactly<ArgumentNullException>(() => Frame.FromDrmPrime(null!, 16, 16));
    }

    // lavfi is libavdevice's filter graph source: the capture-device path with no device behind it.
    [TestMethod]
    public void OpenDevice_Lavfi_ReadsTheGeneratedPictures()
    {
        using var reader = MediaReader.OpenDevice(
            "lavfi",
            "testsrc2=size=64x48:rate=10:duration=1",
            cancellationToken: context.CancellationToken
        );
        MediaStream video = Checks.Required(reader.FindBestStream(MediaType.Video));
        using Decoder decoder = video.CreateDecoder();
        using Packet packet = new();
        using Frame frame = new();
        int frames = 0;
        while (reader.TryReadPacket(packet, context.CancellationToken))
        {
            foreach (Frame decoded in decoder.Decode(packet, frame))
            {
                Assert.AreEqual(64, decoded.Width);
                frames++;
            }
        }

        Assert.AreEqual(10, frames);
        _ = Assert.ThrowsExactly<ArgumentException>(() =>
            MediaReader.OpenDevice(
                "no-such-format",
                "x",
                cancellationToken: context.CancellationToken
            )
        );
        // ! The missing argument is what the test is about.
        _ = Assert.ThrowsExactly<ArgumentNullException>(() =>
            MediaReader.OpenDevice(null!, "x", cancellationToken: context.CancellationToken)
        );
    }

    [TestMethod]
    public void ListDevices_AFormatThatCannotList_ListsNoneAndAnUnknownOneThrows()
    {
        // lavfi has no devices to list; the platform's camera format lists whatever is attached.
        Assert.IsEmpty(MediaReader.ListDevices("lavfi"));
        Assert.IsTrue(MediaReader.ListDevices(CameraFormat()).All(static d => d.Name.Length > 0));
        _ = Assert.ThrowsExactly<ArgumentException>(() =>
            MediaReader.ListDevices("no-such-format")
        );
        // ! The missing argument is what the test is about.
        _ = Assert.ThrowsExactly<ArgumentNullException>(() => MediaReader.ListDevices(null!));
    }

    [TestMethod]
    public async Task Open_WithAnExplicitFormat_ReadsARawElementaryStream()
    {
        CancellationToken cancellationToken = context.CancellationToken;
        using Scratch scratch = new();
        string raw = scratch["stream.h264"];
        _ = await FFmpegCli.FFmpegAsync(
            cancellationToken,
            "-i",
            await TestMedia.ClipAsync("h264", cancellationToken),
            "-c",
            "copy",
            "-bsf:v",
            "h264_mp4toannexb",
            "-f",
            "h264",
            raw
        );

        using var reader = MediaReader.Open(
            raw,
            format: "h264",
            cancellationToken: cancellationToken
        );

        Assert.AreEqual(CodecId.H264, reader.Streams[0].CodecId);
    }

    [TestMethod]
    [DataRow(Rounding.Zero, -1)]
    [DataRow(Rounding.Infinity, -2)]
    [DataRow(Rounding.Down, -2)]
    [DataRow(Rounding.Up, -1)]
    [DataRow(Rounding.NearInfinity, -2)]
    public void Rescale_WithRounding_FollowsTheMode(Rounding rounding, long expected) =>
        // -1.5 units: 3 in 1/2 converted to 1/1.
        Assert.AreEqual(expected, Rational.Rescale(-3, new(1, 2), new(1, 1), rounding));

    [TestMethod]
    public void VersionInfo_NamesTheLoadedBuild() =>
        Assert.IsFalse(string.IsNullOrWhiteSpace(FFmpegLibraries.VersionInfo));

    [TestMethod]
    public unsafe void Logging_RoutesFFmpegsLogToILoggerWithStructuredComponent()
    {
        using CapturingLoggerFactory factory = new();
        FFmpegLogLevel previous = FFmpegLogging.Level;
        try
        {
            FFmpegLogging.UseLoggerFactory(factory);
            FFmpegLogging.Level = FFmpegLogLevel.Info;
            Assert.AreEqual(FFmpegLogLevel.Info, FFmpegLogging.Level);

            // av_dump_format writes each stream line in several calls: this checks the reassembly.
            using var reader = MediaReader.OpenDevice(
                "lavfi",
                "testsrc2=size=64x48:rate=10:duration=1",
                cancellationToken: context.CancellationToken
            );
            using Utf8String name = new("lavfi");
            // SAFETY: the reader is open, and the name outlives the call.
            unsafe
            {
                LibAVFormat.av_dump_format(reader.NativePointer, 0, name, 0);
            }

            // A decoder fed garbage logs an error under its own class, naming itself.
            using var decoder = Decoder.Create(Codec.FindDecoder(CodecId.H264));
            using Packet packet = new();
            packet.CopyFrom([0, 0, 0, 1, 0x65, 0xFF, 0xFF, 0xFF, 0xFF, 0xFF]);
            _ = decoder.TrySend(packet);
        }
        finally
        {
            FFmpegLogging.UseLoggerFactory(factory: null);
            FFmpegLogging.Level = previous;
        }

        Assert.Contains(
            e =>
                e.Message.Contains("Stream #0:0", StringComparison.Ordinal)
                && e.Message.Contains("64x48", StringComparison.Ordinal),
            factory.Entries,
            "The stream line arrives whole: "
                + string.Join(" | ", factory.Entries.Select(e => e.Message))
        );
        (_, _, string? component, string text, string formatted) = factory.Entries.First(e =>
            e.Category == "FFmpeg.AVCodecContext" && e.Level >= LogLevel.Warning
        );
        Assert.AreEqual("h264", component);
        Assert.DoesNotEndWith("\n", text, StringComparison.Ordinal);
        Assert.AreEqual($"h264: {text}", formatted);
    }

    [TestMethod]
    public unsafe void Logging_BelowTheLoggersLevel_AllocatesNothing()
    {
        // FFmpeg passes the message on; the logger does not want it. Decoders log every frame at such
        // levels, so turning one away must cost no string.
        FFmpegLogLevel previous = FFmpegLogging.Level;
        try
        {
            FFmpegLogging.UseLoggerFactory(
                Microsoft.Extensions.Logging.Abstractions.NullLoggerFactory.Instance
            );
            FFmpegLogging.Level = FFmpegLogLevel.Debug;
            using var decoder = Decoder.Create(Codec.FindDecoder(CodecId.H264));
            using Utf8String message = new("a decoder's per-frame note\n");
            void* logging = decoder.NativePointer;

            // The format has no conversions, so the argument list is never read, but it must exist:
            // AArch64's va_list is a 32-byte structure av_vlog copies first. Zeroed, it is a valid empty
            // list on every ABI here (that structure, x86-64's one-element array, Windows' pointer).
            byte* noArguments = stackalloc byte[32];
            // SAFETY: the buffer has the length given, and the message uses no arguments.
            unsafe
            {
                new Span<byte>(noArguments, 32).Clear();
                LibAVUtil.av_vlog(logging, LibAVUtil.AV_LOG_DEBUG, message, noArguments);
                long before = GC.GetAllocatedBytesForCurrentThread();
                for (int i = 0; i < 1000; i++)
                {
                    LibAVUtil.av_vlog(logging, LibAVUtil.AV_LOG_DEBUG, message, noArguments);
                }

                Assert.AreEqual(0, GC.GetAllocatedBytesForCurrentThread() - before);
            }
        }
        finally
        {
            FFmpegLogging.UseLoggerFactory(factory: null);
            FFmpegLogging.Level = previous;
        }
    }

    [TestMethod]
    public void Logging_CodecCreatedDemoted_StaysDemotedOnOtherThreads()
    {
        using CapturingLoggerFactory factory = new();
        FFmpegLogLevel previous = FFmpegLogging.Level;
        try
        {
            FFmpegLogging.UseLoggerFactory(factory);
            FFmpegLogging.Level = FFmpegLogLevel.Info;
            Decoder decoder;
            using (FFmpegLogging.Demote())
            {
                decoder = Decoder.Create(
                    Codec.FindDecoder(CodecId.H264),
                    new DecoderOptions { ThreadCount = 1 }
                );
            }

            using (decoder)
            {
                Thread other = new(() =>
                {
                    using Packet packet = new();
                    packet.CopyFrom([0, 0, 0, 1, 0x65, 0xFF, 0xFF, 0xFF, 0xFF, 0xFF]);
                    _ = Assert.Throws<FFmpegException>(() => decoder.TrySend(packet));
                });
                other.Start();
                other.Join();
            }
        }
        finally
        {
            FFmpegLogging.UseLoggerFactory(factory: null);
            FFmpegLogging.Level = previous;
        }

        Assert.IsNotEmpty(factory.Entries);
        Assert.DoesNotContain(static e => e.Level > LogLevel.Debug, factory.Entries);
    }

    [TestMethod]
    public void Logging_Demoted_LogsAtDebugUntilTheScopeEnds()
    {
        using CapturingLoggerFactory factory = new();
        FFmpegLogLevel previous = FFmpegLogging.Level;
        try
        {
            FFmpegLogging.UseLoggerFactory(factory);
            FFmpegLogging.Level = FFmpegLogLevel.Info;
            using (FFmpegLogging.Demote())
            {
                FeedGarbage();
            }

            Assert.IsNotEmpty(factory.Entries);
            Assert.IsTrue(
                factory.Entries.All(static e => e.Level <= LogLevel.Debug),
                string.Join(
                    " | ",
                    factory.Entries.Select(static e => $"{e.Level} {e.Category} {e.Message}")
                )
            );

            FeedGarbage();
        }
        finally
        {
            FFmpegLogging.UseLoggerFactory(factory: null);
            FFmpegLogging.Level = previous;
        }

        Assert.Contains(
            static e => e.Level >= LogLevel.Warning,
            factory.Entries,
            "the scope ended"
        );

        // One thread: FFmpeg's own decoding threads are outside the scope.
        static void FeedGarbage()
        {
            using var decoder = Decoder.Create(
                Codec.FindDecoder(CodecId.H264),
                new DecoderOptions { ThreadCount = 1 }
            );
            using Packet packet = new();
            packet.CopyFrom([0, 0, 0, 1, 0x65, 0xFF, 0xFF, 0xFF, 0xFF, 0xFF]);
            try
            {
                _ = decoder.TrySend(packet);
            }
            catch (FFmpegException)
            {
                // Expected: decoding on this thread reports the garbage at once.
            }
        }
    }

    [TestMethod]
    public void Logging_RouteDisposed_StopsOnlyWhileStillCurrent()
    {
        using CapturingLoggerFactory first = new();
        using CapturingLoggerFactory second = new();
        FFmpegLogLevel previous = FFmpegLogging.Level;
        try
        {
            FFmpegLogging.Level = FFmpegLogLevel.Info;
            IDisposable replaced = FFmpegLogging.RouteTo(first);
            using IDisposable current = FFmpegLogging.RouteTo(second);
            replaced.Dispose();
            FeedGarbage();
            Assert.IsEmpty(first.Entries);
            Assert.IsNotEmpty(second.Entries, "disposing a replaced route leaves the current one");

            current.Dispose();
            int seen = second.Entries.Count;
            FeedGarbage();
            Assert.HasCount(seen, second.Entries, "a disposed route stops");
        }
        finally
        {
            FFmpegLogging.UseLoggerFactory(factory: null);
            FFmpegLogging.Level = previous;
        }

        static void FeedGarbage()
        {
            using var decoder = Decoder.Create(
                Codec.FindDecoder(CodecId.H264),
                new DecoderOptions { ThreadCount = 1 }
            );
            using Packet packet = new();
            packet.CopyFrom([0, 0, 0, 1, 0x65, 0xFF, 0xFF, 0xFF, 0xFF, 0xFF]);
            try
            {
                _ = decoder.TrySend(packet);
            }
            catch (FFmpegException)
            {
                // Expected: decoding on this thread reports the garbage at once.
            }
        }
    }

    [TestMethod]
    public void Logging_ADisabledLevel_IsNotFormattedOrLogged()
    {
        using CapturingLoggerFactory factory = new() { Enabled = false };
        FFmpegLogLevel previous = FFmpegLogging.Level;
        try
        {
            FFmpegLogging.UseLoggerFactory(factory);
            FFmpegLogging.Level = FFmpegLogLevel.Info;
            using var decoder = Decoder.Create(Codec.FindDecoder(CodecId.H264));
            using Packet packet = new();
            packet.CopyFrom([0, 0, 0, 1, 0x65, 0xFF, 0xFF, 0xFF, 0xFF, 0xFF]);
            _ = decoder.TrySend(packet);
        }
        finally
        {
            FFmpegLogging.UseLoggerFactory(factory: null);
            FFmpegLogging.Level = previous;
        }

        Assert.IsEmpty(factory.Entries);
    }

    [TestMethod]
    [DataRow(FFmpegLogLevel.Panic, LogLevel.Critical)]
    [DataRow(FFmpegLogLevel.Fatal, LogLevel.Critical)]
    [DataRow(FFmpegLogLevel.Error, LogLevel.Error)]
    [DataRow(FFmpegLogLevel.Warning, LogLevel.Warning)]
    [DataRow(FFmpegLogLevel.Info, LogLevel.Information)]
    [DataRow(FFmpegLogLevel.Verbose, LogLevel.Debug)]
    [DataRow(FFmpegLogLevel.Debug, LogLevel.Trace)]
    [DataRow(FFmpegLogLevel.Trace, LogLevel.Trace)]
    public void Logging_MapsEachFFmpegLevel(FFmpegLogLevel level, LogLevel expected) =>
        Assert.AreEqual(expected, FFmpegLogging.ToLogLevel((int)level));

    [TestMethod]
    public void Logging_State_CarriesComponentMessageAndTemplate()
    {
        FFmpegLogging.LogState named = new("h264", "no frame!");
        Assert.HasCount(3, named);
        Assert.AreSequenceEqual(
            [
                new("Component", "h264"),
                new("Message", "no frame!"),
                new("{OriginalFormat}", "{Component}: {Message}"),
            ],
            named
        );
        Assert.HasCount(3, named.Cast<object>());
        _ = Assert.ThrowsExactly<ArgumentOutOfRangeException>(() => named[3]);
        Assert.AreEqual("h264: no frame!", named.ToString());
        Assert.AreEqual(
            "no frame!",
            new FFmpegLogging.LogState(component: null, "no frame!").ToString()
        );
    }

    private static string CameraFormat()
    {
        if (OperatingSystem.IsWindows())
        {
            return "dshow";
        }

        return OperatingSystem.IsMacOS() ? "avfoundation" : "v4l2";
    }

    private sealed class CapturingLoggerFactory : ILoggerFactory
    {
        public ConcurrentQueue<(
            string Category,
            LogLevel Level,
            string? Component,
            string Message,
            string Formatted
        )> Entries { get; } = new();

        public bool Enabled { get; init; } = true;

        public ILogger CreateLogger(string categoryName) =>
            new CapturingLogger(categoryName, Entries, Enabled);

        public void AddProvider(ILoggerProvider provider) => throw new NotSupportedException();

        public void Dispose() { }
    }

    private sealed class CapturingLogger(
        string category,
        ConcurrentQueue<(
            string Category,
            LogLevel Level,
            string? Component,
            string Message,
            string Formatted
        )> entries,
        bool enabled
    ) : ILogger
    {
        public IDisposable? BeginScope<TState>(TState state)
            where TState : notnull => null;

        public bool IsEnabled(LogLevel logLevel) => enabled;

        public void Log<TState>(
            LogLevel logLevel,
            EventId eventId,
            TState state,
            Exception? exception,
            Func<TState, Exception?, string> formatter
        )
        {
            string? component = state is IReadOnlyList<KeyValuePair<string, object?>> values
                ? values.FirstOrDefault(v => v.Key == "Component").Value as string
                : null;
            string message = state is IReadOnlyList<KeyValuePair<string, object?>> fields
                ? fields.First(v => v.Key == "Message").Value as string ?? string.Empty
                : formatter(state, exception);
            Assert.IsTrue(enabled, "A disabled level reached the logger.");
            entries.Enqueue((category, logLevel, component, message, formatter(state, exception)));
        }
    }
}
