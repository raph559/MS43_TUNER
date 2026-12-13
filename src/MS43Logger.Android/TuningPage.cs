using System.Globalization;
using Android.App;
using Android.Content;
using Android.OS;
using Android.Views;
using Android.Views.InputMethods;
using Android.Widget;
using MS43Logger.Mobile;

namespace MS43Logger.Android;

/// <summary>
/// The Live tuning tab for touch: one live map at a time as a grid, under one row of controls so the grid keeps the
/// height. With no cell selected the row chooses the map, says what the ECU reads for it and holds the Live settings
/// switch; once a cell is tapped the same place edits the selection, until the selection's chip is closed. Undo, Redo
/// and Send (the screen's one primary button) stay at the row's end in both. Edits change the page only: nothing reaches the ECU without Send. The V10 overlay takes any
/// value a cell can hold, however far from flashed, so one cell says how many steps it is from flashed. The session,
/// the page and the undo history are the Fun tab's.
/// </summary>
internal sealed class TuningPage
{
    private readonly Activity _activity;
    private readonly CarApp _app;
    private readonly LiveMapsController _maps;
    private readonly LiveMapCursor _cursor;
    private readonly Handler _ui = new(Looper.MainLooper!);
    private readonly Picker _picker;
    private readonly TextView _state, _selection, _problem, _unavailable, _axes, _memory, _live, _unsent;
    private readonly View _problemBanner, _unsentBanner, _bar, _browse, _tools, _footer, _stage, _chip;
    private readonly MapChartView _chart;
    private bool _asChart;
    private readonly Button _send, _more, _down, _up, _set, _add, _scale, _all;
    private readonly ImageButton _undo, _redo;
    private readonly Switch _ab, _range;
    private readonly EditText _input;
    private readonly MapGridView _grid;
    private bool _syncing, _busy, _axesAsked, _shown;

