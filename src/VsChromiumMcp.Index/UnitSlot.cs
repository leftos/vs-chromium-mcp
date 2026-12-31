namespace VsChromiumMcp.Index;

/// <summary>A slot held by one caller at a time and handed on in the order the callers arrived.</summary>
internal sealed class UnitSlot {
    private readonly Lock _lock = new();
    private readonly LinkedList<TaskCompletionSource> _waiting = [];
    private bool _isTaken;

    /// <summary>Waits for the slot. The caller's place is taken during the call, before the returned task ends.</summary>
    /// <exception cref="OperationCanceledException">Cancelled before the slot was handed over; the caller does not hold it.</exception>
    public async Task EnterAsync(CancellationToken cancellationToken) {
        var turn = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        lock (_lock) {
            if (!_isTaken) {
                _isTaken = true;
                return;
            }
            _waiting.AddLast(turn);
        }
        using var registration = cancellationToken.Register(() => Leave(turn, cancellationToken));
        await turn.Task;
    }

    /// <summary>Hands the slot to the caller that has waited longest.</summary>
    public void Release() {
        lock (_lock) {
            if (_waiting.First is not { } next) {
                _isTaken = false;
                return;
            }
            _waiting.RemoveFirst();
            next.Value.SetResult();
        }
    }

    private void Leave(TaskCompletionSource turn, CancellationToken cancellationToken) {
        lock (_lock) {
            if (_waiting.Remove(turn)) {
                turn.SetCanceled(cancellationToken);
            }
        }
    }
}
