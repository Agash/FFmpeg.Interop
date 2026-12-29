using System.Collections.Immutable;
using System.Globalization;

namespace FFmpeg.Interop.Tests;

[TestClass]
public sealed class GpuAdapterTests(TestContext context)
{
    [TestMethod]
    [DataRow(0x10DE, GpuVendor.Nvidia)]
    [DataRow(0x1002, GpuVendor.Amd)]
    [DataRow(0x1022, GpuVendor.Amd)]
    [DataRow(0x8086, GpuVendor.Intel)]
    [DataRow(0x106B, GpuVendor.Apple)]
    [DataRow(0x5143, GpuVendor.Qualcomm)]
    [DataRow(0x1414, GpuVendor.Microsoft)]
    [DataRow(0x1234, GpuVendor.Other)]
    public void Vendor_FollowsThePciVendorId(int vendorId, GpuVendor expected) =>
        Assert.AreEqual(expected, new GpuAdapter { Name = "gpu", VendorId = vendorId }.Vendor);

    [TestMethod]
    public void Vendor_AppleGpuWithoutPci_IsRecognisedByName()
    {
        Assert.AreEqual(GpuVendor.Apple, new GpuAdapter { Name = "Apple GPU" }.Vendor);
        Assert.AreEqual(
            "NVIDIA GeForce RTX 3060 (10de:2503)",
            new GpuAdapter
            {
                Name = "NVIDIA GeForce RTX 3060",
                VendorId = 0x10DE,
                DeviceId = 0x2503,
            }.ToString()
        );
    }

    [TestMethod]
    public void Enumerate_ListsThisMachinesAdaptersWithTheirPlatformIdentity()
    {
        ImmutableArray<GpuAdapter> adapters = GpuAdapter.Enumerate();

        if (OperatingSystem.IsWindows())
        {
            // Every Windows machine has at least the Basic Render Driver; DXGI numbers adapters 0..n.
            Assert.IsGreaterThanOrEqualTo(1, adapters.Length);
            Assert.AreSequenceEqual(
                Enumerable.Range(0, adapters.Length),
                adapters.Select(a => Checks.Required(a.DxgiIndex))
            );
            Assert.IsTrue(adapters.All(a => a.Luid is not null && !string.IsNullOrEmpty(a.Name)));
        }
        else if (OperatingSystem.IsMacOS())
        {
            Assert.AreEqual(GpuVendor.Apple, adapters.Single().Vendor);
        }
        else
        {
            Assert.IsTrue(
                adapters.All(a =>
                    Checks
                        .Required(a.RenderNode)
                        .StartsWith("/dev/dri/renderD", StringComparison.Ordinal)
                )
            );
        }
    }

    [TestMethod]
    public async Task EnumerateRenderNodes_ReadsPciIdsAndSkipsWhatIsNotARenderNode()
    {
        using Scratch scratch = new();
        string drm = scratch["drm"];
        await MakeNodeAsync(drm, "renderD129", "0x10de\n", "0x2503\n");
        await MakeNodeAsync(drm, "renderD128", "0x1002\n", "0x1638\n");
        await MakeNodeAsync(drm, "renderD130", vendor: null, device: null);
        _ = Directory.CreateDirectory(Path.Combine(drm, "card0"));

        List<GpuAdapter> adapters = GpuAdapter.EnumerateRenderNodes(drm);

        Assert.AreSequenceEqual(
            ["/dev/dri/renderD128", "/dev/dri/renderD129", "/dev/dri/renderD130"],
            adapters.Select(a => a.RenderNode)
        );
        Assert.AreEqual(GpuVendor.Amd, adapters[0].Vendor);
        Assert.AreEqual(0x1638, adapters[0].DeviceId);
        Assert.AreEqual(GpuVendor.Nvidia, adapters[1].Vendor);
        Assert.AreEqual(0, adapters[2].VendorId, "A platform GPU has no PCI identity.");
        Assert.IsEmpty(GpuAdapter.EnumerateRenderNodes(scratch["missing"]));
    }

