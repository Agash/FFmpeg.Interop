using System.Collections.Immutable;

namespace FFmpeg.Interop;

/// <summary>What frames one output of a <see cref="FilterGraph"/> gives: video or audio.</summary>
public closed record FilterOutput;

/// <summary>What a video output gives; the graph converts to the first format it can reach.</summary>
public sealed record VideoFilterOutput : FilterOutput
{
    /// <summary>The pixel formats the frames may come in, most preferred first; any when empty.</summary>
    public ImmutableArray<PixelFormat> PixelFormats { get; init; } = [];
}

/// <summary>What an audio output gives; the graph resamples and remixes to what is listed.</summary>
public sealed record AudioFilterOutput : FilterOutput
{
    /// <summary>The sample formats the frames may come in; any when empty.</summary>
    public ImmutableArray<SampleFormat> SampleFormats { get; init; } = [];

    /// <summary>The sample rates the frames may come in; any when empty.</summary>
    public ImmutableArray<int> SampleRates { get; init; } = [];

    /// <summary>The channel layouts the frames may come in; any when empty.</summary>
    public ImmutableArray<ChannelLayout> ChannelLayouts { get; init; } = [];

    /// <summary>
    /// How many samples every frame but the last has, for an encoder that takes a fixed number
    /// (<see cref="Encoder.FrameSize"/>); 0 leaves the frames as the filters make them.
    /// </summary>
    public int FrameSize { get; init; }
}