    public TuningPage(Activity activity, CarApp app)
    {
        _activity = activity;
        _app = app;
        _maps = app.Maps;
        _cursor = app.Cursor;
        var c = activity;
        var root = Ui.Column(c);
        root.SetBackgroundColor(Ui.Pane);

        var bar = Ui.Row(c);
        bar.SetPadding(Ui.Dp(c, 16), Ui.Dp(c, 10), Ui.Dp(c, 16), 0);

        // With nothing selected: the map, its state, the Live settings switch, More.
        var browse = Ui.Row(c);
        _picker = new Picker(activity, "Live map", _ => { }, () => MapChooser.Show(activity, _maps, Open));
        _picker.Button.ContentDescription = "Choose the live map";
        browse.AddView(_picker.Button, new LinearLayout.LayoutParams(0, Ui.Dp(c, 52), 1) { MarginEnd = Ui.Dp(c, 14) });
        _state = Ui.Text(c, string.Empty, 14, Ui.Ink2);
        _state.SetSingleLine(true);
        browse.AddView(_state, Ui.Wrap(c, 14));
        _ab = Ui.Toggle(c, "Live settings");
        _ab.CheckedChange += (_, e) => { if (!_syncing) Run(() => _maps.SetOnAsync(e.IsChecked)); };
        browse.AddView(_ab, Ui.Wrap(c, 10));
        _more = Ui.Button(c, "More", ShowMore, Ui.ButtonKind.Quiet);
        _more.ContentDescription = "More actions for this map and the ECU";
        browse.AddView(_more, Ui.Wrap(c, 6));
        _browse = browse;
        bar.AddView(browse, new LinearLayout.LayoutParams(0, ViewGroup.LayoutParams.WrapContent, 1));

        // With cells selected: what is selected (its cross ends the editing), then the edits.
        var tools = Ui.Row(c);
        tools.Visibility = ViewStates.Gone;
        var chip = Ui.Row(c);
        chip.Clickable = true;
        chip.Focusable = true;
        chip.ContentDescription = "Done: clear the selection and show the map's controls";
        chip.Background = Ui.Pressable(c, Ui.Fill, 8);
        chip.SetPadding(Ui.Dp(c, 8), 0, Ui.Dp(c, 12), 0);
        var close = new ImageView(c);
        close.SetImageResource(Resource.Drawable.ic_close);
        close.ImageTintList = global::Android.Content.Res.ColorStateList.ValueOf(Ui.Ink1);
        chip.AddView(close, Ui.Sized(c, 22, 22, 8));
        _selection = Ui.Number(c, string.Empty, 14, Ui.Ink1);
        _selection.SetSingleLine(true);
        _selection.Ellipsize = global::Android.Text.TextUtils.TruncateAt.End;
        chip.AddView(_selection, new LinearLayout.LayoutParams(0, ViewGroup.LayoutParams.WrapContent, 1));
        _chip = chip;
        tools.AddView(chip, new LinearLayout.LayoutParams(0, Ui.Dp(c, 52), 1) { MarginEnd = Ui.Dp(c, 10) });
        _down = Step(c, "−", "Lower the selected cells one step", -1);
        tools.AddView(_down, Ui.Sized(c, 52, 52, 6));
        _up = Step(c, "+", "Raise the selected cells one step", 1);
        tools.AddView(_up, Ui.Sized(c, 52, 52, 12));
        _input = Ui.NumberField(c, signed: true);
        _input.Hint = "Value";
        _input.EditorAction += (_, e) => { if (e.ActionId == ImeAction.Done) Typed(_maps.Set); };
        tools.AddView(_input, Ui.Sized(c, 92, 52, 6));
        _set = Ui.Button(c, "Set", () => Typed(_maps.Set));
        tools.AddView(_set, Ui.Wrap(c, 6));
        _add = Ui.Button(c, "Add", () => Typed(_maps.Add));
        tools.AddView(_add, Ui.Wrap(c, 6));
        _scale = Ui.Button(c, "Scale %", () => Typed(_maps.Scale));
        _scale.ContentDescription = "Scale the selected cells by the typed percentage";
        tools.AddView(_scale, Ui.Wrap(c, 12));
        _range = Ui.Toggle(c, "Range");
        _range.ContentDescription = "Range: the next tap selects from the first cell to the tapped one";
        tools.AddView(_range, Ui.Wrap(c, 4));
        _all = Ui.Button(c, "All", () => _grid!.SelectAll(), Ui.ButtonKind.Quiet);
        _all.ContentDescription = "Select every cell";
        tools.AddView(_all, Ui.Wrap(c, 6));
        _tools = tools;
        bar.AddView(tools, new LinearLayout.LayoutParams(0, ViewGroup.LayoutParams.WrapContent, 1));

        // In both: Undo, Redo, Send.
        _undo = HistoryButton(c, Resource.Drawable.ic_undo, "Undo", () => { _maps.Undo(); Refresh(); });
        bar.AddView(_undo, Ui.Sized(c, 52, 52, 6));
        _redo = HistoryButton(c, Resource.Drawable.ic_redo, "Redo", () => { _maps.Redo(); Refresh(); });
        bar.AddView(_redo, Ui.Sized(c, 52, 52, 10));
        _send = Ui.Button(c, "Send to the car", () => Run(() => _maps.SendAsync()), Ui.ButtonKind.Primary);
        bar.AddView(_send, Ui.Wrap(c));
        _bar = bar;
        root.AddView(bar, Ui.Full(c));

        var (banner, bannerText) = Ui.Banner(c, warning: true);
        _problemBanner = banner;
        _problem = bannerText;
        root.AddView(banner, new LinearLayout.LayoutParams(ViewGroup.LayoutParams.MatchParent, ViewGroup.LayoutParams.WrapContent) { TopMargin = Ui.Dp(c, 8) });

        // Changes the ECU does not have yet on other maps (edited earlier, or kept from the last drive): a note, with
        // the one action that deals with all of them.
        var (unsent, unsentText) = Ui.Banner(c, warning: false);
        _unsentBanner = unsent;
        _unsent = unsentText;
        var sendAll = Ui.Button(c, "Send them all", () => Run(() => _maps.SendAllUnsentAsync()));
        unsent.AddView(sendAll, new LinearLayout.LayoutParams(ViewGroup.LayoutParams.WrapContent, ViewGroup.LayoutParams.WrapContent)
        {
            TopMargin = Ui.Dp(c, 6), BottomMargin = Ui.Dp(c, 6), MarginEnd = Ui.Dp(c, 16),
        });
        root.AddView(unsent, new LinearLayout.LayoutParams(ViewGroup.LayoutParams.MatchParent, ViewGroup.LayoutParams.WrapContent) { TopMargin = Ui.Dp(c, 8) });

        _unavailable = Ui.Text(c, string.Empty, 16, Ui.Ink2);
        _unavailable.SetLineSpacing(Ui.Dp(c, 4), 1);
        _unavailable.SetPadding(Ui.Dp(c, 24), Ui.Dp(c, 22), Ui.Dp(c, 24), 0);
        root.AddView(_unavailable, Ui.Full(c));

        _grid = new MapGridView(c) { Follow = app.Settings.FollowEngine };
        _grid.SelectionChanged += (_, _) => ShowSelection();
        _range.CheckedChange += (_, e) => _grid.RangeMode = e.IsChecked;
        chip.Click += (_, _) => { _range.Checked = false; _grid.ClearSelection(); };
        // The grid and the chart share one place; More switches between them.
        var stage = new FrameLayout(c);
        stage.AddView(_grid, new FrameLayout.LayoutParams(ViewGroup.LayoutParams.MatchParent, ViewGroup.LayoutParams.MatchParent));
        _chart = new MapChartView(c) { Visibility = ViewStates.Gone };
        stage.AddView(_chart, new FrameLayout.LayoutParams(ViewGroup.LayoutParams.MatchParent, ViewGroup.LayoutParams.MatchParent));
        _stage = stage;
        root.AddView(stage, new LinearLayout.LayoutParams(ViewGroup.LayoutParams.MatchParent, 0, 1)
        {
            LeftMargin = Ui.Dp(c, 8), RightMargin = Ui.Dp(c, 16), TopMargin = Ui.Dp(c, 6),
        });

        var footer = Ui.Row(c);
        footer.SetPadding(Ui.Dp(c, 16), Ui.Dp(c, 6), Ui.Dp(c, 16), Ui.Dp(c, 8));
        _axes = Ui.Text(c, string.Empty, 13, Ui.Ink2);
        _axes.SetSingleLine(true);
        _axes.Ellipsize = global::Android.Text.TextUtils.TruncateAt.End;
        footer.AddView(_axes, Ui.Wrap(c, 20));
        // The engine's position in words, so it never rests on the orange mark alone.
        _live = Ui.Number(c, string.Empty, 13, Ui.Ink2);
        _live.Ellipsize = global::Android.Text.TextUtils.TruncateAt.End;
        footer.AddView(_live, new LinearLayout.LayoutParams(0, ViewGroup.LayoutParams.WrapContent, 1) { MarginEnd = Ui.Dp(c, 12) });
        _memory = Ui.Number(c, string.Empty, 13, Ui.Ink2);
        footer.AddView(_memory, Ui.Wrap(c));
        _footer = footer;
        root.AddView(footer, Ui.Full(c));

        View = root;
        Refresh();
    }

