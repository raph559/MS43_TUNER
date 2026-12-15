using MS43Logger.Core.Tests;
using MS43Logger.Mobile;

namespace MS43Logger.Mobile.Tests;

/// <summary>
/// The head unit's cable writes, and what Fun does when the overlay link stops: on the car, logging worked while
/// every overlay request ended with "The cable did not take the frame", and the session never came back.
/// </summary>
public sealed class CableWriteTests
{
    [Fact]
    public void ATransferTheCableDoesNotTakeIsTriedAgain()
    {
        var counters = new CableCounters();
        var results = new Queue<int>([-1, 5, 4]);
        var offered = new List<(int Offset, int Count)>();

        CableWrite.Send(9, 500, (offset, count, _) => { offered.Add((offset, count)); return results.Dequeue(); }, () => false, counters, _ => { });

        Assert.Equal([(0, 9), (0, 9), (5, 4)], offered);
        Assert.Equal((1L, 1L, 0L), (counters.Frames, counters.Retries, counters.Failures));
        Assert.Contains("result -1", counters.LastTrouble);
    }

    [Fact]
    public void AFrameThatNeverGoesIsATimeoutNotTheEndOfTheLink()
    {
        var counters = new CableCounters();
        var error = Assert.Throws<TimeoutException>(() => CableWrite.Send(9, 500, (_, _, _) => -1, () => false, counters, _ => { }));
        Assert.Contains("3 tries", error.Message);
        Assert.Equal((0L, 2L, 1L), (counters.Frames, counters.Retries, counters.Failures));
    }

    [Fact]
    public void ACableThatIsGoneEndsTheLink()
    {
        Assert.Throws<IOException>(() => CableWrite.Send(9, 500, (_, _, _) => -1, () => true, new CableCounters(), _ => { }));
    }

    [Fact]
    public async Task AStoppedSessionStartsAgainOnTheSameLine()
    {
        var ecu = new FakeOverlayEcu(FakeOverlayEcu.CurrentImage());
        var fun = new FunController(FunController.LoadBundledXdf()) { RetryAfterMilliseconds = 0 };
        var restarted = 0;
        fun.SessionRestarted += (_, _) => restarted++;
        await fun.AttachAsync(ecu);
        Assert.True(fun.IsLive, fun.ReadOnlyReason);

        // What the head unit saw: an I/O failure in the middle of a status, which stops the session for good.
        ecu.FailNext = new IOException("The cable did not take the frame.");
        await fun.TickAsync();
        Assert.False(fun.IsLive);
        Assert.StartsWith("The link to the overlay stopped", fun.ReadOnlyReason);
        Assert.Contains("did not take the frame", fun.LastStop);

        await fun.TickAsync();

        Assert.True(fun.IsLive, fun.ReadOnlyReason);
        Assert.Equal(1, restarted);
        Assert.Equal(1, fun.Restarts);
        fun.FieldsOf("pops").Single(f => f.Label == "Duration").Apply("2.0");
        Assert.True(await fun.SendAsync("pops"), fun.Problem);
    }

    [Fact]
    public async Task ADetectionThatDidNotFinishIsRunAgain()
    {
        var ecu = new FakeOverlayEcu(FakeOverlayEcu.CurrentImage());
        var fun = new FunController(FunController.LoadBundledXdf()) { RetryAfterMilliseconds = 0 };
        ecu.FailWhen = request => request is [0x06, ..] ? new TimeoutException("lost") : null;
        await fun.AttachAsync(ecu);
        Assert.False(fun.IsLive);

        ecu.FailWhen = null;
        await fun.TickAsync();

        Assert.True(fun.IsLive, fun.ReadOnlyReason);
    }
}
