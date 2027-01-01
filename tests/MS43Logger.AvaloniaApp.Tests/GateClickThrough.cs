using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Threading;
using Avalonia.VisualTree;
using MS43Logger.AvaloniaApp.Controls;
using MS43Logger.AvaloniaApp.Views;
using MS43Logger.Core;
using MS43Logger.Core.LiveTuning;
using MS43Logger.Core.Performance;
using MS43Logger.Core.Tests;
using MS43Logger.Core.Tuning;

namespace MS43Logger.AvaloniaApp.Tests;

/// <summary>
/// The click-through scripts of the gate: every button, menu item, switch and segment of a screen,
/// pressed headlessly with its effect asserted. Connect is the one control not pressed: it opens a real serial port.
/// </summary>
internal static class GateClickThrough
{
    private const string Picker = "asks the system picker; headless, none is chosen and nothing changes";

    /// <summary>The header and status bar, on every screen; their script is "shell".</summary>
    public static readonly string[] ShellControls =
    [
        "TabLive", "TabTune", "TabLiveTuning", "TabFun", "TabCompare", "TabPerformance", "FileMenuButton", "SaveButton", "ConnectionButton", "ConnectButton", "SettingsButton",
        "NightButton", "DayButton", "ReadoutsTiles", "ReadoutsDials", "RescanButton", "MinimizeButton", "MaximizeButton", "CloseButton",
    ];

    public static readonly (string Screen, Func<bool, Task<GateClicks?>> Run)[] Screens =
    [
        ("shell", ShellAsync), ("live", LiveAsync), ("tune", TuneAsync), ("compare", CompareAsync), ("settings", SettingsAsync),
        ("dialogs", DialogsAsync), ("performance", PerformanceAsync), ("live-tuning", LiveTuningAsync), ("fun", FunAsync),
    ];

    private static readonly string? Release = TuneRailTests.Local("MS43X001_release_E46_M54B25.bin");

    private static bool IsShell(Control control) => ShellControls.Contains(control.Name);

    private static bool NotShell(Control control) => !IsShell(control);

    private static (MainWindow Window, ShellViewModel Shell) Open(bool night, Func<string[]> ports, double width = 1024, double height = 680, string? folder = null)
    {
        var (window, shell) = TestShell.Create(AppSettings.Load(folder ?? TestShell.NewFolder()), new MainWindowViewModel(new ManualTime(), ports));
        shell.Live.SelectedVariant = "ms43x";
        window.Width = width;
        window.Height = height;
        window.Show();
        shell.IsNight = night;
        shell.IsDay = !night;
        Dispatcher.UIThread.RunJobs();
        return (window, shell);
    }

    private static void Theme(ShellViewModel shell, bool night)
    {
        shell.IsNight = night;
        shell.IsDay = !night;
        Dispatcher.UIThread.RunJobs();
    }

    private static Task<GateClicks?> ShellAsync(bool night)
    {
        var scans = 0;
        var (window, shell) = Open(night, () => { scans++; return ["COM1"]; }, 1600, 900);   // the full header: from 1536 px (the fifth tab)
        var c = new GateClicks(window, shell);

        c.Press("TabTune", "shows the Tune screen", () => shell.SelectedTab == ShellViewModel.TuneTab);
        c.Press("TabLiveTuning", "shows the Live tuning screen", () => shell.SelectedTab == ShellViewModel.LiveTuningTab && shell.LiveTuning.LiveCursor.IsVisible);
        c.Press("TabFun", "shows the Fun screen", () => shell.SelectedTab == ShellViewModel.FunTab && shell.Fun.IsVisible);
        c.Press("TabCompare", "shows the Compare screen", () => shell.SelectedTab == ShellViewModel.CompareTab);
        c.Press("TabPerformance", "shows the Performance screen", () => shell.SelectedTab == ShellViewModel.PerformanceTab && shell.Performance.IsVisible);
        c.Press("TabLive", "shows the Live screen", () => shell.SelectedTab == ShellViewModel.LiveTab);

        var file = c.Named<Button>("FileMenuButton");
        c.Press(file, "opens the file menu", () => file.Flyout is { IsOpen: true });
        var items = ((MenuFlyout)file.Flyout!).Items.OfType<MenuItem>().ToList();
        c.Press(items.Single(item => item.Name == "OpenBinMenuItem"), "Open bin… " + Picker, () => shell.Tune.Document is null);
        c.Press(items.Single(item => item.Name == "UseXdfMenuItem"), "Use another XDF… goes to Tune and " + Picker, () => shell.SelectedTab == ShellViewModel.TuneTab);
        var saveAs = items.Single(item => item.Name == "SaveAsMenuItem");
        Assert.False(saveAs.IsEnabled);
        c.Note(saveAs, "Save as… is off without a bin; pressed in the tune script");
        file.Flyout!.Hide();
        shell.SelectedTab = ShellViewModel.LiveTab;

        var before = scans;
        c.Press("RescanButton", "lists the COM ports again", () => scans == before + 1);
        c.Note(c.Named<Button>("ConnectButton"), "not pressed: it opens the machine's real serial port (its label and states: ConnectIsPrimaryOnlyOnLiveAndPerformance, LiveStateTests); Disconnect is pressed in the live script");
        c.Press("SettingsButton", "opens Settings", () => c.Dialogs.IsOpen && window.GetVisualDescendants().OfType<SettingsView>().Any());
        c.Dialogs.Close();
        c.Press("DayButton", "switches to Day and saves it", () => shell.IsDay && shell.Tune.Settings.Theme == ThemeMode.Day);
        c.Press("NightButton", "switches to Night and saves it", () => shell.IsNight && shell.Tune.Settings.Theme == ThemeMode.Night);
        Theme(shell, night);
        c.Press("ReadoutsDials", "shows the band as dials and saves it", () => shell.IsDials && shell.Tune.Settings.Readouts == ReadoutsMode.Dials);
        c.Press("ReadoutsTiles", "shows the band as tiles and saves it", () => shell.IsTiles && shell.Tune.Settings.Readouts == ReadoutsMode.Tiles);
        c.Press("MinimizeButton", "minimizes the window", () => window.WindowState == WindowState.Minimized);
        window.WindowState = WindowState.Normal;
        c.Press("MaximizeButton", "maximizes the window, then restores it", () => window.WindowState == WindowState.Maximized);
        GateClicks.Activate(c.Named<Button>("MaximizeButton"));
        Assert.Equal(WindowState.Normal, window.WindowState);
        c.Note(c.Named<Button>("CloseButton"), "closes the window through the unsaved-edits prompt; pressed in TitleBarTests.CloseCloses");
        c.Note(c.Named<Button>("SaveButton"), "hidden without a bin; pressed in the tune script");
        c.Audit(window, IsShell);

        // Below 1280 px the port, rescan and definition fold into one button.
        window.Width = 1024;
        window.Height = 680;
        Dispatcher.UIThread.RunJobs();
        var connection = c.Named<Button>("ConnectionButton");
        c.Press(connection, "opens the port, rescan and definition flyout (1024 px)", () => connection.Flyout is { IsOpen: true });
        var flyout = (Control)((Flyout)connection.Flyout!).Content!;
        var compact = Find.Named<Button>(flyout, "CompactRescanButton");
        before = scans;
        c.Press(compact, "lists the COM ports again", () => scans == before + 1);
        c.Audit(flyout);
        connection.Flyout!.Hide();
        c.Audit(window, IsShell);

        foreach (var name in ShellControls)
        {
            Assert.Contains(c.Lines, line => line.StartsWith($"- {name}:", StringComparison.Ordinal));
        }

        return Task.FromResult<GateClicks?>(c);
    }

