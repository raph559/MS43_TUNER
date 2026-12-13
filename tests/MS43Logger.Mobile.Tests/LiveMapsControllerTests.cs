using MS43Logger.Core.LiveTuning;
using MS43Logger.Core.Tests;
using MS43Logger.Core.Tuning;
using MS43Logger.Mobile;

namespace MS43Logger.Mobile.Tests;

/// <summary>
/// The head unit's Live tuning tab against the V10.4 test ECU: the maps come from the ECU's flash and the reference XDF,
/// edits stay on the page until Send, and the switch, Free, all off and Revert all do what the PC's do.
/// </summary>
public sealed class LiveMapsControllerTests
{
    private static readonly Lazy<XdfDefinition> Xdf = new(TestDefinition.Load);
    private static readonly CellRange Corner = new(0, 0, 0, 0);

    private static async Task<(LiveMapsController Maps, FunController Fun, FakeOverlayEcu Ecu)> Connected()
    {
        var ecu = new FakeOverlayEcu(FakeOverlayEcu.CurrentImage());
        var fun = new FunController(Xdf.Value);
        var maps = new LiveMapsController(fun);
        await fun.AttachAsync(ecu);
        return (maps, fun, ecu);
    }

    private static int Mutations(FakeOverlayEcu ecu) => ecu.Requests.Count(r => r is [0x6D, var sub, ..] && sub is >= 1 and <= 9);

    [XdfFact]
    public void TheReferenceXdfDefinesTheCataloguesMaps()
    {
        var maps = new LiveMapsController(new FunController(Xdf.Value));
        var catalogue = OverlayCatalogue.Maps.Count(map => map.ScalarGroup is null && !map.Reserved);
        Assert.Equal(catalogue, maps.Entries.Count);
        Assert.Equal("Timing", maps.Entries[0].Group);
        Assert.Equal("Ignition", maps.Entries[0].Category);
        Assert.Equal("Vanos", maps.Entries.Single(entry => entry.Index == 3).Category);
        Assert.All(maps.Entries, entry => Assert.NotEqual("Axis", entry.Category));
        Assert.Equal(0, maps.Selected!.Index);
        Assert.Equal(320, maps.Selected.Rows * maps.Selected.Cols);
        Assert.Null(maps.Values);
        Assert.Equal("Not connected.", maps.ReadOnlyReason);
        Assert.False(maps.Step(Corner, 1));
    }

    [XdfFact]
    public async Task ReconnectingToV10DropsVeMapsAndClearsTheirAxes()
    {
        var fun = new FunController(Xdf.Value);
        var maps = new LiveMapsController(fun);
        var v11 = FakeOverlayEcu.V11(FakeOverlayEcu.CurrentImage());
        await fun.AttachAsync(v11);
        Assert.Equal(8, maps.Entries.Count(entry => entry.Group == "VE"));
        await maps.SelectAsync(150);
        Assert.True(maps.AxesRead);
        Assert.StartsWith("VE8", maps.Selected!.Title);
        Assert.Equal("VE", maps.Selected.Category);
        Assert.Equal((16, 16), (maps.Selected.Rows, maps.Selected.Cols));
        await fun.AttachAsync(null);
        await fun.AttachAsync(new FakeOverlayEcu(FakeOverlayEcu.CurrentImage()));
        Assert.Null(fun.Problem);
        Assert.DoesNotContain(maps.Entries, entry => entry.Group == "VE");
        Assert.Equal(0, maps.Selected!.Index);
        Assert.False(maps.AxesRead);
    }

