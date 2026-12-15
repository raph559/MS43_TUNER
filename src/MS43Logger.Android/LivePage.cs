using System.Globalization;
using Android.App;
using Android.Content;
using Android.Graphics;
using Android.Views;
using Android.Views.Animations;
using Android.Widget;
using MS43Logger.Core;
using MS43Logger.Mobile;

namespace MS43Logger.Android;

/// <summary>
/// The Live tab, in the arrangement the driver chose (<see cref="LiveLayout"/>): one large dial with two small ones, a
/// grid of four, six or eight dials, or rows only; a reading beside the gear slots; a list of rows that scrolls. Every
/// place is a widget: in edit mode it is outlined, a tap on it changes its reading, its scale or its warning limits,
/// and holding it lifts it to be dropped on another place, which swaps the two (holding one out of edit mode starts
/// edit mode). Rows are added at the end of the list and removed from their own menu. All of it is saved at once.
/// Orange marks what moves
/// with the engine and nothing else: the numerals stay Ink1. Without a link every value reads n/a and nothing is
/// orange; when the link drops the last values stay, in Ink3. The page redraws on the screen's timer, never per sample.
/// </summary>
internal sealed class LivePage
{
    private readonly Activity _activity;
    private readonly IReadOnlyList<LiveChannel> _channels;
    private readonly LiveLayout _layout;
    private readonly Action _save;
    private readonly Dictionary<string, Place> _places = new();
    private readonly TextView[] _gears = new TextView[5];
    private readonly View[] _gearBars = new View[5];
    private readonly Dictionary<string, double> _values = new(StringComparer.OrdinalIgnoreCase);
    private readonly FrameLayout _host;
    private readonly LiveWatch _watch;
    private readonly Func<bool> _showPeaks;
    private readonly List<View> _addButtons = new();
    private LiveSample? _last;
    private long _shown = -1;
    private bool _shownLive;
    private int _gear = -1;
    private double? _revLimit;

    public LivePage(Activity activity, IReadOnlyList<LiveChannel> channels, LiveLayout layout, Action save, LiveWatch watch, Func<bool> showPeaks)
    {
        _watch = watch;
        _showPeaks = showPeaks;
        _activity = activity;
        _channels = channels;
        _layout = layout;
        _save = save;
        _host = new FrameLayout(activity);
        _host.SetBackgroundColor(Ui.Pane);
        View = _host;
        Build();
    }

