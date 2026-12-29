using System.Diagnostics.CodeAnalysis;

namespace FFmpeg.Interop;

/// <summary>
/// The frames or packets one call gives, for <see langword="foreach"/>. All of them come in the same object, which belongs to
/// what gives them: each is valid until the next one, and one to keep is cloned.
/// </summary>
/// <remarks>Enumerating allocates nothing. What an abandoned loop left comes with the next call.</remarks>
/// <typeparam name="T"><see cref="Frame"/> or <see cref="Packet"/>.</typeparam>
[SuppressMessage(
    "Performance",
    "CA1815:Override equals and operator equals on value types",
    Justification = "It is enumerated, and never compared."
)]
public readonly struct OutputSequence<T>
    where T : class
{
    private readonly T _output;
    private readonly Func<CancellationToken, bool> _next;
    private readonly CancellationToken _cancellationToken;

    internal OutputSequence(
        T output,
        Func<CancellationToken, bool> next,
        CancellationToken cancellationToken = default
    )
    {
        _output = output;
        _next = next;
        _cancellationToken = cancellationToken;
    }

    /// <summary>Gets the enumerator.</summary>
    /// <returns>The enumerator.</returns>
    public Enumerator GetEnumerator() => new(this);

    /// <summary>Steps through an <see cref="OutputSequence{T}"/>.</summary>
    [SuppressMessage(
        "Performance",
        "CA1815:Override equals and operator equals on value types",
        Justification = "It is enumerated, and never compared."
    )]
    public readonly struct Enumerator
    {
        private readonly OutputSequence<T> _sequence;

        internal Enumerator(OutputSequence<T> sequence) => _sequence = sequence;

        /// <summary>The current frame or packet.</summary>
        public T Current => _sequence._output;

        /// <summary>Fills <see cref="Current"/> with the next one.</summary>
        /// <returns>Whether there was one.</returns>
        public bool MoveNext() => _sequence._next(_sequence._cancellationToken);
    }
}