    [XdfFact]
    public async Task AnEditStaysOnThePageUntilItIsSent()
    {
        var (maps, _, ecu) = await Connected();
        await maps.SelectAsync(0);
        Assert.True(maps.AxesRead);
        var before = maps.Values!.Raw[0, 0];
        Assert.Equal("As flashed", maps.StateText(0));
        Assert.Null(maps.WhyNotSend);

        Assert.True(maps.Step(new CellRange(0, 0, 1, 1), 2), maps.Problem);

        var values = maps.Values!;
        Assert.Equal(before + 2, values.Raw[0, 0]);
        Assert.Equal(maps.FlashRaw![1, 1] + 2, values.Raw[1, 1]);
        Assert.Equal(maps.FlashRaw[2, 2], values.Raw[2, 2]);
        Assert.Equal("As flashed · unsent changes", maps.StateText(0));
        Assert.Equal(0, Mutations(ecu));

        Assert.True(await maps.SendAsync(), maps.Problem);

        var entry = ecu.Entries[0];
        Assert.Equal(OverlayState.On, entry.State);
        Assert.Equal((byte)(before + 2), ecu.Copies[entry.Offset]);
        Assert.Equal("LIVE", maps.StateText(0));
        Assert.True(maps.IsOn(0) && maps.CanSwitch(0));
        Assert.Equal(1, maps.LoadedCount);
        Assert.Equal("320 of 896 bytes used · 576 free", maps.MemoryText);
        var tag = Assert.Single(maps.CsvTags);
        Assert.Matches("^" + OverlayCatalogue.Maps[0].Key + "=v[0-9a-f]{8}$", tag);
    }

    [XdfFact]
    public async Task AMapsBreakpointsAreReadFromTheEcuWhenItIsOpened()
    {
        // Breakpoints beside the first map, in the ECU only: the app has no bin to take them from.
        var xdf = Xdf.Value;
        var map = OverlayCatalogue.Maps[0];
        var table = xdf.Tables.First(t => t.Z.Data.Address is { } address && BinImage.ToOffset(address) == map.Address);
        XdfData Axis(XdfAxis axis, int count) =>
            axis.LinkedTableId is int link && xdf.FindTableById(link) is { } linked ? linked.Z.Data : axis.Data! with { Rows = count, Cols = 1 };
        var image = FakeOverlayEcu.CurrentImage();
        foreach (var data in new[] { Axis(table.X, table.Z.Data.Cols), Axis(table.Y, table.Z.Data.Rows) })
            for (var i = 0; i < data.Count * data.ElementBytes; i++)
                image[BinImage.ToOffset(data.Address!.Value) + i] = (byte)(7 + 5 * i);
        var expected = new CalibrationReader(xdf, BinImage.FromBytes(image, "expected")).ReadTable(table);
        Assert.Equal(table.Z.Data.Cols, expected.X.Labels.Distinct().Count());

        var fun = new FunController(xdf);
        var maps = new LiveMapsController(fun);
        await fun.AttachAsync(new FakeOverlayEcu(image));
        Assert.False(maps.AxesRead);
        Assert.NotEqual(expected.X.Labels, maps.Values!.X.Labels);

        await maps.SelectAsync(0);

        Assert.True(maps.AxesRead);
        Assert.Equal(expected.X.Labels, maps.Values!.X.Labels);
        Assert.Equal(expected.Y.Labels, maps.Values.Y.Labels);
        Assert.False(maps.HasUnsent(0));
    }

    [XdfFact]
    public async Task TheSwitchFreeAndRevertAllActOnTheEcu()
    {
        var (maps, _, ecu) = await Connected();
        await maps.SelectAsync(0);
        maps.Step(Corner, 1);
        Assert.True(await maps.SendAsync(), maps.Problem);

        Assert.True(await maps.SetOnAsync(false), maps.Problem);
        Assert.Equal(OverlayState.Ready, ecu.Entries[0].State);
        Assert.Equal("Sent, off", maps.StateText(0));
        Assert.True(await maps.SetAllAsync(true), maps.Problem);
        Assert.Equal(OverlayState.On, ecu.Entries[0].State);

        Assert.True(await maps.FreeAsync(), maps.Problem);
        Assert.Equal(OverlayState.Free, ecu.Entries[0].State);
        Assert.Equal("As flashed · unsent changes", maps.StateText(0));       // the edit stays here

        Assert.True(await maps.SendAsync(), maps.Problem);
        Assert.True(await maps.RevertAllAsync(), maps.Problem);
        Assert.All(ecu.Entries, e => Assert.Equal(OverlayState.Free, e.State));
        Assert.Equal(0, maps.LoadedCount);
    }