    /// <summary>
    /// Lays the screen out for the chosen arrangement. With dials: the dials on the left (one large and two small, or a
    /// grid of 4, 6 or 8) over the gear slots and one more reading, then the rows. Without: two columns of rows. On a
    /// narrow screen (a phone held upright) the same parts stack in one scrolling column: the dials across the full
    /// width, the gear slots, then the rows; a grid is two dials across.
    /// </summary>
    private void Build()
    {
        var c = _activity;
        var template = _layout.Template;
        _places.Clear();
        _host.RemoveAllViews();
        var root = Ui.Row(c);

        LinearLayout Strip()
        {
            // The gear indicator: the gear the ECU calculates, lit with a bar under it; plain digits, so it does not
            // read as buttons. None is lit with the engine stopped, in neutral or with the clutch down.
            var under = Ui.Row(c);
            under.SetPadding(Ui.Dp(c, 6), 0, 0, 0);
            under.AddView(Ui.Text(c, "Gear", 13, Ui.Ink3), Ui.Wrap(c, 10));
            for (var i = 0; i < _gears.Length; i++)
            {
                var cell = Ui.Column(c);
                cell.SetGravity(GravityFlags.CenterHorizontal);
                var digit = Ui.Number(c, (i + 1).ToString(CultureInfo.InvariantCulture), 20, Ui.Ink3);
                digit.Gravity = GravityFlags.Center;
                cell.AddView(digit, new LinearLayout.LayoutParams(ViewGroup.LayoutParams.MatchParent, Ui.Dp(c, 30)));
                var bar = new View(c);
                cell.AddView(bar, new LinearLayout.LayoutParams(Ui.Dp(c, 18), Ui.Dp(c, 3)));
                cell.ContentDescription = $"Gear {i + 1}";
                under.AddView(cell, Ui.Sized(c, 30, 40, 4));
                _gears[i] = digit;
                _gearBars[i] = bar;
            }
            under.AddView(Add(LiveLayout.Strip, new StripPlace(c)), new LinearLayout.LayoutParams(0, Ui.Dp(c, 56), 1));
            return under;
        }

        // The rows at a size for a finger, in a list that scrolls (narrow, the page scrolls instead); in edit mode the
        // last one is followed by "Add a reading".
        View Table(int first, int count, bool withAdd, bool scrolls = true)
        {
            var table = Ui.Column(c);
            table.SetPadding(Ui.Dp(c, 8), Ui.Dp(c, 2), Ui.Dp(c, 6), Ui.Dp(c, 2));
            for (var i = first; i < first + count; i++)
            {
                if (i > first) table.AddView(Ui.Rule(c));
                table.AddView(Add(LiveLayout.Row(i), new RowPlace(c)), new LinearLayout.LayoutParams(ViewGroup.LayoutParams.MatchParent, Ui.Dp(c, 46)));
            }
            if (withAdd)
            {
                var add = Ui.Button(c, "Add a reading", AddRow, Ui.ButtonKind.Quiet);
                add.ContentDescription = "Add a reading at the end of the list";
                table.AddView(add, Ui.Full(c, 6));
                _addButtons.Add(add);
            }
            if (!scrolls) return table;
            var scroll = new ScrollView(c) { FillViewport = true, VerticalScrollBarEnabled = true };
            scroll.AddView(table);
            return scroll;
        }

        _addButtons.Clear();
        var rows = _layout.RowCount;
        if (Ui.Narrow(c))
        {
            BuildNarrow(Strip, Table, rows);
            return;
        }
        if (_layout.Dials == 0)
        {
            // List only: two columns of rows; the gears sit under the first.
            var half = (rows + 1) / 2;
            var left = Ui.Column(c);
            left.AddView(Table(1, half, withAdd: false), Ui.Weight(1, horizontal: false));
            left.AddView(Ui.Rule(c));
            var strip = Strip();
            strip.SetPadding(Ui.Dp(c, 14), Ui.Dp(c, 4), Ui.Dp(c, 6), Ui.Dp(c, 8));
            left.AddView(strip, Ui.Full(c));
            root.AddView(left, Ui.Weight(1));
            root.AddView(Ui.Rule(c, vertical: true));
            root.AddView(Table(half + 1, rows - half, withAdd: true), Ui.Weight(1));
        }
        else
        {
            var dials = Ui.Column(c);
            dials.SetPadding(Ui.Dp(c, 10), Ui.Dp(c, 6), Ui.Dp(c, 10), Ui.Dp(c, 12));
            if (_layout.IsCustom && _layout.Pack() is { } spots)
            {
                // The driver's own sizes: every dial on its square of the board.
                var board = new DialBoard(c);
                foreach (var spot in spots)
                    board.Add(Add(spot.Slot, new DialPlace(c, large: spot.Span >= 3)), spot);
                dials.AddView(board, Ui.Weight(1, horizontal: false));
            }
            else if (template.Key == "big")
            {
                // One focal point: the large dial; two small dials beside it.
                var top = Ui.Row(c);
                top.AddView(Add(LiveLayout.Dial(1), new DialPlace(c, large: true)), Ui.Weight(428));
                var small = Ui.Column(c);
                small.AddView(Add(LiveLayout.Dial(2), new DialPlace(c, large: false)), Ui.Weight(1, horizontal: false));
                small.AddView(Add(LiveLayout.Dial(3), new DialPlace(c, large: false)), Ui.Weight(1, horizontal: false));
                top.AddView(small, Ui.Weight(204));
                dials.AddView(top, Ui.Weight(1, horizontal: false));
            }
            else
            {
                // A grid, two rows high. Four dials are large enough for the full scale; six and eight take the small one.
                var across = template.Dials / 2;
                for (var r = 0; r < 2; r++)
                {
                    var line = Ui.Row(c);
                    for (var i = 0; i < across; i++)
                        line.AddView(Add(LiveLayout.Dial(r * across + i + 1), new DialPlace(c, large: template.Dials == 4)), Ui.Weight(1));
                    dials.AddView(line, Ui.Weight(1, horizontal: false));
                }
            }
            dials.AddView(Strip(), Ui.Full(c, 4));
            if (rows == 0)
            {
                root.AddView(dials, Ui.Weight(1));
            }
            else
            {
                // The dials' share of the head unit's 1024 dp, kept as a share on any width (a phone on its side).
                var width = _layout.IsCustom ? 652 : template.Dials switch { 3 => 652, 4 => 560, _ => 620 };
                root.AddView(dials, Ui.Weight(width));
                root.AddView(Ui.Rule(c, vertical: true));
                root.AddView(Table(1, rows, withAdd: true), Ui.Weight(1024 - width));
            }
        }

        _host.AddView(root, new FrameLayout.LayoutParams(ViewGroup.LayoutParams.MatchParent, ViewGroup.LayoutParams.MatchParent));
        Finish();
    }

