using System.Globalization;
using System.Text.Json;

namespace FFmpeg.Interop.Tests;

/// <summary>
/// Decoding and encoding on one GPU, with the pictures never leaving it.
/// </summary>
[TestClass]
[TestCategory("Integration")]
[TestCategory("RequiresGpu")]
public sealed class HardwareTranscodeTests(TestContext context)
{
    [TestInitialize]
    public void RequireNatives() => TestNatives.Require();

    // The transcodes never leave the GPU: the encoder takes the decoder's surfaces through the decoder's
    // own frame pool.
    [TestMethod]
    [TestCategory("RequiresNvidia")]
    [DataRow("h264", "cuda", "hevc_nvenc")]
    [DataRow("av1", "cuda", "h264_nvenc")]
    [DataRow("h264", "d3d11va", "hevc_nvenc")]
    [DataRow("h264", "d3d12va", "hevc_d3d12va")]
    [DataRow("hevc", "vulkan", "h264_vulkan")]
    public Task NvidiaTranscode_StaysOnTheGpu(string clip, string deviceType, string encoder) =>
        AssertGpuTranscodeAsync(clip, GpuVendor.Nvidia, deviceType, encoder);

    [TestMethod]
    [TestCategory("RequiresAmf")]
    [DataRow("h264", "d3d11va", "hevc_amf")]
    public Task AmfTranscode_StaysOnTheGpu(string clip, string deviceType, string encoder) =>
        AssertGpuTranscodeAsync(clip, GpuVendor.Amd, deviceType, encoder);

    [TestMethod]
    [TestCategory("RequiresVaapi")]
    [OSCondition(OperatingSystems.Linux)]
    [DataRow("h264", "vaapi", "hevc_vaapi")]
    public Task VaapiTranscode_StaysOnTheGpu(string clip, string deviceType, string encoder) =>
        AssertGpuTranscodeAsync(clip, GpuVendor.Amd, deviceType, encoder);

    private async Task AssertGpuTranscodeAsync(
        string clip,
        GpuVendor vendor,
        string deviceType,
        string encoderName
    )
    {
        CancellationToken cancellationToken = context.CancellationToken;
        string path = await TestMedia.ClipAsync(clip, cancellationToken);
        using Scratch scratch = new();
        string output = scratch["transcoded.ts"];

        using var device = HardwareDevice.CreateForAdapter(
            TestGpus.DeviceType(deviceType),
            TestGpus.Adapter(vendor)
        );
        int frames = 0;
        using (var reader = MediaReader.Open(path, cancellationToken: context.CancellationToken))
        using (
            Decoder decoder = reader
                .Streams[0]
                .CreateDecoder(options: new DecoderOptions { HardwareDevice = device })
        )
        using (var writer = MediaWriter.Create(output))
        using (Packet input = new())
        using (Packet encoded = new())
        using (Frame frame = new())
        {
            Encoder? encoder = null;
            HardwareFramePool? pool = null;
            int stream = -1;
            try
            {
                void Encode(Frame? decoded)
                {
                    if (decoded is not null && encoder is null)
                    {
                        // The encoder is opened on the first decoded surface, sharing the decoder's pool.
                        pool = HardwareFramePool.Of(decoded);
                        encoder = Encoder.Create(
                            Codec.FindEncoder(encoderName),
                            new VideoEncoderOptions
                            {
                                Width = decoded.Width,
                                Height = decoded.Height,
                                PixelFormat = decoded.PixelFormat,
                                TimeBase = reader.Streams[0].TimeBase,
                                FrameRate = new(TestMedia.FrameRate, 1),
                                BitRate = 4_000_000,
                                MaxBFrames = 0,
                                HardwareFrames = pool,
                                GlobalHeader = writer.RequiresGlobalHeader,
                            }
                        );
                        stream = writer.AddStream(encoder);
                        writer.WriteHeader(cancellationToken: context.CancellationToken);
                    }

                    if (decoded is not null)
                    {
                        Assert.IsTrue(
                            decoded.IsHardwareFrame,
                            "The decoder handed back a system-memory frame."
                        );
                        frames++;
                    }

                    Assert.IsNotNull(encoder, "The decoder produced nothing.");
                    foreach (Packet packet in encoder.Encode(decoded, encoded))
                    {
                        writer.Write(packet, stream, context.CancellationToken);
                    }
                }

                while (reader.TryReadPacket(input, context.CancellationToken))
                {
                    foreach (Frame decoded in decoder.Decode(input, frame))
                    {
                        Encode(decoded);
                    }
                }

                foreach (Frame decoded in decoder.Decode(packet: null, frame))
                {
                    Encode(decoded);
                }

                Encode(decoded: null);
                writer.Complete(context.CancellationToken);
            }
            finally
            {
                encoder?.Dispose();
                pool?.Dispose();
            }
        }

        Assert.AreEqual(TestMedia.FrameCount, frames);
        JsonElement probed = (
            await FFmpegCli.FFprobeAsync(
                cancellationToken,
                "-count_frames",
                "-select_streams",
                "v:0",
                "-show_entries",
                "stream=codec_name,nb_read_frames",
                output
            )
        ).GetProperty("streams")[0];
        Assert.AreEqual(
            encoderName[..encoderName.IndexOf('_', StringComparison.Ordinal)],
            probed.GetProperty("codec_name").GetString()
        );
        Assert.AreEqual(
            $"{TestMedia.FrameCount}",
            probed.GetProperty("nb_read_frames").GetString()
        );

        double psnr = await FFmpegCli.PsnrAsync(["-i", output], ["-i", path], cancellationToken);
        Assert.IsGreaterThan(
            35.0,
            psnr,
            string.Create(
                CultureInfo.InvariantCulture,
                $"PSNR {psnr:F1} dB of the transcode against its input."
            )
        );
    }
}
