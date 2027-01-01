using MS43Logger.Core;
using MS43Logger.Core.LiveTuning;
using MS43Logger.Core.Tests;
using MS43Logger.Core.Tuning;
using MS43Logger.Mobile;

namespace MS43Logger.Mobile.Tests;

/// <summary>
/// The engine's position on the head unit's Live tuning grid. The page there holds only what was read from the ECU
/// (the maps, the calibration's name, an opened map's breakpoints and their counts), so the first thing checked is
/// that it places a sample exactly where a whole bin does.
/// </summary>
public sealed class LiveMapCursorTests
{
    private static readonly Lazy<XdfDefinition> Xdf = new(FunController.LoadBundledXdf);
    private static readonly AdxDefinition Definition = BundledDefinitions.Load(CarLink.Variant);

    private sealed class ManualTime : TimeProvider
    {
        private DateTimeOffset _now = new(2026, 11, 10, 12, 0, 0, TimeSpan.Zero);
        public override DateTimeOffset GetUtcNow() => _now;
        public void Advance(double seconds) => _now += TimeSpan.FromSeconds(seconds);
    }

    private sealed class WatchSpy : IWatchTarget
    {
        public List<uint?> Asked { get; } = new();
        public uint? Watched { get; set; }
        public void SetWatch(uint? address) => Asked.Add(address);
    }

    private static XdfTable TableOf(int index) =>
        Xdf.Value.Tables.First(t => t.Z.Data.Address is { } address && BinImage.ToOffset(address) == OverlayCatalogue.Maps[index].Address);

    /// <summary>
    /// The test ECU's flash as firmware 43X001, with the first map's axes as the ECU stores them: the point count, then
    /// rising breakpoints.
    /// </summary>
    private static byte[] Image()
    {
        var image = FakeOverlayEcu.CurrentImage();
        "ca43X001.DAT"u8.CopyTo(image.AsSpan(0x70040));
        var table = TableOf(0);
        var catalogue = LiveInputMap.LoadBundled("43X001")!.FindTable(table.Z.Data.Address!.Value)!;
        long? First(XdfAxis axis) => axis.LinkedTableId is int link && Xdf.Value.FindTableById(link) is { } linked ? linked.Z.Data.Address : axis.Data?.Address;
        foreach (var axis in catalogue.Axes)
        {
            var bytes = axis.ElementBits / 8;
            var count = First(table.Y) == axis.CountAddress + bytes ? table.Z.Data.Rows : table.Z.Data.Cols;
            void Put(int element, int value)
            {
                for (var b = 0; b < bytes; b++) image[BinImage.ToOffset(axis.CountAddress) + element * bytes + b] = (byte)(value >> (8 * b));
            }
            Put(0, count);
            for (var i = 0; i < count; i++) Put(1 + i, 12 + 11 * i);
        }
        return image;
    }

    private static async Task<(LiveMapCursor Cursor, LiveMapsController Maps, ManualTime Time, byte[] Image)> Connected()
    {
        var image = Image();
        var fun = new FunController(Xdf.Value);
        var maps = new LiveMapsController(fun);
        await fun.AttachAsync(new FakeOverlayEcu(image));
        var time = new ManualTime();
        return (new LiveMapCursor(maps, Definition, time), maps, time, image);
    }

    private static LiveSample Sample(ManualTime time, WatchRecord? record = null, uint? watched = null) =>
        new(time.GetUtcNow(), 0, [], new PayloadMaker(Definition).Drive(3000, floored: true), Watch: record, WatchedAddress: watched);

    [Fact]
    public async Task KnockOfTheWholeDriveIsMarkedOnAnIgnitionMap()
    {
        var (cursor, maps, time, _) = await Connected();
        var maker = new PayloadMaker(Definition);
        var index = 0;
        void Drive(double rpm, double cylinder3)
        {
            var payload = maker.Drive(rpm, floored: true);
            maker.Set(payload, "IGAKNK3", -cylinder3);
            time.Advance(0.026);
            cursor.Knock.Add(new LiveSample(time.GetUtcNow(), index++, Definition.DecodePayload(payload), payload));
        }

        // Before the tab was ever in front, and with the marks off: nothing of the drive is lost.
        Drive(3000, 0);
        Drive(3000, 3);
        await maps.SelectAsync(0);
        cursor.IsVisible = true;
        cursor.Tick();
        Assert.True(cursor.OffersKnock);
        var cells = cursor.KnockCells()!;
        Assert.Equal((2, 1, 3d, 3), cells.Cast<KnockCell>().Where(cell => cell.Samples > 0).Select(cell => (cell.Samples, cell.Starts, cell.Retard, cell.Cylinder)).Single());

        // The grid gets the same array until the marks change, and four new ones a second at most.
        Assert.Same(cells, cursor.KnockCells());
        Drive(3000, 3);
        Assert.Same(cells, cursor.KnockCells());
        time.Advance(0.3);
        Assert.Equal(3, cursor.KnockCells()!.Cast<KnockCell>().Sum(cell => cell.Samples));

        cursor.ClearKnock();
        Assert.Equal(0, cursor.KnockCells()!.Cast<KnockCell>().Sum(cell => cell.Samples));
        Assert.False(new HeadUnitSettings().MarkKnock);
    }

