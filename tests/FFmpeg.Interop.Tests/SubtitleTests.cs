using FFmpeg.Interop.Native;
using static FFmpeg.Interop.Native.LibAVCodec;

namespace FFmpeg.Interop.Tests;

/// <summary>Subtitles as texts from a file, and as pictures from FFmpeg's own DVD encoder.</summary>
[TestClass]
[TestCategory("Integration")]
public sealed class SubtitleTests(TestContext context)
{
    private const string Script = """
        1
        00:00:01,000 --> 00:00:02,500
        Hello, <i>world</i>
        second line

        2
        00:00:03,000 --> 00:00:04,000
        {Not} a style

        """;

    [TestInitialize]
    public void RequireNatives() => TestNatives.Require();

    [TestMethod]
    public void Decode_Texts_GivesTimesAndPlainText()
    {
        using MemoryStream file = new(System.Text.Encoding.UTF8.GetBytes(Script));
        using var reader = MediaReader.OpenStream(
            file,
            format: "srt",
            cancellationToken: context.CancellationToken
        );
        MediaStream stream = Checks.Required(reader.FindBestStream(MediaType.Subtitle));
        using SubtitleDecoder decoder = stream.CreateSubtitleDecoder();
        using Packet packet = new();
        List<Subtitle> subtitles = [];
        while (reader.TryReadPacket(packet, context.CancellationToken))
        {
            subtitles.Add(Checks.Required(decoder.Decode(packet)));
        }

        Assert.IsNull(decoder.Decode(packet: null), "nothing held back");
        Assert.HasCount(2, subtitles);
        Assert.AreEqual(TimeSpan.FromSeconds(1), subtitles[0].Start);
        Assert.AreEqual(TimeSpan.FromSeconds(2.5), subtitles[0].End);
        StyledSubtitle first = Assert.IsInstanceOfType<StyledSubtitle>(subtitles[0].Contents[0]);
        Assert.Contains(@"{\i1}world{\i0}", first.Event);
        Assert.AreEqual("Hello, world\nsecond line", first.Text);
        Assert.AreEqual(TimeSpan.FromSeconds(3), subtitles[1].Start);
        Assert.Contains("[V4+ Styles]", decoder.Header);
    }

    [TestMethod]
    [DataRow("0,0,Default,,0,0,0,,one, two", "one, two")]
    [DataRow(@"0,0,Default,,0,0,0,,{\b1}a{\b0}\Nb\hc\nd", "a\nb\u00A0c\nd")]
    [DataRow("0,0,Default,,0,0,0,,open { brace", "open { brace")]
    [DataRow("0,0,Default", "")]
    public void StyledSubtitle_Text_LeavesOutTheStyling(string line, string text) =>
        Assert.AreEqual(text, new StyledSubtitle(line).Text);

    [TestMethod]
    public void Decode_Pictures_GivesPixelsPaletteAndPlace()
    {
        uint[] palette = [0x00000000, 0xFFFFFFFF, 0xFF000000, 0xFF808080];
        byte[] pixels = new byte[16 * 8];
        for (int i = 0; i < pixels.Length; i++)
        {
            // A frame of one colour around stripes of two others.
            int x = i % 16;
            int y = i / 16;
            bool edge = x is 0 or 15 || y is 0 or 7;
            pixels[i] = edge ? (byte)1 : (byte)(2 + (x / 4 % 2));
        }

        (byte[] data, byte[] header) = EncodeDvd(pixels, palette, x: 40, y: 200);
        using var decoder = SubtitleDecoder.Create(
            Codec.FindDecoder("dvdsub"),
            new Rational(1, 1000),
            header
        );
        using Packet packet = new();
        packet.CopyFrom(data);
        packet.PresentationTimestamp = 2000;

        Subtitle subtitle = Checks.Required(decoder.Decode(packet));

        Assert.AreEqual(TimeSpan.FromSeconds(2), subtitle.Start);
        double end = Checks.Required(subtitle.End).TotalSeconds;
        Assert.AreEqual(3.5, end, 0.012, "shown for 1.5 s, which a DVD counts in 1024/90000 s");
        BitmapSubtitle picture = Assert.IsInstanceOfType<BitmapSubtitle>(
            subtitle.Contents.Single()
        );
        Assert.AreEqual((40, 200, 16, 8), (picture.X, picture.Y, picture.Width, picture.Height));
        Assert.AreSequenceEqual(
            pixels.Select(p => palette[p] & 0xFFFFFF),
            picture.Pixels.Select(p => picture.Palette[p] & 0xFFFFFF)
        );
    }

    [TestMethod]
    public void Create_ForAnotherKindOfCodec_Throws()
    {
        _ = Assert.ThrowsExactly<ArgumentException>(() =>
            SubtitleDecoder.Create(Codec.FindDecoder(CodecId.H264), new Rational(1, 1000))
        );
        _ = Assert.ThrowsExactly<ArgumentException>(() =>
            Decoder.Create(Codec.FindDecoder("dvdsub"))
        );
    }

    // FFmpeg has no text-to-picture path, so the packet comes from its encoder through the bindings.
    private static (byte[] Data, byte[] Header) EncodeDvd(
        byte[] pixels,
        uint[] palette,
        int x,
        int y
    )
    {
        // SAFETY: FFmpeg's objects are checked when made and freed once, at the end.
        unsafe
        {
            using Utf8 name = new("dvdsub");
            AVCodec* codec = Checks.NotNull(avcodec_find_encoder_by_name(name));
            AVCodecContext* encoder = Checks.NotNull(avcodec_alloc_context3(codec));
            try
            {
                encoder->width = 720;
                encoder->height = 576;
                encoder->time_base = new Rational(1, 1000);
                using Utf8 key = new("palette");
                using Utf8 colours = new(
                    string.Join(',', palette.Concat(new uint[12]).Select(c => $"{c & 0xFFFFFF:x6}"))
                );
                Checks.Check(LibAVUtil.av_opt_set(encoder->priv_data, key, colours, 0));
                Checks.Check(avcodec_open2(encoder, codec, options: null));

                fixed (byte* image = pixels)
                {
                    fixed (uint* entries = palette)
                    {
                        AVSubtitleRect rect = default;
                        rect.type = AVSubtitleType.SUBTITLE_BITMAP;
                        rect.x = x;
                        rect.y = y;
                        rect.w = 16;
                        rect.h = 8;
                        rect.nb_colors = palette.Length;
                        rect.data[0] = image;
                        rect.data[1] = (byte*)entries;
                        rect.linesize[0] = 16;
                        AVSubtitleRect* rects = &rect;
                        AVSubtitle subtitle = default;
                        subtitle.num_rects = 1;
                        subtitle.rects = &rects;
                        subtitle.end_display_time = 1500;
                        byte[] output = new byte[4096];
                        fixed (byte* written = output)
                        {
                            int size = Checks.Check(
                                avcodec_encode_subtitle(encoder, written, output.Length, &subtitle)
                            );
                            return (
                                output[..size],
                                new ReadOnlySpan<byte>(
                                    encoder->extradata,
                                    encoder->extradata_size
                                ).ToArray()
                            );
                        }
                    }
                }
            }
            finally
            {
                avcodec_free_context(&encoder);
            }
        }
    }
}
