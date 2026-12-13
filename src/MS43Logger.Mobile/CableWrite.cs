using System.Globalization;

namespace MS43Logger.Mobile;

/// <summary>What the cable did with the frames it was given since the app started, for the Settings page.</summary>
public sealed class CableCounters
{
    private long _frames, _retries, _failures;

    /// <summary>Frames the cable took whole.</summary>
    public long Frames => Interlocked.Read(ref _frames);

    /// <summary>Transfers the cable did not take at first and took when tried again.</summary>
    public long Retries => Interlocked.Read(ref _retries);

    /// <summary>Frames given up on after every try.</summary>
    public long Failures => Interlocked.Read(ref _failures);

    /// <summary>The last transfer the cable did not take: "12:19:03 result -1 after 500 ms, 9 bytes, try 1 of 3"; null when none.</summary>
    public string? LastTrouble { get; private set; }

    /// <summary>"1,204 frames sent, 2 tried again, 0 given up".</summary>
    public string Text => string.Create(CultureInfo.InvariantCulture, $"{Frames:N0} frames sent, {Retries:N0} tried again, {Failures:N0} given up");

    internal void Sent() => Interlocked.Increment(ref _frames);

    internal void Retried() => Interlocked.Increment(ref _retries);

    internal void GaveUp() => Interlocked.Increment(ref _failures);

    internal void Trouble(string text) => LastTrouble = text;
}

/// <summary>
/// Writes one frame to a USB serial chip's bulk OUT endpoint with the PC serial port's meaning of a failure. A transfer
/// the cable does not take (an error on the wire, or no room within the timeout) is tried again: USB's data toggle makes
/// a repeated packet harmless, the chip drops the copy it already has. A frame that still does not go is a
/// <see cref="TimeoutException"/>, as a write timeout is on the PC: the logger polls again and the live-tuning session
/// asks the ECU what arrived before it sends anything twice. Only a cable that is gone is an <see cref="IOException"/>,
/// which ends the link.
/// </summary>
public static class CableWrite
{
    /// <summary>How many times one transfer is offered to the cable.</summary>
    public const int Tries = 3;

    /// <param name="count">The frame's length.</param>
    /// <param name="timeoutMilliseconds">The time one transfer may take.</param>
    /// <param name="transfer">Offers the bytes from an offset on (offset, count, timeout): the bytes taken, or 0 or less.</param>
    /// <param name="gone">Whether the cable is no longer there.</param>
    /// <param name="pause">Waits between two tries; the thread's sleep by default.</param>
    public static void Send(int count, int timeoutMilliseconds, Func<int, int, int, int> transfer, Func<bool> gone, CableCounters counters,
        Action<int>? pause = null, Func<DateTime>? clock = null)
    {
        ArgumentNullException.ThrowIfNull(transfer);
        ArgumentNullException.ThrowIfNull(gone);
        ArgumentNullException.ThrowIfNull(counters);
        var done = 0;
        var tries = 0;
        while (done < count)
        {
            var started = Environment.TickCount64;
            var sent = transfer(done, count - done, timeoutMilliseconds);
            if (sent > 0)
            {
                done += Math.Min(sent, count - done);
                tries = 0;
                continue;
            }

            tries++;
            var at = (clock?.Invoke() ?? DateTime.Now).ToString("HH:mm:ss", CultureInfo.InvariantCulture);
            counters.Trouble(string.Create(CultureInfo.InvariantCulture,
                $"{at} result {sent} after {Environment.TickCount64 - started} ms, {count - done} of {count} bytes left, try {tries} of {Tries}"));
            if (gone()) throw new IOException("The cable was disconnected.");
            if (tries >= Tries)
            {
                counters.GaveUp();
                throw new TimeoutException(string.Create(CultureInfo.InvariantCulture,
                    $"The cable did not take the frame ({count - done} of {count} bytes left after {Tries} tries, last result {sent})."));
            }

            counters.Retried();
            (pause ?? Thread.Sleep)(2);
        }

        counters.Sent();
    }
}
