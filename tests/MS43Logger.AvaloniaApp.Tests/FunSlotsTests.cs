using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Headless.XUnit;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Avalonia.VisualTree;
using MS43Logger.AvaloniaApp.Controls;
using MS43Logger.Core.LiveTuning;
using MS43Logger.Core.Tests;
using MS43Logger.Core.Tuning;

namespace MS43Logger.AvaloniaApp.Tests;

/// <summary>The Fun tab on three slots: a bin's slots edited one by one without a car, and the ECU's slot changed from the tab.</summary>
public sealed class FunSlotsTests : IDisposable
{
    private readonly string _folder = TestShell.NewFolder();

    public void Dispose()
    {
        if (Directory.Exists(_folder)) Directory.Delete(_folder, recursive: true);
    }

    private async Task<(MainWindow Window, ShellViewModel Shell)> Open(byte[] bytes)
    {
        Directory.CreateDirectory(_folder);
        var path = Path.Combine(_folder, "fun-slots.bin");
        File.WriteAllBytes(path, bytes);
        var (window, shell) = TestShell.Create();
        (window.Width, window.Height) = (1280, 800);
        window.Show();
        await shell.Tune.OpenAsync(path, CompareSlotsTests.BundledXdf());
        shell.SelectedTab = ShellViewModel.FunTab;
        Dispatcher.UIThread.RunJobs();
        return (window, shell);
    }

    private static void Close(MainWindow window, ShellViewModel shell)
    {
        shell.LiveTuning.Dispose();
        shell.Fun.Dispose();
        window.Close();
    }

    private static void Choose(FunViewModel fun, string key) => fun.Selected = fun.Features.Single(feature => feature.Key == key);

    private static void Pick(Window window, int slot)
    {
        Find.Named<SlotPicker>(window, "FunSlotPicker").GetVisualDescendants().OfType<ToggleButton>().ElementAt(slot - 1)
            .RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Dispatcher.UIThread.RunJobs();
    }

    private static void Set(FunViewModel fun, string label, string value)
    {
        var editor = fun.ScalarRows.Single(row => row.Label == label).Editor;
        editor.Input = value;
        Assert.True(editor.Apply(), editor.Message);
    }

    private static int[] Changed(byte[] before, CalibrationDocument document) =>
        Enumerable.Range(0, BinImage.Size).Where(at => document.Image.Bytes[at] != before[at]).ToArray();

