using System.Runtime.InteropServices;

namespace FFmpeg.Interop;

// The fences a DMA-BUF carries for whoever uses it next, as sync files (linux/dma-buf.h). The calls came
// with Linux 6.0; an older kernel's fences are waited for on the CPU.
internal static class DmaBufFence
{
    private const nuint ExportSyncFile = 0xC0086202;
    private const nuint ImportSyncFile = 0x40086203;
    private const uint Write = 2;

    // Makes the buffer's readers wait for a sync file. Returns once it has signalled where the kernel
    // does not take it.
    public static void Add(int dmaBuf, int syncFile)
    {
        SyncFile request = new() { Flags = Write, FileDescriptor = syncFile };

        // SAFETY: the request is the struct the call documents.
        if (unsafe(Libc.Control(dmaBuf, ImportSyncFile, &request)) != 0)
        {
            Libc.WaitToRead(syncFile);
        }
    }

    // Everything the buffer's next writer has to wait for, as a sync file the caller closes; -1 when that
    // has been waited for here.
    public static int Take(int dmaBuf)
    {
        SyncFile request = new() { Flags = Write, FileDescriptor = -1 };

        // SAFETY: the request is the struct the call documents.
        if (unsafe(Libc.Control(dmaBuf, ExportSyncFile, &request)) == 0)
        {
            return request.FileDescriptor;
        }

        Libc.WaitToWrite(dmaBuf);
        return -1;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct SyncFile
    {
        public uint Flags;
        public int FileDescriptor;
    }
}