    /// <summary>
    /// The narrow layout: one column that scrolls, the dials first at a height set by the width (the board keeps its
    /// 6 × 4 shape, a grid is two across), then the gear slots, then every row.
    /// </summary>
    private void BuildNarrow(Func<LinearLayout> strip, Func<int, int, bool, bool, View> table, int rows)
    {
        var c = _activity;
        var template = _layout.Template;
        var column = Ui.Column(c);
        var pad = Ui.Dp(c, 8);
        var across = Ui.WindowWidth(c) - 2 * pad;
        if (_layout.Dials > 0)
        {
            View dials;
            int height;
            if (_layout.IsCustom && _layout.Pack() is { } spots)
            {
                var board = new DialBoard(c);
                foreach (var spot in spots) board.Add(Add(spot.Slot, new DialPlace(c, large: spot.Span >= 3)), spot);
                dials = board;
                height = across * LiveLayout.BoardRows / LiveLayout.BoardCols;
            }
            else if (template.Key == "big")
            {
                var top = Ui.Row(c);
                top.AddView(Add(LiveLayout.Dial(1), new DialPlace(c, large: true)), Ui.Weight(428));
                var small = Ui.Column(c);
                small.AddView(Add(LiveLayout.Dial(2), new DialPlace(c, large: false)), Ui.Weight(1, horizontal: false));
                small.AddView(Add(LiveLayout.Dial(3), new DialPlace(c, large: false)), Ui.Weight(1, horizontal: false));
                top.AddView(small, Ui.Weight(204));
                dials = top;
                height = across * 428 / 632;
            }
            else
            {
                // Two across: four dials keep the full scale, six and eight the small one, as on the wide grid.
                var grid = Ui.Column(c);
                var lines = (template.Dials + 1) / 2;
                for (var r = 0; r < lines; r++)
                {
                    var line = Ui.Row(c);
                    for (var i = 0; i < 2 && r * 2 + i < template.Dials; i++)
                        line.AddView(Add(LiveLayout.Dial(r * 2 + i + 1), new DialPlace(c, large: template.Dials == 4)), Ui.Weight(1));
                    grid.AddView(line, Ui.Weight(1, horizontal: false));
                }
                dials = grid;
                height = lines * across * 9 / 20;
            }
            var place = new LinearLayout.LayoutParams(ViewGroup.LayoutParams.MatchParent, height);
            place.SetMargins(pad, pad, pad, 0);
            column.AddView(dials, place);
        }
        var gears = strip();
        gears.SetPadding(Ui.Dp(c, 14), Ui.Dp(c, 4), Ui.Dp(c, 8), Ui.Dp(c, 6));
        column.AddView(gears, Ui.Full(c, 4));
        if (rows > 0)
        {
            column.AddView(Ui.Rule(c));
            column.AddView(table(1, rows, true, false), Ui.Full(c));
        }
        var scroll = new ScrollView(c) { FillViewport = true, VerticalScrollBarEnabled = true };
        scroll.AddView(column);
        _host.AddView(scroll, new FrameLayout.LayoutParams(ViewGroup.LayoutParams.MatchParent, ViewGroup.LayoutParams.MatchParent));
        Finish();
    }

    /// <summary>The places are built: each takes its reading, the edit state and the last sample.</summary>
    private void Finish()
    {
        foreach (var slot in _layout.Slots) Configure(slot);
        _gear = -1;
        SetEditing(IsEditing);
        var (sample, live) = (_last, _shownLive);
        Clear();
        if (sample is not null) Refresh(sample, live);
    }

    /// <summary>Lists the dial arrangements; the chosen one is laid out and saved at once.</summary>
    public void ChooseArrangement()
    {
        Sheet.Show(_activity, "Dial arrangement", LiveLayout.Templates.Select(template => new SheetAction(template.Title, () =>
        {
            if (!_layout.SetTemplate(template.Key)) return;
            _save();
            Build();
        }, Current: template == _layout.Template)).ToArray(), "Your own sizes lets each dial be small, medium or large: set it from a dial's menu in Edit.");
    }

    public View View { get; }

    public bool IsEditing { get; private set; }

    /// <summary>Asks the screen for edit mode (a reading was held out of it), so the header says Done.</summary>
    public Action<bool>? EditRequested { get; set; }

    /// <summary>
    /// Edit mode: every place is outlined, and a tap on one offers another reading for it or warning limits for its
    /// channel. Out of edit mode a tap shows the reading's lowest and highest values, with the reset.
    /// </summary>
    public void SetEditing(bool editing)
    {
        IsEditing = editing;
        foreach (var (slot, place) in _places)
        {
            place.View.Background = Ui.Pressable(_activity, global::Android.Graphics.Color.Transparent, 8, editing ? Ui.Edge : null);
            place.View.Clickable = true;
            place.View.Focusable = true;
            place.View.ContentDescription = editing ? $"Change {Channel(slot).Title}, or hold to move it" : $"{Channel(slot).Title}: lowest and highest";
        }
        foreach (var add in _addButtons) add.Visibility = editing && _layout.RowCount < LiveLayout.MaxRows ? ViewStates.Visible : ViewStates.Gone;
    }

    /// <summary>Back to the default arrangement and places; saved at once.</summary>
    public void Reset()
    {
        _layout.Reset();
        _save();
        Build();
    }

    /// <summary>The rev limit from the car's own limiter (first gear), drawn as the band of an engine-speed dial.</summary>
    public void SetRevLimit(double? rpm)
    {
        if (_revLimit == rpm) return;
        _revLimit = rpm;
        foreach (var place in _places.Values.OfType<DialPlace>()) place.Dial.RedFrom = rpm;
    }

