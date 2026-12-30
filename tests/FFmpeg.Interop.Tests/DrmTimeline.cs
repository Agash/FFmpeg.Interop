#pragma warning disable IDE0380 // The modifier makes the callers vouch for what they pass (see the safety notes); the rule only looks at the body.
using System.Globalization;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;

namespace FFmpeg.Interop.Tests;

// A DRM syncobj timeline on a render node, signalled from the CPU: the producer side of explicit sync.
[SupportedOSPlatform("linux")]
internal sealed partial class DrmTimeline : IDisposable
{
    private const int ReadWrite = 2;
    private const int CloseOnExec = 0x80000;
    private readonly int _drm;
    private readonly uint _handle;

    public DrmTimeline(string renderNode = "/dev/dri/renderD128")
    {
        _drm = Open(renderNode, ReadWrite | CloseOnExec);
        if (_drm < 0)
        {
            throw new InvalidOperationException(
                string.Create(
                    CultureInfo.InvariantCulture,
                    $"{renderNode} did not open (errno {Marshal.GetLastPInvokeError()})."
                )
            );
        }

        Check(Create(_drm, 0, out _handle), "drmSyncobjCreate");
        Check(HandleToFD(_drm, _handle, out int fd), "drmSyncobjHandleToFD");
        Fd = fd;
    }

    public int Fd { get; }

    public void Signal(ulong point)
    {
        uint handle = _handle;
        // SAFETY: both arrays are the one variable each, as the count says.
        unsafe
        {
            Check(TimelineSignal(_drm, ref handle, ref point, 1), "drmSyncobjTimelineSignal");
        }
    }

    public void Dispose()
    {
        _ = Close(Fd);
        _ = Destroy(_drm, _handle);
        _ = Close(_drm);
    }

    private static void Check(int result, string call)
    {
        if (result != 0)
        {
            throw new InvalidOperationException(
                string.Create(CultureInfo.InvariantCulture, $"{call} failed: {result}.")
            );
        }
    }

    /// <safety>It takes no pointer from the caller.</safety>
    [LibraryImport(
        "libc",
        EntryPoint = "open",
        StringMarshalling = StringMarshalling.Utf8,
        SetLastError = true
    )]
    private static safe partial int Open(string path, int flags);

    /// <safety>It takes no pointer from the caller.</safety>
    [LibraryImport("libc", EntryPoint = "close")]
    private static safe partial int Close(int fd);

    /// <safety>It takes no pointer from the caller.</safety>
    [LibraryImport("libdrm.so.2", EntryPoint = "drmSyncobjCreate")]
    private static safe partial int Create(int fd, uint flags, out uint handle);

    /// <safety>It takes no pointer from the caller.</safety>
    [LibraryImport("libdrm.so.2", EntryPoint = "drmSyncobjHandleToFD")]
    private static safe partial int HandleToFD(int fd, uint handle, out int objectFd);

    /// <safety>The count is the length of both arrays.</safety>
    [LibraryImport("libdrm.so.2", EntryPoint = "drmSyncobjTimelineSignal")]
    private static unsafe partial int TimelineSignal(
        int fd,
        ref uint handles,
        ref ulong points,
        uint count
    );

    /// <safety>It takes no pointer from the caller.</safety>
    [LibraryImport("libdrm.so.2", EntryPoint = "drmSyncobjDestroy")]
    private static safe partial int Destroy(int fd, uint handle);
}