    [TestMethod]
    public async Task EnumerateRenderNodes_ReadsTheRenderAndPrimaryDeviceNumbers()
    {
        using Scratch scratch = new();
        string drm = scratch["drm"];
        await MakeNodeAsync(drm, "renderD128", "0x1002\n", "0x1638\n");
        await File.WriteAllTextAsync(
            Path.Combine(drm, "renderD128", "dev"),
            "226:128\n",
            context.CancellationToken
        );
        string primary = Path.Combine(drm, "renderD128", "device", "drm", "card1");
        _ = Directory.CreateDirectory(primary);
        await File.WriteAllTextAsync(
            Path.Combine(primary, "dev"),
            "226:1\n",
            context.CancellationToken
        );

        GpuAdapter adapter = GpuAdapter.EnumerateRenderNodes(drm).Single();

        Assert.AreSequenceEqual([(226UL << 8) | 128, (226UL << 8) | 1], adapter.DrmDeviceNumbers);
    }

    [TestMethod]
    [DataRow(226u, 128u, 0xE280UL)]
    [DataRow(0x1234u, 0x56789u, 0x1000_5672_3489UL)]
    public void MakeDeviceNumber_FollowsTheLinuxLayout(uint major, uint minor, ulong expected) =>
        Assert.AreEqual(expected, GpuAdapter.MakeDeviceNumber(major, minor));

    [TestMethod]
    public void CreateOnAdapter_WithoutTheIdentityTheTypeNeeds_IsNotSupported()
    {
        TestNatives.Require();
        GpuAdapter bare = new() { Name = "bare" };

        _ = Assert.ThrowsExactly<NotSupportedException>(() =>
            HardwareDevice.CreateForAdapter(HardwareDeviceType.D3D11VA, bare)
        );
        _ = Assert.ThrowsExactly<NotSupportedException>(() =>
            HardwareDevice.CreateForAdapter(HardwareDeviceType.Vaapi, bare)
        );
        _ = Assert.ThrowsExactly<NotSupportedException>(() =>
            HardwareDevice.CreateForAdapter(HardwareDeviceType.OpenCL, bare)
        );
        // ! The missing argument is what the test is about.
        _ = Assert.ThrowsExactly<ArgumentNullException>(() =>
            HardwareDevice.CreateForAdapter(HardwareDeviceType.Vulkan, null!)
        );
        if (OperatingSystem.IsWindowsVersionAtLeast(10, 0, 10240))
        {
            _ = Assert.ThrowsExactly<NotSupportedException>(() =>
                HardwareDevice.CreateForAdapter(HardwareDeviceType.Vulkan, bare)
            );
            WrapNullDeviceThrows();
        }
    }

    // FFmpeg prefers libdav1d for AV1, which has no hardware path; the hardware-aware lookup must find
    // the native decoder that does. This reads the codecs' hardware tables, so it needs no GPU.
    [TestMethod]
    public void FindDecoderForDevice_Av1_SkipsTheSoftwareOnlyPreferredDecoder()
    {
        TestNatives.Require();
        // The platform's own video API: the pinned builds have its hwaccel for AV1 and H.264.
        HardwareDeviceType device = TestNatives.PlatformVideoApi;
        Assert.IsFalse(
            Codec.FindDecoder(CodecId.Av1).SupportsDevice(device),
            "The preferred AV1 decoder is libdav1d."
        );

        var decoder = Codec.FindDecoder(CodecId.Av1, device);

        Assert.AreEqual("av1", decoder.Name);
        Assert.IsTrue(decoder.SupportsDevice(device));
        Assert.AreEqual(
            "h264",
            Codec.FindDecoder(CodecId.H264, device).Name,
            "The preferred decoder is kept when it qualifies."
        );
        Assert.IsFalse(Codec.TryFindDecoder(CodecId.PcmS16LE, device, out _));
        _ = Assert.ThrowsExactly<NotSupportedException>(() =>
            Codec.FindDecoder(CodecId.PcmS16LE, device)
        );
    }