    /// <summary>Shows a sample. Not <paramref name="live"/> (the link dropped): the last values stay, in Ink3, no orange.</summary>
    public void Refresh(LiveSample? sample, bool live)
    {
        if (sample is null) { Clear(); return; }
        if (sample.Index == _shown && live == _shownLive) return;
        _last = sample;
        _shown = sample.Index;
        _shownLive = live;
        _values.Clear();
        foreach (var value in sample.Values)
            if (double.IsFinite(value.Value)) _values[value.Definition.Id] = value.Value;
        foreach (var slot in _places.Keys) Show(slot);
        // The gear is the whole part of GEAR: its fraction is the engine speed's high bits.
        ShowGear(_values.TryGetValue("GEAR", out var gear) ? (int)Math.Floor(gear) : 0, live);
    }

    /// <summary>No link: every value reads n/a, arcs and bars are empty, nothing is orange.</summary>
    public void Clear()
    {
        _shown = -1;
        _last = null;
        _values.Clear();
        foreach (var place in _places.Values) place.Show(null, false, LimitBreach.None, null);
        ShowGear(0, false);
    }

    /// <summary>The reading a place shows: the one it will have if the reading being dragged is dropped, while it hovers.</summary>
    private string IdOf(string slot) => _preview.TryGetValue(slot, out var id) ? id : _layout[slot];

    private readonly Dictionary<string, string> _preview = new();

    private void Show(string slot)
    {
        var id = IdOf(slot);
        double? value = _values.TryGetValue(id, out var found) ? found : null;
        var live = _shownLive && _shown >= 0;
        _places[slot].Show(value, live, live ? _watch.LevelOf(Channel(slot), value) : LimitBreach.None, _showPeaks() ? _watch.PeakOf(id)?.Max : null);
    }

    private View Add(string slot, Place place)
    {
        _places[slot] = place;
        var view = place.View;
        view.Click += (_, _) => { if (IsEditing) Edit(slot); else Details(slot); };
        view.LongClick += (_, e) =>
        {
            // A widget is held: edit mode starts, a short buzz, and the reading lifts as a card under the finger.
            if (!IsEditing) EditRequested?.Invoke(true);
            view.PerformHapticFeedback(FeedbackConstants.LongPress);
            const int Opaque = 512;                                        // View.DRAG_FLAG_OPAQUE: the card is not see-through
            view.StartDragAndDrop(ClipData.NewPlainText("slot", slot), new LiftShadow(view), new Java.Lang.String(slot), Opaque);
            e.Handled = true;
        };
        view.Drag += (_, e) =>
        {
            var drag = e.Event!;
            var from = (drag.LocalState as Java.Lang.String)?.ToString();
            e.Handled = from is not null;
            if (from is null || !_places.ContainsKey(from)) return;
            var source = _places[from].View;
            switch (drag.Action)
            {
                case DragAction.Started when from == slot:
                    // Where it came from: a dashed outline, the reading faded, the place a little smaller.
                    view.Background = Dashed();
                    Animate(view, 0.25f, 0.96f, 160);
                    break;
                case DragAction.Entered when from != slot:
                    // Hovering: both places show what a drop would give, the target lifts a little and is outlined.
                    _preview[from] = _layout[slot];
                    _preview[slot] = _layout[from];
                    Configure(from);
                    Configure(slot);
                    view.Background = Ui.Box(_activity, Ui.Fill, 8, Ui.Ink1);
                    Animate(view, 1f, 1.03f, 140);
                    Animate(source, 0.6f, 0.96f, 140);
                    break;
                case DragAction.Exited when from != slot:
                    _preview.Remove(from);
                    _preview.Remove(slot);
                    Configure(from);
                    Configure(slot);
                    view.Background = Ui.Pressable(_activity, Color.Transparent, 8, Ui.Edge);
                    Animate(view, 1f, 1f, 140);
                    Animate(source, 0.25f, 0.96f, 140);
                    break;
                case DragAction.Drop:
                    _preview.Clear();
                    if (from != slot && Move(from, slot))
                    {
                        // Settles: both places spring back to their size.
                        Settle(view);
                        Settle(source);
                    }
                    else
                    {
                        e.Handled = false;
                    }
                    break;
                case DragAction.Ended:
                    if (_preview.Count > 0)
                    {
                        var shown = _preview.Keys.ToArray();
                        _preview.Clear();
                        foreach (var place in shown) Configure(place);
                    }
                    if (view.Alpha < 1f || view.ScaleX != 1f) Animate(view, 1f, 1f, 180);
                    view.Background = Ui.Pressable(_activity, Color.Transparent, 8, IsEditing ? Ui.Edge : null);
                    break;
            }
        };
        return view;
    }

    private static void Animate(View view, float alpha, float scale, long milliseconds) =>
        view.Animate()!.Alpha(alpha).ScaleX(scale).ScaleY(scale).SetDuration(milliseconds).SetInterpolator(new DecelerateInterpolator())!.Start();

