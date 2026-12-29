// An explicit static constructor makes the runtime run it before the first call to any member of the class, so the
// library resolver is in place before the first P/Invoke binds.

namespace FFmpeg.Interop.Native;

public static partial class LibAVDevice
{
    static LibAVDevice() => global::FFmpeg.Interop.FFmpegLibraries.EnsureResolverInstalled();
}