    private static Task<GateClicks?> LiveAsync(bool night)
    {
        var scans = 0;
        var ports = new[] { "COM1" };
        var (window, shell) = Open(night, () => { scans++; return ports; });
        var live = shell.Live;
        var c = new GateClicks(window, shell);

        c.Press("CsvSwitch", "turns the CSV log on", () => live.EnableCsvLogging);
        var path = live.CsvPath;
        c.Press("BrowseCsvButton", "Browse… " + Picker, () => live.CsvPath == path);
        c.Press("PerformanceButton", "opens the Performance tab", () => shell.IsPerformance);
        shell.SelectedTab = ShellViewModel.LiveTab;
        Dispatcher.UIThread.RunJobs();

        live.IsConnected = true;                                   // the button works only while connected
        Dispatcher.UIThread.RunJobs();
        c.Press("FaultMemoryButton", "opens the fault memory", () => window.GetVisualDescendants().OfType<FaultMemoryView>().Any());
        c.Dialogs.Close();
        live.IsConnected = false;
        Dispatcher.UIThread.RunJobs();

        c.Press("PinnedOnlySwitch", "lists the pinned channels only", () => live.ShowPinnedOnly);
        live.ShowPinnedOnly = false;
        Dispatcher.UIThread.RunJobs();

        var pin = GateClicks.Pressable(window).First(control => AutomationProperties.GetName(control)?.StartsWith("Pin ", StringComparison.Ordinal) == true);
        var pinned = AutomationProperties.GetName(pin)!["Pin ".Length..];
        c.Press(pin, "pins the channel (the first row's; every row's button is the same template)", () => live.PinnedValues.Any(value => value.Title == pinned));
        var unpin = GateClicks.Pressable(window).First(control => AutomationProperties.GetName(control)?.StartsWith("Unpin ", StringComparison.Ordinal) == true);
        var unpinned = AutomationProperties.GetName(unpin)!["Unpin ".Length..];
        c.Press(unpin, "unpins the channel (the first pinned row's)", () => live.OtherValues.Any(value => value.Title == unpinned));
        c.CoverRows(control => AutomationProperties.GetName(control) is { } name && (name.StartsWith("Pin ", StringComparison.Ordinal) || name.StartsWith("Unpin ", StringComparison.Ordinal)));
        c.Audit(window, NotShell);

        live.SearchText = "zzzz";
        Dispatcher.UIThread.RunJobs();
        var clear = GateClicks.Pressable(window).Single(control => control is Button { Content: "Clear filter" });
        c.PressLast(clear, window, "empties the filter (shown when nothing matches)", () => live.SearchText.Length == 0, NotShell);

        live.ReportConnectFailure(new UnauthorizedAccessException("Access to the port 'COM1' is denied."));
        Dispatcher.UIThread.RunJobs();
        c.PressLast(c.Named<Button>("ShowDetailsButton"), window, "opens the connection log", () => window.GetVisualDescendants().OfType<ConnectionLogView>().Any(), NotShell);
        c.Dialogs.Close();

        ports = [];
        live.RefreshPorts();
        Dispatcher.UIThread.RunJobs();
        var rescans = scans;
        c.PressLast(c.Named<Button>("BannerAction"), window, "Rescan ports (no port banner) lists the ports again", () => scans == rescans + 1, NotShell);
        ports = ["COM1"];
        live.RefreshPorts();

        live.IsConnected = true;
        Dispatcher.UIThread.RunJobs();
        var logging = live.EnableCsvLogging;
        c.Press("LogButton", "starts or stops the CSV log while connected (LogSwitchTests)", () => live.EnableCsvLogging != logging);
        c.Audit(window, NotShell);
        var disconnect = c.Named<Button>("ConnectButton");
        Assert.Equal("Disconnect", disconnect.Content);
        GateClicks.Activate(disconnect);
        Assert.False(live.IsConnected);
        c.Note("ConnectButton as Disconnect (while connected): stops logging, the button reads Connect again");

        return Task.FromResult<GateClicks?>(c);
    }

    private static async Task<GateClicks?> TuneAsync(bool night)
    {
        var c = await TuneMapAsync(night);
        if (c is null)
        {
            return null;
        }

        var shell = c.Shell;
        var tune = shell.Tune;

        // The other item kinds, in the same window.
        tune.SelectedItem = tune.Document!.Xdf.FindByTitle("c_lc_n_max");
        Dispatcher.UIThread.RunJobs();
        var raw = tune.Value!.Current.Raw;
        c.Press("SetValueButton", "stores the typed value, snapped to one the ECU can hold", () => tune.Value!.Current.Raw != raw, () => tune.Value!.Input = "6000");
        raw = tune.Value!.Current.Raw;
        c.Press("StepUpButton", "one step up", () => tune.Value!.Current.Raw > raw);
        raw = tune.Value!.Current.Raw;
        c.Press("StepDownButton", "one step down", () => tune.Value!.Current.Raw < raw);
        c.Audit(c.Window, NotShell);

        tune.SelectedItem = tune.Document.Xdf.FindByTitle("c_conf_load");
        Dispatcher.UIThread.RunJobs();
        var choice = c.Window.GetVisualDescendants().OfType<ListBoxItem>().First(row => row.DataContext is ChoiceItem item && item.Value != tune.Value!.Current.Raw);
        var chosen = ((ChoiceItem)choice.DataContext!).Value;
        choice.IsSelected = true;
        Dispatcher.UIThread.RunJobs();
        Assert.Equal(chosen, tune.Value!.Current.Raw);
        c.Note("Switch choices (list rows): choosing one writes it");
        c.Audit(c.Window, NotShell);

        tune.SelectedItem = tune.Document.Xdf.FindByTitle("lv_mil_ind_knk_lv_1");
        Dispatcher.UIThread.RunJobs();
        var on = tune.Value!.IsOn;
        c.Press("FlagSwitch", "flips the flag's bit", () => tune.Value!.IsOn != on);
        c.Audit(c.Window, NotShell);


        c.Merge(await TuneEmptyAsync(night));
        return c;
    }

