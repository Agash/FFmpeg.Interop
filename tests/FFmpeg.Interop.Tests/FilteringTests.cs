using FFmpeg.Interop.Native;

namespace FFmpeg.Interop.Tests;

/// <summary>
/// The libavfilter graph, the bitstream filter and the audio FIFO, each against what FFmpeg's own
/// tools give for the same filter.
/// </summary>
[TestClass]
public sealed class FilteringTests
{
    [TestInitialize]
    public void RequireNatives() => TestNatives.Require();

    [TestMethod]
    public void FilterGraph_ScalesAndConvertsToTheSinksFormat()
    {
        using var graph = FilterGraph.Video(
            "scale=32:16",
            [new VideoFilterInput(64, 32, PixelFormat.Yuv420P, new Rational(1, 30))],
            [PixelFormat.Nv12]
        );
        using Frame input = new();
        input.AllocateVideo(64, 32, PixelFormat.Yuv420P);
        input.FillBlack();
        input.PresentationTimestamp = 7;
        using Frame output = new();

        Assert.AreEqual(CodecStatus.NeedsInput, graph.Receive(output));
        graph.Send(input);
        Assert.AreEqual(CodecStatus.Available, graph.Receive(output));

        Assert.AreEqual(32, output.Width);
        Assert.AreEqual(16, output.Height);
        Assert.AreEqual(PixelFormat.Nv12, output.PixelFormat);
        Assert.AreEqual(7, output.PresentationTimestamp);
        Assert.AreEqual(new Rational(1, 30), graph.GetOutputTimeBase());
        Assert.AreEqual(new Rational(1, 30), output.TimeBase);
        Assert.IsTrue(input.HasData, "the sent frame stays the caller's");

        graph.SendEndOfStream();
        Assert.AreEqual(CodecStatus.EndOfStream, graph.Receive(output));
    }

    [TestMethod]
    public void FilterGraph_TwoInputs_OverlaysTheSecondOnTheFirst()
    {
        VideoFilterInput input = new(16, 16, PixelFormat.Yuv420P, new Rational(1, 30));
        using var graph = FilterGraph.Video(
            "[in0][in1]overlay=8:0",
            [input, input],
            [PixelFormat.Yuv420P]
        );
        using Frame background = Filled(0);
        using Frame overlay = Filled(200);
        using Frame output = new();

        Assert.AreEqual(2, graph.InputCount);
        graph.Send(background, 0);
        graph.Send(overlay, 1);
        graph.SendEndOfStream(0);
        graph.SendEndOfStream(1);
        Assert.AreEqual(CodecStatus.Available, graph.Receive(output));

        ReadOnlySpan<byte> row = output.GetPlane(0).GetRow(4);
        Assert.AreEqual(0, row[3], "left of the overlay");
        Assert.AreEqual(200, row[12], "under the overlay");
    }

    [TestMethod]
    public void FilterGraph_Audio_ResamplesToTheSinksFormat()
    {
        using var graph = FilterGraph.Audio(
            "aresample=24000",
            [new AudioFilterInput(48000, SampleFormat.S16, ChannelLayout.Stereo)],
            [SampleFormat.Float]
        );
        using Frame input = new();
        input.AllocateAudio(960, SampleFormat.S16, ChannelLayout.Stereo, 48000);
        input.PresentationTimestamp = 0;
        using Frame output = new();
        int samples = 0;

        graph.Send(input);
        graph.SendEndOfStream();
        while (graph.Receive(output) == CodecStatus.Available)
        {
            Assert.AreEqual(SampleFormat.Float, output.SampleFormat);
            Assert.AreEqual(24000, output.SampleRate);
            samples += output.SampleCount;
        }

        Assert.AreEqual(480, samples, "half the rate, half the samples");
    }

    [TestMethod]
    public void FilterGraph_UnknownFilter_Throws() =>
        _ = Assert.ThrowsExactly<FFmpegException>(() =>
            FilterGraph.Video(
                "no_such_filter",
                [new VideoFilterInput(16, 16, PixelFormat.Yuv420P, new Rational(1, 30))]
            )
        );

    [TestMethod]
    public void FilterGraph_WithoutInputs_MakesItsOwnFrames()
    {
        using var graph = FilterGraph.Create(
            "testsrc2=size=64x32:rate=25:duration=0.2[out0];sine=frequency=440:duration=0.2[out1]",
            [],
            [
                new VideoFilterOutput { PixelFormats = [PixelFormat.Nv12] },
                new AudioFilterOutput
                {
                    SampleFormats = [SampleFormat.FloatPlanar],
                    SampleRates = [48000],
                    ChannelLayouts = [ChannelLayout.Stereo],
                    FrameSize = 960,
                },
            ]
        );
        using Frame frame = new();
        int pictures = 0;
        List<int> blocks = [];

        Assert.AreEqual(0, graph.InputCount);
        Assert.AreEqual(2, graph.OutputCount);
        while (graph.Receive(frame) == CodecStatus.Available)
        {
            Assert.AreEqual(PixelFormat.Nv12, frame.PixelFormat);
            pictures++;
        }

        while (graph.Receive(frame, 1) == CodecStatus.Available)
        {
            Assert.AreEqual(SampleFormat.FloatPlanar, frame.SampleFormat);
            Assert.AreEqual(48000, frame.SampleRate);
            Assert.AreEqual(ChannelLayout.Stereo, frame.ChannelLayout);
            blocks.Add(frame.SampleCount);
        }

        Assert.AreEqual(5, pictures);
        Assert.AreEqual(9600, blocks.Sum(), "0.2 s at 48 kHz");
        Assert.IsTrue(blocks.TrueForAll(size => size == 960), string.Join(", ", blocks));
    }