    public View View { get; }

    /// <summary>
    /// The tab comes to the front: the chosen map's breakpoints are read when they have not been, and the ECU is asked
    /// to record its reads of the map, for the engine's position.
    /// </summary>
    public void Opened()
    {
        _axesAsked = false;
        Refresh();
        if (_shown) return;
        _shown = true;
        _cursor.IsVisible = true;
        PlaceEngine();
    }

    /// <summary>The tab or the app leaves the front: the position is no longer placed, and the ECU's watch stops.</summary>
    public void Hidden()
    {
        if (!_shown) return;
        _shown = false;
        _ui.RemoveCallbacksAndMessages(null);
        _cursor.IsVisible = false;
        _grid.ShowCursor(null);
        _chart.ShowCursor(null);
    }

    // The engine's position, 15 times a second while the tab is in front; the samples arrive faster and are only read here.
    private void PlaceEngine()
    {
        if (!_shown) return;
        var state = _cursor.Tick();
        _grid.ShowVisited(_app.Settings.MarkVisited ? _cursor.Visited : null);
        _grid.ShowCursor(state);
        _chart.ShowCursor(state);
        var text = (_cursor.Text ?? string.Empty).Replace('−', '-');
        if (_live.Text != text) _live.Text = text;
        _live.SetTextColor(_cursor.TextIsLive ? Ui.NowText : Ui.Ink2);
        _ui.PostDelayed(PlaceEngine, 66);
    }