    private static async Task<GateClicks?> TuneMapAsync(bool night)
    {
        if (!TuneScreen.Available)
        {
            return null;
        }

        var bin = TuneScreen.CopyCar(TestShell.NewFolder());
        var (window, shell) = await TuneScreen.OpenAsync("ip_iga_ron98_pl__n__maf", bin);
        window.Width = 1024;
        window.Height = 680;
        Theme(shell, night);
        var tune = shell.Tune;
        var item = tune.SelectedItem!;
        var c = new GateClicks(window, shell);

        c.Press("ModifiedOnlySwitch", "lists only the items this bin changed", () => tune.ModifiedOnly);
        tune.ModifiedOnly = false;
        c.Press("RailCollapseButton", "folds the rail to its strip and saves it", () => tune.RailCollapsed && tune.Settings.RailCollapsed);
        c.Press("RailExpandButton", "shows the rail again", () => !tune.RailCollapsed);
        tune.SetRailCollapsed(true);
        Dispatcher.UIThread.RunJobs();
        c.Press("RailSearchButton", "shows the rail on its search field", () => !tune.RailCollapsed && c.Named<TextBox>("SearchBox").IsFocused);
        c.Note(c.Named<Control>("RailResizeHandle"), "the rail's edge: dragged, arrow keys and double-click in RailPanelTests");
        var sort = c.Named<Button>("RailSortButton");
        c.Press(sort, "opens the sort menu", () => sort.Flyout is { IsOpen: true });
        var sorts = ((MenuFlyout)sort.Flyout!).Items.OfType<MenuItem>().ToList();
        foreach (var (name, key) in new[] { ("SortByAddress", ItemSort.Address), ("SortByKind", ItemSort.Kind), ("SortBySize", ItemSort.Size), ("SortByName", ItemSort.Name) })
        {
            c.Press(sorts.Single(item => item.Name == name), $"sorts the rail by {key.ToString().ToLowerInvariant()} and saves it",
                () => tune.Sort == key && tune.Settings.RailSort == key);
        }

        c.Press(sorts.Single(item => item.Name == "SortDescending"), "reverses the order", () => tune.SortDescending);
        c.Press(sorts.Single(item => item.Name == "SortAscending"), "puts it back", () => !tune.SortDescending);
        sort.Flyout!.Hide();
        c.Press("PinButton", "pins the item to the top of the rail", () => tune.Settings.IsPinned(item.Title));
        tune.TogglePin(item);
        c.Press("OpenWindowButton", "opens the map in a window of its own", () => tune.MapWindows.Count == 1 && ReferenceEquals(tune.MapWindows[0].Table, item));
        tune.CloseMapWindows();

        var frame = LivePayloads.Build(LiveFeed.Ms43x, LiveFeed.PartLoad,
            [("N", 3000), ("MAFIGA", 4700), .. Enumerable.Range(1, 6).Select(cylinder => ($"IGAKNK{cylinder}", 120L))]);
        tune.Knock.Record.Add(new LiveSample(DateTimeOffset.UtcNow, 0, LiveFeed.Ms43x.DecodePayload(frame), frame));
        c.Press("KnockToggle", "marks the drive's knock on the ignition map and saves the choice",
            () => tune.Settings.MarkKnock && tune.Editor!.Knock!.Cast<KnockCell>().Any(cell => cell.Retard > 0));
        c.Press("ClearKnockButton", "forgets the drive's knock", () => tune.Knock.Record.IsEmpty && tune.Editor!.Knock!.Cast<KnockCell>().All(cell => cell.Samples == 0));

        var editor = tune.Editor!;
        double[,] Cells() => (double[,])editor.Values.Physical.Clone();
        bool Changed(double[,] before) => !Cells().Cast<double>().SequenceEqual(before.Cast<double>());
        editor.Selection = new CellRange(2, 2, 5, 5);
        tune.ToolValue = "1";
        var cells = Cells();
        c.Press("InterpolateTool", "fills the range between its corners", () => Changed(cells));
        cells = Cells();
        c.Press("SmoothTool", "averages each cell with its neighbours", () => Changed(cells));
        cells = Cells();
        c.Press("EditAxisX", "makes Interpolate and Smooth work along each row", () => tune.EditAxis == EditAxis.X && editor.Axis == EditAxis.X);
        c.Press("EditAxisY", "makes them work along each column", () => tune.EditAxis == EditAxis.Y && editor.Axis == EditAxis.Y);
        c.Press("EditAxisXY", "makes them work both ways again", () => tune.EditAxis == EditAxis.XY && editor.Axis == EditAxis.XY);
        c.Press("SetTool", "sets the selected cells to the value", () => Changed(cells));
        cells = Cells();
        c.Press("AddTool", "adds the value to the selected cells", () => Changed(cells));
        cells = Cells();
        c.Press("ScaleTool", "changes the selected cells by that many percent", () => Changed(cells), () => tune.ToolValue = "50");
        cells = Cells();
        c.Press("UndoTool", "takes back the last change", () => Changed(cells));
        cells = Cells();
        c.Press("RedoTool", "puts it back", () => Changed(cells));
        c.Press("DetailsToggle", "opens the inspector over the grid (1024 px)", () => tune.InspectorOpen);
        var surface = c.Named<Surface3D>("Surface");
        c.Press("SurfaceZoomInButton", "zooms the surface in", () => surface.Zoom > 1);
        c.Press("SurfaceZoomOutButton", "zooms it out", () => surface.Zoom < 1.0001);
        c.Press("SurfaceEnlargeButton", "opens the surface large in a dialog", () => c.Dialogs.IsOpen && window.GetVisualDescendants().OfType<SurfaceDialog>().Any());
        var large = c.Named<Surface3D>("LargeSurface");
        c.Press("LargeZoomInButton", "zooms the large surface in", () => large.Zoom > 1);
        c.Press("LargeZoomOutButton", "zooms it out", () => large.Zoom < 1.0001);
        c.Press("LargeResetButton", "puts turn, zoom and position back", () => large.Zoom == 1 && large.Pan == default);
        c.Press("CloseSurfaceButton", "closes the large surface", () => !c.Dialogs.IsOpen);
        c.Audit(window, NotShell);
        tune.InspectorOpen = false;
        Dispatcher.UIThread.RunJobs();

        var file = c.Named<Button>("FileMenuButton");
        GateClicks.Activate(file);
        var saveAs = ((MenuFlyout)file.Flyout!).Items.OfType<MenuItem>().Single(menu => menu.Name == "SaveAsMenuItem");
        c.Press(saveAs, "Save as… " + Picker, () => tune.Document!.Path == bin);
        file.Flyout!.Hide();
        var onDisk = File.ReadAllBytes(bin);
        c.Press("SaveButton", "writes the bin and reads Saved", () => !tune.Document!.IsModified && !File.ReadAllBytes(bin).SequenceEqual(onDisk));

        c.Audit(window, NotShell);
        tune.SearchText = "zzzz";
        Dispatcher.UIThread.RunJobs();
        c.PressLast(c.Named<Button>("ClearSearchButton"), window, "empties the search (shown when nothing matches)", () => tune.SearchText.Length == 0, NotShell);
        return c;
    }

    // No bin, then a bin that is not 512 KiB: each offers to open another.
    private static async Task<GateClicks> TuneEmptyAsync(bool night)
    {
        var (window, shell) = Open(night, () => ["COM1"]);
        shell.SelectedTab = ShellViewModel.TuneTab;
        Dispatcher.UIThread.RunJobs();
        var c = new GateClicks(window, shell);
        c.Press("OpenBinButton", "Open bin… (no bin) " + Picker, () => shell.Tune.Document is null);
        c.Press("OpenXdfButton", "Open XDF… (no bin) " + Picker, () => shell.Tune.Document is null);
        c.Audit(window, NotShell);

        var partial = Path.Combine(TestShell.NewFolder(), "backup.bin");
        Directory.CreateDirectory(Path.GetDirectoryName(partial)!);
        File.WriteAllBytes(partial, new byte[262144]);
        await shell.Tune.OpenAsync(partial, TuneScreen.Xdf ?? partial);
        Dispatcher.UIThread.RunJobs();
        c.PressLast(c.Named<Button>("ErrorActionButton"), window, "Open bin… (wrong size) " + Picker, () => shell.Tune.Document is null, NotShell);
        window.Close();
        return c;
    }

    /// <summary>What a press starts on the line ends a little later: the screen's jobs run until the effect shows.</summary>
    private static bool Until(Func<bool> holds)
    {
        for (var i = 0; i < 400 && !holds(); i++)
        {
            Dispatcher.UIThread.RunJobs();
            Thread.Sleep(5);
        }

        return holds();
    }

    private static ToggleButton SlotButton(GateClicks c, string picker, int slot) =>
        c.Named<SlotPicker>(picker).GetVisualDescendants().OfType<ToggleButton>().ElementAt(slot - 1);

    // A made-up three-slot bin of firmware 0.7, open in Tune, on the tab asked for.
    private static async Task<(GateClicks Clicks, byte[] Bytes)> ThreeSlotsAsync(bool night, string tab)
    {
        var bytes = CompareSlotsTests.Bin();
        var path = Path.Combine(TestShell.NewFolder(), "three-slots.bin");
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllBytes(path, bytes);
        var (window, shell) = Open(night, () => ["COM1"]);
        await shell.Tune.OpenAsync(path, CompareSlotsTests.BundledXdf());
        shell.SelectedTab = tab;
        Dispatcher.UIThread.RunJobs();
        return (new GateClicks(window, shell), bytes);
    }

