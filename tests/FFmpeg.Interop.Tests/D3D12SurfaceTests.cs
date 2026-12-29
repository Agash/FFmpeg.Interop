using System.Globalization;
using System.Runtime.InteropServices;
using FFmpeg.Interop.Native.Direct3D;

namespace FFmpeg.Interop.Tests;

/// <summary>An application's Direct3D 12 device, textures and fences, encoded from without a copy.</summary>
[TestClass]
[TestCategory("Integration")]
[TestCategory("RequiresGpu")]
public sealed class D3D12SurfaceTests(TestContext context)
{
    [TestInitialize]
    public void RequireNatives() => TestNatives.Require();

    [TestMethod]
    [TestCategory("RequiresNvidia")]
    [System.Runtime.Versioning.SupportedOSPlatform("windows10.0.10240")]
    [OSCondition(OperatingSystems.Windows)]
    public void D3D12Surfaces_RoundTripAndExposeTheirFence()
    {
        using var device = HardwareDevice.CreateForAdapter(
            HardwareDeviceType.D3D12VA,
            TestGpus.Adapter(GpuVendor.Nvidia)
        );
        using var pool = HardwareFramePool.Create(
            device,
            device.SurfaceFormat,
            PixelFormat.Nv12,
            64,
            48
        );
        using Frame source = new();
        source.AllocateVideo(64, 48, PixelFormat.Nv12);
        byte[] pixels = new byte[source.GetImageSize()];
        new Random(7).NextBytes(pixels);
        source.CopyImageFrom(pixels);

        using Frame surface = new();
        pool.Upload(source, surface);
        Assert.IsTrue(surface.TryGetD3D12Texture(out D3D12Texture texture));
        Assert.AreNotEqual(0, texture.Resource);
        Assert.AreNotEqual(0, texture.Fence);

        using Frame back = new();
        surface.TransferTo(back);
        byte[] downloaded = new byte[back.GetImageSize()];
        _ = back.CopyImageTo(downloaded);
        Assert.AreSequenceEqual(pixels, downloaded);
    }

    [TestMethod]
    [TestCategory("RequiresNvidia")]
    [System.Runtime.Versioning.SupportedOSPlatform("windows10.0.10240")]
    [OSCondition(OperatingSystems.Windows)]
    public async Task ApplicationOwnedD3D12Device_EncodesItsSurfaces()
    {
        using var opened = HardwareDevice.CreateForAdapter(
            HardwareDeviceType.D3D12VA,
            TestGpus.Adapter(GpuVendor.Nvidia)
        );
        Assert.IsTrue(opened.TryGetD3D12(out D3D12Device application));
        unsafe
        {
            using var wrapped = HardwareDevice.FromD3D12Device(application.Device);

            await HardwareEncode.OnDeviceAsync(
                "h264_d3d12va",
                wrapped,
                EncoderInput.Surfaces,
                cancellationToken: context.CancellationToken
            );
        }
    }

