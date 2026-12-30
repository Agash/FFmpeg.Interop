#pragma warning disable IDE0380 // The modifier makes the callers vouch for what they pass (see the safety notes); the rule only looks at the body.
using System.Runtime.InteropServices;

namespace FFmpeg.Interop;

internal static class NativeString
{
    /// <safety>The value is null, or a string that ends with a zero byte.</safety>
    public static unsafe string? Read(sbyte* value) => unsafe(Marshal.PtrToStringUTF8((nint)value));
}

/// <summary>A NUL-terminated UTF-8 copy of a string for a <c>const char*</c> parameter.</summary>
internal readonly ref struct Utf8String : IDisposable
{
    private readonly nint _pointer;

    public Utf8String(string? value) =>
        _pointer = value is null ? 0 : Marshal.StringToCoTaskMemUTF8(value);

    public sbyte* Pointer => (sbyte*)_pointer;

    public static implicit operator sbyte*(Utf8String value) => value.Pointer;

    public void Dispose()
    {
        // SAFETY: the memory is this instance's own, from StringToCoTaskMemUTF8, or null.
        unsafe
        {
            Marshal.FreeCoTaskMem(_pointer);
        }
    }
}