    // How each device type reaches a chosen GPU, for both platforms' routes, checked on every machine.
    [TestMethod]
    [DataRow("d3d11va", true, "open d3d11va 1")]
    [DataRow("d3d12va", true, "open d3d12va 1")]
    [DataRow("amf", true, "open d3d11va 1 | derive amf")]
    [DataRow("qsv", true, "open d3d11va 1 | derive qsv")]
    [DataRow("qsv", false, "open vaapi /dev/dri/renderD129 | derive qsv")]
    [DataRow("vulkan", true, "vulkan luid 42")]
    [DataRow("vulkan", false, "open drm /dev/dri/renderD129 | derive vulkan")]
    [DataRow("cuda", true, "vulkan luid 42 | derive cuda")]
    [DataRow("cuda", false, "open drm /dev/dri/renderD129 | derive vulkan | derive cuda")]
    [DataRow("vaapi", false, "open vaapi /dev/dri/renderD129")]
    [DataRow("drm", false, "open drm /dev/dri/renderD129")]
    [DataRow("videotoolbox", false, "open videotoolbox ")]
    public void Route_ResolvesEachDeviceTypeToTheSameGpu(string type, bool windows, string expected)
    {
        TestNatives.Require();
        Assert.IsTrue(HardwareDeviceType.TryParse(type, out HardwareDeviceType deviceType));
        GpuAdapter adapter = new()
        {
            Name = "gpu",
            DxgiIndex = 1,
            Luid = 42,
            RenderNode = "/dev/dri/renderD129",
        };

        string route = string.Join(
            " | ",
            HardwareDevice.Route(deviceType, adapter, windows).Select(Describe)
        );

        Assert.AreEqual(expected, route);
    }

    [TestMethod]
    public void Route_TypeWithoutTheIdentityItNeeds_IsNotSupported()
    {
        TestNatives.Require();
        GpuAdapter linuxOnly = new() { Name = "gpu", RenderNode = "/dev/dri/renderD128" };
        GpuAdapter windowsOnly = new()
        {
            Name = "gpu",
            DxgiIndex = 0,
            Luid = 1,
        };

        _ = Assert.ThrowsExactly<NotSupportedException>(() =>
            HardwareDevice.Route(HardwareDeviceType.D3D11VA, linuxOnly, windows: true)
        );
        _ = Assert.ThrowsExactly<NotSupportedException>(() =>
            HardwareDevice.Route(HardwareDeviceType.Vulkan, linuxOnly, windows: true)
        );
        _ = Assert.ThrowsExactly<NotSupportedException>(() =>
            HardwareDevice.Route(HardwareDeviceType.Vaapi, windowsOnly, windows: false)
        );
        _ = Assert.ThrowsExactly<NotSupportedException>(() =>
            HardwareDevice.Route(HardwareDeviceType.Cuda, windowsOnly, windows: false)
        );
        _ = Assert.ThrowsExactly<NotSupportedException>(() =>
            HardwareDevice.Route(HardwareDeviceType.OpenCL, windowsOnly, windows: true)
        );
    }

    [System.Runtime.Versioning.SupportedOSPlatform("windows10.0.10240")]
    private static void WrapNullDeviceThrows()
    {
        // SAFETY: a null device is refused before it is used.
        _ = Assert.ThrowsExactly<ArgumentNullException>(() =>
            unsafe(HardwareDevice.FromD3D11Device(0))
        );
        // SAFETY: a null device is refused before it is used.
        _ = Assert.ThrowsExactly<ArgumentNullException>(() =>
            unsafe(HardwareDevice.FromD3D12Device(0))
        );
    }

    private static string Describe(DeviceStep step) =>
        step switch
        {
            OpenDevice open => $"open {open.Type} {open.Selector}",
            OpenVulkanByLuid vulkan => string.Create(
                CultureInfo.InvariantCulture,
                $"vulkan luid {vulkan.Luid}"
            ),
            DeriveDevice derive => $"derive {derive.Type}",
        };

    private async Task MakeNodeAsync(string drm, string name, string? vendor, string? device)
    {
        string path = Path.Combine(drm, name, "device");
        _ = Directory.CreateDirectory(path);
        if (vendor is not null)
        {
            await File.WriteAllTextAsync(
                Path.Combine(path, "vendor"),
                vendor,
                context.CancellationToken
            );
            await File.WriteAllTextAsync(
                Path.Combine(path, "device"),
                device,
                context.CancellationToken
            );
        }
    }
}