    [XdfFact]
    public async Task EditsAreUndoneAndAMapGoesBackToFlashed()
    {
        var (maps, _, _) = await Connected();
        await maps.SelectAsync(0);
        var flashed = maps.FlashRaw!;
        var whole = new CellRange(0, 0, maps.Selected!.Rows - 1, maps.Selected.Cols - 1);

        Assert.True(maps.Add(whole, "1.5"), maps.Problem);
        Assert.NotEqual(flashed[3, 3], maps.Values!.Raw[3, 3]);
        Assert.True(maps.Undo());
        Assert.Equal(flashed[3, 3], maps.Values!.Raw[3, 3]);
        Assert.True(maps.Redo());
        Assert.True(maps.HasUnsent(0));

        Assert.True(maps.ResetToFlash(), maps.Problem);
        Assert.False(maps.HasUnsent(0));
        Assert.Equal(flashed[3, 3], maps.Values!.Raw[3, 3]);
    }

    [XdfTheory]
    [InlineData("abc", "'abc' is not a number.")]
    [InlineData("", "Type a value first.")]
    public async Task ABadValueChangesNothing(string text, string problem)
    {
        var (maps, _, _) = await Connected();
        await maps.SelectAsync(0);
        Assert.False(maps.Set(Corner, text));
        Assert.Equal(problem, maps.Problem);
        Assert.False(maps.HasUnsent(0));
    }

    [XdfFact]
    public async Task AStoppedEngineIsSaidBeforeAnythingIsSent()
    {
        var (maps, fun, ecu) = await Connected();
        ecu.Running = false;
        await fun.TickAsync();
        await maps.SelectAsync(0);
        maps.Step(Corner, 1);

        Assert.False(await maps.SendAsync());

        Assert.StartsWith("Not sent: Start the engine", maps.Problem);
        Assert.Equal(0, Mutations(ecu));
    }

    [XdfFact]
    public async Task AWordMapIsEditedAndSentAsWords()
    {
        var (maps, _, ecu) = await Connected();
        var word = maps.Entries.First(entry => OverlayCatalogue.Maps[entry.Index].ElementBits == 16);
        await maps.SelectAsync(word.Index);
        var before = maps.Values!.Raw[0, 0];

        Assert.True(maps.Step(Corner, 3), maps.Problem);
        Assert.True(await maps.SendAsync(), maps.Problem);

        var entry = ecu.Entries[word.Index];
        Assert.Equal(OverlayState.On, entry.State);
        Assert.Equal(before + 3, ecu.Copies[entry.Offset] | ecu.Copies[entry.Offset + 1] << 8);
    }

    [XdfFact]
    public async Task TheFunTabAndTheMapsShareOneSessionAndOneHistory()
    {
        var (maps, fun, ecu) = await Connected();
        await maps.SelectAsync(0);
        maps.Step(Corner, 1);
        Assert.True(await maps.SendAsync(), maps.Problem);
        fun.FieldsOf("pops").Single(f => f.Label == "Duration").Apply("2.0");
        Assert.True(await fun.SendAsync("pops"), fun.Problem);

        // One editing session with the ECU: both are live, and the big switch takes both off.
        Assert.Equal(OverlayState.On, ecu.Entries[0].State);
        Assert.Equal(OverlayState.On, ecu.Entries[OverlaySettings.Pops].State);
        Assert.True(await maps.SetAllAsync(false), maps.Problem);
        Assert.Equal(OverlayState.Ready, ecu.Entries[0].State);
        Assert.Equal(OverlayState.Ready, ecu.Entries[OverlaySettings.Pops].State);
        Assert.False(fun.IsOn("pops"));
    }

