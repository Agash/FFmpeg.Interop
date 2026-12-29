using System.Runtime.InteropServices;

namespace FFmpeg.Interop.Tests;

/// <summary>A NUL-terminated UTF-8 copy of a string in native memory, for <c>const char*</c> parameters.</summary>
internal readonly struct Utf8(string value) : IDisposable
{
    private readonly nint _pointer = Marshal.StringToCoTaskMemUTF8(value);

    public sbyte* Pointer => (sbyte*)_pointer;

    public static implicit operator sbyte*(Utf8 value) => value.Pointer;

    public void Dispose()
    {
        // SAFETY: allocated by the constructor with the same allocator.
        unsafe
        {
            Marshal.FreeCoTaskMem(_pointer);
        }
    }
}