    private static void Settle(View view)
    {
        view.Alpha = 1f;
        view.ScaleX = view.ScaleY = 0.92f;
        view.Animate()!.ScaleX(1f).ScaleY(1f).SetDuration(260).SetInterpolator(new OvershootInterpolator(2.2f))!.Start();
    }

    private global::Android.Graphics.Drawables.GradientDrawable Dashed()
    {
        var box = new global::Android.Graphics.Drawables.GradientDrawable();
        box.SetColor(Color.Transparent);
        box.SetCornerRadius(Ui.Dp(_activity, 8));
        box.SetStroke(Ui.Dp(_activity, 2), Ui.Ink3, Ui.Dp(_activity, 8), Ui.Dp(_activity, 6));
        return box;
    }

    /// <summary>A reading dropped on another place: the two swap, and the swap is saved.</summary>
    private bool Move(string from, string to)
    {
        if (!_places.ContainsKey(from) || !_layout.Swap(from, to)) return false;
        _save();
        Configure(from);
        Configure(to);
        SetEditing(IsEditing);
        return true;
    }

    /// <summary>
    /// What follows the finger: the place as a card a little larger than it sits (the Fill surface, an Ink1 edge and
    /// a soft shadow under it), held where the finger took it.
    /// </summary>
    private sealed class LiftShadow(View view) : View.DragShadowBuilder(view)
    {
        private const float Grow = 1.06f;
        private readonly int _pad = (int)(view.Resources!.DisplayMetrics!.Density * 14);

        public override void OnProvideShadowMetrics(Point? outShadowSize, Point? outShadowTouchPoint)
        {
            if (outShadowSize is null || outShadowTouchPoint is null) return;
            var v = View!;
            outShadowSize.Set((int)(v.Width * Grow) + 2 * _pad, (int)(v.Height * Grow) + 2 * _pad);
            outShadowTouchPoint.Set(outShadowSize.X / 2, outShadowSize.Y / 2);
        }

        public override void OnDrawShadow(Canvas? canvas)
        {
            if (canvas is null) return;
            var v = View!;
            var d = v.Resources!.DisplayMetrics!.Density;
            float w = v.Width * Grow, h = v.Height * Grow;
            var card = new RectF(_pad, _pad, _pad + w, _pad + h);
            using var shadow = new Paint(PaintFlags.AntiAlias) { Color = Ui.Fill };
            shadow.SetShadowLayer(12 * d, 0, 4 * d, Color.Argb(150, 0, 0, 0));
            canvas.DrawRoundRect(card, 10 * d, 10 * d, shadow);
            using var edge = new Paint(PaintFlags.AntiAlias) { Color = Ui.Ink1, StrokeWidth = 2 * d };
            edge.SetStyle(Paint.Style.Stroke);
            canvas.Save();
            canvas.Translate(_pad, _pad);
            canvas.Scale(Grow, Grow);
            var background = v.Background;
            v.Background = null;
            v.Draw(canvas);
            v.Background = background;
            canvas.Restore();
            canvas.DrawRoundRect(card, 10 * d, 10 * d, edge);
        }
    }

    private void AddRow() =>
        ChannelChooser.Show(_activity, "Add a reading", _channels, null, channel =>
        {
            if (_layout.AddRow(channel.Id) is null) return;
            _save();
            Build();
        });

    /// <summary>The channel of a place, with the driver's own scale when he set one.</summary>
    private LiveChannel Channel(string slot) => _layout.Scaled(_channels.First(channel => channel.Id == IdOf(slot)));

    private void Configure(string slot)
    {
        var place = _places[slot];
        var channel = Channel(slot);
        place.Configure(channel, _watch.LimitOf(channel.Id));
        if (place is DialPlace dial) dial.Dial.RedFrom = _revLimit;
        Show(slot);
    }

    /// <summary>Edit mode's tap: another reading for this place, its scale, warning limits for its channel, or out of the list.</summary>
    private void Edit(string slot)
    {
        var channel = Channel(slot);
        var actions = new List<SheetAction> { new("Show another reading", () => Choose(slot), channel.Title) };
        if (slot != LiveLayout.Strip)
        {
            var unit = channel.Unit.Length > 0 ? " " + channel.Unit : string.Empty;
            actions.Add(new("Scale", () => Scale(channel),
                $"{LiveWatch.Format(channel.Scale.Min, channel)} to {LiveWatch.Format(channel.Scale.Max, channel)}{unit}" + (_layout.HasOwnScale(channel.Id) ? ", yours" : string.Empty)));
        }
        actions.Add(new("Warning limits", () => Limits(channel), _watch.LimitText(channel) ?? "none"));
        if (slot[0] == 'd')
        {
            actions.Add(new("Size", () => Resize(slot), _layout.IsCustom ? _layout.SizeOf(slot).ToString() : "set by the arrangement"));
            if (_layout.Dials < LiveLayout.MaxDials) actions.Add(new("Add another dial", AddDial));
            if (_layout.IsCustom && _layout.Dials > 1)
                actions.Add(new("Remove this dial", () => { if (_layout.RemoveDial(slot)) { _save(); Build(); } }, Danger: true));
        }
        if (slot[0] == 'r' && _layout.RowCount > 1)
            actions.Add(new("Remove this row", () => { if (_layout.RemoveRow(slot)) { _save(); Build(); } }, Danger: true));
        Sheet.Show(_activity, channel.Title, actions, "Hold a reading and drop it on another to swap them.");
    }

