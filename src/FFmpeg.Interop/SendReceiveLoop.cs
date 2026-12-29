namespace FFmpeg.Interop;

/// <summary>
/// FFmpeg's send and receive contract as one step: an input is sent, retried while output has to be received first, and
/// everything it gives is received.
/// </summary>
/// <param name="output">What the output is received into; the loop disposes it.</param>
/// <param name="trySend">Sends an input, or the end of the stream for null; false while output waits.</param>
/// <param name="receive">Receives into the output.</param>
internal sealed class SendReceiveLoop<TInput, TOutput>(
    TOutput output,
    Func<TInput?, bool> trySend,
    Func<TOutput, CodecStatus> receive
) : IDisposable
    where TInput : class
    where TOutput : class, IDisposable
{
    private Func<CancellationToken, bool>? _next;
    private TInput? _input;
    private bool _isSent;

    public OutputSequence<TOutput> Run(TInput? input)
    {
        if (_input is not null)
        {
            throw new InvalidOperationException(
                "The output of the last call has to be read to its end first."
            );
        }

        _isSent = trySend(input);
        _input = _isSent ? null : input;
        return new(output, _next ??= MoveNext);
    }

    /// <summary>Forgets an input that was not taken.</summary>
    public void Reset() => _input = null;

    public void Dispose() => output.Dispose();

    private bool MoveNext(CancellationToken cancellationToken)
    {
        if (!_isSent)
        {
            _isSent = trySend(_input);
        }

        CodecStatus status = receive(output);
        if (status is CodecStatus.NeedsInput && !_isSent)
        {
            // Everything that was in the way is received, so the input is taken now.
            _isSent = trySend(_input);
            status = receive(output);
        }

        if (_isSent)
        {
            _input = null;
        }
        else if (status is CodecStatus.NeedsInput)
        {
            throw new InvalidOperationException("FFmpeg neither took input nor gave output.");
        }

        return status is CodecStatus.Available;
    }
}
