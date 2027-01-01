using System.Text;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Headless.XUnit;
using MS43Logger.Core.LiveTuning;
using MS43Logger.Core.Tests;
using MS43Logger.Core.Tuning;

namespace MS43Logger.AvaloniaApp.Tests;

public sealed class LiveTuningMapSwitchTests : IDisposable
{
    private readonly string _folder = TestShell.NewFolder();
    private static readonly string BundledXdf = FindBundledXdf();

    public void Dispose()
    {
        if (Directory.Exists(_folder)) Directory.Delete(_folder, recursive: true);
    }

    private static string FindBundledXdf()
    {
        for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir is not null; dir = dir.Parent)
        {
            var path = Path.Combine(dir.FullName, "definitions", "Siemens_MS43_MS43X001_512K_v1.0.0.xdf");
            if (File.Exists(path)) return path;
        }
        throw new FileNotFoundException("Bundled MS43X001 XDF not found.");
    }

    private static string WriteBin(string folder, string name, byte[] bytes)
    {
        Directory.CreateDirectory(folder);
        var path = Path.Combine(folder, name);
        File.WriteAllBytes(path, bytes);
        return path;
    }

    private static byte[] MakePlainBin()
    {
        var bytes = FakeOverlayEcu.CurrentImage();
        Encoding.ASCII.GetBytes("ca43X001.DAT").CopyTo(bytes, 0x70040);
        return bytes;
    }

    private static byte[] MakeSwitchBin(MapSwitchMode mode = MapSwitchMode.Live, bool distinctBanks = true)
    {
        var bytes = FakeOverlayEcu.MapSwitchImage(mode, distinctBanks: distinctBanks);
        Encoding.ASCII.GetBytes("ca43X001.DAT").CopyTo(bytes, 0x70040);
        "LTOV"u8.CopyTo(bytes.AsSpan(0x4B544));
        return bytes;
    }

    [AvaloniaFact]
    public async Task MapSwitchUi_ShowsSlotInfo_HidesBenchButtonsOnLiveBuild_AndShowsThemOnBench()
    {
        var (window, shell) = TestShell.Create();
        try
        {
            window.Show();
            window.FindControl<ToggleButton>("TabLiveTuning")!.IsChecked = true;
            Avalonia.Threading.Dispatcher.UIThread.RunJobs();

            var liveBytes = MakeSwitchBin(MapSwitchMode.Live);
            var binPath = WriteBin(_folder, "live-switch.bin", liveBytes);
            await shell.Tune.OpenAsync(binPath, BundledXdf);

            var ecu = FakeOverlayEcu.MapSwitch((byte[])liveBytes.Clone(), MapSwitchMode.Live, initialSlot: 2);
            await shell.LiveTuning.AttachLine(ecu);
            Avalonia.Threading.Dispatcher.UIThread.RunJobs();

            Assert.True(shell.LiveTuning.HasMapSwitch);
            Assert.Equal(2, shell.LiveTuning.ActiveSlot);
            Assert.Equal("firmware 0.5", shell.LiveTuning.OverlayLabel);
            Assert.Null(shell.LiveTuning.BinDiffers);
            Assert.Contains("Firmware 0.5 found · Slot 2", shell.LiveTuning.LinkText, StringComparison.Ordinal);
            Assert.Equal("Slot 2 of 3 · steering-wheel switch", shell.LiveTuning.SlotText);
            Assert.Equal("slot=2", shell.LiveTuning.CsvCell);
            Assert.Contains("firmware 0.5 · Slot 2", shell.Fun.ModeText, StringComparison.Ordinal);
            Assert.True(Find.Named<Control>(window, "LiveSlotPanel").IsEffectivelyVisible);
            Assert.False(Find.Named<Control>(window, "LiveSlotButtons").IsEffectivelyVisible);

            // Switched table vs shared VE header scope.
            shell.LiveTuning.Selected = shell.LiveTuning.Maps[0];
            Assert.Contains("Slot 2", shell.LiveTuning.SelectedHeaderText, StringComparison.Ordinal);
            shell.LiveTuning.Selected = shell.LiveTuning.Maps[143];
            Assert.Contains("Shared", shell.LiveTuning.SelectedHeaderText, StringComparison.Ordinal);

            // Bench mode (0x82) shows the diagnostic selector when stopped & empty.
            var benchBytes = MakeSwitchBin(MapSwitchMode.Bench);
            var bench = FakeOverlayEcu.MapSwitch((byte[])benchBytes.Clone(), MapSwitchMode.Bench, initialSlot: 1);
            bench.Running = false;
            await shell.LiveTuning.AttachLine(bench);
            Avalonia.Threading.Dispatcher.UIThread.RunJobs();

            Assert.True(shell.LiveTuning.OffersSlots);
            Assert.True(shell.LiveTuning.CanSelectSlot);
            Assert.True(Find.Named<Control>(window, "LiveSlotButtons").IsEffectivelyVisible);

            await shell.LiveTuning.SelectSlotAsync(3);
            Avalonia.Threading.Dispatcher.UIThread.RunJobs();
            Assert.Equal(3, shell.LiveTuning.ActiveSlot);
            Assert.Equal(3, Find.Named<Controls.SlotPicker>(window, "LiveSlotButtons").Slot);
        }
        finally
        {
            shell.LiveTuning.Dispose();
            shell.Fun.Dispose();
            window.Close();
        }
    }

    [AvaloniaFact]
    public async Task IdenticalSlot1AndSlot2_KeepEditsIsolatedPerSlot_AndRebuildsOnSwitch()
    {
        var bytes = MakeSwitchBin(MapSwitchMode.Live, distinctBanks: false);
        var binPath = WriteBin(_folder, "same-banks.bin", bytes);
        var tune = new TuneViewModel(AppSettings.Load(_folder));
        await tune.OpenAsync(binPath, BundledXdf);
        var ecu = FakeOverlayEcu.MapSwitch((byte[])bytes.Clone(), MapSwitchMode.Live, initialSlot: 1);
        var store = new LiveEditStore(Path.Combine(_folder, "live-edits.json"));
        using var page = new LiveTuningViewModel(new MainWindowViewModel(ports: () => ["COM1"]), tune, store);
        await page.AttachLine(ecu);

        var origByte0 = bytes[OverlayCatalogue.MapsFw04[0].Address];
        page.Selected = page.Maps[0];
        page.Editor!.Selection = new CellRange(0, 0, 0, 0);
        Assert.True(page.Editor.Apply(new EditRequest(EditKind.Step, 2)), page.Editor.Message);
        Assert.Equal((byte)(origByte0 + 2), page.Page!.Image.Bytes[OverlayCatalogue.MapsFw04[0].Address]);

        // Switch to Slot 2 on the car: Slot 2 starts from flash (not Slot 1's edit) and shows no spurious KeptForOtherFlash.
        Assert.True(ecu.SwitchSlotOnCar(2));
        await page.TickAsync();
        Assert.Equal(2, page.ActiveSlot);
        Assert.Equal(origByte0, page.Page!.Image.Bytes[OverlayCatalogue.MapsFw04[0].Address]);
        Assert.Null(page.KeptForOtherFlash);

        // Edit Slot 2 differently (+4), then switch back to Slot 1: Slot 1's +2 edit comes back cleanly.
        page.Editor!.Selection = new CellRange(0, 0, 0, 0);
        Assert.True(page.Editor.Apply(new EditRequest(EditKind.Step, 4)), page.Editor.Message);
        Assert.Equal((byte)(origByte0 + 4), page.Page!.Image.Bytes[OverlayCatalogue.MapsFw04[0].Address]);

        Assert.True(ecu.SwitchSlotOnCar(1));
        await page.TickAsync();
        Assert.Equal(1, page.ActiveSlot);
        Assert.Equal((byte)(origByte0 + 2), page.Page!.Image.Bytes[OverlayCatalogue.MapsFw04[0].Address]);
    }

    [AvaloniaFact]
    public async Task CopyToTuneAndLimiter_InSlot2_WritesSlot2Bank_AndRefusesPlainBin()
    {
        var bytes = MakeSwitchBin(MapSwitchMode.Live, distinctBanks: true);
        var switchBinPath = WriteBin(_folder, "switch.bin", bytes);
        var plainBinPath = WriteBin(_folder, "plain.bin", MakePlainBin());
        var tune = new TuneViewModel(AppSettings.Load(_folder));
        await tune.OpenAsync(switchBinPath, BundledXdf);
        var ecu = FakeOverlayEcu.MapSwitch((byte[])bytes.Clone(), MapSwitchMode.Live, initialSlot: 2);
        using var page = new LiveTuningViewModel(new MainWindowViewModel(ports: () => ["COM1"]), tune, new LiveEditStore(Path.Combine(_folder, "live-edits.json")));
        await page.AttachLine(ecu);

        var slot1Addr = OverlayCatalogue.MapsFw04[0].Address;
        var slot2Addr = SlotLayout.V1.Address(OverlayCatalogue.MapsFw065[0].Address, 2);
        var slot1Before = tune.Document!.Image.Bytes[slot1Addr];
        var slot2Before = tune.Document.Image.Bytes[slot2Addr];

        // Edit ign98_pl in Slot 2 and send live.
        page.Selected = page.Maps[0];
        page.Editor!.Selection = new CellRange(0, 0, 0, 0);
        Assert.True(page.Editor.Apply(new EditRequest(EditKind.Step, 3)), page.Editor.Message);
        Assert.True(await page.SendAsync(page.Maps[0]), page.Problem);

        // Copy to Tune writes to Slot 2's bank (0x71480) and leaves Slot 1 (0x77315) untouched.
        Assert.Null(await page.CopyToTuneAsync([page.Maps[0]]));
        Assert.Equal(slot1Before, tune.Document.Image.Bytes[slot1Addr]);
        Assert.Equal((byte)(slot2Before + 3), tune.Document.Image.Bytes[slot2Addr]);

        // Limiter hysteresis copy writes to Slot 2's hysteresis (0x71429), leaving Slot 1 (0x70BFF) untouched.
        var slot1HystBefore = tune.Document.Image.Bytes[LimiterInBin.HysteresisAt];
        page.LimiterHysteresis = "128";
        page.LimiterEnabled = true;
        await page.SendLimiterAsync();
        page.CopyLimiterToTune();
        Assert.Equal(slot1HystBefore, tune.Document.Image.Bytes[LimiterInBin.HysteresisAt]);
        Assert.Equal((byte)4, tune.Document.Image.Bytes[SlotLayout.V1.Address(LimiterInBin.HysteresisAt, 2)]);

        // Undo reverses the copy cleanly.
        Assert.True(tune.History!.Undo());

        // Switching the Tune tab to a plain (non-map-switch) bin safely refuses Slot 2 copies.
        await tune.OpenAsync(plainBinPath, BundledXdf);
        var plainBefore = tune.Document!.Image.ToArray();
        var refusal = await page.CopyToTuneAsync([page.Maps[0]]);
        Assert.NotNull(refusal);
        Assert.StartsWith("Nothing was copied", refusal, StringComparison.Ordinal);
        Assert.Equal(plainBefore, tune.Document.Image.ToArray());

        page.CopyLimiterToTune();
        Assert.StartsWith("Nothing was copied", page.Problem, StringComparison.Ordinal);
        Assert.Equal(plainBefore, tune.Document.Image.ToArray());
    }

    private static byte[] MakeFirmware07Bin()
    {
        var bytes = FakeOverlayEcu.MapSwitchImage(slots: SlotLayout.V2);
        Encoding.ASCII.GetBytes("ca43X001.DAT").CopyTo(bytes, 0x70040);
        "LTOV"u8.CopyTo(bytes.AsSpan(0x4B544));
        (bytes[0x4B548], bytes[0x4B549]) = (11, 5);
        return bytes;
    }

    [AvaloniaFact]
    public async Task Firmware07_TheSlotButtonsWorkWithTheEngineRunning_AndARefusalSaysWhatToDo()
    {
        var (window, shell) = TestShell.Create();
        try
        {
            window.Show();
            window.FindControl<ToggleButton>("TabLiveTuning")!.IsChecked = true;
            var bytes = MakeFirmware07Bin();
            await shell.Tune.OpenAsync(WriteBin(_folder, "fw07.bin", bytes), BundledXdf);
            var ecu = FakeOverlayEcu.MapSwitchFw07((byte[])bytes.Clone());
            var page = shell.LiveTuning;
            await page.AttachLine(ecu);
            Avalonia.Threading.Dispatcher.UIThread.RunJobs();

            Assert.True(ecu.Running);
            Assert.Null(page.BinDiffers);
            Assert.Contains("Firmware 0.7 found · Slot 1 · engine running", page.LinkText, StringComparison.Ordinal);
            var buttons = Find.Named<Control>(window, "LiveSlotButtons");
            Assert.True(buttons.IsEffectivelyVisible && buttons.IsEffectivelyEnabled);
            Assert.DoesNotContain("bench", page.SlotHintText, StringComparison.OrdinalIgnoreCase);

            await page.SelectSlotAsync(2);
            Avalonia.Threading.Dispatcher.UIThread.RunJobs();
            Assert.Equal((2, 2, null), (ecu.ActiveSlot, page.ActiveSlot, page.Problem));
            Assert.Equal(20, page.Page!.Image.Bytes[0x71351]);

            ecu.RefuseSlot = OverlayReason.Fuel;
            await page.SelectSlotAsync(3);
            Assert.Equal("Slot 3 was not selected: that slot is for another fuel; stop the engine first.", page.Problem);
            Assert.Equal(2, page.ActiveSlot);
            ecu.RefuseSlot = null;

            // An edit in the ECU takes the buttons away until it is reverted.
            page.Selected = page.Maps[0];
            page.Editor!.Selection = new CellRange(0, 0, 0, 0);
            Assert.True(page.Editor.Apply(new EditRequest(EditKind.Step, 1)), page.Editor.Message);
            Assert.True(await page.SendAsync(page.Maps[0]), page.Problem);
            Avalonia.Threading.Dispatcher.UIThread.RunJobs();
            Assert.False(buttons.IsEffectivelyEnabled);
            Assert.Equal("Revert live edits before switching slots.", page.SlotHintText);
            await page.RevertAllAsync();
            Avalonia.Threading.Dispatcher.UIThread.RunJobs();
            Assert.True(buttons.IsEffectivelyEnabled);
        }
        finally
        {
            shell.LiveTuning.Dispose();
            shell.Fun.Dispose();
            window.Close();
        }
    }

    /// <summary>Firmware 0.7: whatever is copied out of slot 2 lands in slot 2, and every other byte of the bin stays.</summary>
    [AvaloniaFact]
    public async Task Firmware07_CopyToTuneFromSlot2_ChangesSlot2Only_AndRefusesTheOlderSlotLayout()
    {
        var bytes = MakeFirmware07Bin();
        var tune = new TuneViewModel(AppSettings.Load(_folder));
        await tune.OpenAsync(WriteBin(_folder, "fw07-copy.bin", bytes), BundledXdf);
        var ecu = FakeOverlayEcu.MapSwitchFw07((byte[])bytes.Clone(), initialSlot: 2, automatic: true);
        using var page = new LiveTuningViewModel(new MainWindowViewModel(ports: () => ["COM1"]), tune, new LiveEditStore(Path.Combine(_folder, "live-edits.json")));
        await page.AttachLine(ecu);
        Assert.Equal("Automatic gearbox limits · RPM in steps of 32", page.LimiterGearboxText);
        Assert.All(page.LimiterGears, gear => Assert.Equal((200 * 32).ToString(), gear.Rpm));

        // A pedal table, pops, the blip, and the launch control bytes the slots shared before.
        page.Selected = page.Maps[189];
        page.Editor!.Selection = new CellRange(0, 0, 0, 0);
        Assert.True(page.Editor.Apply(new EditRequest(EditKind.Step, 5)), page.Editor.Message);
        void Set(int group, int offset, string value)
        {
            var row = page.BuildScalarRows(page.Maps[group].Map)![offset];
            row.Editor.Input = value;
            Assert.True(row.Editor.Apply(), row.Editor.Message);
            row.Dispose();
        }
        Set(OverlaySettings.Pops, 1, "3.3");
        Set(OverlaySettings.Blip, 2, "77");
        Set(OverlaySettings.LaunchControl, 1, "17");
        Set(OverlaySettings.LaunchContact, 1, "160");
        var rows = new[] { 189, OverlaySettings.Pops, OverlaySettings.Blip, OverlaySettings.LaunchControl, OverlaySettings.LaunchContact }.Select(i => page.Maps[i]).ToArray();
        foreach (var row in rows) Assert.True(await page.SendAsync(row), page.Problem);
        Assert.Null(await page.CopyToTuneAsync(rows));
        page.LimiterGears[0].Rpm = "4800";
        page.LimiterHysteresis = "128";
        page.LimiterMode = 0;
        page.LimiterEnabled = true;
        await page.SendLimiterAsync();
        page.CopyLimiterToTune();
        Assert.StartsWith("Copied the confirmed limiter settings (Slot 2)", page.Problem, StringComparison.Ordinal);

        var after = tune.Document!.Image.ToArray();
        int Own(int address) => SlotLayout.V2.Address(address, 2);
        var expected = new Dictionary<int, byte>
        {
            [Own(0x71351)] = 33, [Own(0x71362)] = 77, [Own(0x7132D)] = 17, [Own(0x71359)] = 5,
            [Own(LimiterInBin.AutomaticGearsAt)] = 150, [Own(LimiterInBin.HysteresisAt)] = 4, [Own(LimiterInBin.ModeAt)] = 0,
        };
        foreach (var (at, value) in expected) Assert.Equal((at, value), (at, after[at]));
        var changed = Enumerable.Range(0, after.Length).Where(at => after[at] != bytes[at]).ToArray();
        Assert.Equal(expected.Keys.Append(Own(0x7E8D4)).Order(), changed);
        Assert.All(changed, at => Assert.InRange(at, 0x71410, 0x7292F));

        // A 0.6.5 bin keeps its slots in layout 1: pops and the pedal would land in all three. Nothing is copied.
        var older = MakeSwitchBin();
        (older[0x4B548], older[0x4B549]) = (11, 4);
        await tune.OpenAsync(WriteBin(_folder, "fw065-copy.bin", older), BundledXdf);
        var before = tune.Document!.Image.ToArray();
        Assert.Equal("Nothing was copied: the open bin has the slots of another firmware version, so Slot 2 maps cannot be copied into it.",
            await page.CopyToTuneAsync(rows));
        page.CopyLimiterToTune();
        Assert.StartsWith("Nothing was copied: the open bin has the slots of another firmware version", page.Problem, StringComparison.Ordinal);
        Assert.Equal(before, tune.Document.Image.ToArray());
    }

    [AvaloniaFact]
    public async Task Firmware06MapSwitch_Shows198MapsAndCopiesId183ToSlot2Bank()
    {
        var bytes = MakeSwitchBin(MapSwitchMode.Live, distinctBanks: true);
        bytes[0x4B548] = 11;
        bytes[0x4B549] = 2;
        var binPath = WriteBin(_folder, "fw06-switch.bin", bytes);
        var tune = new TuneViewModel(AppSettings.Load(_folder));
        await tune.OpenAsync(binPath, BundledXdf);
        var ecu = FakeOverlayEcu.MapSwitchFw06((byte[])bytes.Clone(), MapSwitchMode.Live, initialSlot: 2);
        using var page = new LiveTuningViewModel(new MainWindowViewModel(ports: () => ["COM1"]), tune, new LiveEditStore(Path.Combine(_folder, "live-edits.json")));
        await page.AttachLine(ecu);

        Assert.True(page.HasMapSwitch);
        Assert.Equal("firmware 0.6", page.OverlayLabel);
        Assert.Equal(2, page.ActiveSlot);
        Assert.Contains("Firmware 0.6 found · Slot 2", page.LinkText, StringComparison.Ordinal);
        Assert.Equal(198, page.Maps.Count);

        var row183 = page.Maps[183];
        var row189 = page.Maps[189];
        page.Selected = row183;
        Assert.Contains("Slot 2", page.SelectedHeaderText, StringComparison.Ordinal);
        page.Selected = row189;
        Assert.Contains("Shared", page.SelectedHeaderText, StringComparison.Ordinal);

        // Edit ID 183 (ip_dri_n_sp_is__tco) in Slot 2, send live, and Copy to Tune -> writes 0x72140, leaves 0x79F74 untouched.
        var slot1Addr = OverlayCatalogue.MapsFw06[183].Address;
        var slot2Addr = SlotLayout.V1.Address(OverlayCatalogue.MapsFw065[183].Address, 2);
        var slot1Before = tune.Document!.Image.Bytes.Slice(slot1Addr, 12).ToArray();
        var slot2Before = tune.Document.Image.Bytes.Slice(slot2Addr, 12).ToArray();

        page.Selected = row183;
        page.Editor!.Selection = new CellRange(0, 0, 0, 0);
        Assert.True(page.Editor.Apply(new EditRequest(EditKind.Step, 2)), page.Editor.Message);
        Assert.True(await page.SendAsync(row183), page.Problem);
        Assert.Null(await page.CopyToTuneAsync([row183]));

        Assert.Equal(slot1Before, tune.Document.Image.Bytes.Slice(slot1Addr, 12).ToArray());
        Assert.NotEqual(slot2Before, tune.Document.Image.Bytes.Slice(slot2Addr, 12).ToArray());
    }

    /// <summary>
    /// Firmware 0.6.1's full-load VANOS curves are shared: sent live from any slot, Copy to Tune writes them at their one
    /// place in the bin and nowhere else.
    /// </summary>
    [AvaloniaFact]
    public async Task Firmware061_SendsAFullLoadVanosCurveAndCopiesItToTheBin()
    {
        var bytes = MakeSwitchBin(MapSwitchMode.Live, distinctBanks: true);
        bytes[0x4B548] = 11;
        bytes[0x4B549] = 3;
        for (var i = 0; i < 16; i++) bytes[0x7635C + i] = (byte)(140 + i);
        var binPath = WriteBin(_folder, "fw061-switch.bin", bytes);
        var tune = new TuneViewModel(AppSettings.Load(_folder));
        await tune.OpenAsync(binPath, BundledXdf);
        var ecu = FakeOverlayEcu.MapSwitchFw061((byte[])bytes.Clone(), MapSwitchMode.Live, initialSlot: 2);
        using var page = new LiveTuningViewModel(new MainWindowViewModel(ports: () => ["COM1"]), tune, new LiveEditStore(Path.Combine(_folder, "live-edits.json")));
        await page.AttachLine(ecu);

        Assert.Equal("firmware 0.6.1", page.OverlayLabel);
        Assert.Contains("Firmware 0.6.1 found · Slot 2", page.LinkText, StringComparison.Ordinal);
        Assert.Equal(202, page.Maps.Count);

        var row = page.Maps[198];
        page.Selected = row;
        Assert.Contains("ip_cam_sp_ron98_in_fl__n", page.SelectedHeaderText, StringComparison.Ordinal);
        Assert.Contains("Shared", page.SelectedHeaderText, StringComparison.Ordinal);
        page.Editor!.Selection = new CellRange(3, 0, 3, 0);
        Assert.True(page.Editor.Apply(new EditRequest(EditKind.Step, -4)), page.Editor.Message);
        Assert.True(await page.SendAsync(row), page.Problem);
        Assert.Null(await page.CopyToTuneAsync([row]));

        var expected = (byte[])bytes.Clone();
        expected[0x7635C + 3] -= 4;
        Assert.Equal(expected, tune.Document!.Image.ToArray());
    }

    [AvaloniaFact]
    public async Task Firmware065_AutoSendAppliesOnlyTheSelectedSlotAndDisarmsOnDisconnect()
    {
        var bytes = MakeSwitchBin();
        bytes[0x4B548] = 11;
        bytes[0x4B549] = 4;
        var tune = new TuneViewModel(AppSettings.Load(_folder));
        await tune.OpenAsync(WriteBin(_folder, "fw065.bin", bytes), BundledXdf);
        var ecu = FakeOverlayEcu.MapSwitchFw065((byte[])bytes.Clone(), initialSlot: 2);
        var store = new LiveEditStore(Path.Combine(_folder, "live-edits.json"));
        using var page = new LiveTuningViewModel(new MainWindowViewModel(ports: () => ["COM1"]), tune, store);
        await page.AttachLine(ecu);
        var row = page.Maps[202];
        page.Selected = row;
        Assert.False(page.AutoSend);
        Assert.Contains("ip_bc_fixed_pwm__n", page.SelectedHeaderText);
        var address = SlotLayout.V1.Address(OverlayCatalogue.MapsFw065[202].Address, 2);
        page.AutoSend = true;
        Assert.True(page.AutoSend, page.ReadOnlyReason);
        page.Editor!.Selection = new CellRange(0, 0, 0, 0);
        Assert.True(page.Editor.Apply(new EditRequest(EditKind.Step, 2)), page.Editor.Message);
        Assert.True(page.Editor.Apply(new EditRequest(EditKind.Step, 1)), page.Editor.Message);
        Assert.Equal(OverlayState.Free, row.State);
        for (var i = 0; i < 80 && row.HasUnsent; i++) await Task.Delay(25);
        Assert.Equal(OverlayState.On, row.State);
        Assert.False(row.HasUnsent);
        Assert.Single(store.KeysHolding(row.Map.Key));
        Assert.Null(await page.CopyToTuneAsync([row]));
        var expected = (byte[])bytes.Clone();
        expected[address] += 3;
        Assert.Equal(expected, tune.Document!.Image.ToArray());

        Assert.True(page.Editor.Apply(new EditRequest(EditKind.Step, 2)));
        await page.AttachLine(null);
        Assert.False(page.AutoSend);
        await page.AttachLine(ecu);
        await Task.Delay(LiveAutoSend.QuietPeriod + TimeSpan.FromMilliseconds(50));
        Assert.True(page.Maps[202].HasUnsent);
        Assert.False(page.CanAutoSend);
    }
}