    /// <summary>
    /// A dial's size: Small, Medium or Large on the board. The first resize turns the arrangement into "Your own sizes",
    /// looking as it did; a size the board has no room for is refused, with what to do.
    /// </summary>
    private void Resize(string slot)
    {
        (DialSize Size, string Cells)[] sizes = [(DialSize.Small, "2 × 2"), (DialSize.Medium, "3 × 3"), (DialSize.Large, "4 × 4")];
        Sheet.Show(_activity, $"Size: {Channel(slot).Title}", sizes.Select(choice => new SheetAction(choice.Size.ToString(), () =>
        {
            var wasCustom = _layout.IsCustom;
            var problem = _layout.SetSize(slot, choice.Size);
            if (problem is not null) Toast.MakeText(_activity, problem, ToastLength.Long)!.Show();
            if (problem is null || !wasCustom)
            {
                _save();
                Build();
            }
        }, $"{choice.Cells} of the 6 × 4 board", Current: _layout.IsCustom && _layout.SizeOf(slot) == choice.Size)).ToArray(),
            "A size the board has no room for is refused: make another dial smaller first.");
    }

    private void AddDial() =>
        ChannelChooser.Show(_activity, "Add a dial", _channels, null, channel =>
        {
            var wasCustom = _layout.IsCustom;
            var added = _layout.AddDial(channel.Id) is not null;
            if (!added) Toast.MakeText(_activity, "No room on the board for another dial: make one smaller or remove one.", ToastLength.Long)!.Show();
            if (added || !wasCustom)
            {
                _save();
                Build();
            }
        });

    /// <summary>The ends of a reading's dial and bar, wherever it is shown; "Usual scale" gives the built-in one back.</summary>
    private void Scale(LiveChannel channel)
    {
        var c = _activity;
        var box = Ui.Column(c);
        box.SetPadding(Ui.Dp(c, 24), Ui.Dp(c, 12), Ui.Dp(c, 24), 0);
        var note = Ui.Text(c, "The dial and the bar run from the bottom to the top, on every place that shows this reading. The ticks fall on round steps between them.", 14, Ui.Ink2);
        note.SetLineSpacing(Ui.Dp(c, 3), 1);
        box.AddView(note);
        EditText Field(string label, double value)
        {
            var row = Ui.Row(c);
            row.AddView(Ui.Text(c, label, 16, Ui.Ink1), Ui.Sized(c, 130, -1));
            var field = Ui.NumberField(c, signed: true);
            field.Text = LiveWatch.Format(value, channel);
            row.AddView(field, Ui.Sized(c, 150, 52, 8));
            row.AddView(Ui.Text(c, channel.Unit, 13, Ui.Ink3), Ui.Wrap(c));
            box.AddView(row, Ui.Full(c, 12));
            return field;
        }
        var low = Field("Bottom", channel.Scale.Min);
        var high = Field("Top", channel.Scale.Max);
        void Redraw()
        {
            _save();
            foreach (var slot in _places.Keys.ToArray()) Configure(slot);
            SetEditing(IsEditing);
        }
        new AlertDialog.Builder(_activity)
            .SetTitle($"Scale: {channel.Title}")!
            .SetView(box)!
            .SetPositiveButton("Save", (_, _) =>
            {
                if (_layout.SetScale(channel.Id, low.Text, high.Text) is { } problem)
                {
                    Toast.MakeText(_activity, problem, ToastLength.Long)!.Show();
                    return;
                }
                Redraw();
            })!
            .SetNeutralButton("Usual scale", (_, _) => { if (_layout.ClearScale(channel.Id)) Redraw(); })!
            .SetNegativeButton("Cancel", (IDialogInterfaceOnClickListener?)null)!
            .Show();
    }

    private void Choose(string slot) =>
        ChannelChooser.Show(_activity, "Show here", _channels, _layout[slot], channel =>
        {
            if (!_layout.Set(slot, channel.Id)) return;
            _save();
            Configure(slot);
            SetEditing(IsEditing);
        });

