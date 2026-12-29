namespace FFmpeg.Interop.Tests;

/// <summary>Raw elementary streams cut into frames, against the packets libavformat's own demuxer gives.</summary>
[TestClass]
[TestCategory("Integration")]
public sealed class PacketParserTests(TestContext context)
{
    [TestInitialize]
    public void RequireNatives() => TestNatives.Require();

    [TestMethod]
    [DataRow(1)]
    [DataRow(777)]
    [DataRow(1_000_000)]
    public async Task TryRead_PiecesOfAnySize_GivesTheDemuxersPackets(int piece)
    {
        string path = await RawH264Async();
        List<(string Hash, bool Key)> expected = [];
        using (
            var reader = MediaReader.Open(
                path,
                format: "h264",
                cancellationToken: context.CancellationToken
            )
        )
        {
            using Packet read = new();
            while (reader.TryReadPacket(read, context.CancellationToken))
            {
                expected.Add((Hash(read), read.IsKeyFrame));
            }
        }

        byte[] stream = await File.ReadAllBytesAsync(path, context.CancellationToken);
        using PacketParser parser = new(CodecId.H264);
        using Packet packet = new();
        List<(string Hash, bool Key)> parsed = [];
        for (int offset = 0; offset < stream.Length; offset += piece)
        {
            parser.Append(stream.AsSpan(offset, Math.Min(piece, stream.Length - offset)));
            Drain();
        }

        parser.CompleteInput();
        Drain();

        Assert.HasCount(TestMedia.FrameCount, parsed);
        Assert.AreSequenceEqual(expected, parsed);

        void Drain()
        {
            while (parser.TryRead(packet))
            {
                parsed.Add((Hash(packet), packet.IsKeyFrame));
            }
        }
    }

    [TestMethod]
    public async Task TryRead_TimestampsOfAPiece_GoToTheFrameThatStartsInIt()
    {
        string path = await RawH264Async();
        List<byte[]> frames = [];
        using (
            var reader = MediaReader.Open(
                path,
                format: "h264",
                cancellationToken: context.CancellationToken
            )
        )
        {
            using Packet read = new();
            while (reader.TryReadPacket(read, context.CancellationToken))
            {
                frames.Add(read.Data.ToArray());
            }
        }

        Rational timeBase = new(1, 90000);
        using PacketParser parser = new(CodecId.H264, timeBase);
        using Packet packet = new();
        List<long?> timestamps = [];
        for (int i = 0; i < frames.Count; i++)
        {
            parser.Append(frames[i], presentationTimestamp: i * 3000, decodeTimestamp: i * 3000);
            Drain();
        }

        parser.CompleteInput();
        Drain();

        Assert.AreSequenceEqual(
            Enumerable.Range(0, frames.Count).Select(i => (long?)(i * 3000)),
            timestamps
        );

        void Drain()
        {
            while (parser.TryRead(packet))
            {
                Assert.AreEqual(timeBase, packet.TimeBase);
                Assert.AreEqual(packet.PresentationTimestamp, packet.DecodeTimestamp);
                timestamps.Add(packet.PresentationTimestamp);
            }
        }
    }

    [TestMethod]
    public void Append_BeforeTheLastPieceIsRead_Throws()
    {
        using PacketParser parser = new(CodecId.H264);
        parser.Append([0, 0, 0, 1]);

        _ = Assert.ThrowsExactly<InvalidOperationException>(() => parser.Append([1]));
    }

    [TestMethod]
    public void Constructor_FormatWithoutAParser_Throws() =>
        _ = Assert.ThrowsExactly<NotSupportedException>(() => new PacketParser(CodecId.PcmS16LE));

    private static string Hash(Packet packet) =>
        Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(packet.Data));

    private async Task<string> RawH264Async()
    {
        string clip = await TestMedia.ClipAsync("h264", context.CancellationToken);
        string path = TestMedia.PathOf("parser.h264");
        if (!File.Exists(path))
        {
            _ = await FFmpegCli.FFmpegAsync(
                context.CancellationToken,
                ["-i", clip, "-map", "0:v", "-c", "copy", "-f", "h264", path]
            );
        }

        return path;
    }
}
