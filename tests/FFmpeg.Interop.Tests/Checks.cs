using System.Globalization;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using static FFmpeg.Interop.Native.LibAVUtil;

namespace FFmpeg.Interop.Tests;

/// <summary>Assertions for FFmpeg return codes and pointers, naming the call that failed.</summary>
internal static class Checks
{
    public static int Check(
        int result,
        [CallerArgumentExpression(nameof(result))] string? call = null
    )
    {
        if (result < 0)
        {
            Assert.Fail(
                string.Create(
                    CultureInfo.InvariantCulture,
                    $"{call} failed: {av_err2str(result)} ({result})"
                )
            );
        }

        return result;
    }

    public static T* NotNull<T>(
        T* pointer,
        [CallerArgumentExpression(nameof(pointer))] string? call = null
    )
        where T : unmanaged
    {
        if (pointer is null)
        {
            Assert.Fail($"{call} returned null.");
        }

        return pointer;
    }

    /// <summary>The value the test goes on with, which has to be there.</summary>
    public static T Required<T>(
        T? value,
        [CallerArgumentExpression(nameof(value))] string? call = null
    )
        where T : struct
    {
        Assert.IsNotNull(value, call);
        return value.Value;
    }

    /// <summary>The object the test goes on with, which has to be there.</summary>
    public static T Required<T>(
        T? value,
        [CallerArgumentExpression(nameof(value))] string? call = null
    )
        where T : class
    {
        Assert.IsNotNull(value, call);
        return value;
    }

    // SAFETY: FFmpeg's strings are zero-terminated and outlive the call.
    public static string? String(sbyte* value) => unsafe(Marshal.PtrToStringUTF8((nint)value));
}