    /// <summary>Follows the controller: the map's state, the grid, what can be pressed.</summary>
    public void Refresh()
    {
        _syncing = true;
        try
        {
            var entry = _maps.Selected;
            var values = entry is null ? null : _maps.Values;
            var ready = _maps.IsLive && values is not null && entry is not null;

            _picker.Show([], -1, shown: entry is null ? "No live map" : $"{entry.Group} · {entry.Title}");
            _picker.Button.Enabled = !_busy && _maps.Entries.Count > 0;

            var on = ready && _maps.IsOn(entry!.Index);
            _state.Text = ready ? _maps.StateText(entry!.Index) : string.Empty;
            _state.SetTextColor(on ? Ui.NowText : Ui.Ink2);
            _state.Visibility = ready ? ViewStates.Visible : ViewStates.Gone;
            _ab.Checked = on;
            _ab.Enabled = ready && !_busy && _maps.CanSwitch(entry!.Index);
            _ab.Visibility = ready ? ViewStates.Visible : ViewStates.Gone;
            _more.Visibility = ready ? ViewStates.Visible : ViewStates.Gone;
            _more.Enabled = !_busy;
            _send.Visibility = ready ? ViewStates.Visible : ViewStates.Gone;
            // Nothing differs from what the ECU reads: the button rests in its off look until a cell is changed.
            _send.Enabled = !_busy && ready && _maps.HasUnsent(entry!.Index);

            _bar.Visibility = ready ? ViewStates.Visible : ViewStates.Gone;
            _stage.Visibility = ready ? ViewStates.Visible : ViewStates.Invisible;
            _grid.Visibility = _asChart ? ViewStates.Gone : ViewStates.Visible;
            _chart.Visibility = _asChart ? ViewStates.Visible : ViewStates.Gone;
            _footer.Visibility = ready ? ViewStates.Visible : ViewStates.Gone;
            _unavailable.Text = ready ? string.Empty
                : _maps.ReadOnlyReason == "Not connected." ? "Not connected. Connect to the car to see and change its live maps."
                : _maps.ReadOnlyReason ?? "The ECU's maps are not read yet.";
            _unavailable.Visibility = ready ? ViewStates.Gone : ViewStates.Visible;
            _problem.Text = _maps.Problem ?? string.Empty;
            _problemBanner.Visibility = ready && _maps.Problem is not null ? ViewStates.Visible : ViewStates.Gone;

            // Other maps with changes the ECU does not have; the map shown says its own beside its name.
            var waiting = ready ? _maps.Unsent.Where(other => other.Index != entry!.Index).ToArray() : Array.Empty<LiveMapEntry>();
            _unsent.Text = waiting.Length == 0 ? string.Empty
                : (waiting.Length == 1 ? "1 other map has" : $"{waiting.Length} other maps have") + " changes that are not in the ECU: "
                    + string.Join(", ", waiting.Take(3).Select(other => other.Title)) + (waiting.Length > 3 ? $" and {waiting.Length - 3} more" : string.Empty) + ".";
            _unsentBanner.Visibility = waiting.Length > 0 && !_busy ? ViewStates.Visible : ViewStates.Gone;

            var flash = ready ? _maps.FlashRaw : null;
            _grid.Show(ready ? values : null, flash, _maps.AxesRead);
            _chart.Show(_asChart && ready ? values : null, flash, _maps.AxesRead, _grid.Selection);
            if (ready)
            {
                var z = values!.Table.Z.Units;
                var cells = z.Length > 0 ? $"Cells: {z}" : "Cells";
                _axes.Text = _maps.AxesRead
                    ? $"{cells}   ·   Across: {Named(values.X.Units, "columns")}   ·   Down: {Named(values.Y.Units, "rows")}"
                    : $"{cells}   ·   The headings are row and column numbers until the axes are read from the ECU.";
                _memory.Text = _maps.MemoryText;
            }
            ShowSelection();

            // The breakpoints sit in the ECU beside the map: read once per connection, when the map is first shown.
            if (ready && !_maps.AxesRead && !_axesAsked && !_busy)
            {
                _axesAsked = true;
                Run(() => _maps.SelectAsync(entry!.Index));
            }
            if (!ready) _axesAsked = false;
        }
        finally
        {
            _syncing = false;
        }
    }

