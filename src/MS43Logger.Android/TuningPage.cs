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
/// and Send (the screen's one primary button) stay at the row's end in both. Auto-send is opt-in per map. The V10 overlay takes any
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
    private readonly View _problemBanner, _unsentBanner, _bar, _footer, _stage, _chip;
    private readonly LinearLayout _history;
    private readonly List<View> _browseParts = new(), _toolParts = new();
    private LinearLayout? _historyInline, _historyBelow;
    private View? _toolsBelow;
    private readonly MapChartView _chart;
    private bool _asChart;
    private readonly Button _send, _more, _down, _up, _set, _add, _scale, _all;
    private readonly ImageButton _undo, _redo;
    private readonly Switch _ab, _range;
    private readonly EditText _input;
    private readonly MapGridView _grid;
    private bool _syncing, _busy, _axesAsked, _shown, _othersUnsent;
    private string _axesText = string.Empty;

    public TuningPage(Activity activity, CarApp app)
    {
        _activity = activity;
        _app = app;
        _maps = app.Maps;
        _cursor = app.Cursor;
        var c = activity;
        var root = Ui.Column(c);
        root.SetBackgroundColor(Ui.Pane);

        // The controls are made first, then placed for the screen's width (Arrange).
        _picker = new Picker(activity, "Live map", _ => { }, () => MapChooser.Show(activity, _maps, Open));
        _picker.Button.ContentDescription = "Choose the live map";
        _state = Ui.Text(c, string.Empty, 14, Ui.Ink2);
        _state.SetSingleLine(true);
        _state.Ellipsize = global::Android.Text.TextUtils.TruncateAt.End;
        _ab = Ui.Toggle(c, "Live settings");
        _ab.CheckedChange += (_, e) => { if (!_syncing) Run(() => _maps.SetOnAsync(e.IsChecked)); };
        _more = Ui.Button(c, "More", ShowMore, Ui.ButtonKind.Quiet);
        _more.ContentDescription = "More actions for this map and the ECU";

        // With cells selected: what is selected (its cross ends the editing), then the edits.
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
        _down = Step(c, "−", "Lower the selected cells one step", -1);
        _up = Step(c, "+", "Raise the selected cells one step", 1);
        _input = Ui.NumberField(c, signed: true);
        _input.Hint = "Value";
        _input.EditorAction += (_, e) => { if (e.ActionId == ImeAction.Done) Typed(_maps.Set); };
        _set = Ui.Button(c, "Set", () => Typed(_maps.Set));
        _add = Ui.Button(c, "Add", () => Typed(_maps.Add));
        _scale = Ui.Button(c, "Scale %", () => Typed(_maps.Scale));
        _scale.ContentDescription = "Scale the selected cells by the typed percentage";
        _range = Ui.Toggle(c, "Range");
        _range.ContentDescription = "Range: the next tap selects from the first cell to the tapped one";
        _all = Ui.Button(c, "All", () => _grid!.SelectAll(), Ui.ButtonKind.Quiet);
        _all.ContentDescription = "Select every cell";

        // In both: Undo, Redo, Send.
        _undo = HistoryButton(c, Resource.Drawable.ic_undo, "Undo", () => { _maps.Undo(); Refresh(); });
        _redo = HistoryButton(c, Resource.Drawable.ic_redo, "Redo", () => { _maps.Redo(); Refresh(); });
        _send = Ui.Button(c, "Send to the car", () =>
        {
            if (_maps.AutoSend) { _maps.AutoSend = false; Refresh(); }
            else Run(() => _maps.SendAsync());
        }, Ui.ButtonKind.Primary);
        _history = Ui.Row(c);
        _history.AddView(_undo, Ui.Sized(c, 52, 52, 6));
        _history.AddView(_redo, Ui.Sized(c, 52, 52, 10));
        _history.AddView(_send, Ui.Wrap(c));

        _bar = Arrange(c);
        root.AddView(_bar, Ui.Full(c));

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
            LeftMargin = Ui.Dp(c, Ui.Narrow(c) ? 4 : 8), RightMargin = Ui.Dp(c, Ui.Narrow(c) ? 4 : 16), TopMargin = Ui.Dp(c, 6),
        });

        // Narrow, the axes take a line of their own over the engine's position and the room left.
        var narrow = Ui.Narrow(c);
        var footer = narrow ? Ui.Column(c) : Ui.Row(c);
        var side = narrow ? 12 : 16;
        footer.SetPadding(Ui.Dp(c, side), Ui.Dp(c, 6), Ui.Dp(c, side), Ui.Dp(c, 8));
        _axes = Ui.Text(c, string.Empty, 13, Ui.Ink2);
        _axes.SetSingleLine(true);
        _axes.Ellipsize = global::Android.Text.TextUtils.TruncateAt.End;
        footer.AddView(_axes, narrow ? Ui.Full(c) : Ui.Wrap(c, 20));
        var position = narrow ? Ui.Row(c) : footer;
        // The engine's position in words, so it never rests on the orange mark alone.
        _live = Ui.Number(c, string.Empty, 13, Ui.Ink2);
        _live.Ellipsize = global::Android.Text.TextUtils.TruncateAt.End;
        position.AddView(_live, new LinearLayout.LayoutParams(0, ViewGroup.LayoutParams.WrapContent, 1) { MarginEnd = Ui.Dp(c, 12) });
        _memory = Ui.Number(c, string.Empty, 13, Ui.Ink2);
        position.AddView(_memory, Ui.Wrap(c));
        if (narrow) footer.AddView(position, Ui.Full(c, 4));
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
        _maps.AutoSend = false;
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
        ShowKnock();
        _grid.ShowCursor(state);
        _chart.ShowCursor(state);
        var text = (_cursor.Text ?? string.Empty).Replace('−', '-');
        if (_live.Text != text) _live.Text = text;
        _live.SetTextColor(_cursor.TextIsLive ? Ui.NowText : Ui.Ink2);
        _ui.PostDelayed(PlaceEngine, 66);
    }

    /// <summary>The knock marks on an ignition map; with them on, the footer says the selected cell's in words.</summary>
    private void ShowKnock()
    {
        var knock = _app.Settings.MarkKnock ? _cursor.KnockCells() : null;
        _grid.ShowKnock(knock);
        var text = knock is not null && !_asChart && _grid.Selection is { Rows: 1, Cols: 1 } cell && cell.Row0 < knock.GetLength(0) && cell.Col0 < knock.GetLength(1)
            ? knock[cell.Row0, cell.Col0].Describe() : _axesText;
        if (_axes.Text != text) _axes.Text = text;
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

            var mapLabel = entry is null ? "No live map"
                : _maps.HasMapSwitch ? $"{entry.Group} · {entry.Title} ({_maps.SlotScopeText(entry.Index)})"
                : $"{entry.Group} · {entry.Title}";
            _picker.Show([], -1, shown: mapLabel);
            _picker.Button.Enabled = !_busy && _maps.Entries.Count > 0;

            var on = ready && _maps.IsOn(entry!.Index);
            _state.Text = ready ? (_maps.AutoSend ? "Auto-send on · " : string.Empty) + _maps.StateText(entry!.Index) : string.Empty;
            _state.SetTextColor(on ? Ui.NowText : Ui.Ink2);
            _state.Visibility = ready ? ViewStates.Visible : ViewStates.Gone;
            _ab.Checked = on;
            _ab.Enabled = ready && !_busy && _maps.CanSwitch(entry!.Index);
            _ab.Visibility = ready ? ViewStates.Visible : ViewStates.Gone;
            _more.Visibility = ready ? ViewStates.Visible : ViewStates.Gone;
            _more.Enabled = !_busy;
            _send.Visibility = ready ? ViewStates.Visible : ViewStates.Gone;
            // Nothing differs from what the ECU reads: the button rests in its off look until a cell is changed.
            _send.Enabled = !_busy && ready && (_maps.AutoSend || _maps.HasUnsent(entry!.Index));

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
            _othersUnsent = waiting.Length > 0 && !_busy;

            var flash = ready ? _maps.FlashRaw : null;
            _grid.Show(ready ? values : null, flash, _maps.AxesRead);
            _chart.Show(_asChart && ready ? values : null, flash, _maps.AxesRead, _grid.Selection);
            if (ready)
            {
                var z = values!.Table.Z.Units;
                var cells = z.Length > 0 ? $"Cells: {z}" : "Cells";
                _axesText = _maps.AxesRead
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
        foreach (var part in _toolParts) part.Visibility = editing ? ViewStates.Visible : ViewStates.Gone;
        foreach (var part in _browseParts) part.Visibility = editing ? ViewStates.Gone : ViewStates.Visible;
        PlaceHistory(editing);
        // On a phone the note about other maps steps aside while cells are edited: the map needs its height.
        _unsentBanner.Visibility = _othersUnsent && (!editing || Ui.Wide(_activity)) ? ViewStates.Visible : ViewStates.Gone;
        var sendText = _maps.AutoSend ? "Auto-send on" : editing ? "Send" : "Send to the car";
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
        // Range mode without its switch on screen (narrow): the chip says what the next tap does.
        else if (_range.Checked && _range.Parent is null) text = "Range: tap the far corner";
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
        ShowKnock();
    }

    /// <summary>
    /// Places the controls for the screen's width. Wide (the head unit): one row, the map's controls or the edits, then
    /// Undo, Redo and Send. In between (a phone on its side, where height is short): the same row while browsing; once
    /// cells are selected the edits keep the row and Range, All, Undo, Redo and Send take a second one. Narrow (a phone
    /// held upright): the map and More, then its state and the Live settings switch, then Undo, Redo and Send; with
    /// cells selected, the selection and the steps, then the typed edits, then the selection's More (which holds Range
    /// and All there, so the line fits a 360 dp phone with large text) beside Undo, Redo and Send.
    /// </summary>
    private LinearLayout Arrange(Context c)
    {
        var bar = Ui.Column(c);
        var side = Ui.Narrow(c) ? 8 : 16;
        bar.SetPadding(Ui.Dp(c, side), Ui.Dp(c, 10), Ui.Dp(c, side), 0);
        LinearLayout Line(float topDp = 0)
        {
            var line = Ui.Row(c);
            bar.AddView(line, Ui.Full(c, topDp));
            return line;
        }
        LinearLayout Part(LinearLayout line, bool tools, float weight = 1)
        {
            var part = Ui.Row(c);
            line.AddView(part, weight > 0 ? new LinearLayout.LayoutParams(0, ViewGroup.LayoutParams.WrapContent, weight) : Ui.Wrap(c));
            (tools ? _toolParts : _browseParts).Add(part);
            return part;
        }
        var chipPlace = new LinearLayout.LayoutParams(0, Ui.Dp(c, 52), 1) { MarginEnd = Ui.Dp(c, 10) };

        if (Ui.Narrow(c))
        {
            var first = Line();
            var map = Part(first, tools: false);
            map.AddView(_picker.Button, new LinearLayout.LayoutParams(0, Ui.Dp(c, 52), 1) { MarginEnd = Ui.Dp(c, 6) });
            map.AddView(_more, Ui.Wrap(c));
            var selection = Part(first, tools: true);
            selection.AddView(_chip, chipPlace);
            selection.AddView(_down, Ui.Sized(c, 52, 52, 6));
            selection.AddView(_up, Ui.Sized(c, 52, 52));

            var second = Line(8);
            var state = Part(second, tools: false);
            state.AddView(_state, new LinearLayout.LayoutParams(0, ViewGroup.LayoutParams.WrapContent, 1) { MarginEnd = Ui.Dp(c, 10) });
            state.AddView(_ab, Ui.Wrap(c));
            var typed = Part(second, tools: true);
            typed.AddView(_input, new LinearLayout.LayoutParams(0, Ui.Dp(c, 52), 1) { MarginEnd = Ui.Dp(c, 6) });
            typed.AddView(_set, Ui.Wrap(c, 6));
            typed.AddView(_add, Ui.Wrap(c, 6));
            typed.AddView(_scale, Ui.Wrap(c));

            var third = Line(8);
            var range = Part(third, tools: true, weight: 0);
            // The selection's own More: Range, Select every cell, Interpolate, Smooth and Copy.
            var more = Ui.Button(c, "More", ShowMore, Ui.ButtonKind.Quiet);
            more.ContentDescription = "More actions for the selected cells";
            range.AddView(more, Ui.Wrap(c, 2));
            third.AddView(new View(c), new LinearLayout.LayoutParams(0, 1, 1));
            third.AddView(_history, Ui.Wrap(c));
            return bar;
        }

        var row = Line();
        var browse = Part(row, tools: false);
        if (Ui.Wide(c))
        {
            browse.AddView(_picker.Button, new LinearLayout.LayoutParams(0, Ui.Dp(c, 52), 1) { MarginEnd = Ui.Dp(c, 14) });
            browse.AddView(_state, Ui.Wrap(c, 14));
        }
        else
        {
            // In between, the state is a caption under the map, so the map's name keeps its room with large text.
            var named = Ui.Column(c);
            named.AddView(_picker.Button, new LinearLayout.LayoutParams(ViewGroup.LayoutParams.MatchParent, Ui.Dp(c, 52)));
            _state.SetTextSize(global::Android.Util.ComplexUnitType.Sp, 13);
            named.AddView(_state, Ui.Full(c, 2));
            browse.AddView(named, new LinearLayout.LayoutParams(0, ViewGroup.LayoutParams.WrapContent, 1) { MarginEnd = Ui.Dp(c, 12) });
        }
        browse.AddView(_ab, Ui.Wrap(c, 10));
        browse.AddView(_more, Ui.Wrap(c, 6));
        var tools = Part(row, tools: true);
        tools.AddView(_chip, chipPlace);
        tools.AddView(_down, Ui.Sized(c, 52, 52, 6));
        tools.AddView(_up, Ui.Sized(c, 52, 52, 12));
        tools.AddView(_input, Ui.Sized(c, 92, 52, 6));
        tools.AddView(_set, Ui.Wrap(c, 6));
        tools.AddView(_add, Ui.Wrap(c, 6));
        tools.AddView(_scale, Ui.Wrap(c, 12));
        if (Ui.Wide(c))
        {
            tools.AddView(_range, Ui.Wrap(c, 4));
            tools.AddView(_all, Ui.Wrap(c, 6));
            row.AddView(_history, Ui.Wrap(c));
            return bar;
        }
        // In between: the history sits at the row's end while browsing and moves under the edits (PlaceHistory).
        _historyInline = Ui.Row(c);
        row.AddView(_historyInline, Ui.Wrap(c));
        var below = Line(8);
        below.AddView(_range, Ui.Wrap(c, 4));
        below.AddView(_all, Ui.Wrap(c, 6));
        below.AddView(new View(c), new LinearLayout.LayoutParams(0, 1, 1));
        _historyBelow = Ui.Row(c);
        below.AddView(_historyBelow, Ui.Wrap(c));
        _toolsBelow = below;
        return bar;
    }

    /// <summary>In between widths: Undo, Redo and Send at the row's end while browsing, on the second row while editing.</summary>
    private void PlaceHistory(bool editing)
    {
        if (_historyInline is null || _historyBelow is null || _toolsBelow is null) return;
        var target = editing ? _historyBelow : _historyInline;
        _toolsBelow.Visibility = editing ? ViewStates.Visible : ViewStates.Gone;
        if (_history.Parent == target) return;
        (_history.Parent as ViewGroup)?.RemoveView(_history);
        target.AddView(_history, Ui.Wrap(_activity));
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
        if (_maps.CanAutoSend)
            actions.Add((_maps.AutoSend ? "Turn off auto-send" : "Auto-send this map after a 400 ms pause", () =>
            {
                _maps.AutoSend = !_maps.AutoSend;
                Refresh();
            }));
        if (selected)
        {
            actions.Add(("Interpolate the selected cells", () => Edit(_maps.Interpolate)));
            actions.Add(("Smooth the selected cells", () => Edit(_maps.Smooth)));
        }
        // Narrow, Range and All have no place on screen: they are here.
        if (_grid.Selection is not null && _range.Parent is null)
            actions.Add((_range.Checked ? "Stop selecting a range" : "Select a range: tap the far corner next", () => { _range.Checked = !_range.Checked; ShowSelection(); }));
        if (_grid.Selection is not null && _all.Parent is null)
            actions.Add(("Select every cell", () => _grid.SelectAll()));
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
        if (_cursor.OffersKnock)
        {
            actions.Add((_app.Settings.MarkKnock ? "Stop marking knock" : "Mark where the ECU took timing back for knock", () =>
            {
                _app.Settings.MarkKnock = !_app.Settings.MarkKnock;
                _app.SaveSettings();
                ShowKnock();
            }));
            if (_app.Settings.MarkKnock && !_cursor.Knock.IsEmpty)
                actions.Add(("Clear the knock marks", () => { _cursor.ClearKnock(); ShowKnock(); }));
        }
        if (_app.Settings.MarkVisited && _cursor.Visited is not null)
            actions.Add(("Clear the marks of where the engine has been", () => _cursor.ClearVisited()));
        actions.Add(("Put this map back to flashed, here only", () => { _maps.ResetToFlash(); Refresh(); }));
        if (_maps.StateOf(entry.Index) is Core.LiveTuning.OverlayState.On or Core.LiveTuning.OverlayState.Ready)
            actions.Add(("Free this map in the ECU", () => Run(() => _maps.FreeAsync())));
        actions.Add(("Switch everything sent on", () => Run(() => _maps.SetAllAsync(true))));
        actions.Add(("Switch everything sent off", () => Run(() => _maps.SetAllAsync(false))));
        if (_maps.OffersSlots)
            actions.Add(($"Switch slot (now Slot {_maps.ActiveSlot})…", ShowSlotPicker));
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

    private void ShowSlotPicker()
    {
        if (!_maps.CanSelectSlot)
        {
            new AlertDialog.Builder(_activity)
                .SetTitle("Switch slot")!
                .SetMessage(_maps.SlotHint)!
                .SetPositiveButton("Close", (IDialogInterfaceOnClickListener?)null)!
                .Show();
            return;
        }
        string[] labels = ["Slot 1", "Slot 2", "Slot 3"];
        new AlertDialog.Builder(_activity)
            .SetTitle($"Switch slot (now Slot {_maps.ActiveSlot})")!
            .SetItems(labels, (_, e) =>
            {
                var target = e.Which + 1;
                if (target != _maps.ActiveSlot) Run(() => _maps.SelectSlotAsync(target));
            })!
            .SetNegativeButton("Cancel", (IDialogInterfaceOnClickListener?)null)!
            .Show();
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
