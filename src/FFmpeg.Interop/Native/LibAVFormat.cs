#pragma warning disable IDE0380 // The modifier makes the callers vouch for what they pass (see the safety notes); the rule only looks at the body.
// An explicit static constructor makes the runtime run it before the first call to any member of the class, so the
// library resolver is in place before the first P/Invoke binds.
#pragma warning disable SA1300 // They keep FFmpeg's own names.
#pragma warning disable CA1707 // Identifiers should not contain underscores
#pragma warning disable IDE1006 // Naming rule violation

namespace FFmpeg.Interop.Native;

public static partial class LibAVFormat
{
    // stdio's SEEK_CUR, which avio_seek takes as its whence argument.
    private const int SeekCurrent = 1;

    static LibAVFormat() => global::FFmpeg.Interop.FFmpegLibraries.EnsureResolverInstalled();

    /// <summary><c>avio_tell</c>: the current position in the stream.</summary>
    /// <param name="s">The I/O context.</param>
    /// <returns>The position, or a negative FFmpeg error code.</returns>
    /// <safety>The context is an open one.</safety>
    // SAFETY: the caller keeps what avio_seek asks for.
    public static unsafe long avio_tell(AVIOContext* s) => unsafe(avio_seek(s, 0, SeekCurrent));
}