    [Fact]
    public async Task ASampleIsPlacedWhereAWholeBinPlacesIt()
    {
        var (cursor, maps, time, image) = await Connected();
        var table = TableOf(0);
        var whole = CalibrationDocument.FromParts(Xdf.Value, BinImage.FromBytes(image, "whole"), null);
        var binding = LiveTableBinding.Resolve(LiveInputMap.LoadBundled("43X001"), whole, table);
        Assert.True(binding.HasInput, binding.Reason);
        var sample = Sample(time);
        var expected = binding.Locate(Definition, sample.Payload.Span, whole.Reader.ReadTable(table).Physical);

        // Before the map is opened its breakpoints are not here: no position, and the reason.
        cursor.IsVisible = true;
        cursor.Push(sample);
        Assert.Null(cursor.Tick());
        Assert.StartsWith("No live input:", cursor.Text);

        await maps.SelectAsync(0);
        var state = cursor.Tick();

        Assert.NotNull(state);
        Assert.Equal(expected.Row, state.Fix.Row);
        Assert.Equal(expected.Col, state.Fix.Col);
        Assert.Equal(expected.Value, state.Fix.Value, 9);
        Assert.False(state.IsStale);
        Assert.StartsWith("Live ", cursor.Text);
        Assert.True(cursor.TextIsLive);

        // No new sample for over a second: the last position, dim.
        time.Advance(1.1);
        Assert.True(cursor.Tick()!.IsStale);
        Assert.EndsWith("(stale)", cursor.Text);
        Assert.False(cursor.TextIsLive);
    }

    [Fact]
    public async Task TheWatchFollowsTheMapShownWhileTheTabIsInFront()
    {
        var (cursor, maps, _, _) = await Connected();
        var spy = new WatchSpy();
        cursor.Watch = () => spy;
        await maps.SelectAsync(0);
        var first = (uint)TableOf(0).Z.Data.Address!.Value;

        cursor.IsVisible = true;
        cursor.Tick();
        cursor.Tick();
        Assert.Equal([first], spy.Asked);

        var other = maps.Entries.First(entry => entry.Index != 0);
        await maps.SelectAsync(other.Index);
        cursor.Tick();
        Assert.Equal((uint)TableOf(other.Index).Z.Data.Address!.Value, spy.Asked[^1]);

        cursor.IsVisible = false;
        Assert.Null(spy.Asked[^1]);
        Assert.Equal(3, spy.Asked.Count);
    }

    [Fact]
    public async Task AWatchRecordGivesTheCellAndSaysWhetherTheEcuReadsTheMap()
    {
        var (cursor, maps, time, _) = await Connected();
        await maps.SelectAsync(0);
        var address = (uint)TableOf(0).Z.Data.Address!.Value;
        var spy = new WatchSpy { Watched = address };
        cursor.Watch = () => spy;
        cursor.IsVisible = true;

        cursor.Push(Sample(time, new WatchRecord(WatchKind.None, 0, 0, 0, 0, 0, 0), address));
        Assert.Null(cursor.Tick());
        Assert.Equal("Not read by the ECU since the connect", cursor.Text);

        cursor.Push(Sample(time, new WatchRecord(WatchKind.MapIndices, 1, 3, 0x8000, 5, 0x4000, 0), address));
        var state = cursor.Tick();
        Assert.NotNull(state);
        Assert.Equal(3.5, state.Fix.Row!.Value.Position);
        Assert.Equal(5.25, state.Fix.Col!.Value.Position);
        Assert.False(state.IsStale);
        Assert.StartsWith("Live exact cell · map ", cursor.Text);
        Assert.EndsWith(" · in use", cursor.Text);

        // The four cells that read drew from are the visited ones.
        var visited = cursor.Visited!;
        Assert.True(visited[3, 5] && visited[4, 5] && visited[3, 6] && visited[4, 6]);
        Assert.Equal(4, visited.Cast<bool>().Count(on => on));

        // The samples go on but the count stands still: the ECU has stopped reading this map.
        time.Advance(1.2);
        cursor.Push(Sample(time, new WatchRecord(WatchKind.MapIndices, 1, 3, 0x8000, 5, 0x4000, 0), address));
        state = cursor.Tick();
        Assert.True(state!.IsStale);
        Assert.Equal("Not read by the ECU now · last read 1 s ago", cursor.Text);

        // A record of the map shown before never shows on this one.
        cursor.Push(Sample(time, new WatchRecord(WatchKind.MapIndices, 9, 1, 0, 1, 0, 0), address + 1));
        spy.Watched = address + 1;
        cursor.Tick();
        Assert.DoesNotContain("in use", cursor.Text ?? string.Empty);
    }

    [Fact]
    public async Task ADroppedLinkTakesThePositionAway()
    {
        var (cursor, maps, time, _) = await Connected();
        await maps.SelectAsync(0);
        cursor.IsVisible = true;
        cursor.Push(Sample(time));
        Assert.NotNull(cursor.Tick());

        Assert.NotNull(cursor.Visited);
        cursor.Clear();

        Assert.Null(cursor.Tick());
        Assert.Null(cursor.State);
        Assert.Null(cursor.Text);
        Assert.NotNull(cursor.Visited);                                     // a drop does not forget where the engine has been
        cursor.ClearVisited();
        Assert.Null(cursor.Visited);
    }
}