    private static string Named(string units, string fallback) => units.Length > 0 ? units : fallback;

    private void Open(int index)
    {
        _axesAsked = true;
        Run(() => _maps.SelectAsync(index));
    }

    /// <summary>What is selected, and for one cell how far it is from the flashed value in the ECU's own steps.</summary>
    private void ShowSelection()
    {
        var live = _maps.IsLive && _maps.Values is not null;
        var range = _grid.Selection;
        var can = live && range is not null && !_busy;
        // The row edits while cells are selected, and shows the map's controls again once the selection is closed.
        var editing = live && range is not null;
        _tools.Visibility = editing ? ViewStates.Visible : ViewStates.Gone;
        _browse.Visibility = editing ? ViewStates.Gone : ViewStates.Visible;
        var sendText = editing ? "Send" : "Send to the car";
        if (_send.Text != sendText) _send.Text = sendText;
        _chip.Enabled = !_busy;
        foreach (var button in new[] { _down, _up, _set, _add, _scale }) button.Enabled = can;
        _input.Enabled = live && !_busy;
        _all.Enabled = live && !_busy;
        _range.Enabled = live && !_busy;
        _undo.Enabled = live && !_busy;
        _redo.Enabled = live && !_busy;

        string text;
        if (!live || range is not { } r) text = string.Empty;
        else if (r.Rows * r.Cols > 1) text = $"{r.Rows} × {r.Cols} cells";
        else
        {
            var values = _maps.Values!;
            var steps = _maps.FlashRaw is { } flash ? values.Raw[r.Row0, r.Col0] - flash[r.Row0, r.Col0] : 0;
            text = steps == 0 ? "1 cell · as flashed"
                : $"1 cell · {(steps > 0 ? "+" : "-")}{Math.Abs(steps).ToString(CultureInfo.InvariantCulture)} {(Math.Abs(steps) == 1 ? "step" : "steps")}";
        }
        if (_selection.Text != text) _selection.Text = text;
        if (_asChart) _chart.Show(live ? _maps.Values : null, _maps.FlashRaw, _maps.AxesRead, range);
    }

    /// <summary>Undo or Redo as a 52 dp icon on the secondary surface; the icon dims when the button is off.</summary>
    private static ImageButton HistoryButton(Context c, int icon, string description, Action onClick)
    {
        var button = Ui.IconButton(c, c.GetDrawable(icon)!, description, onClick);
        button.Background = Ui.Pressable(c, Ui.ButtonFill, 8, Ui.ButtonEdge);
        button.ImageTintList = new global::Android.Content.Res.ColorStateList(
            [[global::Android.Resource.Attribute.StateEnabled], []], [Ui.Ink1, Ui.Ink3]);
        button.SetScaleType(ImageView.ScaleType.Center);
        return button;
    }

    private Button Step(Context c, string sign, string description, int steps)
    {
        var button = Ui.Button(c, sign, () => Edit(range => _maps.Step(range, steps)));
        button.ContentDescription = description;
        button.SetTextSize(global::Android.Util.ComplexUnitType.Sp, 22);
        button.SetPadding(0, 0, 0, 0);
        return button;
    }

    private void Edit(Func<Core.Tuning.CellRange, bool> edit)
    {
        if (_grid.Selection is not { } range) return;
        edit(range);
        Refresh();
    }

    private void Typed(Func<Core.Tuning.CellRange, string, bool> edit)
    {
        if (_grid.Selection is not { } range) return;
        if (edit(range, _input.Text ?? string.Empty)) _input.Text = string.Empty;
        Refresh();
    }

