using System.Runtime.InteropServices;
using FFmpeg.Interop.Native;

namespace FFmpeg.Interop;

/// <summary>A colour as CIE 1931 xy coordinates.</summary>
/// <param name="X">The x coordinate.</param>
/// <param name="Y">The y coordinate.</param>
public readonly record struct Chromaticity(Rational X, Rational Y);

/// <summary>The primaries and white point of a display.</summary>
/// <param name="Red">The red primary.</param>
/// <param name="Green">The green primary.</param>
/// <param name="Blue">The blue primary.</param>
/// <param name="White">The white point.</param>
public sealed record DisplayPrimaries(
    Chromaticity Red,
    Chromaticity Green,
    Chromaticity Blue,
    Chromaticity White
);

/// <summary>The darkest and brightest a display shows, in cd/m².</summary>
/// <param name="Minimum">The darkest.</param>
/// <param name="Maximum">The brightest.</param>
public readonly record struct LuminanceRange(Rational Minimum, Rational Maximum);

/// <summary>
/// The display HDR content was mastered on (SMPTE ST 2086, <see cref="AVMasteringDisplayMetadata"/>), which
/// a display with a smaller range tone-maps from.
/// </summary>
public sealed record MasteringDisplay
{
    /// <summary>The display's primaries and white point, when stated.</summary>
    public DisplayPrimaries? Primaries { get; init; }

    /// <summary>The display's luminance range, when stated.</summary>
    public LuminanceRange? Luminance { get; init; }

    // SAFETY: the struct is numbers alone, and the read checks that the data is long enough.
    internal static MasteringDisplay? Read(ReadOnlySpan<byte> data)
    {
        if (data.IsEmpty)
        {
            return null;
        }

        AVMasteringDisplayMetadata native =
            unsafe(
            MemoryMarshal.Read<AVMasteringDisplayMetadata>(data)
        );
        return new()
        {
            // Red, green and blue in turn, each as x and y.
            Primaries =
                native.has_primaries != 0
                    ? new(
                        new(native.display_primaries[0], native.display_primaries[1]),
                        new(native.display_primaries[2], native.display_primaries[3]),
                        new(native.display_primaries[4], native.display_primaries[5]),
                        new(native.white_point[0], native.white_point[1])
                    )
                    : null,
            Luminance =
                native.has_luminance != 0
                    ? new LuminanceRange(native.min_luminance, native.max_luminance)
                    : null,
        };
    }

    internal void Write(ref AVMasteringDisplayMetadata native)
    {
        native.has_primaries = Primaries is null ? 0 : 1;
        if (Primaries is { } primaries)
        {
            ReadOnlySpan<Chromaticity> colours = [primaries.Red, primaries.Green, primaries.Blue];
            for (int i = 0; i < colours.Length; i++)
            {
                native.display_primaries[2 * i] = colours[i].X;
                native.display_primaries[(2 * i) + 1] = colours[i].Y;
            }

            native.white_point[0] = primaries.White.X;
            native.white_point[1] = primaries.White.Y;
        }

        native.has_luminance = Luminance is null ? 0 : 1;
        if (Luminance is { } luminance)
        {
            native.min_luminance = luminance.Minimum;
            native.max_luminance = luminance.Maximum;
        }
    }
}

/// <summary>How bright HDR content gets (CTA-861.3, <see cref="AVContentLightMetadata"/>), in cd/m².</summary>
/// <param name="Maximum">The brightest pixel of the content (MaxCLL).</param>
/// <param name="FrameAverage">The brightest average of a picture (MaxFALL).</param>
public readonly record struct ContentLight(int Maximum, int FrameAverage)
{
    // SAFETY: the struct is numbers alone, and the read checks that the data is long enough.
    internal static ContentLight? Read(ReadOnlySpan<byte> data)
    {
        if (data.IsEmpty)
        {
            return null;
        }

        AVContentLightMetadata native =
            unsafe(
            MemoryMarshal.Read<AVContentLightMetadata>(data)
        );
        return new((int)native.MaxCLL, (int)native.MaxFALL);
    }

    internal void Write(ref AVContentLightMetadata native)
    {
        native.MaxCLL = (uint)Maximum;
        native.MaxFALL = (uint)FrameAverage;
    }
}