    /// <summary>The limits of a channel: warn below, warn above; an empty box is no limit at that end.</summary>
    private void Limits(LiveChannel channel)
    {
        var c = _activity;
        var limit = _watch.LimitOf(channel.Id);
        var box = Ui.Column(c);
        box.SetPadding(Ui.Dp(c, 24), Ui.Dp(c, 12), Ui.Dp(c, 24), 0);
        var note = Ui.Text(c, "A value outside these is shown in red and named in a banner on every tab; it turns yellow shortly before. Leave a box empty for no limit at that end.", 14, Ui.Ink2);
        note.SetLineSpacing(Ui.Dp(c, 3), 1);
        box.AddView(note);
        EditText Field(string label, double? value)
        {
            var row = Ui.Row(c);
            row.AddView(Ui.Text(c, label, 16, Ui.Ink1), Ui.Sized(c, 130, -1));
            var field = Ui.NumberField(c, signed: true);
            field.Text = value is { } v ? LiveWatch.Format(v, channel) : string.Empty;
            row.AddView(field, Ui.Sized(c, 150, 52, 8));
            row.AddView(Ui.Text(c, channel.Unit, 13, Ui.Ink3), Ui.Wrap(c));
            box.AddView(row, Ui.Full(c, 12));
            return field;
        }
        var low = Field("Warn below", limit?.Low);
        var high = Field("Warn above", limit?.High);
        void Save(string? lowText, string? highText)
        {
            if (_watch.SetLimit(channel.Id, lowText, highText) is { } problem)
            {
                Toast.MakeText(_activity, problem, ToastLength.Long)!.Show();
                return;
            }
            foreach (var slot in _places.Keys.ToArray()) Configure(slot);
            SetEditing(IsEditing);
        }
        new AlertDialog.Builder(_activity)
            .SetTitle($"Warning limits: {channel.Title}")!
            .SetView(box)!
            .SetPositiveButton("Save", (_, _) => Save(low.Text, high.Text))!
            .SetNeutralButton("No warning", (_, _) => Save(null, null))!
            .SetNegativeButton("Cancel", (IDialogInterfaceOnClickListener?)null)!
            .Show();
    }

    /// <summary>A tap out of edit mode: what the reading has been since the peaks were reset, and the reset.</summary>
    private void Details(string slot)
    {
        var channel = Channel(slot);
        var unit = channel.Unit.Length > 0 ? " " + channel.Unit : string.Empty;
        var lines = new List<string>
        {
            _values.TryGetValue(channel.Id, out var now) && _shownLive ? $"Now {LiveWatch.Format(now, channel)}{unit}" : "No value now.",
        };
        if (_watch.PeakOf(channel.Id) is { } peak)
        {
            var since = _watch.Since is { } at ? $" since {at.ToString("HH:mm", CultureInfo.InvariantCulture)}" : string.Empty;
            lines.Add($"Highest {LiveWatch.Format(peak.Max, channel)}{unit}, lowest {LiveWatch.Format(peak.Min, channel)}{unit}{since}");
        }
        lines.Add(_watch.LimitText(channel) is { } limits ? $"Warns {limits}." : "No warning limits. Edit, then tap this reading to set them.");
        new AlertDialog.Builder(_activity)
            .SetTitle(channel.Title)!
            .SetMessage(string.Join("\n", lines))!
            .SetPositiveButton("Close", (IDialogInterfaceOnClickListener?)null)!
            .SetNeutralButton("Reset all peaks", (_, _) => { _watch.ResetPeaks(); _shown = -1; })!
            .SetNegativeButton("Reset this peak", (_, _) => { _watch.ResetPeaks(channel.Id); _shown = -1; })!
            .Show();
    }

    private void ShowGear(int gear, bool live)
    {
        var key = gear * 2 + (live ? 1 : 0);
        if (key == _gear) return;
        _gear = key;
        for (var i = 0; i < _gears.Length; i++)
        {
            var on = i + 1 == gear;
            _gears[i].SetTextColor(on ? (live ? Ui.NowText : Ui.Ink2) : Ui.Ink3);
            _gears[i].Typeface = on ? Ui.DataBold : Ui.Data;
            _gears[i].SetTextSize(global::Android.Util.ComplexUnitType.Sp, on ? 26 : 20);
            _gearBars[i].Background = on ? Ui.Box(_activity, live ? Ui.Now : Ui.Ink3, 1.5f) : null;
        }
    }

    /// <summary>A place on the screen that can show any channel.</summary>
    private abstract class Place
    {
        public abstract View View { get; }
        public abstract void Configure(LiveChannel channel, ChannelLimit? limit);
        public abstract void Show(double? value, bool live, LimitBreach breach, double? peak);
    }

    private sealed class DialPlace : Place
    {
        private readonly FrameLayout _frame;

        public DialPlace(Context context, bool large)
        {
            Dial = new DialView(context, large);
            _frame = new FrameLayout(context);
            _frame.AddView(Dial, new FrameLayout.LayoutParams(ViewGroup.LayoutParams.MatchParent, ViewGroup.LayoutParams.MatchParent));
        }

        public DialView Dial { get; }
        public override View View => _frame;
        public override void Configure(LiveChannel channel, ChannelLimit? limit) => Dial.Configure(channel, limit);
        public override void Show(double? value, bool live, LimitBreach breach, double? peak) => Dial.Show(value, live, breach, peak);
    }

