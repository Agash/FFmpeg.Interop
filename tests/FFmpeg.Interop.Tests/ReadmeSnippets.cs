namespace FFmpeg.Interop.Tests;

// Every C# snippet in README.md, compiled here: ReadmeTests checks that the README shows exactly
// these lines, so a snippet that stops compiling fails the build instead of misleading a reader.
internal static class ReadmeSnippets
{
    public static void Decoding()
    {
        using var reader = MediaReader.Open("clip.mkv");
        MediaStream video = reader.FindBestStream(MediaType.Video)
            ?? throw new InvalidDataException("clip.mkv has no video.");
        using Decoder decoder = video.CreateDecoder();
        using Packet packet = new();
        using Frame frame = new();

        while (reader.TryReadPacket(packet))
        {
            foreach (Frame decoded in decoder.Decode(packet, frame))
            {
                Show(decoded);
            }
        }

        // The decoder still holds the last pictures.
        foreach (Frame decoded in decoder.Decode(packet: null, frame))
        {
            Show(decoded);
        }

        static void Show(Frame decoded)
        {
            // A row is a ReadOnlySpan<byte> into FFmpeg's buffer.
            ReadOnlySpan<byte> firstRow = decoded.GetPlane(0).GetRow(0);
            Console.WriteLine(firstRow[0]);
        }
    }

    public static void Hardware(MediaStream video)
    {
        GpuAdapter gpu = GpuAdapter.Enumerate().First(a => a.Vendor == GpuVendor.Nvidia);

        using var cuda = HardwareDevice.CreateForAdapter(HardwareDeviceType.Cuda, gpu);
        using Decoder decoder = video.CreateDecoder(
            options: new DecoderOptions { HardwareDevice = cuda }
        );
    }

    public static void Remuxing()
    {
        using var reader = MediaReader.Open("in.mp4");
        using var writer = MediaWriter.Create("out.mkv");
        int[] streams = [.. reader.Streams.Select(writer.AddStream)];
        writer.SetMetadata("title", "Remuxed");
        writer.WriteHeader();

        using Packet packet = new();
        while (reader.TryReadPacket(packet))
        {
            writer.Write(packet, streams[packet.StreamIndex]);
        }

        writer.Complete();
    }

    public static void Filtering(Frame decoded, Frame scaled)
    {
        using var graph = FilterGraph.Video(
            "yadif,scale=1280:720",
            [new VideoFilterInput(1920, 1080, PixelFormat.Yuv420P, new Rational(1, 30))],
            [PixelFormat.Nv12]
        );

        graph.Send(decoded);
        while (graph.Receive(scaled) == CodecStatus.Available)
        {
            // scaled is deinterlaced 1280x720 NV12, timed in its own TimeBase.
        }
    }

    public static void Subtitles(MediaStream stream, Packet packet)
    {
        using SubtitleDecoder decoder = stream.CreateSubtitleDecoder();
        if (decoder.Decode(packet) is { } subtitle)
        {
            foreach (SubtitleContent content in subtitle.Contents)
            {
                string line = content switch
                {
                    PlainSubtitle plain => plain.Text,
                    StyledSubtitle styled => styled.Text,
                    BitmapSubtitle => "(a picture)",
                };
                Console.WriteLine(line);
            }
        }
    }

    public static void FilteringOnTheGpu(Frame decoded, HardwareDevice cuda)
    {
        using var graph = FilterGraph.Video(
            "scale_cuda=1280:720",
            [VideoFilterInput.Of(decoded, HardwareFramePool.Of(decoded))],
            options: new FilterGraphOptions { HardwareDevice = cuda }
        );
    }
}
