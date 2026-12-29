using System.Collections.Immutable;

namespace FFmpeg.Interop.Tests;

/// <summary>The GPUs of this machine, by vendor, and what their drivers can do.</summary>
internal static class TestGpus
{
    internal static GpuAdapter Adapter(GpuVendor vendor)
    {
        ImmutableArray<GpuAdapter> adapters = GpuAdapter.Enumerate();
        GpuAdapter? adapter = adapters.FirstOrDefault(a => a.Vendor == vendor && !a.IsSoftware);
        Assert.IsNotNull(adapter, $"No {vendor} GPU among: {string.Join(", ", adapters)}.");
        return adapter;
    }

    // Rows that span vendors run wherever their API is; the vendor-specific suites are picked by the GPU
    // present, so a row for another vendor's GPU has nothing to run on.
    internal static void RequireAdapter(GpuVendor vendor)
    {
        if (!GpuAdapter.Enumerate().Any(a => a.Vendor == vendor && !a.IsSoftware))
        {
            Assert.Inconclusive($"No {vendor} GPU on this machine.");
        }
    }

    // A driver without D3D12 encoding for the codec has nothing to run on; the query has to agree with
    // the encoder, which then fails to open.
    [System.Runtime.Versioning.SupportedOSPlatform("windows10.0.10240")]
    internal static void RequireD3D12Encode(HardwareDevice device, string encoder, GpuVendor vendor)
    {
        var codec = Codec.FindEncoder(encoder);
        if (device.CanD3D12Encode(codec.Id))
        {
            return;
        }

        using var pool = HardwareFramePool.Create(
            device,
            PixelFormat.D3D12,
            PixelFormat.Nv12,
            640,
            360
        );
        _ = Assert.Throws<FFmpegException>(
            () =>
                Encoder.Create(
                    codec,
                    new VideoEncoderOptions
                    {
                        Width = 640,
                        Height = 360,
                        PixelFormat = PixelFormat.D3D12,
                        TimeBase = new(1, 30),
                        MaxBFrames = 0,
                        HardwareFrames = pool,
                    }
                ),
            "the encoder opened where the driver reported no D3D12 encoding"
        );
        Assert.Inconclusive($"The {vendor} GPU's driver has no D3D12 Video encode for {codec.Id}.");
    }

    internal static HardwareDeviceType DeviceType(string name) =>
        HardwareDeviceType.TryParse(name, out HardwareDeviceType type)
            ? type
            : throw new ArgumentException($"Unknown device type {name}.");
}
