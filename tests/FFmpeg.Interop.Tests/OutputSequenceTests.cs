namespace FFmpeg.Interop.Tests;

/// <summary>What the calls read with <see langword="foreach"/> give, and what a loop left early leaves.</summary>
[TestClass]
public sealed class OutputSequenceTests(TestContext context)
{
    private const int Rate = 48000;

    [TestMethod]
    public void Decode_LoopLeftEarly_GivesTheRestWithTheNextCall()
    {
        TestNatives.Require();
        using Decoder decoder = PcmDecoder();
        using Packet packet = new();
        packet.CopyFrom([1, 0, 2, 0]);

        // Never enumerated: the frame waits in the decoder.
        _ = decoder.Decode(packet);
        packet.CopyFrom([3, 0]);

        List<int> counts = [];
        foreach (Frame frame in decoder.Decode(packet))
        {
            counts.Add(frame.SampleCount);
        }

        Assert.AreSequenceEqual([2, 1], counts);
    }

    [TestMethod]
    public void Decode_InputWaitsForAnUnreadLoop_ThrowsInsteadOfLosingIt()
    {
        TestNatives.Require();
        using Decoder decoder = PcmDecoder();
        using Packet packet = new();
        packet.CopyFrom([1, 0]);

        // Without anything received, FFmpeg stops taking input after a few packets.
        _ = Assert.ThrowsExactly<InvalidOperationException>(() =>
        {
            for (int i = 0; i < 10; i++)
            {
                _ = decoder.Decode(packet);
            }
        });

        decoder.Flush();
        int frames = 0;
        foreach (Frame _ in decoder.Decode(packet))
        {
            frames++;
        }

        Assert.AreEqual(1, frames, "Flush starts over");
    }

    [TestMethod]
    public void Decode_FramesShareOneObject_AndCloneKeepsOne()
    {
        TestNatives.Require();
        using Decoder decoder = PcmDecoder();
        using Packet packet = new();
        packet.CopyFrom([1, 0]);
        Frame? given = null;
        Frame? kept = null;
        foreach (Frame frame in decoder.Decode(packet))
        {
            given = frame;
            kept = frame.Clone();
        }

        packet.CopyFrom([2, 0]);
        foreach (Frame frame in decoder.Decode(packet))
        {
            Assert.AreSame(given, frame);
        }

        Assert.IsNotNull(kept);
        using (kept)
        {
            Assert.AreEqual(1, kept.GetSamples<short>()[0]);
        }
    }

    [TestMethod]
    public void SendEndOfStream_EncoderOutputWaits_Throws()
    {
        TestNatives.Require();
        using var encoder = Encoder.Create(
            Codec.FindEncoder("pcm_s16le"),
            new AudioEncoderOptions
            {
                SampleRate = Rate,
                ChannelLayout = ChannelLayout.Mono,
                SampleFormat = SampleFormat.S16,
            }
        );
        using var frame = Frame.CreateAudio(960, SampleFormat.S16, ChannelLayout.Mono, Rate);
        bool taken;
        do
        {
            taken = encoder.TrySend(frame);
        } while (taken);

        _ = Assert.ThrowsExactly<InvalidOperationException>(encoder.SendEndOfStream);
    }

    [TestMethod]
    public async Task ReadPackets_GivesWhatTryReadPacketGives()
    {
        string path = await TestMedia.ClipAsync("h264", context.CancellationToken);
        List<long?> expected = [];
        using (var reader = MediaReader.Open(path, cancellationToken: context.CancellationToken))
        using (Packet packet = new())
        {
            while (reader.TryReadPacket(packet, context.CancellationToken))
            {
                expected.Add(packet.DecodeTimestamp);
            }
        }

        List<long?> read = [];
        using (var reader = MediaReader.Open(path, cancellationToken: context.CancellationToken))
        {
            foreach (Packet packet in reader.ReadPackets(context.CancellationToken))
            {
                read.Add(packet.DecodeTimestamp);
            }
        }

        Assert.IsNotEmpty(read);
        Assert.AreSequenceEqual(expected, read);
    }

    [TestMethod]
    public void Filter_AndDrain_GiveEverySample()
    {
        TestNatives.Require();
        using var graph = FilterGraph.Audio(
            "aresample=24000",
            [new AudioFilterInput(Rate, SampleFormat.S16, ChannelLayout.Mono)],
            [SampleFormat.S16]
        );
        using var input = Frame.CreateAudio(960, SampleFormat.S16, ChannelLayout.Mono, Rate);
        input.PresentationTimestamp = 0;
        int samples = 0;
        foreach (Frame frame in graph.Filter(input))
        {
            samples += frame.SampleCount;
        }

        foreach (Frame frame in graph.Drain())
        {
            samples += frame.SampleCount;
        }

        Assert.AreEqual(480, samples);
    }

    [TestMethod]
    public void Filter_SeveralInputs_Throws()
    {
        TestNatives.Require();
        AudioFilterInput input = new(Rate, SampleFormat.S16, ChannelLayout.Mono);
        using var graph = FilterGraph.Audio("[in0][in1]amix", [input, input], [SampleFormat.S16]);
        using var frame = Frame.CreateAudio(960, SampleFormat.S16, ChannelLayout.Mono, Rate);

        _ = Assert.ThrowsExactly<InvalidOperationException>(() => graph.Filter(frame));
        _ = Assert.ThrowsExactly<InvalidOperationException>(() => graph.Drain());
    }

    [TestMethod]
    public void Resampler_Drain_GivesTheSamplesHeldBack()
    {
        TestNatives.Require();
        using Resampler resampler = new(
            ChannelLayout.Mono,
            SampleFormat.S16,
            Rate,
            ChannelLayout.Mono,
            SampleFormat.S16,
            24000
        );
        Span<short> output = stackalloc short[1024];

        int converted = resampler.Convert<short, short>(new short[960], output);
        Assert.AreEqual(0, resampler.Convert<short, short>([], output), "no input ends nothing");
        converted += resampler.Convert<short, short>(new short[960], output);
        converted += resampler.Drain(output);

        Assert.AreEqual(960, converted, 16);
    }

    [TestMethod]
    public void FramePool_Rent_GivesThePictureBackWhenDisposed()
    {
        TestNatives.Require();
        using FramePool pool = new();
        nint first = Rent();

        Assert.AreEqual(first, Rent());

        nint Rent()
        {
            using Frame frame = pool.Rent(64, 32, PixelFormat.Nv12);
            Assert.AreEqual(64, frame.Width);
            return (nint)frame.Native.data[0];
        }
    }

    private static Decoder PcmDecoder() =>
        Decoder.Create(
            Codec.FindDecoder("pcm_s16le"),
            new DecoderOptions { SampleRate = Rate, ChannelLayout = ChannelLayout.Mono }
        );
}
