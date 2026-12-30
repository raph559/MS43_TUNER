namespace MS43Logger.Core.LiveTuning;

/// <summary>
/// One explicit opt-in on a clean map. The editor calls Edit only for user changes, and Stop when
/// leaving the map. A burst replaces pending snapshots. A write already on the wire finishes first.
/// </summary>
public sealed class LiveAutoSend(LiveTuningSession session, int table, Action<string?> completed, TimeProvider? time = null)
{
    public static readonly TimeSpan QuietPeriod = TimeSpan.FromMilliseconds(400);
    private readonly int _epoch = session.EditEpoch;
    private uint? _connection = session.Last?.Session;
    private readonly int _slot = session.ActiveSlot;
    private CancellationTokenSource? _pending;
    private bool _stopped;

    public bool IsCurrent => !_stopped && !session.IsStopped && session.EditEpoch == _epoch
        && session.Last is { Running: true } status && status.Session == _connection && status.ActiveSlot == _slot
        && session.Detection is { Problem: null } && session.ActiveSlot == _slot;

    public Task Idle { get; private set; } = Task.CompletedTask;

    public void Stop()
    {
        _stopped = true;
        _pending?.Cancel();
    }

    public void Edit(byte[] copy)
    {
        if (!IsCurrent) return;
        _pending?.Cancel();
        _pending = new CancellationTokenSource();
        Idle = SendAfterPauseAsync(Idle, (byte[])copy.Clone(), _pending);
    }

    private async Task SendAfterPauseAsync(Task previous, byte[] snapshot, CancellationTokenSource pending)
    {
        try
        {
            var delay = Task.Delay(QuietPeriod, time ?? TimeProvider.System, pending.Token);
            await previous;
            await delay;
            if (pending.IsCancellationRequested || !IsCurrent) return;
            var basis = session.Intent(table) == MapIntent.None ? null : session.SentCopy(table);
            if (snapshot.AsSpan().SequenceEqual(basis ?? session.Detection!.Flash[table])) return;

            var result = await session.SendAutomaticAsync(table, snapshot, _epoch, pending.Token);
            if (result.Refused is not null || result.FreeFirst is not null)
                Fail(session.Problem ?? "Auto-send stopped. Check the current map and connection.");
            else if (!_stopped)
            {
                // A first write opens the overlay session and replaces the initial zero token.
                _connection = session.Last?.Session;
                completed(null);
            }
        }
        catch (OperationCanceledException) when (pending.IsCancellationRequested) { }
        catch (Exception error)
        {
            Fail(error.Message);
        }
        finally
        {
            if (ReferenceEquals(_pending, pending)) _pending = null;
            pending.Dispose();
        }
    }

    private void Fail(string reason)
    {
        if (_stopped) return;
        Stop();
        completed(reason);
    }
}
