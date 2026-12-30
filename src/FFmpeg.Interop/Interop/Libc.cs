#pragma warning disable IDE0380 // The modifier makes the callers vouch for what they pass (see the safety notes); the rule only looks at the body.
using System.Runtime.InteropServices;

namespace FFmpeg.Interop;

// The C library's file descriptor and mutex calls that .NET has no equivalent for.
internal static partial class Libc
{
    /// <safety>The function takes no pointer.</safety>
    [LibraryImport("libc", EntryPoint = "lseek", SetLastError = true)]
    public static safe partial long Seek(int fileDescriptor, long offset, int whence);

    /// <safety>The function takes no pointer.</safety>
    [LibraryImport("libc", EntryPoint = "dup", SetLastError = true)]
    public static safe partial int Duplicate(int fileDescriptor);

    /// <safety>The function takes no pointer.</safety>
    [LibraryImport("libc", EntryPoint = "close", SetLastError = true)]
    public static safe partial int Close(int fileDescriptor);

    // Blocks until a sync file has signalled.
    public static void WaitToRead(int fileDescriptor) => Wait(fileDescriptor, 1);

    // Blocks until everyone using a DMA-BUF is done with it.
    public static void WaitToWrite(int fileDescriptor) => Wait(fileDescriptor, 4);

    /// <safety>The argument is the struct the request documents.</safety>
    [LibraryImport("libc", EntryPoint = "ioctl", SetLastError = true)]
    public static unsafe partial int Control(int fileDescriptor, nuint request, void* argument);

    /// <safety>The mutex is an initialized pthread_mutex_t that no thread holds.</safety>
    [LibraryImport("libc", EntryPoint = "pthread_mutex_destroy")]
    public static unsafe partial int DestroyMutex(void* mutex);

    /// <safety>The count is the number of requests behind the reference: one.</safety>
    [LibraryImport("libc", EntryPoint = "poll", SetLastError = true)]
    private static unsafe partial int Poll(ref PollRequest requests, nuint count, int timeout);

    private static void Wait(int fileDescriptor, short events)
    {
        const int Interrupted = 4;
        PollRequest request = new() { FileDescriptor = fileDescriptor, Events = events };

        // SAFETY: the count is the one request.
        while (unsafe(Poll(ref request, 1, -1)) < 0 && Marshal.GetLastPInvokeError() == Interrupted)
        { }
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct PollRequest
    {
        public int FileDescriptor;
        public short Events;
        public short Returned;
    }
}
