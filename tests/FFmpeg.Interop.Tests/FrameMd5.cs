using System.Diagnostics.CodeAnalysis;
using System.Security.Cryptography;

namespace FFmpeg.Interop.Tests;

/// <summary>The MD5 of a picture's packed bytes, as the ffmpeg tool's framemd5 output has it.</summary>
internal static class FrameMd5
{
    public static string Of(Frame frame)
    {
        byte[] image = new byte[frame.GetImageSize()];
        Assert.AreEqual(image.Length, frame.CopyImageTo(image));
        return Of(image);
    }

    [SuppressMessage(
        "Security",
        "CA5351:Do not use broken cryptographic algorithms",
        Justification = "The ffmpeg tool's framemd5 output is what the hash is compared with."
    )]
    public static string Of(ReadOnlySpan<byte> image) =>
        Convert.ToHexStringLower(MD5.HashData(image));
}
