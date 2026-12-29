using System.Collections.Immutable;
using System.Runtime.InteropServices;
using System.Text;
using FFmpeg.Interop.Native;
using static FFmpeg.Interop.Native.LibAVCodec;

namespace FFmpeg.Interop;

/// <summary>Turns subtitle packets into texts and pictures.</summary>
public sealed class SubtitleDecoder : CodecContext
{
    // SAFETY: the handle keeps the codec context for as long as the decoder is not disposed, and a decoded
    // subtitle is copied before it is freed.
    private SubtitleDecoder(Codec codec)
        : base(codec) { }

    /// <summary>
    /// The Advanced SubStation Alpha script header with the styles the events name; empty for pictures.
    /// </summary>
    public string Header
    {
        get
        {
            AVCodecContext* context = NativePointer;
            return unsafe(
                context->subtitle_header is null
                    ? string.Empty
                    : Encoding.UTF8.GetString(context->subtitle_header, context->subtitle_header_size)
            );
        }
    }

    /// <summary>Opens a decoder for packets that come without a container.</summary>
    /// <param name="codec">A subtitle decoder.</param>
    /// <param name="packetTimeBase">The time base of the packets' timestamps.</param>
    /// <param name="extraData">Codec setup data, for formats that carry it out of band.</param>
    /// <param name="codecOptions">Codec-private options. Unknown names are an error.</param>
    /// <returns>The decoder.</returns>
    public static SubtitleDecoder Create(
        Codec codec,
        Rational packetTimeBase,
        ReadOnlySpan<byte> extraData = default,
        IReadOnlyDictionary<string, string>? codecOptions = null
    ) => unsafe(Create(codec, null, packetTimeBase, codecOptions, extraData));

    /// <safety>The parameters are null or valid for the call.</safety>
    internal static unsafe SubtitleDecoder Create(
        Codec codec,
        AVCodecParameters* parameters,
        Rational packetTimeBase,
        IReadOnlyDictionary<string, string>? codecOptions,
        ReadOnlySpan<byte> extraData = default
    )
    {
        if (!codec.IsDecoder || codec.MediaType != MediaType.Subtitle)
        {
            throw new ArgumentException($"{codec} is not a subtitle decoder.", nameof(codec));
        }

        SubtitleDecoder decoder = new(codec);
        try
        {
            AVCodecContext* context = decoder.NativePointer;
            unsafe
            {
                if (parameters is not null)
                {
                    FFmpegError.ThrowIfError(avcodec_parameters_to_context(context, parameters));
                }

                decoder.SetExtraData(extraData);
                context->pkt_timebase = packetTimeBase;
            }

            decoder.Open(codecOptions);
            return decoder;
        }
        catch
        {
            decoder.Dispose();
            throw;
        }
    }

    /// <summary>Decodes a packet.</summary>
    /// <param name="packet">
    /// The packet, or null at end of stream: call until it gives null for the subtitles a decoder still holds.
    /// </param>
    /// <returns>The subtitle, or null when the packet completes none.</returns>
    public Subtitle? Decode(Packet? packet)
    {
        AVSubtitle subtitle = default;
        int found = 0;
        unsafe
        {
            if (packet is null)
            {
                // An empty packet drains the decoder.
                using Packet empty = new();
                FFmpegError.ThrowIfError(
                    avcodec_decode_subtitle2(NativePointer, &subtitle, &found, empty.NativePointer),
                    "avcodec_decode_subtitle2"
                );
            }
            else
            {
                FFmpegError.ThrowIfError(
                    avcodec_decode_subtitle2(
                        NativePointer,
                        &subtitle,
                        &found,
                        packet.NativePointer
                    ),
                    "avcodec_decode_subtitle2"
                );
            }

            if (found == 0)
            {
                return null;
            }

            try
            {
                return Read(&subtitle);
            }
            finally
            {
                avsubtitle_free(&subtitle);
            }
        }
    }

    /// <safety>The subtitle is one a decoder filled.</safety>
    private static unsafe Subtitle Read(AVSubtitle* subtitle)
    {
        unsafe
        {
            TimeSpan? timestamp =
                subtitle->pts == LibAVUtil.AV_NOPTS_VALUE
                    ? null
                    : Rational.Microseconds.ToTimeSpan(subtitle->pts);
            ImmutableArray<SubtitleContent>.Builder contents =
                ImmutableArray.CreateBuilder<SubtitleContent>((int)subtitle->num_rects);
            for (int i = 0; i < subtitle->num_rects; i++)
            {
                AVSubtitleRect* rect = subtitle->rects[i];
                SubtitleContent? content = rect->type switch
                {
                    AVSubtitleType.SUBTITLE_ASS => new StyledSubtitle(
                        NativeString.Read(rect->ass) ?? string.Empty
                    ),
                    AVSubtitleType.SUBTITLE_TEXT => new PlainSubtitle(
                        NativeString.Read(rect->text) ?? string.Empty
                    ),
                    AVSubtitleType.SUBTITLE_BITMAP => ReadBitmap(rect),
                    _ => null,
                };
                if (content is not null)
                {
                    contents.Add(content);
                }
            }

            // No end, 0 or the largest value, means until the next subtitle.
            return new Subtitle(
                timestamp + TimeSpan.FromMilliseconds(subtitle->start_display_time),
                subtitle->end_display_time is 0 or uint.MaxValue
                    ? null
                    : timestamp + TimeSpan.FromMilliseconds(subtitle->end_display_time),
                contents.ToImmutable()
            );
        }
    }

    /// <safety>The rectangle is a decoder's, with a picture.</safety>
    private static unsafe BitmapSubtitle ReadBitmap(AVSubtitleRect* rect)
    {
        unsafe
        {
            byte[] pixels = new byte[checked(rect->w * rect->h)];
            for (int row = 0; row < rect->h; row++)
            {
                new ReadOnlySpan<byte>(
                    rect->data[0] + ((nint)row * rect->linesize[0]),
                    rect->w
                ).CopyTo(pixels.AsSpan(row * rect->w));
            }

            return new BitmapSubtitle(
                rect->x,
                rect->y,
                rect->w,
                rect->h,
                ImmutableCollectionsMarshal.AsImmutableArray(pixels),
                [.. new ReadOnlySpan<uint>(rect->data[1], rect->nb_colors)]
            );
        }
    }
}