    [AvaloniaFact]
    public async Task EachSlotOfABinIsEditedOnItsOwn()
    {
        var bytes = CompareSlotsTests.Bin();
        var (window, shell) = await Open(bytes);
        try
        {
            var (fun, document) = (shell.Fun, shell.Tune.Document!);
            Assert.Equal((FunMode.Bin, true, 1), (fun.Mode, fun.ShowsSlots, fun.Slot));
            Choose(fun, FunFeatures.Pops);
            Assert.Equal("4.0", Reading(fun, "Duration"));
            Pick(window, 2);
            Assert.Equal((2, "2.0"), (fun.Slot, Reading(fun, "Duration")));
            Assert.Equal("Each slot has its own settings.", fun.SlotHint);
            Set(fun, "Duration", "3.3");
            Assert.Equal([0x728D1], Changed(bytes, document));
            Assert.Equal(33, document.Image.Bytes[0x728D1]);
            Assert.Equal("Not saved", shell.Tune.SaveStateText);                 // pops is not in the XDF, and still a change
            Screens.Save(window, "fun-slots-pops");

            // The switch the list shows is the slot's too, and the firmware's rules hold for it.
            Choose(fun, FunFeatures.Blip);
            var hold = fun.ScalarRows.Single(row => row.Label == "Hold opening").Editor;
            hold.Input = "30";
            Assert.True(hold.Apply(), hold.Message);
            var opening = fun.ScalarRows.Single(row => row.Label == "Blip opening").Editor;
            opening.Input = "10";
            Assert.False(opening.Apply());
            Assert.Contains("the hold opening is above the blip opening", opening.Message, StringComparison.Ordinal);
            fun.Undo();

            Choose(fun, FunFeatures.LaunchControl);
            Pick(window, 3);
            Assert.Equal(["Activation", "Maximum vehicle speed"], fun.ScalarRows.Take(2).Select(row => row.Label));
            Assert.Equal(["Off", "Always on", "Cruise light on", "ASC off", "A/C on"], fun.ScalarRows[0].Editor.Choices!.Select(choice => choice.Text));
            Set(fun, "Maximum vehicle speed", "17");
            fun.ScalarRows.Single(row => row.Label == "Armed by").Editor.SelectedChoice = fun.ScalarRows.Single(row => row.Label == "Armed by").Editor.Choices![1];
            Assert.Equal([0x71431, 0x728D1, 0x72908], Changed(bytes, document));
            Assert.Equal((17, 1), (document.Image.Bytes[0x71431], document.Image.Bytes[0x72908]));
            Screens.Save(window, "fun-slots-launch");

            // The hardcut, for either gearbox, in one step.
            Choose(fun, FunFeatures.Hardcut);
            var steps = shell.Tune.History!.UndoCount;
            Assert.Equal((199 * 32).ToString(), fun.OfflineGears[0].Rpm);
            fun.OfflineAutomatic = true;
            Assert.Equal((190 * 32).ToString(), fun.OfflineGears[0].Rpm);
            Screens.Save(window, "fun-slots-hardcut");
            fun.OfflineGears[0].Rpm = "4800";
            fun.OfflineHysteresis = "256";
            fun.OfflineMode = 1;
            fun.ApplyOfflineLimiter();
            Assert.Null(fun.Problem);
            Assert.Equal((150, 8, 1), (document.Image.Bytes[0x728A6], document.Image.Bytes[0x71449], document.Image.Bytes[0x7292C]));
            Assert.Equal((steps + 1, "Set hardcut (Slot 3)"), (shell.Tune.History.UndoCount, shell.Tune.History.NextUndoLabel));
            fun.Undo();
            Assert.Equal((190 * 32).ToString(), fun.OfflineGears[0].Rpm);
            Assert.Equal([0x71431, 0x728D1, 0x72908], Changed(bytes, document));
        }
        finally
        {
            Close(window, shell);
        }

        static string Reading(FunViewModel fun, string label) => fun.ScalarRows.Single(row => row.Label == label).Editor.ReadingText;
    }

    [AvaloniaFact]
    public async Task TheBlipsRatiosAreFilledInByEngineOrFromTheCalibration()
    {
        var bytes = CompareSlotsTests.Bin();
        var (window, shell) = await Open(bytes);
        try
        {
            var (fun, document) = (shell.Fun, shell.Tune.Document!);
            shell.Tune.Settings.SpeedometerKmhPerRpm = new() { [2] = 1 / 70.0, [3] = 1 / 46.0 };
            Pick(window, 2);
            Choose(fun, FunFeatures.Blip);
            Dispatcher.UIThread.RunJobs();
            var box = Find.Named<ComboBox>(window, "FunRatioSet");
            Assert.Equal(["This car's speed calibration", "M54B22, 5-speed, 3.38 final drive", "M54B25, 5-speed, 3.15 final drive", "M54B30, 5-speed, 2.93 final drive"],
                fun.RatioSets.Select(set => set.Name));
            Assert.Equal("M54B25, 5-speed, 3.15 final drive", (box.SelectedItem as GearRatioSet)?.Name);

            var steps = shell.Tune.History!.UndoCount;
            box.SelectedItem = fun.RatioSets[1];
            Dispatcher.UIThread.RunJobs();
            Assert.Equal(new byte[] { 242, 144, 95, 72 }, document.Image.Bytes.Slice(0x728F0, 4).ToArray());
            Assert.Equal([0x728F0, 0x728F1, 0x728F2, 0x728F3], Changed(bytes, document));
            Assert.Equal((steps + 1, "Gear ratios: M54B22, 5-speed, 3.38 final drive"), (shell.Tune.History.UndoCount, shell.Tune.History.NextUndoLabel));
            Assert.Equal("121.0", fun.ScalarRows.Single(row => row.Label == "rpm per km/h, 1st").Editor.ReadingText);
            Screens.Save(window, "fun-ratios");

            // A value typed by hand makes them nobody's; undone, they are the M54B22's again.
            Set(fun, "rpm per km/h, 4th", "35");
            Dispatcher.UIThread.RunJobs();
            Assert.Null(box.SelectedItem);
            fun.Undo();
            Dispatcher.UIThread.RunJobs();
            Assert.Same(fun.RatioSets[1], box.SelectedItem);

            // The calibration fills the two gears it has.
            box.SelectedItem = fun.RatioSets[0];
            Dispatcher.UIThread.RunJobs();
            Assert.Equal(new byte[] { 242, 140, 92, 72 }, document.Image.Bytes.Slice(0x728F0, 4).ToArray());
        }
        finally
        {
            Close(window, shell);
        }
    }

