namespace VsChromiumMcp.Tests;

/// <summary>
/// One direction of an in-memory pipe. Each write is read as a chunk of its own, and the writer can wait until
/// the reader has come back for more, which it does only after it handled everything written before.
/// </summary>
internal sealed class ChunkStream : Stream {
    private readonly Lock _lock = new();
    private readonly Queue<byte[]> _chunks = new();
    private ReadOnlyMemory<byte> _current;
    private bool _completed;
    private TaskCompletionSource _written = NewSignal();
    private TaskCompletionSource _drained = NewSignal();

    public override bool CanRead => true;
    public override bool CanSeek => false;
    public override bool CanWrite => true;
    public override long Length => throw new NotSupportedException();

    public override long Position {
        get => throw new NotSupportedException();
        set => throw new NotSupportedException();
    }

    /// <summary>Ends when the reader waits for the next chunk with nothing left to read.</summary>
    public Task WaitDrainedAsync() {
        lock (_lock) {
            return _drained.Task;
        }
    }

    /// <summary>Ends the stream after what was written.</summary>
    public void Complete() {
        lock (_lock) {
            _completed = true;
            _written.TrySetResult();
        }
    }

    public override void Write(ReadOnlySpan<byte> buffer) {
        lock (_lock) {
            if (_completed) {
                throw new IOException("the pipe is closed");
            }
            _chunks.Enqueue(buffer.ToArray());
            if (_drained.Task.IsCompleted) {
                _drained = NewSignal();
            }
            _written.TrySetResult();
        }
    }

    public override void Write(byte[] buffer, int offset, int count) {
        Write(buffer.AsSpan(offset, count));
    }

    public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default) {
        while (true) {
            Task written;
            lock (_lock) {
                if (_current.IsEmpty && _chunks.TryDequeue(out var chunk)) {
                    _current = chunk;
                }
                if (!_current.IsEmpty) {
                    var count = Math.Min(buffer.Length, _current.Length);
                    _current[..count].CopyTo(buffer);
                    _current = _current[count..];
                    return count;
                }
                _drained.TrySetResult();
                if (_completed) {
                    return 0;
                }
                _written = NewSignal();
                written = _written.Task;
            }
            await written.WaitAsync(cancellationToken);
        }
    }

    public override Task<int> ReadAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken) {
        return ReadAsync(buffer.AsMemory(offset, count), cancellationToken).AsTask();
    }

    public override int Read(byte[] buffer, int offset, int count) {
        throw new NotSupportedException();
    }

    public override void Flush() { }

    public override long Seek(long offset, SeekOrigin origin) {
        throw new NotSupportedException();
    }

    public override void SetLength(long value) {
        throw new NotSupportedException();
    }

    private static TaskCompletionSource NewSignal() {
        return new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
    }
}