    [XdfFact]
    public async Task KeptEditsComeBackAfterAKeyCycleAndAreSentAgain()
    {
        var folder = Path.Combine(Path.GetTempPath(), "ms43-kept-" + Guid.NewGuid().ToString("N"));
        var path = Path.Combine(folder, "live-edits.json");
        try
        {
            var image = FakeOverlayEcu.CurrentImage();
            var ecu = new FakeOverlayEcu(image);
            var fun = new FunController(Xdf.Value, store: new LiveEditStore(path));
            var maps = new LiveMapsController(fun);
            await fun.AttachAsync(ecu);
            Assert.Equal(0, fun.RestoredCount);
            await maps.SelectAsync(0);
            maps.Step(Corner, 3);
            var edited = maps.Values!.Raw[0, 0];
            Assert.True(await maps.SendAsync(), maps.Problem);
            var second = maps.Entries[1];
            await maps.SelectAsync(second.Index);
            maps.Step(Corner, 2);                                           // edited, never sent
            fun.FieldsOf("pops").Single(f => f.Label == "Duration").Apply("2.0");

            // The file is the PC app's: the map's key and its flashed bytes' hash, then the map's key and its copy.
            var first = OverlayCatalogue.Maps[0];
            var key = first.Key + ":" + LiveEditStore.FlashKey([image.AsSpan(first.Address & 0x7FFFF, first.Bytes).ToArray()]);
            Assert.Equal((byte)edited, new LiveEditStore(path).Load(key)[first.Key][0]);

            // Key off, the app closed. Later: the app again, the engine started.
            ecu.KeyCycle();
            ecu.Running = true;
            fun = new FunController(Xdf.Value, store: new LiveEditStore(path));
            maps = new LiveMapsController(fun);
            await fun.AttachAsync(ecu);

            Assert.Equal(3, fun.RestoredCount);                             // two maps and the pops group
            await maps.SelectAsync(0);
            Assert.Equal(edited, maps.Values!.Raw[0, 0]);
            Assert.Equal("As flashed · unsent changes", maps.StateText(0));
            Assert.Equal([0, second.Index], maps.Unsent.Select(entry => entry.Index));
            Assert.True(fun.HasUnsent("pops"));
            Assert.All(ecu.Entries, entry => Assert.Equal(OverlayState.Free, entry.State));

            Assert.True(await maps.SendAllUnsentAsync(), maps.Problem);

            Assert.Equal(OverlayState.On, ecu.Entries[0].State);
            Assert.Equal(OverlayState.On, ecu.Entries[second.Index].State);
            Assert.Equal((byte)edited, ecu.Copies[ecu.Entries[0].Offset]);
            Assert.Empty(maps.Unsent);
            Assert.Equal(OverlayState.Free, ecu.Entries[OverlaySettings.Pops].State);   // Fun settings are sent from Fun

            // A map put back to flashed is no longer kept.
            Assert.True(maps.ResetToFlash(), maps.Problem);
            Assert.False(new LiveEditStore(path).Load(key).ContainsKey(first.Key));
        }
        finally
        {
            if (Directory.Exists(folder)) Directory.Delete(folder, recursive: true);
        }
    }

    [XdfFact]
    public async Task EditsKeptAgainstOtherFlashedBytesAreNotApplied()
    {
        var folder = Path.Combine(Path.GetTempPath(), "ms43-kept-" + Guid.NewGuid().ToString("N"));
        var path = Path.Combine(folder, "live-edits.json");
        try
        {
            var fun = new FunController(Xdf.Value, store: new LiveEditStore(path));
            var maps = new LiveMapsController(fun);
            await fun.AttachAsync(new FakeOverlayEcu(FakeOverlayEcu.CurrentImage()));
            await maps.SelectAsync(0);
            maps.Step(Corner, 3);

            // Another bin was flashed since: this map's flashed bytes are different.
            fun = new FunController(Xdf.Value, store: new LiveEditStore(path));
            maps = new LiveMapsController(fun);
            await fun.AttachAsync(new FakeOverlayEcu(FakeOverlayEcu.CurrentImage(seed: 1)));
            await maps.SelectAsync(0);

            Assert.Equal(0, fun.RestoredCount);
            Assert.False(maps.HasUnsent(0));
            Assert.Equal(maps.FlashRaw![0, 0], maps.Values!.Raw[0, 0]);
            Assert.Single(new LiveEditStore(path).KeysHolding(OverlayCatalogue.Maps[0].Key));   // still in the file, under its own flash
        }
        finally
        {
            if (Directory.Exists(folder)) Directory.Delete(folder, recursive: true);
        }
    }

