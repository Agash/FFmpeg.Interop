using System.Globalization;
using System.Text.Json;

namespace FFmpeg.Interop.Tests;

/// <summary>
/// Encodes the test clip on a GPU, reads the output back with ffprobe and measures it against the source with
/// the ffmpeg tool.
/// </summary>
internal static class HardwareEncode
{
    internal static async Task OnGpuAsync(
        string encoder,
        GpuVendor vendor,
        string deviceType,
        EncoderInput input,
        CancellationToken cancellationToken
    )
    {
        using var device = HardwareDevice.CreateForAdapter(
            TestGpus.DeviceType(deviceType),
            TestGpus.Adapter(vendor)
        );
        await OnDeviceAsync(encoder, device, input, cancellationToken: cancellationToken);
    }

    // trimmedRows encodes a picture that many rows shorter than the textures holding it.
    internal static async Task OnDeviceAsync(
        string encoderName,
        HardwareDevice device,
        EncoderInput input,
        int trimmedRows = 0,
        CancellationToken cancellationToken = default
    )
    {
        int height = TestMedia.Height - trimmedRows;
        string raw = await TestMedia.RawVideoAsync("nv12", cancellationToken);
        byte[] video = await File.ReadAllBytesAsync(raw, cancellationToken);
        using Scratch scratch = new();
        // MPEG-TS carries parameter sets in band, as the D3D12 encoders produce them: FFmpeg 9's D3D12
        // encoders never fill extradata for a global header, so Matroska and MP4 refuse their output.
        string output = scratch["hardware.ts"];
        using (var feed = EncoderFeed.Create(input, device, height))
        {
            Encode(encoderName, device, feed, height, video, output, cancellationToken);
            feed.Drained();
        }

        JsonElement probed = (
            await FFmpegCli.FFprobeAsync(
                cancellationToken,
                "-count_frames",
                "-select_streams",
                "v:0",
                "-show_entries",
                "stream=codec_name,width,height,nb_read_frames",
                output
            )
        ).GetProperty("streams")[0];
        Assert.AreEqual(
            encoderName[..encoderName.IndexOf('_', StringComparison.Ordinal)],
            probed.GetProperty("codec_name").GetString()
        );
        Assert.AreEqual(TestMedia.Width, probed.GetProperty("width").GetInt32());
        Assert.AreEqual(height, probed.GetProperty("height").GetInt32());
        Assert.AreEqual(
            $"{TestMedia.FrameCount}",
            probed.GetProperty("nb_read_frames").GetString()
        );

        double psnr = await FFmpegCli.PsnrAsync(
            ["-i", output],
            FFmpegCli.RawVideoInput(raw, "nv12", TestMedia.Width, TestMedia.Height),
            cancellationToken,
            trimmedRows == 0
                ? null
                : string.Create(
                    CultureInfo.InvariantCulture,
                    $"crop={TestMedia.Width}:{height}:0:0"
                )
        );
        Assert.IsGreaterThan(
            35.0,
            psnr,
            string.Create(
                CultureInfo.InvariantCulture,
                $"{encoderName}: PSNR {psnr:F1} dB against the source."
            )
        );
    }

    private static void Encode(
        string encoderName,
        HardwareDevice device,
        EncoderFeed feed,
        int height,
        byte[] video,
        string output,
        CancellationToken cancellationToken
    )
    {
        const int FrameSize = TestMedia.Width * TestMedia.Height * 3 / 2;
        using var writer = MediaWriter.Create(output);
        using var encoder = Encoder.Create(
            Codec.FindEncoder(encoderName),
            new VideoEncoderOptions
            {
                Width = TestMedia.Width,
                Height = height,
                PixelFormat = feed.Pool?.Format ?? PixelFormat.Nv12,
                TimeBase = new(1, TestMedia.FrameRate),
                FrameRate = new(TestMedia.FrameRate, 1),
                BitRate = 4_000_000,
                MaxBFrames = 0,
                HardwareFrames = feed.Pool,
                HardwareDevice = feed.Pool is null ? device : null,
                GlobalHeader = writer.RequiresGlobalHeader,
            }
        );
        using Packet packet = new();
        int stream = writer.AddStream(encoder);
        writer.WriteHeader(cancellationToken: cancellationToken);
        for (int i = 0; i < TestMedia.FrameCount; i++)
        {
            using var picture = Frame.WrapImage(
                video.AsMemory(i * FrameSize, FrameSize),
                TestMedia.Width,
                TestMedia.Height,
                PixelFormat.Nv12
            );
            Frame fed = feed.Feed(picture);
            fed.PresentationTimestamp = i;
            foreach (Packet encoded in encoder.Encode(fed, packet))
            {
                writer.Write(encoded, stream, cancellationToken);
            }
        }

        foreach (Packet encoded in encoder.Encode(frame: null, packet))
        {
            writer.Write(encoded, stream, cancellationToken);
        }

        writer.Complete(cancellationToken);
    }
}
