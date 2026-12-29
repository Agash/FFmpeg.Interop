using System.Collections.Immutable;
using System.Text;

namespace FFmpeg.Interop;

/// <summary>A subtitle: what to show, from when until when.</summary>
/// <param name="Start">When it appears, in the input's time; null when the packet had no timestamp.</param>
/// <param name="End">When it goes; null when it stays until the next one, which may be empty and only clear it.</param>
/// <param name="Contents">The texts and pictures shown together.</param>
public sealed record Subtitle(
    TimeSpan? Start,
    TimeSpan? End,
    ImmutableArray<SubtitleContent> Contents
);

/// <summary>One text or picture of a <see cref="Subtitle"/>.</summary>
public closed record SubtitleContent;

/// <summary>A plain text.</summary>
/// <param name="Text">The text.</param>
public sealed record PlainSubtitle(string Text) : SubtitleContent;

/// <summary>
/// A text with its styling, as an event line of Advanced SubStation Alpha, which FFmpeg turns every text format
/// into. The styles it names are in <see cref="SubtitleDecoder.Header"/>.
/// </summary>
/// <param name="Event">The line: read order, layer, style, name, three margins, effect and text.</param>
public sealed record StyledSubtitle(string Event) : SubtitleContent
{
    private const int FieldsBeforeText = 8;

    /// <summary>The text alone, without style overrides, its line breaks as <c>\n</c>.</summary>
    public string Text
    {
        get
        {
            // The text is the last field and may hold commas of its own.
            int start = 0;
            for (int i = 0; i < FieldsBeforeText; i++)
            {
                int comma = Event.IndexOf(',', start);
                if (comma < 0)
                {
                    return string.Empty;
                }

                start = comma + 1;
            }

            StringBuilder text = new(Event.Length - start);
            for (int i = start; i < Event.Length; i++)
            {
                char next = i + 1 < Event.Length ? Event[i + 1] : '\0';
                switch (Event[i])
                {
                    case '{' when Event.IndexOf('}', i) is >= 0 and int close:
                        i = close;
                        break;
                    case '\\' when next is 'N' or 'n':
                        text.Append('\n');
                        i++;
                        break;
                    case '\\' when next is 'h':
                        text.Append('\u00A0');
                        i++;
                        break;
                    default:
                        text.Append(Event[i]);
                        break;
                }
            }

            return text.ToString();
        }
    }
}

/// <summary>A picture, as DVDs, Blu-rays and broadcasts carry subtitles.</summary>
/// <param name="X">Its left edge in the video.</param>
/// <param name="Y">Its top edge in the video.</param>
/// <param name="Width">Its width.</param>
/// <param name="Height">Its height.</param>
/// <param name="Pixels">Its rows without gaps, each pixel an index into the palette.</param>
/// <param name="Palette">The colours, as 32-bit ARGB with straight alpha.</param>
public sealed record BitmapSubtitle(
    int X,
    int Y,
    int Width,
    int Height,
    ImmutableArray<byte> Pixels,
    ImmutableArray<uint> Palette
) : SubtitleContent;
