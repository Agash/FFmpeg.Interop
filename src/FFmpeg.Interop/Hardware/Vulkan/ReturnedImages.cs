using System.Diagnostics.CodeAnalysis;

namespace FFmpeg.Interop;

// The pictures readers have returned, from any thread, for the exporter's next submission to take back.
internal sealed class ReturnedImages
{
    private readonly Lock _gate = new();

    // Under the gate: a queue reuses its buffer, where a concurrent one allocates a segment every few dozen
    // frames.
    private readonly Queue<ExportedImage> _images = new();
    private bool _closed;

    // False once closed: the picture is the caller's to free.
    public bool TryAdd(ExportedImage image)
    {
        lock (_gate)
        {
            if (_closed)
            {
                return false;
            }

            _images.Enqueue(image);
            return true;
        }
    }

    public bool TryTake([NotNullWhen(true)] out ExportedImage? image)
    {
        lock (_gate)
        {
            return _images.TryDequeue(out image);
        }
    }

    public void Close()
    {
        lock (_gate)
        {
            _closed = true;
        }
    }
}
