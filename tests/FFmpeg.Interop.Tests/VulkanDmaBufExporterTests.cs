using System.Globalization;
using System.Runtime.Versioning;

namespace FFmpeg.Interop.Tests;

/// <summary>Vulkan pictures handed to readers as DMA-BUFs, and taken back from them.</summary>
[TestClass]
[TestCategory("Integration")]
[TestCategory("RequiresVulkan")]
[OSCondition(OperatingSystems.Linux)]
[SupportedOSPlatform("linux")]
[DoNotParallelize]
public sealed class VulkanDmaBufExporterTests
{
    [TestInitialize]
    public void RequireNatives() => TestNatives.Require();

    // An AV1 stream shows one picture again with show_existing_frame.
    [TestMethod]
    public void Export_ThePictureAgain_WaitsUntilItsReadersAreDone()
    {
        using var device = HardwareDevice.Create(HardwareDeviceType.Vulkan);
        TestSurfaces.RequireDmaBufSharing(device);
        using HardwareFramePool producer = TestSurfaces.DmaBufProducer(device, 64, 48);
        using VulkanDmaBufExporter exporter = new();
        (Frame source, byte[] pixels) = TestSurfaces.Uploaded(producer, seed: 37);
        using (source)
        {
            using Frame first = new();
            using Frame second = new();
            Assert.IsTrue(exporter.Export(source, first));
            Assert.IsFalse(exporter.Export(source, second), "the picture is with its first reader");
            Assert.AreSequenceEqual(pixels, Read(device, first));

            first.Reset();
            Assert.IsTrue(exporter.Export(source, second), "its first reader returned the picture");
            Assert.AreSequenceEqual(pixels, Read(device, second));

            second.Reset();
            exporter.Flush();
            Assert.AreSequenceEqual(pixels, TestSurfaces.Downloaded(source));
        }
    }

    [TestMethod]
    public void Dispose_APictureStillWithItsReader_KeepsItUntilTheReaderReturnsIt()
    {
        using var device = HardwareDevice.Create(HardwareDeviceType.Vulkan);
        TestSurfaces.RequireDmaBufSharing(device);
        using HardwareFramePool producer = TestSurfaces.DmaBufProducer(device, 64, 48);
        using Frame shared = new();
        byte[] pixels;
        using (VulkanDmaBufExporter exporter = new())
        {
            (Frame source, pixels) = TestSurfaces.Uploaded(producer, seed: 41);
            using (source)
            {
                Assert.IsTrue(exporter.Export(source, shared));
            }
        }

        string dmaBuf = string.Create(
            CultureInfo.InvariantCulture,
            $"/proc/self/fd/{TestSurfaces.SingleLayer(shared).Objects[0].FileDescriptor}"
        );
        Assert.AreSequenceEqual(pixels, Read(device, shared));
        Assert.IsTrue(File.Exists(dmaBuf));

        shared.Reset();
        Assert.IsFalse(File.Exists(dmaBuf), "the memory stayed exported after its last reader");
    }

    private static byte[] Read(HardwareDevice device, Frame drm)
    {
        using HardwareFramePool pool = TestSurfaces.Readable(device, 64, 48);
        using VulkanDmaBufImporter importer = new(pool);
        using Frame imported = new();
        using Frame copy = new();
        importer.Import(TestSurfaces.SingleLayer(drm), 64, 48, imported);
        importer.Acquire(imported);
        pool.GetFrame(copy);
        imported.CopyTo(copy);
        importer.Release(imported);
        return TestSurfaces.Downloaded(copy);
    }
}
