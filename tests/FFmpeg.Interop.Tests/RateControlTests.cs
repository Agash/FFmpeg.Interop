using System.Globalization;

namespace FFmpeg.Interop.Tests;

/// <summary>
/// A rate changed while the encoder runs, as congestion control needs it: the frames that follow take the
/// new rate, no key frame is spent on it, and the stream still decodes.
/// </summary>
[TestClass]
[TestCategory("Integration")]
public sealed class RateControlTests(TestContext context)
{
    private const int Width = 640;
    private const int Height = 360;
    private const int Rate = 30;
    private const int Step = 90;
    private const long High = 6_000_000;
    private const long Low = 1_000_000;
    private const long Higher = 8_000_000;

    [TestInitialize]
    public void RequireNatives() => TestNatives.Require();

    [TestMethod]
    [DataRow("libopenh264")]
    [DataRow("libaom-av1")]
    public void Software_TakesTheNewRate(string encoder) =>
        AssertRateFollows(encoder, device: null, pool: null);

    [TestMethod]
    [TestCategory("RequiresGpu")]
    [TestCategory("RequiresNvidia")]
    [DataRow("h264_nvenc")]
    [DataRow("hevc_nvenc")]
    public void Nvenc_TakesTheNewRate(string encoder)
    {
        using HardwareDevice device = Device(HardwareDeviceType.Cuda, GpuVendor.Nvidia);
        AssertRateFollows(encoder, device, pool: null);
    }

    [TestMethod]
    [TestCategory("RequiresGpu")]
    [TestCategory("RequiresAmf")]
    [DataRow("h264_amf")]
    [DataRow("hevc_amf")]
    public void Amf_TakesTheNewRate(string encoder)
    {
        using HardwareDevice device = Device(HardwareDeviceType.D3D11VA, GpuVendor.Amd);
        AssertRateFollows(encoder, device, pool: null);
    }

    [TestMethod]
    [TestCategory("RequiresGpu")]
    [TestCategory("RequiresQsv")]
    [DataRow("h264_qsv")]
    [DataRow("hevc_qsv")]
    public void Qsv_TakesTheNewRate(string encoder)
    {
        using HardwareDevice device = Device(HardwareDeviceType.Qsv, GpuVendor.Intel);
        AssertRateFollows(encoder, device, pool: null);
    }

    [TestMethod]
    [TestCategory("RequiresGpu")]
    [OSCondition(OperatingSystems.Windows)]
    [DataRow("h264_d3d12va", GpuVendor.Nvidia)]
    [DataRow("hevc_d3d12va", GpuVendor.Nvidia)]
    [DataRow("h264_d3d12va", GpuVendor.Amd)]
    [DataRow("hevc_d3d12va", GpuVendor.Amd)]
    [DataRow("h264_d3d12va", GpuVendor.Intel)]
    [DataRow("hevc_d3d12va", GpuVendor.Intel)]
    [System.Runtime.Versioning.SupportedOSPlatform("windows10.0.10240")]
    public void D3D12_TakesTheNewRate(string encoder, GpuVendor vendor)
    {
        using HardwareDevice device = Device(HardwareDeviceType.D3D12VA, vendor);
        TestGpus.RequireD3D12Encode(device, encoder, vendor);
        AssertOnSurfaces(encoder, device);
    }

    [TestMethod]
    [TestCategory("RequiresGpu")]
    [TestCategory("RequiresVulkan")]
    [DataRow("h264_vulkan", GpuVendor.Nvidia)]
    [DataRow("hevc_vulkan", GpuVendor.Nvidia)]
    [DataRow("h264_vulkan", GpuVendor.Amd)]
    [DataRow("hevc_vulkan", GpuVendor.Amd)]
    public void Vulkan_TakesTheNewRate(string encoder, GpuVendor vendor)
    {
        using HardwareDevice device = Device(HardwareDeviceType.Vulkan, vendor);
        CodecId codec = Codec.FindEncoder(encoder).Id;
        if (!device.CanVulkanEncode(codec))
        {
            Assert.Inconclusive($"The {vendor} GPU's driver has no Vulkan encode for {codec}.");
        }

        AssertOnSurfaces(encoder, device);
    }

    [TestMethod]
    [TestCategory("RequiresGpu")]
    [TestCategory("RequiresVaapi")]
    [OSCondition(OperatingSystems.Linux)]
    [DataRow("h264_vaapi")]
    [DataRow("hevc_vaapi")]
    public void Vaapi_TakesTheNewRate(string encoder)
    {
        using HardwareDevice device = Device(HardwareDeviceType.Vaapi, GpuVendor.Amd);
        AssertOnSurfaces(encoder, device);
    }