    [XdfFact]
    public async Task TheAfrTargetMapReadsInAfrAndTakesLeanerAndRicherCells()
    {
        // The map's equation multiplies by the stoichiometric ratio, a constant elsewhere in the calibration
        // (c_af_stoich_ron98, 14.7): the page has to get it from the ECU, there is no bin to take it from.
        var image = FakeOverlayEcu.CurrentImage();
        image[0x70E11] = 147;
        var ecu = new FakeOverlayEcu(image);
        var fun = new FunController(Xdf.Value);
        var maps = new LiveMapsController(fun);
        await fun.AttachAsync(ecu);
        var afr = maps.Entries.Single(entry => entry.Title == "ip_af_target_ron98__maf__n");
        await maps.SelectAsync(afr.Index);

        var raw = maps.Values!.Raw[0, 0];
        Assert.Equal(14.7 * (384 - raw) / 256, maps.Values.Physical[0, 0], 2);

        // Richer and leaner than flashed, and far from it: the V10 overlay has no step limit and no richer-only rule.
        Assert.True(maps.Set(Corner, "12.5"), maps.Problem);
        Assert.Equal(166, maps.Values!.Raw[0, 0]);
        Assert.True(maps.Set(new CellRange(0, 1, 0, 1), "16"), maps.Problem);
        Assert.Equal(105, maps.Values!.Raw[0, 1]);
        Assert.Equal(16.0, maps.Values.Physical[0, 1], 1);

        // The byte's ends: 7.41 at 255, 22.05 at 0 (past the XDF's 22.0, which is said, not refused).
        maps.Set(new CellRange(1, 0, 1, 0), "5");
        Assert.Equal(255, maps.Values!.Raw[1, 0]);
        Assert.Equal(7.41, maps.Values.Physical[1, 0], 2);
        maps.Set(new CellRange(1, 1, 1, 1), "30");
        Assert.Equal(0, maps.Values!.Raw[1, 1]);
        Assert.Equal(22.05, maps.Values.Physical[1, 1], 2);

        Assert.True(await maps.SendAsync(), maps.Problem);
        var entry = ecu.Entries[afr.Index];
        Assert.Equal(OverlayState.On, entry.State);
        Assert.Equal(new byte[] { 166, 105 }, ecu.Copies.AsSpan(entry.Offset, 2).ToArray());
    }

    [XdfFact]
    public async Task CellsAreCopiedAndPastedAsText()
    {
        var (maps, _, _) = await Connected();
        await maps.SelectAsync(0);
        maps.Step(new CellRange(0, 0, 1, 1), 2);
        var copied = maps.Copy(new CellRange(0, 0, 1, 1))!;
        Assert.Equal(2, copied.Split("\r\n").Length);
        Assert.Contains('\t', copied);

        Assert.True(maps.Paste(4, 5, copied), maps.Problem);

        var values = maps.Values!;
        Assert.Equal(values.Raw[0, 0], values.Raw[4, 5]);
        Assert.Equal(values.Raw[1, 1], values.Raw[5, 6]);
        Assert.True(maps.Undo());
        Assert.Equal(maps.FlashRaw![4, 5], maps.Values!.Raw[4, 5]);

        Assert.False(maps.Paste(0, 0, "not numbers"));
        Assert.StartsWith("Not pasted:", maps.Problem);
        Assert.False(maps.Paste(maps.Selected!.Rows - 1, maps.Selected.Cols - 1, copied));   // would run off the map
    }

    [XdfFact]
    public async Task ARestartedAppShowsTheMapTheEcuHolds()
    {
        var (maps, _, ecu) = await Connected();
        await maps.SelectAsync(0);
        maps.Step(Corner, 4);
        Assert.True(await maps.SendAsync(), maps.Problem);
        var sent = maps.Values!.Raw[0, 0];

        var fun = new FunController(Xdf.Value);
        var restarted = new LiveMapsController(fun);
        await fun.AttachAsync(ecu);
        await restarted.SelectAsync(0);

        Assert.Equal(sent, restarted.Values!.Raw[0, 0]);
        Assert.Equal("LIVE", restarted.StateText(0));
        Assert.False(restarted.HasUnsent(0));
    }
}