    private void ShowMore()
    {
        if (_maps.Selected is not { } entry) return;
        var selected = _grid.Selection is { } range && range.Rows * range.Cols > 1;
        var actions = new List<(string Label, Action Run)>();
        if (selected)
        {
            actions.Add(("Interpolate the selected cells", () => Edit(_maps.Interpolate)));
            actions.Add(("Smooth the selected cells", () => Edit(_maps.Smooth)));
        }
        if (_grid.Selection is { } cells)
        {
            actions.Add((cells.Rows * cells.Cols > 1 ? "Copy the selected cells" : "Copy the selected cell", () => Copy(cells)));
            if (Clipboard() is { Length: > 0 }) actions.Add(("Paste, from the selected cell", () => { _maps.Paste(cells.Row0, cells.Col0, Clipboard()); Refresh(); }));
        }
        actions.Add((_asChart ? "Show the map as a grid" : "Show the map as a chart", () => { _asChart = !_asChart; Refresh(); }));
        if (_maps.Unsent.Count > 0)
            actions.Add(($"Send every map with unsent changes ({_maps.Unsent.Count})", () => Run(() => _maps.SendAllUnsentAsync())));
        actions.Add((_grid.Follow ? "Stop following the engine" : "Follow the engine on the grid", () =>
        {
            _grid.Follow = _app.Settings.FollowEngine = !_grid.Follow;
            _app.SaveSettings();
        }));
        if (_app.Settings.MarkVisited && _cursor.Visited is not null)
            actions.Add(("Clear the marks of where the engine has been", () => _cursor.ClearVisited()));
        actions.Add(("Put this map back to flashed, here only", () => { _maps.ResetToFlash(); Refresh(); }));
        if (_maps.StateOf(entry.Index) is Core.LiveTuning.OverlayState.On or Core.LiveTuning.OverlayState.Ready)
            actions.Add(("Free this map in the ECU", () => Run(() => _maps.FreeAsync())));
        actions.Add(("Switch everything sent on", () => Run(() => _maps.SetAllAsync(true))));
        actions.Add(("Switch everything sent off", () => Run(() => _maps.SetAllAsync(false))));
        actions.Add(("Revert the ECU to flashed…", ConfirmRevert));
        actions.Add((_app.Write.Pending is null ? "Make my edits permanent…" : "Finish the calibration write…", () => PermanentDialog.Show(_activity, _app)));
        if (entry.Description.Trim().Length > 0)
            actions.Add(("About this map", () => new AlertDialog.Builder(_activity).SetTitle(entry.Title)!.SetMessage(entry.Description.Trim())!
                .SetPositiveButton("Close", (IDialogInterfaceOnClickListener?)null)!.Show()));
        Sheet.Show(_activity, entry.Title, actions.Select(action => new SheetAction(action.Label, action.Run,
            Danger: action.Label.StartsWith("Revert", StringComparison.Ordinal) || action.Label.StartsWith("Free", StringComparison.Ordinal))).ToArray());
    }

    private ClipboardManager? Clips => _activity.GetSystemService(Context.ClipboardService) as ClipboardManager;

    /// <summary>The clipboard's text, the app's own copy or another app's; null when it holds none.</summary>
    private string? Clipboard()
    {
        try
        {
            return Clips?.PrimaryClip is { ItemCount: > 0 } clip ? clip.GetItemAt(0)?.CoerceToText(_activity)?.ToString() : null;
        }
        catch (Java.Lang.SecurityException)
        {
            return null;
        }
    }

    private void Copy(Core.Tuning.CellRange cells)
    {
        if (_maps.Copy(cells) is not { } text || Clips is not { } clips) return;
        clips.PrimaryClip = ClipData.NewPlainText("MS43 map cells", text);
        Toast.MakeText(_activity, cells.Rows * cells.Cols > 1 ? $"{cells.Rows} × {cells.Cols} cells copied" : "1 cell copied", ToastLength.Short)!.Show();
    }

    private void ConfirmRevert() =>
        new AlertDialog.Builder(_activity)
            .SetTitle("Revert the ECU to flashed?")!
            .SetMessage("Every live map and every Fun setting in the ECU goes back to what is flashed, and their room is freed. Your edits stay on this screen, unsent.")!
            .SetPositiveButton("Revert", (_, _) => Run(() => _maps.RevertAllAsync()))!
            .SetNegativeButton("Cancel", (IDialogInterfaceOnClickListener?)null)!
            .Show();

    private async void Run(Func<Task> action)
    {
        if (_busy) return;
        _busy = true;
        Refresh();
        try
        {
            await action();
        }
        catch (Exception error)
        {
            Toast.MakeText(_activity, error.Message, ToastLength.Long)!.Show();
        }
        finally
        {
            _busy = false;
            Refresh();
        }
    }
}