    /// <summary>Firmware 0.6.5 and earlier: the tab says what its slots share, and an edit of it is slot 1's byte.</summary>
    [AvaloniaFact]
    public async Task ABinOfTheFirstLayoutSaysWhatItsSlotsShare()
    {
        var bytes = FakeOverlayEcu.MapSwitchImage();
        System.Text.Encoding.ASCII.GetBytes("ca43X001.DAT").CopyTo(bytes, 0x70040);
        "LTOV"u8.CopyTo(bytes.AsSpan(0x4B544));
        (bytes[0x4B548], bytes[0x4B549]) = (11, 4);
        var (window, shell) = await Open(bytes);
        try
        {
            var fun = shell.Fun;
            Pick(window, 2);
            Choose(fun, FunFeatures.Pops);
            Assert.Equal("The three slots share these settings.", fun.SlotHint);
            Choose(fun, FunFeatures.LaunchControl);
            Assert.Equal("Each slot has its own settings, except those marked as shared.", fun.SlotHint);
            Assert.Equal(["Activation", "Maximum vehicle speed (shared by the three slots)", "Minimum pedal position (shared by the three slots)", "Engine speed limit"],
                fun.ScalarRows.Take(4).Select(row => row.Label));
            Assert.DoesNotContain(fun.ScalarRows, row => row.Label == "Armed by");
            Set(fun, "Maximum vehicle speed (shared by the three slots)", "9");
            Set(fun, "Engine speed limit", "4800");
            Assert.Equal([0x7132D, 0x71413], Changed(bytes, shell.Tune.Document!));
            Choose(fun, FunFeatures.NoLiftShift);
            Assert.Equal("Each slot has its own settings.", fun.SlotHint);
        }
        finally
        {
            Close(window, shell);
        }
    }

    [AvaloniaFact]
    public async Task ConnectedTheTabChangesTheEcusSlot()
    {
        var bytes = CompareSlotsTests.Bin();
        var (window, shell) = await Open(bytes);
        try
        {
            var fun = shell.Fun;
            Pick(window, 3);                                                    // the bin's slot chosen before says nothing about the ECU's
            var ecu = FakeOverlayEcu.MapSwitchFw07((byte[])bytes.Clone());
            await shell.LiveTuning.AttachLine(ecu);
            Dispatcher.UIThread.RunJobs();
            Assert.Equal((FunMode.Live, 1, true), (fun.Mode, fun.Slot, fun.CanPickSlot));
            await fun.SelectSlotAsync(2);
            Dispatcher.UIThread.RunJobs();
            Assert.Equal((2, 2, 2), (ecu.ActiveSlot, fun.Slot, Find.Named<SlotPicker>(window, "FunSlotPicker").Slot));
            Assert.Null(fun.Problem);
            Choose(fun, FunFeatures.Pops);
            Assert.Equal("2.0", fun.ScalarRows.Single(row => row.Label == "Duration").Editor.ReadingText);

            ecu.RefuseSlot = OverlayReason.Pedal;
            await fun.SelectSlotAsync(3);
            Assert.Equal("Slot 3 was not selected: release the accelerator pedal.", fun.Problem);
            Assert.Equal(2, Find.Named<SlotPicker>(window, "FunSlotPicker").Slot);
            ecu.RefuseSlot = null;

            Set(fun, "Duration", "1.5");
            await fun.SendAsync();
            Dispatcher.UIThread.RunJobs();
            Assert.Null(fun.Problem);
            Assert.False(Find.Named<SlotPicker>(window, "FunSlotPicker").IsEffectivelyEnabled);
            Assert.Equal("Revert live edits before switching slots.", fun.SlotHint);
            Screens.Save(window, "fun-slots-live");
        }
        finally
        {
            Close(window, shell);
        }
    }
}
