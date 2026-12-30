#pragma warning disable IDE0380 // The modifier makes the callers vouch for what they pass (see the safety notes); the rule only looks at the body.
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using FFmpeg.Interop.Native;

namespace FFmpeg.Interop;

// Ties a CoreFoundation object's lifetime to an FFmpeg buffer: the buffer holds one retain, released
// when FFmpeg frees the buffer, the way FFmpeg's own VideoToolbox frames hold their CVPixelBuffers.
[SupportedOSPlatform("macos")]
internal static partial class CoreFoundation
{
    // SAFETY: the objects are the ones the caller promises, and the buffer releases the reference taken here.
    private const string Library =
        "/System/Library/Frameworks/CoreFoundation.framework/CoreFoundation";

    /// <safety>The value is a live Core Foundation object.</safety>
    public static unsafe AVBufferRef* RetainAsBuffer(nint value)
    {
        unsafe
        {
            _ = CFRetain(value);
            AVBufferRef* buffer = LibAVUtil.av_buffer_create(
                (byte*)value,
                0,
                &Release,
                (void*)value,
                0
            );
            if (buffer is null)
            {
                CFRelease(value);
                FFmpegError.ThrowOutOfMemory("av_buffer_create");
            }

            return buffer;
        }
    }

    // Drops a reference the caller holds.

    /// <safety>The value is a reference the caller owns.</safety>
    public static unsafe void ReleaseReference(nint value)
    {
        unsafe
        {
            CFRelease(value);
        }
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    private static void Release(void* opaque, byte* data)
    {
        unsafe
        {
            CFRelease((nint)opaque);
        }
    }

    /// <safety>Every argument is a live object of the type the function takes.</safety>
    [LibraryImport(Library)]
    private static unsafe partial nint CFRetain(nint value);

    /// <safety>Every argument is a live object of the type the function takes.</safety>
    [LibraryImport(Library)]
    private static unsafe partial void CFRelease(nint value);
}