    // Live tuning on a simulated ECU of firmware 0.7: a map edited, sent, compared and copied, the slot, the limiter.
    private static async Task<GateClicks?> LiveTuningAsync(bool night)
    {
        var (c, bytes) = await ThreeSlotsAsync(night, ShellViewModel.LiveTuningTab);
        var (shell, page) = (c.Shell, c.Shell.LiveTuning);
        var ecu = FakeOverlayEcu.MapSwitchFw07((byte[])bytes.Clone());
        await page.AttachLine(ecu);
        Assert.True(Until(() => page.HasVerifiedCatalogue && page.CanSelectSlot));
        foreach (var slot in new[] { 3, 1, 2 })
        {
            c.Press(SlotButton(c, "LiveSlotButtons", slot), "asks the ECU to run that slot", () => Until(() => ecu.ActiveSlot == slot && page.ActiveSlot == slot && page.CanSelectSlot));
        }

        page.Selected = page.Maps[0];
        Dispatcher.UIThread.RunJobs();
        var editor = page.Editor!;
        double First() => page.Editor!.Values.Physical[0, 0];
        Button Tool(string text) => GateClicks.Pressable(c.Window).OfType<Button>().First(button => button.Content as string == text && button.FindAncestorOfType<Controls.MapGrid>() is null);
        editor.Selection = new CellRange(0, 0, 1, 1);
        var flashed = First();
        c.Press(Tool("Set"), "sets the selected cells to the value", () => Math.Abs(First() - 12) < 0.4, () => page.ToolValue = "12");
        c.Press(Tool("Add"), "adds the value to the selected cells", () => Math.Abs(First() - 15) < 0.4, () => page.ToolValue = "3");
        c.Press(Tool("Scale %"), "changes the selected cells by that many percent", () => First() > 15.4, () => page.ToolValue = "10");
        c.Press(Tool("Undo"), "takes back the last change", () => Math.Abs(First() - 15) < 0.4);
        c.Press(Tool("Redo"), "puts it back", () => First() > 15.4);

        c.Press("LiveTuningSend", "sends the map and switches it on", () => Until(() => ecu.Entries[0].State == OverlayState.On && page.Maps[0].IsOn));
        c.Press("LiveTuningAB", "puts the flashed values back in use", () => Until(() => !page.Maps[0].IsOn));
        c.Press("LiveTuningAB", "and the edited ones again", () => Until(() => page.Maps[0].IsOn));
        c.Press("LiveTuningCopy", "writes what the ECU confirmed into the slot of the open bin", () => Until(() => !shell.Tune.Document!.Image.Bytes.SequenceEqual(bytes)));
        Assert.True(Until(() => page.CanAutoSend), page.Problem);
        c.Press("LiveTuningAutoSend", "sends each edit after a pause", () => page.AutoSend);
        c.Press("LiveTuningAutoSend", "stops doing so", () => !page.AutoSend);
        editor.Selection = new CellRange(0, 0, 0, 0);
        c.Press("LiveTuningSendAll", "sends every map with changes", () => Until(() => !page.Maps[0].HasUnsent), () => { page.ToolValue = "9"; page.ApplyTool(EditKind.Set); });
        c.Press("LiveTuningRevert", "puts every map back to flashed", () => Until(() => ecu.Entries.All(entry => entry.State == OverlayState.Free)));
        Assert.NotEqual(flashed, First());
        c.Press("LiveTuningSend", "sends the map again", () => Until(() => page.Maps[0].IsOn));
        Assert.True(Until(() => page.Maps[0].CanSwitch));
        page.MapSearch = "ip_iga_ron98_pl";
        Dispatcher.UIThread.RunJobs();
        static bool IsRowSwitch(Control control) => AutomationProperties.GetName(control) == "Use the edited map";
        c.Press(c.Window.GetVisualDescendants().OfType<ToggleSwitch>().First(toggle => IsRowSwitch(toggle) && toggle.IsEffectivelyVisible),
            "puts this map alone back to the flashed values (every row has the same switch)", () => Until(() => !page.Maps[0].IsOn));
        c.CoverRows(IsRowSwitch);
        page.MapSearch = string.Empty;
        c.Press("LiveTuningFree", "takes the map out of the ECU's RAM", () => Until(() => ecu.Entries[0].State == OverlayState.Free));

        var loaded = c.Window.GetVisualDescendants().OfType<CheckBox>().Single(box => box.Content as string == "Loaded only");
        c.Press(loaded, "lists the maps in the ECU only", () => page.LoadedOnly);
        c.Press(loaded, "lists every map again", () => !page.LoadedOnly);
        c.Named<Expander>("LiveLimiterPanel").IsExpanded = true;
        Dispatcher.UIThread.RunJobs();
        c.Note(c.Named<Expander>("LiveLimiterPanel"), "opens the hardcut");
        c.Press("LiveLimiterEnabled", "has the live limits used once they are sent", () => page.LimiterEnabled);
        c.Press("LiveLimiterSend", "sends the limits to the ECU", () => Until(() => ecu.Limiter is { Enabled: true }));
        c.Press("LiveLimiterCopy", "writes the limits the ECU confirmed into the open bin", () => shell.Tune.UndoTip.Length > 0);
        c.Audit(c.Window, NotShell);

        // A settings group: the same rows as on Fun, on this page.
        page.Selected = page.Maps[OverlaySettings.Pops];
        Dispatcher.UIThread.RunJobs();
        c.CoverRows(control => control is Button { Content: "Set" } && control.DataContext is LiveScalarRow);
        c.Note("Set (a settings group's rows): stores the typed value, as pressed on the Fun tab");
        var undo = Tool("Undo");
        page.ScalarFields.First(field => field.Editor.IsValue).Editor.Input = "1.5";
        Assert.True(page.ScalarFields.First(field => field.Editor.IsValue).Editor.Apply());
        c.Press(undo, "takes the setting back", () => page.ScalarFields.Count > 0);
        c.Press(Tool("Redo"), "puts it back", () => page.ScalarFields.Count > 0);
        c.Audit(c.Window, NotShell);
        page.Dispose();
        shell.Fun.Dispose();
        return c;
    }

    // Fun: the bin's slots and both gearboxes without a car, then the same page on a simulated ECU of firmware 0.7.
    private static async Task<GateClicks?> FunAsync(bool night)
    {
        var (c, bytes) = await ThreeSlotsAsync(night, ShellViewModel.FunTab);
        var (shell, fun) = (c.Shell, c.Shell.Fun);
        void Show(string key) { fun.Selected = fun.Features.Single(feature => feature.Key == key); Dispatcher.UIThread.RunJobs(); }
        bool Edited() => !shell.Tune.Document!.Image.Bytes.SequenceEqual(bytes);
        c.CoverRows(control => AutomationProperties.GetName(control)?.StartsWith("Set ", StringComparison.Ordinal) == true);

        foreach (var slot in new[] { 3, 1, 2 })
        {
            c.Press(SlotButton(c, "FunSlotPicker", slot), "shows and edits that slot of the open bin", () => fun.Slot == slot);
        }

        Show(FunFeatures.Pops);
        var duration = fun.ScalarRows.Single(row => row.Label == "Duration").Editor;
        c.Press(GateClicks.Pressable(c.Window).Single(control => AutomationProperties.GetName(control) == "Set Duration"),
            "stores the typed value (every setting's row has the same button)", Edited, () => duration.Input = "3.3");
        c.Press("FunUndo", "takes the change back", () => !Edited());
        c.Press("FunRedo", "puts it back", Edited);
        fun.Undo();
        Show(FunFeatures.Blip);
        var ratios = c.Named<ComboBox>("FunRatioSet");
        ratios.SelectedItem = fun.RatioSets[0];
        Dispatcher.UIThread.RunJobs();
        Assert.True(Edited());
        c.Note(ratios, "chosen from the list, fills the four ratios in one step");
        fun.Undo();
        Show(FunFeatures.Hardcut);
        var manual = fun.OfflineGears[0].Rpm;
        c.Press("FunAutomatic", "shows the limits of an automatic gearbox", () => fun.OfflineGears[0].Rpm != manual);
        c.Press("FunManual", "shows the manual gearbox's again", () => fun.OfflineGears[0].Rpm == manual);
        c.Press("FunLimiterApply", "writes the hardcut into the bin", Edited, () => fun.OfflineGears[0].Rpm = "4800");
        c.Press("FunLimiterUndo", "takes it back in one step", () => !Edited() && fun.OfflineGears[0].Rpm == manual);
        foreach (var feature in fun.Features.ToList())
        {
            fun.Selected = feature;
            Dispatcher.UIThread.RunJobs();
            c.Audit(c.Window, NotShell);
        }

        var ecu = FakeOverlayEcu.MapSwitchFw07((byte[])bytes.Clone());
        await shell.LiveTuning.AttachLine(ecu);
        Assert.True(Until(() => fun.Mode == FunMode.Live && fun.CanPickSlot));
        c.Press(SlotButton(c, "FunSlotPicker", 2), "asks the ECU to run that slot", () => Until(() => ecu.ActiveSlot == 2 && fun.Slot == 2));
        Show(FunFeatures.Pops);
        fun.ScalarRows.Single(row => row.Label == "Duration").Editor.Input = "1.5";
        Assert.True(fun.ScalarRows.Single(row => row.Label == "Duration").Editor.Apply());
        c.Press("FunSend", "sends the page to the ECU and switches it on", () => Until(() => fun.IsOn && fun.Problem is null));
        c.Press("FunWriteToBin", "writes what the ECU confirmed into the slot of the bin", () => Until(Edited));
        c.Press("FunAB", "puts the flashed settings back in the ECU", () => Until(() => !fun.IsOn));
        c.Audit(c.Window, NotShell);
        Show(FunFeatures.Hardcut);
        shell.LiveTuning.LimiterEnabled = true;
        shell.LiveTuning.LimiterGears[0].Rpm = "4800";
        c.Press("FunLimiterSend", "sends the hardcut to the ECU", () => Until(() => ecu.Limiter is { Enabled: true }));
        var bin = shell.Tune.Document!.Image.ToArray();
        c.Press("FunLimiterToBin", "writes the hardcut the ECU confirmed into the bin", () => Until(() => !shell.Tune.Document!.Image.Bytes.SequenceEqual(bin)));
        c.CoverRows(control => control is CheckBox { Content: "Use live limiter settings" });
        c.Note("Use live limiter settings: a check box sent with the hardcut (FunTabTests)");
        c.Audit(c.Window, NotShell);
        shell.LiveTuning.Dispose();
        shell.Fun.Dispose();
        return c;
    }