    [TestMethod]
    public void FilterGraph_VideoIntoAudioAndVideo_LinksEachPadToItsOwnKind()
    {
        // Labels out of order: a pad goes where its label says, whatever comes first in the text.
        using var graph = FilterGraph.Create(
            "[in1]anull[out1];[in0]null[out0]",
            [
                new VideoFilterInput(16, 16, PixelFormat.Yuv420P, new Rational(1, 30)),
                new AudioFilterInput(48000, SampleFormat.S16, ChannelLayout.Mono),
            ],
            [new VideoFilterOutput(), new AudioFilterOutput()]
        );
        using Frame picture = Filled(80);
        using Frame sound = new();
        sound.AllocateAudio(480, SampleFormat.S16, ChannelLayout.Mono, 48000);
        using Frame output = new();

        graph.Send(picture, 0);
        graph.Send(sound, 1);

        Assert.AreEqual(CodecStatus.Available, graph.Receive(output, 0));
        Assert.AreEqual(16, output.Width);
        Assert.AreEqual(CodecStatus.Available, graph.Receive(output, 1));
        Assert.AreEqual(480, output.SampleCount);
    }

    [TestMethod]
    [DataRow("[in0][in1]overlay", 1, DisplayName = "more labels than inputs")]
    [DataRow("overlay", 1, DisplayName = "more pads than inputs")]
    [DataRow("null", 2, DisplayName = "more inputs than pads")]
    [DataRow("[background]null", 1, DisplayName = "a label of another name")]
    public void FilterGraph_PadsAndInputsThatDoNotMatch_Throws(string description, int inputs) =>
        _ = Assert.ThrowsExactly<ArgumentException>(() =>
            FilterGraph.Video(
                description,
                [
                    .. Enumerable.Repeat(
                        new VideoFilterInput(16, 16, PixelFormat.Yuv420P, new Rational(1, 30)),
                        inputs
                    ),
                ]
            )
        );

    [TestMethod]
    public void FilterGraph_InputOfAFrame_CarriesItsColours()
    {
        using Frame frame = Filled(80);
        frame.TimeBase = new(1, 25);
        frame.ColorRange = ColorRange.Full;
        frame.ColorSpace = ColorSpace.Bt709;
        frame.ChromaLocation = ChromaLocation.Left;
        frame.SampleAspectRatio = new(4, 3);

        using var graph = FilterGraph.Video("null", [VideoFilterInput.Of(frame)]);
        using Frame output = new();
        graph.Send(frame);
        Assert.AreEqual(CodecStatus.Available, graph.Receive(output));

        // SAFETY: the graph is alive, and the index stays below its count.
        unsafe
        {
            AVFilterContext* source = null;
            for (int i = 0; i < graph.NativePointer->nb_filters; i++)
            {
                AVFilterContext* filter = graph.NativePointer->filters[i];
                source = filter->nb_inputs == 0 ? filter : source;
            }

            AVFilterLink* link = source->outputs[0];
            Assert.AreEqual(AVColorSpace.AVCOL_SPC_BT709, link->colorspace);
            Assert.AreEqual(AVColorRange.AVCOL_RANGE_JPEG, link->color_range);
        }

        Assert.AreEqual(new Rational(4, 3), output.SampleAspectRatio);
        Assert.AreEqual(ColorRange.Full, output.ColorRange);
        Assert.AreEqual(ColorSpace.Bt709, output.ColorSpace);
    }

    [TestMethod]
    public void FilterGraph_SendCommand_ChangesTheRunningFilter()
    {
        using var graph = FilterGraph.Audio(
            "volume@mic=volume=1:precision=fixed",
            [new AudioFilterInput(48000, SampleFormat.S16, ChannelLayout.Mono)]
        );

        Assert.AreEqual((short)1000, Loudest());
        _ = graph.SendCommand("volume@mic", "volume", "0.5");
        Assert.AreEqual((short)500, Loudest());
        FFmpegException refused = Assert.ThrowsExactly<FFmpegException>(() =>
            graph.SendCommand("volume@mic", "no_such_command", "1")
        );
        Assert.AreEqual("avfilter_graph_send_command", refused.Operation);

        short Loudest()
        {
            using Frame input = new();
            input.AllocateAudio(480, SampleFormat.S16, ChannelLayout.Mono, 48000);
            input.GetWritableSamples<short>().Fill(1000);
            using Frame output = new();
            graph.Send(input);
            Assert.AreEqual(CodecStatus.Available, graph.Receive(output));
            return output.GetSamples<short>()[0];
        }
    }

