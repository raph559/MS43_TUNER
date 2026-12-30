using MS43Logger.Core.LiveTuning;

namespace MS43Logger.Core.Tests;

public sealed class LiveAutoSendTests
{
    private static async Task<(FakeOverlayEcu Ecu, LiveTuningSession Session, byte[] Map)> OpenAsync()
    {
        var image = FakeOverlayEcu.MapSwitchImage(MapSwitchMode.Live, distinctBanks: true);
        var ecu = FakeOverlayEcu.MapSwitchFw065(image, initialSlot: 2);
        var session = new LiveTuningSession(ecu);
        var detection = await session.StartAsync();
        await session.TickAsync();
        return (ecu, session, (byte[])detection.Flash[202].Clone());
    }

    [Fact]
    public async Task BurstSendsOnlyTheLastSnapshotAndDoesNotReplayItAfterAKeyCycle()
    {
        var (ecu, session, map) = await OpenAsync();
        var results = new List<string?>();
        var auto = new LiveAutoSend(session, 202, results.Add);
        map[0]++;
        auto.Edit(map);
        map[0]++;
        auto.Edit(map);
        var expected = (byte[])map.Clone();
        map[1]++;
        await auto.Idle;
        Assert.Null(Assert.Single(results));
        Assert.Equal(expected, session.SentCopy(202));
        Assert.True(auto.IsCurrent);
        auto.Edit(map);
        await auto.Idle;
        Assert.Equal(map, session.SentCopy(202));
        Assert.Equal(OverlayState.On, ecu.Entries[202].State);
        await session.RebindAsync(ecu);
        await session.StartAsync();
        await session.TickAsync();
        Assert.False(auto.IsCurrent);
        ecu.KeyCycle();
        ecu.Running = true;
        await session.TickAsync();
        Assert.Equal(OverlayState.Free, ecu.Entries[202].State);
        Assert.False(auto.IsCurrent);
    }

    [Fact]
    public async Task UndoBeforeThePauseAndExplicitCancellationDoNotTouchTheLine()
    {
        var (ecu, session, map) = await OpenAsync();
        var count = ecu.Requests.Count;
        var results = new List<string?>();
        var auto = new LiveAutoSend(session, 202, results.Add);
        map[0]++;
        auto.Edit(map);
        map[0]--;
        auto.Edit(map);
        await auto.Idle;
        map[0]++;
        auto.Edit(map);
        auto.Stop();
        await auto.Idle;
        Assert.Empty(results);
        Assert.Equal(count, ecu.Requests.Count);
    }

    [Theory]
    [InlineData("slot")]
    [InlineData("disconnect")]
    [InlineData("timeout")]
    [InlineData("refused")]
    [InlineData("stall")]
    public async Task AChangedSessionOrAnErrorStopsFurtherAutomaticWrites(string cause)
    {
        var (ecu, session, map) = await OpenAsync();
        var results = new List<string?>();
        var auto = new LiveAutoSend(session, 202, results.Add);
        map[0]++;
        auto.Edit(map);
        switch (cause)
        {
            case "slot": Assert.True(ecu.SwitchSlotOnCar(3)); break;
            case "disconnect": await session.RebindAsync(ecu); await session.StartAsync(); break;
            case "timeout": ecu.FailNext = new TimeoutException(); break;
            case "refused": ecu.RefuseLoad = (202, OverlayReason.Overlap); break;
            case "stall": ecu.Stall(); break;
        }
        await auto.Idle;
        Assert.False(auto.IsCurrent);
        Assert.False(session.IsStopped);
        var sent = ecu.Requests.Count;
        auto.Edit(map);
        await auto.Idle;
        Assert.Equal(sent, ecu.Requests.Count);
        Assert.Equal(OverlayState.Free, ecu.Entries[202].State);
        if (cause != "disconnect") Assert.NotNull(Assert.Single(results));
    }
}