    private static async Task<GateClicks?> CompareAsync(bool night)
    {
        if (!TuneScreen.Available || Release is null)
        {
            return null;
        }

        var (window, shell) = await TuneScreen.OpenAsync(select: null, binPath: TuneScreen.CopyCar(TestShell.NewFolder()));
        window.Width = 1024;
        window.Height = 680;
        Theme(shell, night);
        shell.SelectedTab = ShellViewModel.CompareTab;
        Dispatcher.UIThread.RunJobs();
        var compare = shell.Compare;
        var c = new GateClicks(window, shell);

        var openB = GateClicks.Pressable(window).Single(control => control is Button { Content: "Open B…" });
        c.PressLast(openB, window, "Open B… (no B yet) " + Picker, () => compare.FileB is null, NotShell);
        Assert.True(compare.OpenB(Release));
        Dispatcher.UIThread.RunJobs();
        var map = compare.Result!.Items.Single(item => item.Item.Title == "ip_iga_ron98_pl__n__maf");
        compare.Selected = map;
        Dispatcher.UIThread.RunJobs();

        var fileB = compare.FileB;
        c.Press("ChangeBButton", "Change… " + Picker, () => compare.FileB == fileB);
        foreach (var (name, key) in new[] { ("KindMap", "map"), ("KindCurve", "curve"), ("KindAxis", "axis"), ("KindValue", "value"), ("KindAll", "all") })
        {
            c.Press(name, $"lists the {key} differences", () => compare.Kind == key);
        }

        var all = c.Named<ToggleButton>("KindAll");
        GateClicks.Activate(all);
        Assert.True(all.IsChecked == true && compare.Kind == "all");
        c.Note("KindAll pressed again: stays lit, since the filter has no \"none\"");

        compare.Selected = map;
        Dispatcher.UIThread.RunJobs();
        c.Press("ViewA", "shows A's values in the map colours", () => compare.View == "a");
        c.Press("ViewB", "shows B's values", () => compare.View == "b");
        c.Press("ViewDelta", "shows A − B", () => compare.View == "delta");
        c.Press("DeltaRaw", "reads A − B in stored counts and saves it", () => compare.DeltaMode == DeltaMode.Raw && compare.Settings.CompareDeltaMode == DeltaMode.Raw);
        c.Press("DeltaPercent", "reads A − B as a percentage of B", () => compare.DeltaMode == DeltaMode.Percent);
        c.Press("DeltaUnits", "reads A − B in the map's units", () => compare.DeltaMode == DeltaMode.Units);
        c.Press("SwapButton", "asks before swapping A and B", () => c.Dialogs.IsOpen && window.GetVisualDescendants().OfType<ConfirmActionDialog>().Any());
        c.Note(c.Named<Button>("ConfirmActionButton"), "Swap: B opens as A and A becomes B; pressed in CompareSwapTests on copies of both bins");
        c.Press("ConfirmCancelButton", "closes the question and swaps nothing", () => !c.Dialogs.IsOpen && compare.FileB == fileB);
        compare.Selected = map;
        Dispatcher.UIThread.RunJobs();
        c.Press("CompareCollapseButton", "folds the list to its strip and saves it", () => compare.RailCollapsed && compare.Settings.CompareRailCollapsed);
        c.Press("CompareExpandButton", "shows the list again", () => !compare.RailCollapsed);
        compare.SetRailCollapsed(true);
        Dispatcher.UIThread.RunJobs();
        c.Press("CompareSearchButton", "shows the list on its search field", () => !compare.RailCollapsed && c.Named<TextBox>("CompareSearchBox").IsFocused);
        c.Note(c.Named<Control>("CompareResizeHandle"), "the list's edge: dragged in CompareRailTests (the same RailSizer as the Tune rail's)");
        compare.Selected = map;
        Dispatcher.UIThread.RunJobs();
        c.Press("EditInTuneButton", "opens this item of A on Tune", () => shell.SelectedTab == ShellViewModel.TuneTab && shell.Tune.SelectedItem?.Title == map.Item.Title);
        // On Tune with a B open: the map as B or A − B, back to A, and B's values copied into the selection.
        Dispatcher.UIThread.RunJobs();
        c.Press("TuneViewB", "shows B's values of the map on Tune", () => shell.Tune.GridView == "b");
        c.Press("TuneViewDelta", "shows A − B on Tune", () => shell.Tune.GridView == "delta");
        c.Press("TuneDeltaRaw", "reads A − B in stored counts on Tune", () => shell.Tune.DeltaMode == DeltaMode.Raw && shell.Tune.ShownEditor!.DeltaMode == DeltaMode.Raw);
        c.Press("TuneDeltaPercent", "reads A − B as a percentage of B on Tune", () => shell.Tune.DeltaMode == DeltaMode.Percent);
        c.Press("TuneDeltaUnits", "reads A − B in the map's units on Tune", () => shell.Tune.DeltaMode == DeltaMode.Units);
        c.Press("TuneViewA", "shows A again, the one edited", () => shell.Tune.GridView == "a");
        c.Press("CopyFromBTool", "writes B's values into the selected cells", () => shell.Tune.UndoTip.StartsWith("Undo: Copy ", StringComparison.Ordinal),
            () => shell.Tune.Editor!.Selection = new MS43Logger.Core.Tuning.CellRange(3, 3, 3, 3));
        shell.Tune.Undo();
        shell.SelectedTab = ShellViewModel.CompareTab;
        compare.SearchText = "ip_iga_ron";
        Dispatcher.UIThread.RunJobs();
        c.Press("CopyAllButton", "writes B's value of every listed item into A, as one step", () => shell.Tune.UndoTip.StartsWith("Undo: Copy ", StringComparison.Ordinal)
            && compare.Result!.Items.All(item => !item.Item.Title.StartsWith("ip_iga_ron", StringComparison.Ordinal)));
        shell.Tune.Undo();
        compare.SearchText = string.Empty;
        compare.Selected = compare.Result!.Items.Single(item => item.Item.Title == map.Item.Title);
        Dispatcher.UIThread.RunJobs();
        c.PressLast(c.Named<Button>("CopyFromB"), window, "writes B's value of this item into A", () => shell.Tune.Document!.IsModified
            && compare.Result!.Items.All(item => item.Item.Title != map.Item.Title), NotShell);

        // Without a bin, Compare asks for one.
        var (empty, emptyShell) = Open(night, () => ["COM1"]);
        emptyShell.SelectedTab = ShellViewModel.CompareTab;
        Dispatcher.UIThread.RunJobs();
        var other = new GateClicks(empty, emptyShell);
        var openA = GateClicks.Pressable(empty).Single(control => control is Button { Content: "Open bin…" });
        other.PressLast(openA, empty, "Open bin… (Compare without a bin) " + Picker, () => emptyShell.Tune.Document is null, NotShell);
        c.Merge(other);
        empty.Close();
        return c;
    }

