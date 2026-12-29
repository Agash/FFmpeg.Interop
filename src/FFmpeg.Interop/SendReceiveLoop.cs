namespace FFmpeg.Interop;

/// <summary>
/// FFmpeg's send and receive contract as one step: an input is sent, and everything it gives is received. Input that is
/// refused while output waits is kept until that output is received, also over a loop that was left early.
/// </summary>
/// <param name="output">What the output is received into; the loop disposes it.</param>
/// <param name="trySend">Sends an input, or the end of the stream for null; false while output waits.</param>
/// <param name="receive">Receives into the output.</param>
/// <param name="clone">A new reference to an input, which its caller may fill again.</param>
internal sealed class SendReceiveLoop<TInput, TOutput>(
    TOutput output,
    Func<TInput?, bool> trySend,
    Func<TOutput, CodecStatus> receive,
    Func<TInput, TInput> clone
) : IDisposable
    where TInput : class, IDisposable
    where TOutput : class, IDisposable
{
    private readonly Queue<TInput> _refused = [];
    private Func<CancellationToken, bool>? _next;
    private bool _endRefused;

    private bool IsWaiting => _refused.Count > 0 || _endRefused;

    public OutputSequence<TOutput> Run(TInput? input)
    {
        if (IsWaiting || !trySend(input))
        {
            if (input is null)
            {
                _endRefused = true;
            }
            else
            {
                _refused.Enqueue(clone(input));
            }
        }

        return new(output, _next ??= _ => MoveNext());
    }

    /// <summary>Forgets the input that waits.</summary>
    public void Reset()
    {
        while (_refused.TryDequeue(out TInput? input))
        {
            input.Dispose();
        }

        _endRefused = false;
    }

    public void Dispose()
    {
        Reset();
        output.Dispose();
    }

    private bool MoveNext()
    {
        _ = SendWaiting();
        CodecStatus status = receive(output);
        while (status is CodecStatus.NeedsInput && IsWaiting)
        {
            if (!SendWaiting())
            {
                throw new InvalidOperationException("FFmpeg neither took input nor gave output.");
            }

            status = receive(output);
        }

        return status is CodecStatus.Available;
    }

    // Whether any of it was taken.
    private bool SendWaiting()
    {
        bool sent = false;
        while (_refused.TryPeek(out TInput? input))
        {
            bool taken = false;
            bool failed = true;
            try
            {
                taken = trySend(input);
                failed = false;
            }
            finally
            {
                // An input FFmpeg cannot use is not tried again.
                if (taken || failed)
                {
                    _refused.Dequeue().Dispose();
                }
            }

            if (!taken)
            {
                return sent;
            }

            sent = true;
        }

        if (_endRefused && trySend(null))
        {
            _endRefused = false;
            sent = true;
        }

        return sent;
    }
}