    // FFmpeg's D3D12 uninit does not release the device; a wrapped device must not keep the
    // application's alive.
    [TestMethod]
    [TestCategory("RequiresNvidia")]
    [System.Runtime.Versioning.SupportedOSPlatform("windows10.0.10240")]
    [OSCondition(OperatingSystems.Windows)]
    public void FromD3D12Device_ReleasesTheApplicationsDeviceWhenFreed()
    {
        using var opened = HardwareDevice.CreateForAdapter(
            HardwareDeviceType.D3D12VA,
            TestGpus.Adapter(GpuVendor.Nvidia)
        );
        Assert.IsTrue(opened.TryGetD3D12(out D3D12Device application));
        uint before = References(application.Device);

        HardwareDevice wrapped = unsafe(HardwareDevice.FromD3D12Device(application.Device));
        // The wrapper holds the device, and FFmpeg's init takes its ID3D12VideoDevice, which is the
        // same object.
        Assert.IsGreaterThan(before, References(application.Device));
        wrapped.Dispose();

        Assert.AreEqual(before, References(application.Device));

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
    [OSCondition(OperatingSystems.Windows)]
    [System.Runtime.Versioning.SupportedOSPlatform("windows10.0.10240")]
    [DataRow("h264_d3d12va", GpuVendor.Nvidia)]
    [DataRow("hevc_d3d12va", GpuVendor.Nvidia)]
    [DataRow("h264_d3d12va", GpuVendor.Amd)]
    [DataRow("hevc_d3d12va", GpuVendor.Amd)]
    public async Task WrapD3D12Texture_EncodesApplicationTexturesWithoutACopy(
        string encoder,
        GpuVendor vendor
    )
    {
        TestGpus.RequireAdapter(vendor);
        using var opened = HardwareDevice.CreateForAdapter(
            HardwareDeviceType.D3D12VA,
            TestGpus.Adapter(vendor)
        );
        TestGpus.RequireD3D12Encode(opened, encoder, vendor);
        Assert.IsTrue(opened.TryGetD3D12(out D3D12Device application));
        unsafe
        {
            using var device = HardwareDevice.FromD3D12Device(application.Device);

            await HardwareEncode.OnDeviceAsync(
                encoder,
                device,
                EncoderInput.WrappedD3D12Textures,
                cancellationToken: context.CancellationToken
            );
        }
    }

    // A decoder pads its surfaces to the codec's block size (1088 rows for 1080p); the encoder reads the
    // picture from the top-left of the taller texture in place. Eight rows short, as 1080 is of 1088.
    [TestMethod]
    [OSCondition(OperatingSystems.Windows)]
    [System.Runtime.Versioning.SupportedOSPlatform("windows10.0.10240")]
    [DataRow("h264_d3d12va", GpuVendor.Nvidia)]
    [DataRow("hevc_d3d12va", GpuVendor.Nvidia)]
    [DataRow("h264_d3d12va", GpuVendor.Amd)]
    [DataRow("hevc_d3d12va", GpuVendor.Amd)]
    public async Task WrapD3D12Texture_ATallerTexture_EncodesTheTopLeftPicture(
        string encoder,
        GpuVendor vendor
    )
    {
        TestGpus.RequireAdapter(vendor);
        using var device = HardwareDevice.CreateForAdapter(
            HardwareDeviceType.D3D12VA,
            TestGpus.Adapter(vendor)
        );
        TestGpus.RequireD3D12Encode(device, encoder, vendor);

        await HardwareEncode.OnDeviceAsync(
            encoder,
            device,
            EncoderInput.WrappedD3D12Textures,
            trimmedRows: 8,
            cancellationToken: context.CancellationToken
        );
    }

    // The frame's fence is signalled on the producer's queue behind the work already submitted to it,
    // so the encoder waits for the producer on the GPU. The queue is held back by a gate fence here,
    // standing in for rendering that has not finished yet.
    [TestMethod]
    [TestCategory("RequiresNvidia")]
    [System.Runtime.Versioning.SupportedOSPlatform("windows10.0.10240")]
    [OSCondition(OperatingSystems.Windows)]
    public unsafe void WrapD3D12Texture_IsReadyWhenTheProducersQueueGetsThere()
    {
        using var device = HardwareDevice.CreateForAdapter(
            HardwareDeviceType.D3D12VA,
            TestGpus.Adapter(GpuVendor.Nvidia)
        );
        Assert.IsTrue(device.TryGetD3D12(out D3D12Device objects));
        using var producer = HardwareFramePool.Create(
            device,
            PixelFormat.D3D12,
            PixelFormat.Nv12,
            64,
            48
        );
        using var pool = HardwareFramePool.Create(
            device,
            PixelFormat.D3D12,
            PixelFormat.Nv12,
            64,
            48
        );
        using Frame source = new();
        source.AllocateVideo(64, 48, PixelFormat.Nv12);
        byte[] pixels = new byte[source.GetImageSize()];
        new Random(13).NextBytes(pixels);
        source.CopyImageFrom(pixels);
        using Frame rendered = new();
        producer.Upload(source, rendered);
        Assert.IsTrue(rendered.TryGetD3D12Texture(out D3D12Texture texture));

        using D3D12Fence gate = new(device);

        // SAFETY: the device outlives the queue, which is released below.
        nint queue =
            unsafe(
            (nint)D3D12.CreateQueue(
                objects.Device,
                D3D12_COMMAND_LIST_TYPE.D3D12_COMMAND_LIST_TYPE_DIRECT
            )
        );
        unsafe
        {
            try
            {
                Marshal.ThrowExceptionForHR(
                    ((ID3D12CommandQueue*)queue)->Wait((ID3D12Fence*)gate.Handle, 1)
                );
                using Frame wrapped = new();
                pool.WrapD3D12Texture(texture.Resource, queue, wrapped);
                Assert.IsTrue(wrapped.TryGetD3D12Texture(out D3D12Texture frame));
                Assert.AreEqual(texture.Resource, frame.Resource);
                Assert.AreEqual(1UL, frame.FenceValue);
                using D3D12Fence ready = new(frame);
                Assert.AreEqual(0UL, ready.Value, "The frame was ready before its producer.");

                gate.Signal(1);
                ready.WaitFor(1);

                // Reading the wrapped frame reads the producer's texture: nothing was copied.
                using Frame back = new();
                wrapped.TransferTo(back);
                byte[] downloaded = new byte[back.GetImageSize()];
                _ = back.CopyImageTo(downloaded);
                Assert.AreSequenceEqual(pixels, downloaded);
            }
            finally
            {
                // The queue is idle once the gate is open and its signal has landed.
                gate.Signal(1);
                _ = Marshal.Release(queue);
            }
        }
    }

    // A texture that is ready when another component's fence reaches a value: the frame's own fence
    // follows the producer's on the GPU, and the producer's timeline is left where it was.
    [TestMethod]
    [TestCategory("RequiresNvidia")]
    [System.Runtime.Versioning.SupportedOSPlatform("windows10.0.10240")]
    [OSCondition(OperatingSystems.Windows)]
    public unsafe void WrapD3D12Texture_WithAReadyFence_FollowsItWithoutAdvancingIt()
    {
        using var device = HardwareDevice.CreateForAdapter(
            HardwareDeviceType.D3D12VA,
            TestGpus.Adapter(GpuVendor.Nvidia)
        );
        using var producer = HardwareFramePool.Create(
            device,
            PixelFormat.D3D12,
            PixelFormat.Nv12,
            64,
            48
        );
        using var pool = HardwareFramePool.Create(
            device,
            PixelFormat.D3D12,
            PixelFormat.Nv12,
            64,
            48
        );
        using Frame source = new();
        source.AllocateVideo(64, 48, PixelFormat.Nv12);
        byte[] pixels = new byte[source.GetImageSize()];
        new Random(17).NextBytes(pixels);
        source.CopyImageFrom(pixels);
        using Frame rendered = new();
        producer.Upload(source, rendered);
        Assert.IsTrue(rendered.TryGetD3D12Texture(out D3D12Texture texture));

        using D3D12Fence producerFence = new(device);
        try
        {
            using Frame wrapped = new();
            unsafe
            {
                pool.WrapD3D12Texture(texture.Resource, producerFence.Handle, 5, wrapped);
            }

            Assert.IsTrue(wrapped.TryGetD3D12Texture(out D3D12Texture frame));
            using D3D12Fence ready = new(frame);
            Assert.AreNotEqual(
                producerFence.Handle,
                frame.Fence,
                "The producer's fence was taken over."
            );
            Assert.AreEqual(0UL, ready.Value, "The frame was ready before its producer.");

            producerFence.Signal(5);
            ready.WaitFor(frame.FenceValue);

            using Frame back = new();
            wrapped.TransferTo(back);
            byte[] downloaded = new byte[back.GetImageSize()];
            _ = back.CopyImageTo(downloaded);
            Assert.AreSequenceEqual(pixels, downloaded);
            Assert.AreEqual(5UL, producerFence.Value, "The producer's fence was advanced.");
        }
        finally
        {
            producerFence.Signal(5);
        }
    }

    // A decoder pads its surfaces past the picture; the copy takes the picture's region into a surface
    // of the pool's size, after the source's fence, on the GPU.
    [TestMethod]
    [TestCategory("RequiresNvidia")]
    [System.Runtime.Versioning.SupportedOSPlatform("windows10.0.10240")]
    [OSCondition(OperatingSystems.Windows)]
    public unsafe void CopyFromD3D12Texture_TakesTheTopLeftOfALargerTexture()
    {
        using var device = HardwareDevice.CreateForAdapter(
            HardwareDeviceType.D3D12VA,
            TestGpus.Adapter(GpuVendor.Nvidia)
        );
        using var padded = HardwareFramePool.Create(
            device,
            PixelFormat.D3D12,
            PixelFormat.Nv12,
            96,
            64
        );
        using var pool = HardwareFramePool.Create(
            device,
            PixelFormat.D3D12,
            PixelFormat.Nv12,
            64,
            48
        );
        using Frame source = new();
        source.AllocateVideo(96, 64, PixelFormat.Nv12);
        byte[] pixels = new byte[source.GetImageSize()];
        new Random(19).NextBytes(pixels);
        source.CopyImageFrom(pixels);
        using Frame rendered = new();
        padded.Upload(source, rendered);
        Assert.IsTrue(rendered.TryGetD3D12Texture(out D3D12Texture texture));

        using Frame copy = new();
        unsafe
        {
            pool.CopyFromD3D12Texture(
                texture.Resource,
                texture.Subresource,
                texture.Fence,
                texture.FenceValue,
                copy
            );
        }

        using Frame back = new();
        copy.TransferTo(back);

        // NV12 at 96x64: luma rows of 96, then interleaved chroma rows of 96.
        for (int y = 0; y < 48; y++)
        {
            Assert.AreSequenceEqual(
                pixels.AsSpan(y * 96, 64).ToArray(),
                back.GetPlane(0).GetRow(y)[..64].ToArray(),
                string.Create(CultureInfo.InvariantCulture, $"Luma row {y}.")
            );
        }

        for (int y = 0; y < 24; y++)
        {
            Assert.AreSequenceEqual(
                pixels.AsSpan((96 * 64) + (y * 96), 64).ToArray(),
                back.GetPlane(1).GetRow(y)[..64].ToArray(),
                string.Create(CultureInfo.InvariantCulture, $"Chroma row {y}.")
            );
        }
    }

    [TestMethod]
    [TestCategory("RequiresNvidia")]
    [System.Runtime.Versioning.SupportedOSPlatform("windows10.0.10240")]
    [OSCondition(OperatingSystems.Windows)]
    public void WrapD3D12Texture_RefusesTexturesThePoolCannotHold()
    {
        using var device = HardwareDevice.CreateForAdapter(
            HardwareDeviceType.D3D12VA,
            TestGpus.Adapter(GpuVendor.Nvidia)
        );
        using var producer = HardwareFramePool.Create(
            device,
            PixelFormat.D3D12,
            PixelFormat.Nv12,
            64,
            48
        );
        using Frame rendered = new();
        producer.GetFrame(rendered);
        Assert.IsTrue(rendered.TryGetD3D12Texture(out D3D12Texture texture));
        using Frame wrapped = new();

        using var p010 = HardwareFramePool.Create(
            device,
            PixelFormat.D3D12,
            PixelFormat.P010,
            64,
            48
        );
        using var larger = HardwareFramePool.Create(
            device,
            PixelFormat.D3D12,
            PixelFormat.Nv12,
            128,
            96
        );
        _ = Assert.ThrowsExactly<ArgumentException>(() =>
        {
            unsafe
            {
                p010.WrapD3D12Texture(texture.Resource, 0, wrapped);
            }
        });
        _ = Assert.ThrowsExactly<ArgumentException>(() =>
        {
            unsafe
            {
                larger.WrapD3D12Texture(texture.Resource, 0, wrapped);
            }
        });
        _ = Assert.ThrowsExactly<ArgumentNullException>(() =>
        {
            unsafe
            {
                producer.WrapD3D12Texture(0, 0, wrapped);
            }
        });
        _ = Assert.ThrowsExactly<ArgumentNullException>(() =>
        {
            unsafe
            {
                // ! The missing argument is what the test is about.
                producer.WrapD3D12Texture(texture.Resource, 0, null!);
            }
        });

        using var d3d11 = HardwareDevice.CreateForAdapter(
            HardwareDeviceType.D3D11VA,
            TestGpus.Adapter(GpuVendor.Nvidia)
        );
        using var d3d11Pool = HardwareFramePool.Create(
            d3d11,
            PixelFormat.D3D11,
            PixelFormat.Nv12,
            64,
            48
        );
        _ = Assert.ThrowsExactly<InvalidOperationException>(() =>
        {
            unsafe
            {
                d3d11Pool.WrapD3D12Texture(texture.Resource, 0, wrapped);
            }
        });
    }
}