    private static Task<GateClicks?> SettingsAsync(bool night)
    {
        var (window, shell) = Open(night, () => ["COM1"]);
        var settings = shell.Tune.Settings;
        var c = new GateClicks(window, shell);
        GateClicks.Activate(c.Named<Button>("SettingsButton"));

        c.Press("ThemeDay", "Day, saved", () => settings.Theme == ThemeMode.Day && shell.IsDay);
        c.Press("ThemeFollow", "follows Windows, saved", () => settings.Theme == ThemeMode.FollowWindows);
        c.Press("ThemeNight", "Night, saved", () => settings.Theme == ThemeMode.Night && shell.IsNight);
        Theme(shell, night);
        c.Press("SettingsDials", "dials, saved", () => settings.Readouts == ReadoutsMode.Dials && shell.IsDials);
        c.Press("SettingsTiles", "tiles, saved", () => settings.Readouts == ReadoutsMode.Tiles && shell.IsTiles);
        c.Press("Trend30", "30 s trends, saved", () => settings.TrendSeconds == 30);
        c.Press("Trend60", "60 s trends, saved", () => settings.TrendSeconds == 60);
        c.Press("Trend10", "10 s trends, saved", () => settings.TrendSeconds == 10);
        var folder = settings.LogFolder;
        c.Press("LogFolderBrowse", "Browse… " + Picker, () => settings.LogFolder == folder);
        var start = settings.StartCsvOnConnect;
        c.Press("StartCsvSwitch", "starts the CSV log on connect, saved", () => settings.StartCsvOnConnect != start);
        c.Press("MapsRaw", "opens maps in raw values, saved", () => settings.OpenMapsRaw);
        c.Press("MapsPhysical", "opens maps in physical values, saved", () => !settings.OpenMapsRaw);
        c.Press("TrailOff", "no cursor trail, saved", () => settings.CursorTrail == TrailMode.Off);
        c.Press("TrailLong", "long cursor trail, saved", () => settings.CursorTrail == TrailMode.Long);
        c.Press("TrailShort", "short cursor trail, saved", () => settings.CursorTrail == TrailMode.Short);
        var reopen = settings.ReopenLastBin;
        c.Press("ReopenSwitch", "reopens the last bin at start, saved", () => settings.ReopenLastBin != reopen);
        var bak = settings.KeepBackup;
        c.Press("BakSwitch", "keeps a .bak before the first save, saved", () => settings.KeepBackup != bak);
        var log = settings.AppendEditLog;
        c.Press("EditLogSwitch", "adds changes to the edit log, saved", () => settings.AppendEditLog != log);
        var support = c.Named<HyperlinkButton>("SupportLink");
        Uri? destination = null;
        support.Click += (_, _) =>
        {
            destination = support.NavigateUri;
            support.NavigateUri = null; // Capture the target without launching a browser during tests.
        };
        c.Press(support, "links to the project's Ko-fi page", () => destination == new Uri("https://ko-fi.com/raph559"));
        c.PressLast(c.Named<Button>("CloseButton"), c.Dialogs, "closes Settings", () => !c.Dialogs.IsOpen);

        // A settings file that cannot be written: the banner's Try again.
        var parent = TestShell.NewFolder();
        Directory.CreateDirectory(parent);
        var blocker = Path.Combine(parent, "blocker");
        File.WriteAllText(blocker, string.Empty);
        var (blocked, blockedShell) = TestShell.Create(AppSettings.Load(Path.Combine(blocker, "settings")), new MainWindowViewModel(new ManualTime(), () => ["COM1"]));
        blocked.Show();
        Theme(blockedShell, night);
        var other = new GateClicks(blocked, blockedShell);
        GateClicks.Activate(other.Named<Button>("SettingsButton"));
        GateClicks.Activate(other.Named<ToggleButton>("Trend30"));
        Assert.True(other.Named<Border>("SaveErrorBanner").IsEffectivelyVisible);
        File.Delete(blocker);
        other.CoverRows(control => control.FindAncestorOfType<SettingsView>() is not null && control.Name != "TryAgainButton");
        other.PressLast(other.Named<Button>("TryAgainButton"), other.Dialogs, "writes the settings again and hides the banner (save failure)",
            () => !other.Named<Border>("SaveErrorBanner").IsEffectivelyVisible);
        c.Merge(other);
        blocked.Close();
        return Task.FromResult<GateClicks?>(c);
    }

    private static Task<GateClicks?> DialogsAsync(bool night)
    {
        var (window, shell) = Open(night, () => ["COM1"]);
        var c = new GateClicks(window, shell);
        foreach (var (name, choice) in new[] { ("CancelButton", SaveChoice.Cancel), ("DontSaveButton", SaveChoice.DontSave), ("SaveButton", SaveChoice.Save) })
        {
            var asked = shell.Tune.AskToSave!("Save the changes to CAR.bin?");
            Dispatcher.UIThread.RunJobs();
            var dialog = window.GetVisualDescendants().OfType<ConfirmDialog>().Single();
            var button = Find.Named<Button>(dialog, name);
            if (choice == SaveChoice.Save)
            {
                c.PressLast(button, dialog, $"save prompt: answers {choice} and closes", () => asked.IsCompleted && asked.Result == choice && !c.Dialogs.IsOpen);
            }
            else
            {
                c.Press(button, $"save prompt: answers {choice} and closes", () => asked.IsCompleted && asked.Result == choice && !c.Dialogs.IsOpen);
            }
        }

        shell.Live.ReportConnectFailure(new UnauthorizedAccessException("Access to the port 'COM1' is denied."));
        shell.Live.ShowConnectionLog();
        Dispatcher.UIThread.RunJobs();
        var view = window.GetVisualDescendants().OfType<ConnectionLogView>().Single();
        c.PressLast(Find.Named<Button>(view, "CloseButton"), view, "connection log: closes", () => !c.Dialogs.IsOpen);
        return Task.FromResult<GateClicks?>(c);
    }

