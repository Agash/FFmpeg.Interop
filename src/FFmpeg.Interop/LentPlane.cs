using System.Runtime.InteropServices;

namespace FFmpeg.Interop;

/// <summary>One plane of a picture in memory lent to FFmpeg (<see cref="Frame.WrapPlanes"/>).</summary>
/// <param name="Address">The first byte of the plane's first row.</param>
/// <param name="Length">The bytes readable from there.</param>
/// <param name="Stride">The bytes from one row to the next.</param>
[StructLayout(LayoutKind.Auto)]
public readonly record struct LentPlane(nint Address, int Length, int Stride);