    [TestMethod]
    [TestCategory("RequiresGpu")]
    [TestCategory("RequiresVideoToolbox")]
    [OSCondition(OperatingSystems.OSX)]
    [DataRow("h264_videotoolbox")]
    [DataRow("hevc_videotoolbox")]
    public void VideoToolbox_TakesTheNewRate(string encoder) =>
        AssertRateFollows(encoder, device: null, pool: null);

    // An encoder that reads its rate only when opened says so, and stays as it was.
    [TestMethod]
    public void TrySetRateControl_OnAnEncoderThatReadsItOnce_IsFalse()
    {
        using var encoder = Encoder.Create(
            Codec.FindEncoder("mpeg4"),
            Options(
                PixelFormat.Yuv420P,
                device: null,
                pool: null,
                new() { ["strict"] = "unofficial" }
            )
        );

        Assert.IsFalse(encoder.SupportsRateControlChanges);
        Assert.IsFalse(encoder.TrySetRateControl(Low));
        Assert.AreEqual(High, encoder.BitRate);
    }

    [TestMethod]
    public void TrySetRateControl_Arguments_AreChecked()
    {
        using var encoder = Encoder.Create(
            Codec.FindEncoder("libopenh264"),
            Options(PixelFormat.Yuv420P, device: null, pool: null, [])
        );

        Assert.IsTrue(encoder.TrySetRateControl(300_000, 400_000, 200_000));
        Assert.AreEqual(300_000, encoder.BitRate);
        _ = Assert.ThrowsExactly<ArgumentOutOfRangeException>(() => encoder.TrySetRateControl(0));
        _ = Assert.ThrowsExactly<ArgumentOutOfRangeException>(() =>
            encoder.TrySetRateControl(300_000, maxRate: 100_000)
        );
        _ = Assert.ThrowsExactly<ArgumentOutOfRangeException>(() =>
            encoder.TrySetRateControl(300_000, bufferSize: 0)
        );
    }

    private static HardwareDevice Device(HardwareDeviceType type, GpuVendor vendor)
    {
        TestGpus.RequireAdapter(vendor);
        return HardwareDevice.CreateForAdapter(type, TestGpus.Adapter(vendor));
    }

    // Noise over a flat picture: it compresses badly enough that the output size follows the rate
    // control, and stays within what every encoder can reach at the low rate.
    private static Frame Picture(PixelFormat format, int index)
    {
        Random noise = new(index);
        Frame frame = new();
        frame.AllocateVideo(Width, Height, format);
        ImagePlane luma = frame.GetWritablePlane(0);
        for (int row = 0; row < luma.Height; row++)
        {
            Span<byte> pixels = luma.GetRow(row);
            noise.NextBytes(pixels);
            foreach (ref byte pixel in pixels)
            {
                pixel = (byte)(100 + (pixel & 31));
            }
        }

        for (int plane = 1; plane < (format == PixelFormat.Nv12 ? 2 : 3); plane++)
        {
            ImagePlane chroma = frame.GetWritablePlane(plane);
            for (int row = 0; row < chroma.Height; row++)
            {
                chroma.GetRow(row).Fill(128);
            }
        }

        return frame;
    }

    private static VideoEncoderOptions Options(
        PixelFormat format,
        HardwareDevice? device,
        HardwareFramePool? pool,
        Dictionary<string, string> codecOptions
    ) =>
        new()
        {
            Width = Width,
            Height = Height,
            PixelFormat = format,
            TimeBase = new(1, Rate),
            FrameRate = new(Rate, 1),
            BitRate = High,
            MaxRate = High,
            BufferSize = (int)(High / 2),
            GopSize = 100 * Rate,
            MaxBFrames = 0,
            LowDelay = true,
            HardwareDevice = device,
            HardwareFrames = pool,
            CodecOptions = codecOptions,
        };

