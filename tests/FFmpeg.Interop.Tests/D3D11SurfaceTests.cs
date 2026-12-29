using System.Runtime.InteropServices;

namespace FFmpeg.Interop.Tests;

/// <summary>An application's Direct3D 11 device and textures, encoded from on the GPU.</summary>
[TestClass]
[TestCategory("Integration")]
[TestCategory("RequiresGpu")]
public sealed class D3D11SurfaceTests(TestContext context)
{
    [TestInitialize]
    public void RequireNatives() => TestNatives.Require();

    // The capture-to-encode path StreamTransport takes: the application owns the D3D device (a Windows
    // Graphics Capture session), and the encoder is handed that device rather than opening its own.
    [TestMethod]
    [TestCategory("RequiresNvidia")]
    [System.Runtime.Versioning.SupportedOSPlatform("windows10.0.10240")]
    [OSCondition(OperatingSystems.Windows)]
    public async Task ApplicationOwnedD3D11Device_EncodesItsSurfaces()
    {
        using var opened = HardwareDevice.CreateForAdapter(
            HardwareDeviceType.D3D11VA,
            TestGpus.Adapter(GpuVendor.Nvidia)
        );
        Assert.IsTrue(opened.TryGetD3D11(out D3D11Device application));
        unsafe
        {
            using var wrapped = HardwareDevice.FromD3D11Device(application.Device);
            Assert.IsTrue(wrapped.TryGetD3D11(out D3D11Device shared));
            Assert.AreEqual(application.Device, shared.Device);

            await HardwareEncode.OnDeviceAsync(
                "h264_nvenc",
                wrapped,
                EncoderInput.Surfaces,
                cancellationToken: context.CancellationToken
            );
        }
    }

    [TestMethod]
    [OSCondition(OperatingSystems.Windows)]
    [System.Runtime.Versioning.SupportedOSPlatform("windows6.1")]
    public void WrapD3D11Texture_HoldsTheTextureWhileTheFrameDoes()
    {
        using var device = HardwareDevice.Create(HardwareDeviceType.D3D11VA);
        unsafe
        {
            using var pool = HardwareFramePool.Create(
                device,
                PixelFormat.D3D11,
                PixelFormat.Nv12,
                64,
                48,
                initialSize: 2,
                configure: HardwareTests.UseAsDecoderTarget
            );
            using var textures = HardwareFramePool.Create(
                device,
                PixelFormat.D3D11,
                PixelFormat.Nv12,
                64,
                48
            );
            using var larger = HardwareFramePool.Create(
                device,
                PixelFormat.D3D11,
                PixelFormat.Nv12,
                128,
                96
            );
            using Frame application = new();
            textures.GetFrame(application);
            Assert.IsTrue(application.TryGetD3D11Texture(out D3D11Texture texture));
            using Frame big = new();
            larger.GetFrame(big);
            Assert.IsTrue(big.TryGetD3D11Texture(out D3D11Texture bigTexture));
            uint before = References(texture.Texture);

            Frame wrapped = new();
            pool.WrapD3D11Texture(texture.Texture, texture.ArraySlice, wrapped);

            Assert.IsTrue(wrapped.TryGetD3D11Texture(out D3D11Texture inPool));
            Assert.AreEqual(texture.Texture, inPool.Texture);
            Assert.IsGreaterThan(before, References(texture.Texture));
            wrapped.Dispose();
            Assert.AreEqual(before, References(texture.Texture));

            using Frame refused = new();
            _ = Assert.ThrowsExactly<ArgumentException>(() =>
            {
                pool.WrapD3D11Texture(bigTexture.Texture, 0, refused);
            });
        }

        static uint References(nint unknown)
        {
            unsafe
            {
                _ = Marshal.AddRef(unknown);
                return (uint)Marshal.Release(unknown);
            }
        }
    }

    [TestMethod]
    [TestCategory("RequiresNvidia")]
    [System.Runtime.Versioning.SupportedOSPlatform("windows10.0.10240")]
    [OSCondition(OperatingSystems.Windows)]
    public void CopyFromD3D11Texture_CopiesOnTheGpuAndRefusesAnotherDevicesTexture()
    {
        using var nvidia = HardwareDevice.CreateForAdapter(
            HardwareDeviceType.D3D11VA,
            TestGpus.Adapter(GpuVendor.Nvidia)
        );
        using var capture = HardwareFramePool.Create(
            nvidia,
            PixelFormat.D3D11,
            PixelFormat.Nv12,
            64,
            48
        );
        using var encoderPool = HardwareFramePool.Create(
            nvidia,
            PixelFormat.D3D11,
            PixelFormat.Nv12,
            64,
            48
        );
        using Frame source = new();
        source.AllocateVideo(64, 48, PixelFormat.Nv12);
        byte[] pixels = new byte[source.GetImageSize()];
        new Random(11).NextBytes(pixels);
        source.CopyImageFrom(pixels);
        using Frame captured = new();
        capture.Upload(source, captured);
        Assert.IsTrue(captured.TryGetD3D11Texture(out D3D11Texture texture));

        using Frame copy = new();
        unsafe
        {
            encoderPool.CopyFromD3D11Texture(texture.Texture, texture.ArraySlice, copy);
        }

        using Frame downloaded = new();
        copy.TransferTo(downloaded);
        byte[] back = new byte[downloaded.GetImageSize()];
        _ = downloaded.CopyImageTo(back);
        Assert.AreSequenceEqual(pixels, back);

        // The same texture handed to a pool on the other GPU: a cross-device copy is undefined in D3D11.
        using var amd = HardwareDevice.CreateForAdapter(
            HardwareDeviceType.D3D11VA,
            TestGpus.Adapter(GpuVendor.Amd)
        );
        using var otherGpu = HardwareFramePool.Create(
            amd,
            PixelFormat.D3D11,
            PixelFormat.Nv12,
            64,
            48
        );
        _ = Assert.ThrowsExactly<ArgumentException>(() =>
        {
            unsafe
            {
                otherGpu.CopyFromD3D11Texture(texture.Texture, texture.ArraySlice, copy);
            }
        });

        // A texture in another format, or smaller than the pool, cannot fill its surfaces.
        using var p010 = HardwareFramePool.Create(
            nvidia,
            PixelFormat.D3D11,
            PixelFormat.P010,
            64,
            48
        );
        using var larger = HardwareFramePool.Create(
            nvidia,
            PixelFormat.D3D11,
            PixelFormat.Nv12,
            128,
            96
        );
        _ = Assert.ThrowsExactly<ArgumentException>(() =>
        {
            unsafe
            {
                p010.CopyFromD3D11Texture(texture.Texture, texture.ArraySlice, copy);
            }
        });
        _ = Assert.ThrowsExactly<ArgumentException>(() =>
        {
            unsafe
            {
                larger.CopyFromD3D11Texture(texture.Texture, texture.ArraySlice, copy);
            }
        });
        _ = Assert.ThrowsExactly<ArgumentNullException>(() =>
        {
            unsafe
            {
                encoderPool.CopyFromD3D11Texture(0, 0, copy);
            }
        });
    }
}