    // The Performance tab: the rail; each test's Run side, a pull run through to its result and
    // the setup steps; then the saved results, two compared, one opened, renamed and deleted. Samples reach the tab through
    // Live, as from the car; Connect itself is the shell's and is not pressed.
    private static Task<GateClicks?> PerformanceAsync(bool night)
    {
        // Three saved 3rd gear pulls, the earliest cold; the pedal not calibrated yet.
        var folder = TestShell.NewFolder();
        PerfFeed.SaveResult(folder, "Morning", 6.4, minute: 0, cold: true);
        PerfFeed.SaveResult(folder, "Baseline", 6.2, minute: 1);
        PerfFeed.SaveResult(folder, "Ignition +1.5", 6.0, minute: 2);
        var (window, shell) = Open(night, () => ["COM1"], folder: folder);
        var performance = shell.Performance;
        var run = performance.Run;
        var results = performance.Results;
        var settings = shell.Tune.Settings;
        shell.SelectedTab = ShellViewModel.PerformanceTab;
        Dispatcher.UIThread.RunJobs();
        var c = new GateClicks(window, shell);
        var arm = c.Named<Button>("ArmButton");

        PerformanceTestEntry Entry(string key) => performance.Entries.OfType<PerformanceTestEntry>().Single(entry => entry.Key == key);
        void Choose(string key)
        {
            c.Named<ListBox>("PerformanceTests").SelectedItem = Entry(key);
            Dispatcher.UIThread.RunJobs();
            Assert.Same(Entry(key), performance.SelectedEntry);
        }

        void Enter(string name, string text, Func<bool> holds, string effect)
        {
            var box = c.Named<TextBox>(name);
            box.Text = text;
            Dispatcher.UIThread.RunJobs();
            Assert.True(holds(), $"{name}: expected \"{effect}\"");
            c.Note(box, effect);
        }

        // The rail.
        c.Press("ResultsModeButton", "shows the saved results", () => performance.IsResultsMode && c.Named<Control>("ResultsList").IsEffectivelyVisible);
        c.Press("RunModeButton", "shows the chosen test's Run side", () => performance.IsRunMode && c.Named<Control>("RunPane").IsEffectivelyVisible);
        c.Press("PerformanceCollapseButton", "folds the rail to its strip and saves it", () => performance.RailCollapsed && settings.PerformanceRailCollapsed);
        c.Press("PerformanceExpandButton", "shows the rail again", () => !performance.RailCollapsed && !settings.PerformanceRailCollapsed);
        var handle = c.Named<Border>("PerformanceResizeHandle");
        var width = c.Named<Border>("PerformanceRail").Bounds.Width;
        handle.Focus(NavigationMethod.Tab);
        window.KeyPressQwerty(PhysicalKey.ArrowRight, RawInputModifiers.None);
        Dispatcher.UIThread.RunJobs();
        Assert.Equal(width + 16, settings.PerformanceRailWidth);
        c.Note(handle, "the rail's edge: an arrow key moves it 16 px and saves the width; dragged as the Compare list's (CompareRailTests, the same RailSizer)");
        performance.SetRailWidth(null, save: true);

        // A pull while disconnected: its gear, band and baseline; Arm is off and says why under it.
        Assert.Equal("pull", performance.SelectedEntry.Key);
        c.Press("Gear2", "picks 2nd and its band, 1500 to 6400 rpm", () => run.SelectedGear == 2 && run.StartRpm == "1500" && run.EndRpm == "6400");
        c.Press("Gear4", "picks 4th, 1500 to 4500 rpm", () => run.SelectedGear == 4 && run.StartRpm == "1500" && run.EndRpm == "4500");
        c.Press("Gear3", "picks 3rd, 2000 to 6400 rpm without a bin open", () => run.SelectedGear == 3 && run.StartRpm == "2000" && run.EndRpm == "6400");
        Enter("StartRpmBox", "2500", () => run.StartRpm == "2500", "the band's start as typed, used when Arm is pressed");
        Enter("EndRpmBox", "6000", () => run.EndRpm == "6000", "the band's end as typed");
        run.StartRpm = "2000";
        run.EndRpm = "6400";
        var picker = c.Named<ComboBox>("BaselinePicker");
        Assert.Equal(["None", "Ignition +1.5", "Baseline"], run.BaselineChoices.Select(choice => choice.Text));
        picker.SelectedItem = run.BaselineChoices.Single(choice => choice.Text == "Baseline");
        Dispatcher.UIThread.RunJobs();
        Assert.True(run.SelectedBaseline?.Text == "Baseline" && run.BaselineTrace is { Count: > 0 });
        c.Note(picker, "Compare against: None or a saved warm pull of this gear, newest first; the one chosen is dashed behind the live run");
        Assert.False(arm.IsEffectivelyEnabled);
        Assert.Equal("Connect to the car to run a test.", c.Named<NumberText>("ArmTipText").Value);
        c.Note(arm, "Arm pull is off while disconnected, the reason in the line under it: \"Connect to the car to run a test.\"");
        c.Audit(window, NotShell);

        // Connected with the pedal not calibrated: the way to the Pedal step.
        PerfFeed.Connect(shell);
        var perfLogging = shell.Live.EnableCsvLogging;
        c.Press("LogButton", "starts or stops the CSV log while connected (LogSwitchTests)", () => shell.Live.EnableCsvLogging != perfLogging);
        Dispatcher.UIThread.RunJobs();
        Assert.Equal("Calibrate the pedal first.", run.ArmTip);
        c.PressLast(c.Named<Button>("CalibratePedalButton"), window, "Calibrate the pedal (shown until it is): opens the Pedal step",
            () => performance.SelectedEntry.Key == "pedal", NotShell);
        c.Audit(window, NotShell);
        c.Press(arm, "Read pedal: asks for the pedal held floored", () => run.Stage == RunStage.Running && c.Named<Control>("CancelRunButton").IsEffectivelyVisible);
        c.PressLast(c.Named<Button>("CancelRunButton"), window, "stops the test and keeps nothing; Arm shows again", () => run.Stage is null && arm.IsEffectivelyVisible, NotShell);
        run.Arm();
        PerfFeed.Feed(shell, PerfFeed.Steady(2.5, 0, 0, values: [("PVS", SyntheticRuns.FullPedal), ("TCO", 92), ("TOIL", 88)]));
        Assert.True(settings.FullPedal is { } full && Math.Abs(full - SyntheticRuns.FullPedal) < 0.5);
        c.Note("Pedal held floored for 2 s (fed through Live): its reading is saved as the full pedal");

        // A pull from the rail, through its ready check and running view to its result.
        Choose("pull");
        c.Note("PerformanceTests rows (list items): choosing one shows that test's Run side; a run of another test goes on");
        Assert.Contains("primary", arm.Classes);
        c.Press(arm, "Arm pull (connected, pedal calibrated): the ready check shows and the options are fixed",
            () => run.Stage == RunStage.Waiting && c.Named<Control>("ReadyChecks").IsEffectivelyVisible && !c.Named<ToggleButton>("Gear2").IsEffectivelyEnabled);
        c.Audit(window, NotShell);
        var pull = SyntheticRuns.Pull(PerfFeed.Ms43x, 3, 1700, 6500, 6.0, knockCyl4: 1.6);
        // Up to the first sample with cylinder 4 knocking (5000 to 5600 rpm).
        var fed = 0;
        while (run.KnockWarning is null && fed < pull.Count)
        {
            shell.Live.ShowSample(pull[fed++]);
        }

        Dispatcher.UIThread.RunJobs();
        Assert.Equal(RunStage.Running, run.Stage);
        var rpm = c.Named<ReadingText>("RunRpm");
        Assert.True(rpm.IsEffectivelyVisible && rpm.Value == run.RpmText);
        c.Note(rpm, "the running rpm in Data 56 (asserted equal to the run's)");
        var progress = c.Named<ReadoutBar>("RunProgress");
        Assert.True(progress.Minimum == 2000 && progress.Maximum == 6400 && progress.FillFraction is > 0 and < 1);
        c.Note(progress, "the progress over the band, 2000 to 6400 rpm (asserted part filled)");
        var knock = c.Named<CylinderBars>("KnockBars");
        Assert.True(knock.IsLive && knock.Values is { Count: 6 } && run.KnockWarning is not null);
        c.Note(knock, "six live knock bars; cylinder 4 at 1.6 degrees also gets the warning line under them (asserted)");
        var chart = c.Named<RunChart>("LiveRunChart");
        Assert.True(chart.IsRunning && chart.IsLive && chart.TraceA is { Count: > 0 } && chart.TraceB is { Count: > 0 });
        c.Note(chart, "this run's rpm against time, the baseline dashed behind it (asserted both traces)");
        c.Audit(window, NotShell);

        PerfFeed.Feed(shell, pull.Skip(fed));
        var save = c.Named<Button>("SaveResultButton");
        Assert.True(run.HasResult && save.Classes.Contains("primary") && run.Name.StartsWith("3rd pull ", StringComparison.Ordinal));
        Enter("ResultNameBox", "Gate pull", () => run.Name == "Gate pull", "the result's name, pre-filled as \"3rd pull\" and the time, edited inline");
        Enter("ResultDescriptionBox", "Stock bin", () => run.Description == "Stock bin", "the description, optional");
        c.Press("DirectionA", "marks the road as driven A", () => run.Direction == "A");
        c.Press("DirectionB", "marks it B", () => run.Direction == "B");
        GateClicks.Activate(c.Named<ToggleButton>("DirectionB"));
        Assert.Null(run.Direction);
        c.Note("DirectionB pressed again: clears the direction (one direction)");
        run.Direction = "A";
        c.Press(save, "writes the result with its tune, conditions and samples to the results; Saved shows",
            () => run.IsSaved && !save.IsEffectivelyEnabled && results.Rows.Any(row => row.Name == "Gate pull"));
        c.Press("RunAgainButton", "drops the run from the pane and arms the pull again", () => run.Stage == RunStage.Waiting);
        PerfFeed.Feed(shell, pull);
        Assert.True(run.HasResult);
        c.PressLast(c.Named<Button>("DiscardResultButton"), window, "drops the run unsaved; Arm shows again", () => run.Stage is null && arm.IsEffectivelyVisible, NotShell);

        // The other tests.
        Choose("knock");
        Assert.Equal([4], run.GearChoices);
        c.Audit(window, NotShell);
        Choose("rollon");
        c.Press("Gear4", "Roll-on: picks 4th, 80 to 120 km/h", () => run.SelectedGear == 4 && run.StartKmh == "80" && run.EndKmh == "120");
        c.Press("Gear3", "Roll-on: picks 3rd, 60 to 100 km/h", () => run.SelectedGear == 3 && run.StartKmh == "60" && run.EndKmh == "100");
        Enter("StartKmhBox", "50", () => run.StartKmh == "50", "the roll-on's start speed as typed");
        Enter("EndKmhBox", "110", () => run.EndKmh == "110", "its end speed");
        c.Press(arm, "Arm roll-on: the ready check shows", () => run.Stage == RunStage.Waiting);
        run.Cancel();
        c.Audit(window, NotShell);
        Choose("standing");
        c.Press(arm, "Arm standing start: waits for the car stopped", () => run.Stage == RunStage.Waiting && run.Checks.Any(check => check.Label == "Stopped"));
        run.Cancel();
        c.Audit(window, NotShell);
        Choose("link");
        c.Press(arm, "Start link test: counts the samples", () => run.Stage is RunStage.Waiting or RunStage.Running);
        run.Cancel();
        c.Audit(window, NotShell);

        Choose("calibration");
        c.Press(arm, "Start capture: captures each gear held steady", () => run.IsCapturing);
        PerfFeed.Feed(shell, PerfFeed.Steady(4, 3000, 5, values: [("VS", 100), ("PVS", 20), ("TCO", 92), ("TOIL", 88)]));
        Assert.True(run.CanSaveCalibration);
        Enter("GpsSpeedBox", "97", () => run.GpsVsKmh == "100", "the GPS speed as typed; the speedometer's reading at that moment fills GpsVsBox");
        Enter("GpsVsBox", "100", () => run.GpsVsKmh == "100", "the speedometer's reading, editable");
        c.PressLast(c.Named<Button>("SaveCalibrationButton"), window, "saves 5th corrected by GPS over speedometer and ends the capture",
            () => Math.Abs(settings.KmhPerRpm[5] - 0.97 * 100 / 3000) < 1e-9 && settings.GpsChecked[5] && run.Stage is null, NotShell);

        Choose("car");
        Enter("MassBox", "1520", () => settings.TestMassKg == 1520, "the test mass with the driver, saved as typed");
        c.Note(c.Named<Control>("TyreWidthPicker"), "picks the tyre width; TyreSizeIsPickedFromThreeLists sets all three and checks the saved size");
        c.Note(c.Named<Control>("TyreAspectPicker"), "picks the tyre profile (see TyreSizeIsPickedFromThreeLists)");
        c.Note(c.Named<Control>("TyreRimPicker"), "picks the rim diameter (see TyreSizeIsPickedFromThreeLists)");
        c.Press("GearboxAutomatic", "an automatic gearbox, saved", () => settings.Automatic);
        c.Press("GearboxManual", "a manual one, saved", () => !settings.Automatic);
        c.Audit(window, NotShell);
        run.MassKg = "1480";
        run.TyreSize = "205/55 R16";

        // The saved results.
        performance.IsResultsMode = true;
        Dispatcher.UIThread.RunJobs();
        Assert.Equal(3, results.Rows.Count);
        c.Press("ShowColdSwitch", "lists the cold runs too", () => results.ShowCold && results.Rows.Count == 4);
        c.Press("ShowColdSwitch", "hides them again", () => !results.ShowCold && results.Rows.Count == 3);
        Enter("ResultsSearchBox", "Ignition", () => results.Rows.Count == 1, "filters the results as typed; Ctrl K puts the keyboard here (PerformanceViewTests.CtrlBTogglesTheRailOnPerformance)");
        results.SearchText = "";
        Dispatcher.UIThread.RunJobs();

        Control Row<T>(string name, string result)
            where T : Control => GateClicks.Pressable(window).OfType<T>().Single(control => control.Name == name && control.DataContext is ResultRow { Name: var shown } && shown == result);
        c.Press(Row<CheckBox>("PickBox", "Baseline"), "ticks a result to compare (each row's tick)", () => results.PickedCount == 1 && !c.Named<Button>("CompareButton").IsEffectivelyEnabled);
        GateClicks.Activate(Row<CheckBox>("PickBox", "Ignition +1.5"));
        Assert.True(results.CanCompare);
        c.Press("CompareButton", "compares the two ticked results, the newer as A", () => results.HasComparison && !results.ShowsList);
        var compare = c.Named<RunChart>("CompareChart");
        Assert.True(compare.TraceA is { Count: > 0 } && compare.TraceB is { Count: > 0 } && compare.LabelA == "A: Ignition +1.5");
        c.Note(compare, "A solid and B dashed against rpm (asserted both traces; their look in RunChartTests)");
        foreach (var (name, metric, what) in new[]
                 {
                     ("MetricTorque", ComparisonMetric.Torque, "torque"), ("MetricIgnition", ComparisonMetric.Ignition, "ignition"),
                     ("MetricKnock", ComparisonMetric.Knock, "knock"), ("MetricVanos", ComparisonMetric.Vanos, "VANOS intake"),
                     ("MetricAfr", ComparisonMetric.Afr, "AFR target"), ("MetricMaf", ComparisonMetric.Maf, "airflow"),
                     ("MetricRpm", ComparisonMetric.Rpm, "engine speed against time"), ("MetricPower", ComparisonMetric.Power, "power"),
                 })
        {
            c.Press(name, $"draws the {what} of both runs", () => results.Comparison?.Metric == metric);
        }

        c.PressLast(c.Named<Button>("CloseComparisonButton"), window, "Back to the list: closes the comparison", () => !results.HasComparison && results.ShowsList, NotShell);

        var baseline = results.Rows.Single(row => row.Name == "Baseline").FileName;
        c.Press(Row<Button>("OpenResultButton", "Baseline"), "Open: the whole stored result, read-only but for its name, description and direction", () => results.Opened?.FileName == baseline);
        Enter("OpenedNameBox", "Before", () => results.Opened!.Name == "Before", "the stored result's name");
        Enter("OpenedDescriptionBox", "Stock ignition", () => results.Opened!.Description == "Stock ignition", "its description");
        c.Press("OpenedDirectionA", "marks it as driven A", () => results.Opened!.Direction == "A");
        c.Press("OpenedDirectionB", "marks it B", () => results.Opened!.Direction == "B");
        c.Press("SaveDetailsButton", "writes the name, description and direction into its file",
            () => performance.Store.Load(baseline) is { Name: "Before", Description: "Stock ignition", Direction: "B" });
        c.PressLast(c.Named<Button>("CloseOpenedButton"), window, "Back to the list: closes the result", () => !results.HasOpened && results.Rows.Any(row => row.Name == "Before"), NotShell);
        c.Press(Row<Button>("RenameButton", "Before"), "Rename: opens the result on its name, selected", () => results.HasOpened && c.Named<TextBox>("OpenedNameBox").IsFocused);
        results.CloseOpened();
        Dispatcher.UIThread.RunJobs();

        var files = Directory.GetFiles(Path.Combine(folder, "results")).Length;
        c.Press(Row<Button>("DeleteResultButton", "Gate pull"), "Delete…: asks first in the confirm dialog",
            () => c.Dialogs.IsOpen && window.GetVisualDescendants().OfType<ConfirmActionDialog>().Any());
        c.Press("ConfirmCancelButton", "closes the question and keeps the file", () => !c.Dialogs.IsOpen && Directory.GetFiles(Path.Combine(folder, "results")).Length == files);
        GateClicks.Activate(Row<Button>("DeleteResultButton", "Gate pull"));
        var dialog = window.GetVisualDescendants().OfType<ConfirmActionDialog>().Single();
        c.PressLast(Find.Named<Button>(dialog, "ConfirmActionButton"), dialog, "Delete: removes the result's file and its row",
            () => !c.Dialogs.IsOpen && Directory.GetFiles(Path.Combine(folder, "results")).Length == files - 1 && results.Rows.All(row => row.Name != "Gate pull"));
        c.Audit(window, NotShell);
        return Task.FromResult<GateClicks?>(c);
    }
}