    private static Dictionary<string, string> CodecOptions(string name) =>
        name switch
        {
            "h264_nvenc" or "hevc_nvenc" => new() { ["rc"] = "cbr", ["tune"] = "ull" },
            "h264_qsv" or "hevc_qsv" => new() { ["preset"] = "veryfast", ["async_depth"] = "1" },
            "h264_amf" or "hevc_amf" => new() { ["rc"] = "cbr", ["usage"] = "ultralowlatency" },
            "h264_d3d12va" or "hevc_d3d12va" => new() { ["rc_mode"] = "CBR" },
            "h264_vulkan" or "hevc_vulkan" => new() { ["rc_mode"] = "cbr", ["tune"] = "ull" },
            "h264_vaapi" or "hevc_vaapi" => new() { ["rc_mode"] = "CBR", ["async_depth"] = "1" },
            "h264_videotoolbox" or "hevc_videotoolbox" => new() { ["realtime"] = "1" },
            "libopenh264" => new() { ["rc_mode"] = "bitrate", ["allow_skip_frames"] = "0" },
            "libaom-av1" => new() { ["usage"] = "realtime", ["cpu-used"] = "8" },
            _ => [],
        };

    private void AssertOnSurfaces(string encoder, HardwareDevice device)
    {
        using var pool = HardwareFramePool.Create(
            device,
            device.SurfaceFormat,
            PixelFormat.Nv12,
            Width,
            Height
        );
        AssertRateFollows(encoder, device: null, pool);
    }

    // Three seconds at the high rate, three at the low one, three above what the encoder opened with; the last
    // second of each is measured, since some rate controls take two to settle even on a freshly opened encoder.
    private void AssertRateFollows(string name, HardwareDevice? device, HardwareFramePool? pool)
    {
        var codec = Codec.FindEncoder(name);
        PixelFormat input = name is "libopenh264" or "libaom-av1"
            ? PixelFormat.Yuv420P
            : PixelFormat.Nv12;
        using var encoder = Encoder.Create(
            codec,
            Options(pool?.Format ?? input, device, pool, CodecOptions(name))
        );
        using var decoder = Decoder.Create(Codec.FindDecoder(codec.Id));
        using Packet packet = new();
        using Frame decoded = new();
        using Frame surface = new();
        long[] bytes = new long[3];
        List<long> keyFrames = [];
        int decodedFrames = 0;

        Assert.IsTrue(encoder.SupportsRateControlChanges, $"{name} declares no rate change.");
        for (int i = 0; i < 3 * Step; i++)
        {
            if (i is Step or (2 * Step))
            {
                long rate = i == Step ? Low : Higher;
                if (!encoder.TrySetRateControl(rate, rate, (int)(rate / 2)))
                {
                    Assert.Inconclusive($"{name}'s driver takes a rate only when opened.");
                }

                Assert.AreEqual(rate, encoder.BitRate);
            }

            using Frame picture = Picture(input, i);
            Frame fed = picture;
            if (pool is not null)
            {
                pool.Upload(picture, surface);
                fed = surface;
            }

            fed.PresentationTimestamp = i;
            foreach (Packet encoded in encoder.Encode(fed, packet))
            {
                Take(encoded);
            }
        }

        foreach (Packet encoded in encoder.Encode(frame: null, packet))
        {
            Take(encoded);
        }

        foreach (Frame _ in decoder.Decode(packet: null, decoded))
        {
            decodedFrames++;
        }

        string rates = string.Join(
            ", ",
            bytes.Select(static sum =>
                string.Create(CultureInfo.InvariantCulture, $"{sum * 8.0 / 1e6:F2} Mb/s")
            )
        );
        context.WriteLine($"{name}: {rates}; key frames at {string.Join(", ", keyFrames)}");
        Assert.AreEqual(3 * Step, decodedFrames, "the stream lost frames across the changes");
        // OpenH264 places key frames of its own where it sees a scene change, which noise is full of.
        Assert.IsFalse(
            keyFrames.Exists(static at => at >= Step && at % Step < 5),
            $"A change was paid with a key frame: {string.Join(", ", keyFrames)}."
        );
        Assert.IsGreaterThan(2.0, bytes[0] / (double)bytes[1], $"The rate did not drop: {rates}.");
        Assert.IsGreaterThan(2.0, bytes[2] / (double)bytes[1], $"The rate did not rise: {rates}.");

        void Take(Packet encoded)
        {
            long timestamp = encoded.PresentationTimestamp ?? -1;
            (long step, long position) = Math.DivRem(timestamp, Step);
            if (position >= Step - Rate)
            {
                bytes[step] += encoded.Size;
            }

            if (encoded.IsKeyFrame)
            {
                keyFrames.Add(timestamp);
            }

            foreach (Frame _ in decoder.Decode(encoded, decoded))
            {
                decodedFrames++;
            }
        }
    }
}
