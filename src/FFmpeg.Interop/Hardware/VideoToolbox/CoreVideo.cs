#pragma warning disable IDE0380 // The modifier makes the callers vouch for what they pass (see the safety notes); the rule only looks at the body.
using System.Globalization;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using FFmpeg.Interop.Native;

namespace FFmpeg.Interop;

// The CoreVideo and IOSurface calls that turn an IOSurface into the CVPixelBuffer a VideoToolbox frame
// carries, and FFmpeg's mapping between its pixel formats and CoreVideo's (hwcontext_videotoolbox.h,
// which the generated bindings leave out because it includes Apple's headers).
[SupportedOSPlatform("macos")]
internal static partial class CoreVideo
{
    // SAFETY: the objects are the ones the caller promises.
    private const string CoreVideoLibrary =
        "/System/Library/Frameworks/CoreVideo.framework/CoreVideo";
    private const string IOSurfaceLibrary =
        "/System/Library/Frameworks/IOSurface.framework/IOSurface";

    // The FFmpeg format of a CoreVideo pixel format (a four-character code), in video or full range.
    public static PixelFormat PixelFormatOf(uint format) => new(MapPixelFormat(format));

    // A +1 CVPixelBuffer over the surface, sharing its memory.

    /// <safety>The value is a live IOSurface.</safety>
    public static unsafe nint CreatePixelBuffer(nint surface)
    {
        int result = unsafe(CVPixelBufferCreateWithIOSurface(0, surface, 0, out nint pixelBuffer));
        return result == 0 && pixelBuffer != 0
            ? pixelBuffer
            : throw new FFmpegException(
                string.Create(
                    CultureInfo.InvariantCulture,
                    $"CVPixelBufferCreateWithIOSurface failed (CVReturn {result})."
                )
            );
    }

    /// <safety>The value is a live IOSurface.</safety>
    public static unsafe (int Width, int Height, uint PixelFormat) Describe(nint surface) =>
        unsafe((
            (int)IOSurfaceGetWidth(surface),
            (int)IOSurfaceGetHeight(surface),
            IOSurfaceGetPixelFormat(surface)
        ));

    // A four-character code as its characters, as CoreVideo names formats ('BGRA', '420v').
    public static string FourCC(uint code) =>
        code == 0 ? "none" : string.Create(4, code, static (span, value) =>
            {
                for (int i = 0; i < 4; i++)
                {
                    span[i] = (char)((value >> (24 - (8 * i))) & 0xFF);
                }
            });

    // The IOSurface behind a pixel buffer, or 0 when it has none; not retained.

    /// <safety>The value is a live CVPixelBuffer.</safety>
    public static unsafe nint SurfaceOf(nint pixelBuffer) =>
        unsafe(CVPixelBufferGetIOSurface(pixelBuffer));

    /// <safety>The function takes no pointer.</safety>
    [LibraryImport("avutil", EntryPoint = "av_map_videotoolbox_format_to_pixfmt")]
    private static safe partial AVPixelFormat MapPixelFormat(uint format);

    /// <safety>Every argument is a live object of the type the function takes.</safety>
    [LibraryImport(CoreVideoLibrary)]
    private static unsafe partial int CVPixelBufferCreateWithIOSurface(
        nint allocator,
        nint surface,
        nint attributes,
        out nint pixelBuffer
    );

    /// <safety>Every argument is a live object of the type the function takes.</safety>
    [LibraryImport(CoreVideoLibrary)]
    private static unsafe partial nint CVPixelBufferGetIOSurface(nint pixelBuffer);

    /// <safety>Every argument is a live object of the type the function takes.</safety>
    [LibraryImport(IOSurfaceLibrary)]
    private static unsafe partial nuint IOSurfaceGetWidth(nint surface);

    /// <safety>Every argument is a live object of the type the function takes.</safety>
    [LibraryImport(IOSurfaceLibrary)]
    private static unsafe partial nuint IOSurfaceGetHeight(nint surface);

    /// <safety>Every argument is a live object of the type the function takes.</safety>
    [LibraryImport(IOSurfaceLibrary)]
    private static unsafe partial uint IOSurfaceGetPixelFormat(nint surface);
}