    /// <summary>The reading beside the gear slots: its name, then the number at the size of a context reading.</summary>
    private sealed class StripPlace : Place
    {
        private readonly LinearLayout _row;
        private readonly TextView _title, _unit;
        private readonly Number _number;

        public StripPlace(Context c)
        {
            _row = Ui.Row(c);
            _row.SetGravity(GravityFlags.CenterVertical | GravityFlags.End);
            _row.SetPadding(Ui.Dp(c, 8), 0, Ui.Dp(c, 8), 0);
            _title = Ui.Text(c, string.Empty, 14, Ui.Ink2);
            _title.SetSingleLine(true);
            _title.Ellipsize = global::Android.Text.TextUtils.TruncateAt.End;
            _title.Gravity = GravityFlags.End;
            _row.AddView(_title, new LinearLayout.LayoutParams(0, ViewGroup.LayoutParams.WrapContent, 1));
            _number = new Number(c, 38);
            _number.View.SetPadding(Ui.Dp(c, 12), 0, Ui.Dp(c, 6), 0);
            _row.AddView(_number.View, Ui.Wrap(c));
            _unit = Ui.Text(c, string.Empty, 13, Ui.Ink3);
            _row.AddView(_unit, Ui.Wrap(c));
        }

        public override View View => _row;

        public override void Configure(LiveChannel channel, ChannelLimit? limit)
        {
            _title.Text = channel.Title;
            _unit.Text = channel.Unit;
            _number.Decimals = channel.Scale.Decimals;
        }

        public override void Show(double? value, bool live, LimitBreach breach, double? peak) => _number.Show(value, live, breach);
    }

    /// <summary>A table row: name, bar, number, unit.</summary>
    private sealed class RowPlace : Place
    {
        private readonly LinearLayout _row;
        private readonly TextView _title, _unit;
        private readonly BarView _bar;
        private readonly Number _number;

        public RowPlace(Context c)
        {
            _row = Ui.Row(c);
            _row.SetPadding(Ui.Dp(c, 10), 0, Ui.Dp(c, 6), 0);
            _title = Ui.Text(c, string.Empty, 15, Ui.Ink2);
            _title.SetSingleLine(true);
            _title.Ellipsize = global::Android.Text.TextUtils.TruncateAt.End;
            _row.AddView(_title, new LinearLayout.LayoutParams(0, ViewGroup.LayoutParams.WrapContent, 1));
            _bar = new BarView(c);
            _row.AddView(_bar, Ui.Sized(c, 60, 20, 8));
            _number = new Number(c, 26);
            _number.View.Gravity = GravityFlags.End;
            _row.AddView(_number.View, Ui.Sized(c, 70, -1));
            _unit = Ui.Text(c, string.Empty, 13, Ui.Ink3);
            _unit.SetSingleLine(true);
            _unit.SetPadding(Ui.Dp(c, 8), 0, 0, 0);
            // Narrow, the unit takes what it needs (large system text widens "mg/stk") and the name gives way.
            if (Ui.Narrow(c)) { _unit.SetMinWidth(Ui.Dp(c, 50)); _row.AddView(_unit, Ui.Wrap(c)); }
            else _row.AddView(_unit, Ui.Sized(c, 50, -1));
        }

        public override View View => _row;

        public override void Configure(LiveChannel channel, ChannelLimit? limit)
        {
            _title.Text = channel.Title;
            _unit.Text = channel.Unit;
            _bar.Configure(channel.Scale);
            _number.Decimals = channel.Scale.Decimals;
        }

        public override void Show(double? value, bool live, LimitBreach breach, double? peak)
        {
            _bar.Show(value, live, breach);
            _number.Show(value, live, breach);
        }
    }

    /// <summary>
    /// A number in the data face and Ink1, or "n/a" in the UI face and Ink3, set smaller so an idle screen is quiet. Outside
    /// its limits it is Warn and bold, approaching one it is Caution; the banner under the header says which limit in words.
    /// </summary>
    private sealed class Number(Context context, float sp)
    {
        private string? _text = "?";
        private bool _live;
        private LimitBreach _breach;

        public TextView View { get; } = Ui.Number(context, string.Empty, sp, Ui.Ink1);

        public int Decimals { get; set; }

        public void Show(double? value, bool live, LimitBreach breach = LimitBreach.None)
        {
            var text = value?.ToString("F" + Decimals, CultureInfo.InvariantCulture);
            if (text is not null && text.StartsWith('-') && text.Trim('-', '0', '.').Length == 0) text = text[1..];
            if (text == _text && live == _live && breach == _breach) return;
            _text = text;
            _live = live;
            _breach = breach;
            View.Text = text ?? "n/a";
            View.Typeface = text is null ? Ui.UiFace : breach.IsOver() && live ? Ui.DataBold : Ui.Data;
            View.SetTextSize(global::Android.Util.ComplexUnitType.Sp, text is null ? Math.Min(sp, 16) : sp);
            View.SetTextColor(text is null || !live ? Ui.Ink3 : Ui.LevelColor(breach, Ui.Ink1));
        }
    }
}