    [TestMethod]
    public void FilterGraph_FrameMetadata_IsWhatTheFilterMeasured()
    {
        using var graph = FilterGraph.Video(
            "signalstats",
            [new VideoFilterInput(16, 16, PixelFormat.Yuv420P, new Rational(1, 30))]
        );
        using Frame input = Filled(200);
        using Frame output = new();
        graph.Send(input);
        Assert.AreEqual(CodecStatus.Available, graph.Receive(output));

        Assert.AreEqual("200", output.Metadata["lavfi.signalstats.YMAX"]);
        Assert.IsEmpty(input.Metadata);
    }

    [TestMethod]
    public void FilterGraph_IsAvailable_KnowsTheBuildsFilters()
    {
        Assert.IsTrue(FilterGraph.IsAvailable("scale"));
        Assert.IsFalse(FilterGraph.IsAvailable("no_such_filter"));
    }

    [TestMethod]
    public void FilterGraph_HardwareInputWithoutItsPool_Throws() =>
        _ = Assert.ThrowsExactly<ArgumentException>(() =>
            FilterGraph.Video(
                "null",
                [new VideoFilterInput(16, 16, PixelFormat.Vulkan, new Rational(1, 30))]
            )
        );

    [TestMethod]
    public void AudioFifo_GivesFramesOfTheSizeAsked()
    {
        using AudioFifo fifo = new(SampleFormat.Float, ChannelLayout.Stereo, 48000);
        using Frame input = new();
        input.AllocateAudio(500, SampleFormat.Float, ChannelLayout.Stereo, 48000);
        using Frame output = new();

        fifo.Write(input);
        fifo.Write(input);
        Assert.IsFalse(fifo.TryRead(output, 1024), "1000 held");
        fifo.Write(input);
        Assert.IsTrue(fifo.TryRead(output, 1024));

        Assert.AreEqual(1024, output.SampleCount);
        Assert.AreEqual(SampleFormat.Float, output.SampleFormat);
        Assert.AreEqual(48000, output.SampleRate);
        Assert.AreEqual(476, fifo.Count);
        fifo.Clear();
        Assert.AreEqual(0, fifo.Count);
    }

    [TestMethod]
    public void AudioFifo_FrameInAnotherFormat_Throws()
    {
        using AudioFifo fifo = new(SampleFormat.Float, ChannelLayout.Stereo, 48000);
        using Frame input = new();
        input.AllocateAudio(10, SampleFormat.S16, ChannelLayout.Stereo, 48000);

        _ = Assert.ThrowsExactly<ArgumentException>(() => fifo.Write(input));
    }

    [TestMethod]
    public unsafe void BitstreamFilter_PassesPacketsThroughInOrder()
    {
        AVCodecParameters* parameters = LibAVCodec.avcodec_parameters_alloc();
        // SAFETY: the parameters are freed once, at the end of this block.
        unsafe
        {
            try
            {
                parameters->codec_type = AVMediaType.AVMEDIA_TYPE_VIDEO;
                parameters->codec_id = AVCodecID.AV_CODEC_ID_MPEG4;
                using var filter = BitstreamFilter.Create("null", parameters, new(1, 30));
                using Packet packet = new();
                using Packet filtered = new();

                for (int i = 0; i < 3; i++)
                {
                    packet.CopyFrom([(byte)i, 1, 2, 3]);
                    packet.PresentationTimestamp = i;
                    Assert.IsTrue(filter.TrySend(packet));
                    Assert.AreEqual(CodecStatus.Available, filter.Receive(filtered));
                    Assert.AreEqual(i, filtered.PresentationTimestamp);
                    Assert.AreEqual((byte)i, filtered.Data[0]);
                    Assert.AreEqual(new Rational(1, 30), filtered.TimeBase);
                }

                filter.SendEndOfStream();
                Assert.AreEqual(CodecStatus.EndOfStream, filter.Receive(filtered));
                Assert.AreEqual(new Rational(1, 30), filter.OutputTimeBase);
            }
            finally
            {
                LibAVCodec.avcodec_parameters_free(&parameters);
            }
        }
    }

    [TestMethod]
    public unsafe void BitstreamFilter_UnknownName_Throws() =>
        // SAFETY: the name is refused before the parameters are read.
        _ = Assert.ThrowsExactly<FFmpegException>(() =>
            unsafe(BitstreamFilter.Create("no_such_bsf", parameters: null, new Rational(1, 30)))
        );

    private static Frame Filled(byte value)
    {
        Frame frame = new();
        frame.AllocateVideo(16, 16, PixelFormat.Yuv420P);
        frame.PresentationTimestamp = 0;
        ImagePlane plane = frame.GetWritablePlane(0);
        for (int row = 0; row < plane.Height; row++)
        {
            plane.GetRow(row).Fill(value);
        }

        return frame;
    }
}
