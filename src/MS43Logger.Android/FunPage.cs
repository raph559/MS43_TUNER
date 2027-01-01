using Android.App;
using Android.Content;
using Android.Content.Res;
using Android.Text;
using Android.Views;
using Android.Views.InputMethods;
using Android.Widget;
using MS43Logger.Core.LiveTuning;
using MS43Logger.Mobile;

namespace MS43Logger.Android;

/// <summary>
/// The Fun tab for touch: the six features in a rail on the left with what their switch reads, the chosen one's settings
/// on the right as rows divided by hairlines. Edits change the live page only; Send (the screen's one primary button)
/// puts them in the ECU, every group checked first and the switch last; the Live settings switch flips between the sent
/// settings and the flashed ones. A setting's caption is its description's first line: tap the setting for the rest.
/// On a narrow screen (a phone held upright) the rail is a picker over the settings; below the head unit's width a
/// setting's name takes a line of its own over its value and steps.
/// </summary>
internal sealed class FunPage
{
    private readonly Activity _activity;
    private readonly FunController _fun;
    private readonly Dictionary<string, RailRow> _rail = new();
    private readonly TextView _title, _state, _note, _unavailable, _problem;
    private readonly View _problemBanner, _actions, _fieldsTop;
    private readonly Button _send, _undo, _redo;
    private readonly Switch _ab;
    private readonly LinearLayout _fields, _hardcut;
    private readonly Picker? _feature;
    private readonly bool _stacked;
    private readonly List<FieldRow> _rows = new();
    private readonly EditText[] _gears = new EditText[6];
    private readonly EditText _hysteresis;
    private readonly Picker _cutMode;
    private readonly CheckBox _limiterOn;
    private readonly TextView _limiterState, _gearbox;
    private readonly LinearLayout _slotRow, _ratios;
    private readonly Picker _ratioSet;
    private readonly Picker _slot;
    private readonly TextView _slotHint;
    private int _limiterSlot = 1;
    private IReadOnlyList<FieldEditor>? _builtFor;
    private string _key = FunFeatures.Pops;
    private int _cut;
    private bool _syncing;
    private bool _busy;

    public FunPage(Activity activity, FunController fun)
    {
        _activity = activity;
        _fun = fun;
        var c = activity;
        var narrow = Ui.Narrow(c);
        _stacked = !Ui.Wide(c);
        var root = narrow ? Ui.Column(c) : Ui.Row(c);
        root.SetGravity(GravityFlags.Top);
        root.SetBackgroundColor(Ui.Pane);

        if (narrow)
        {
            // The features as a picker on the Frame band, each with what its switch reads.
            var band = Ui.Row(c);
            band.SetBackgroundColor(Ui.Frame);
            band.SetPadding(Ui.Dp(c, 12), Ui.Dp(c, 8), Ui.Dp(c, 12), Ui.Dp(c, 8));
            _feature = new Picker(activity, "Fun feature", index => Select(FunFeatures.Order[index]));
            _feature.Button.ContentDescription = "Choose the Fun feature";
            band.AddView(_feature.Button, new LinearLayout.LayoutParams(0, Ui.Dp(c, 52), 1));
            root.AddView(band, Ui.Full(c));
            root.AddView(Ui.Rule(c));
        }
        else
        {
            var rail = Ui.Column(c);
            rail.SetBackgroundColor(Ui.Frame);
            rail.SetPadding(0, Ui.Dp(c, 8), 0, Ui.Dp(c, 8));
            foreach (var key in FunFeatures.Order)
            {
                var row = new RailRow(c, FunController.Titles[key], () => Select(key));
                rail.AddView(row.View, new LinearLayout.LayoutParams(ViewGroup.LayoutParams.MatchParent, Ui.Dp(c, 62)));
                _rail[key] = row;
            }
            var railScroll = new ScrollView(c) { FillViewport = true };
            railScroll.SetBackgroundColor(Ui.Frame);
            railScroll.AddView(rail);
            root.AddView(railScroll, new LinearLayout.LayoutParams(Ui.Dp(c, Ui.Wide(c) ? 264 : 212), ViewGroup.LayoutParams.MatchParent));
            root.AddView(Ui.Rule(c, vertical: true));
        }

        var detail = Ui.Column(c);
        var side = narrow ? 16 : 24;
        detail.SetPadding(Ui.Dp(c, side), Ui.Dp(c, 18), Ui.Dp(c, side), Ui.Dp(c, 28));

        // The slot the ECU runs holds for every feature, so its picker stands over all of them.
        _slot = new Picker(activity, "Slot", index => Run(() => _fun.SelectSlotAsync(index + 1)));
        _slot.Button.ContentDescription = "Choose the slot the ECU runs";
        _slotRow = Ui.Row(c);
        _slotRow.AddView(_slot.Button, Ui.Sized(c, 132, 52, 14));
        _slotHint = Ui.Text(c, string.Empty, 14, Ui.Ink2);
        _slotRow.AddView(_slotHint, new LinearLayout.LayoutParams(0, ViewGroup.LayoutParams.WrapContent, 1));
        var slotPlace = Ui.Full(c);
        slotPlace.BottomMargin = Ui.Dp(c, 14);
        detail.AddView(_slotRow, slotPlace);

        var heading = Ui.Row(c);
        _title = Ui.Text(c, string.Empty, 22, Ui.Ink1, bold: true);
        heading.AddView(_title, new LinearLayout.LayoutParams(0, ViewGroup.LayoutParams.WrapContent, 1));
        _state = Ui.Text(c, string.Empty, 14, Ui.Ink2);
        heading.AddView(_state, Ui.Wrap(c));
        detail.AddView(heading, Ui.Full(c));
        _note = Ui.Text(c, string.Empty, 14, Ui.Ink2);
        _note.SetLineSpacing(Ui.Dp(c, 3), 1);
        detail.AddView(_note, Ui.Full(c, 8));
        _unavailable = Ui.Text(c, string.Empty, 16, Ui.Ink2);
        _unavailable.SetLineSpacing(Ui.Dp(c, 4), 1);
        detail.AddView(_unavailable, Ui.Full(c, 12));

        var (banner, bannerText) = Ui.Banner(c, warning: true);
        _problemBanner = banner;
        _problem = bannerText;
        detail.AddView(banner, Ui.Full(c, 14));

        // Narrow, Send, Undo and Redo fill a line and the Live settings switch takes the next.
        var actions = narrow ? Ui.Column(c) : Ui.Row(c);
        var buttons = narrow ? Ui.Row(c) : actions;
        _send = Ui.Button(c, "Send to the car", () => Run(() => _fun.SendAsync(_key)), Ui.ButtonKind.Primary);
        buttons.AddView(_send, Ui.Wrap(c, 12));
        _undo = Ui.Button(c, "Undo", () => _fun.Undo());
        buttons.AddView(_undo, Ui.Wrap(c, 6));
        _redo = Ui.Button(c, "Redo", () => _fun.Redo());
        buttons.AddView(_redo, Ui.Wrap(c));
        if (narrow) actions.AddView(buttons, Ui.Full(c));
        else actions.AddView(new View(c), new LinearLayout.LayoutParams(0, 1, 1));
        _ab = new Switch(c) { Text = "Live settings" };
        _ab.SetTextColor(Ui.Ink1);
        _ab.SetTextSize(global::Android.Util.ComplexUnitType.Sp, 16);
        _ab.SwitchPadding = Ui.Dp(c, 12);
        _ab.SetMinHeight(Ui.Dp(c, 52));
        int[][] states = [[global::Android.Resource.Attribute.StateChecked], []];
        _ab.ThumbTintList = new ColorStateList(states, [Ui.Ink1, Ui.Ink3]);
        _ab.TrackTintList = new ColorStateList(states, [Ui.Ink2, Ui.Edge]);
        _ab.CheckedChange += (_, e) => { if (!_syncing) Run(() => _fun.SetOnAsync(_key, e.IsChecked)); };
        actions.AddView(_ab, narrow ? Ui.Wrap(c, 0, 8) : Ui.Wrap(c));
        _actions = actions;
        detail.AddView(actions, Ui.Full(c, 16));

        _fieldsTop = Ui.Rule(c);
        var ruleSlot = Ui.Column(c);
        ruleSlot.AddView(_fieldsTop);
        detail.AddView(ruleSlot, Ui.Full(c, 16));
        // The blip's ratios depend on the gearbox and the final drive: a whole set at once, over the fields that hold them.
        _ratios = Ui.Column(c);
        _ratios.AddView(Ui.Text(c, "Gear ratios", 16, Ui.Ink1), Ui.Full(c, 14));
        _ratioSet = new Picker(activity, "Gear ratios", index => { _fun.FillRatios(index); Refresh(); });
        _ratioSet.Button.ContentDescription = "Choose the gear ratios";
        _ratios.AddView(_ratioSet.Button, new LinearLayout.LayoutParams(ViewGroup.LayoutParams.MatchParent, Ui.Dp(c, 52)) { TopMargin = Ui.Dp(c, 8) });
        var ratioNote = Ui.Text(c, "Other wheels or another final drive change them. The Speed calibration on the Performance tab measures this car's own.", 13, Ui.Ink2);
        _ratios.AddView(ratioNote, Ui.Full(c, 6));
        var ratioEnd = Ui.Column(c);
        ratioEnd.AddView(Ui.Rule(c));
        _ratios.AddView(ratioEnd, Ui.Full(c, 14));
        detail.AddView(_ratios, Ui.Full(c));
        _fields = Ui.Column(c);
        detail.AddView(_fields, Ui.Full(c));

        _hardcut = Ui.Column(c);
        _gearbox = Ui.Text(c, string.Empty, 14, Ui.Ink2);
        _hardcut.AddView(_gearbox, Ui.Full(c));
        string[] ordinals = ["1st", "2nd", "3rd", "4th", "5th", "6th"];
        for (var i = 0; i < 6; i++) _gears[i] = Ui.NumberField(c, signed: false);
        _hysteresis = Ui.NumberField(c, signed: false);
        _cutMode = new Picker(activity, "Cut mode", index => { _cut = index; _cutMode!.Show(CutModes, _cut); });
        if (_stacked)
        {
            // One setting a line: the six gears in order, then hysteresis and the cut mode.
            for (var i = 0; i < 6; i++) _hardcut.AddView(Labelled(c, $"{ordinals[i]} gear", _gears[i], "rpm"), Ui.Full(c, 10));
            _hardcut.AddView(Labelled(c, "Hysteresis", _hysteresis, "rpm"), Ui.Full(c, 10));
            _hardcut.AddView(Labelled(c, "Cut mode", _cutMode.Button, string.Empty), Ui.Full(c, 10));
        }
        else
        {
            for (var r = 0; r < 3; r++)
            {
                var pair = Ui.Row(c);
                pair.AddView(Labelled(c, $"{ordinals[r]} gear", _gears[r], "rpm"), Ui.Weight(1));
                pair.AddView(Labelled(c, $"{ordinals[r + 3]} gear", _gears[r + 3], "rpm"), Ui.Weight(1));
                _hardcut.AddView(pair, Ui.Full(c, 10));
            }
            var last = Ui.Row(c);
            last.AddView(Labelled(c, "Hysteresis", _hysteresis, "rpm"), Ui.Weight(1));
            last.AddView(Labelled(c, "Cut mode", _cutMode.Button, string.Empty), Ui.Weight(1));
            _hardcut.AddView(last, Ui.Full(c, 10));
        }
        _limiterOn = new CheckBox(c) { Text = "Use the live limiter settings" };
        _limiterOn.SetTextColor(Ui.Ink1);
        _limiterOn.SetTextSize(global::Android.Util.ComplexUnitType.Sp, 16);
        _limiterOn.SetMinHeight(Ui.Dp(c, 52));
        _limiterOn.ButtonTintList = new ColorStateList(states, [Ui.Ink1, Ui.Edge]);
        _hardcut.AddView(_limiterOn, Ui.Full(c, 10));
        var hardcutActions = Ui.Row(c);
        hardcutActions.AddView(Ui.Button(c, "Send hardcut", SendLimiter, Ui.ButtonKind.Primary), Ui.Wrap(c, 16));
        _limiterState = Ui.Text(c, string.Empty, 14, Ui.Ink2);
        hardcutActions.AddView(_limiterState, new LinearLayout.LayoutParams(0, ViewGroup.LayoutParams.WrapContent, 1));
        _hardcut.AddView(hardcutActions, Ui.Full(c, 12));
        detail.AddView(_hardcut, Ui.Full(c, 18));

        var detailScroll = new ScrollView(c) { FillViewport = true };
        detailScroll.AddView(detail);
        root.AddView(detailScroll, Ui.Weight(1, horizontal: !narrow));
        View = root;
        Select(_key);
    }

    private static readonly string[] CutModes = ["Fuel cut", "Ignition cut"];

    public View View { get; }

    private void Select(string key)
    {
        _key = key;
        _builtFor = null;
        LoadLimiterFields();
        Refresh();
    }

    /// <summary>Follows the controller: the rail's switch texts, the chosen feature's state, its fields' readings.</summary>
    public void Refresh()
    {
        _syncing = true;
        try
        {
            var features = _fun.Features;
            foreach (var feature in features)
                if (_rail.TryGetValue(feature.Key, out var row))
                    row.Show(feature.IsAvailable ? feature.SwitchText : string.Empty, feature.Key == _key, feature.IsAvailable, _fun.IsOn(feature.Key));
            if (_feature is not null)
            {
                string Named(FunFeatureState feature) => feature.IsAvailable && feature.SwitchText.Length > 0 ? $"{feature.Title} · {feature.SwitchText}" : feature.Title;
                var order = FunFeatures.Order.Select(key => features.Single(f => f.Key == key)).ToArray();
                _feature.Show(order.Select(Named).ToArray(), FunFeatures.Order.ToList().IndexOf(_key));
            }

            var chosen = features.Single(f => f.Key == _key);
            var hardcut = _key == FunFeatures.Hardcut;
            var group = chosen.IsAvailable && !hardcut;
            _slotRow.Visibility = _fun.OffersSlots ? ViewStates.Visible : ViewStates.Gone;
            _slot.Show(["Slot 1", "Slot 2", "Slot 3"], _fun.ActiveSlot - 1);
            _slot.Button.Enabled = !_busy && _fun.CanSelectSlot;
            _slotHint.Text = _fun.SlotHint;
            _title.Text = _fun.HasMapSwitch ? $"{chosen.Title} · {_fun.SlotScopeOf(_key)}" : chosen.Title;
            var on = group && _fun.IsOn(_key);
            _state.Text = group ? _fun.StateText(_key) : string.Empty;
            _state.SetTextColor(on ? Ui.NowText : Ui.Ink2);
            _note.Text = chosen.IsAvailable ? _fun.NoteOf(_key) ?? string.Empty : string.Empty;
            _note.Visibility = _note.Text!.Length > 0 ? ViewStates.Visible : ViewStates.Gone;
            _unavailable.Text = chosen.Unavailable is { } why ? Unavailable(why) : string.Empty;
            _unavailable.Visibility = chosen.IsAvailable ? ViewStates.Gone : ViewStates.Visible;

            _actions.Visibility = group ? ViewStates.Visible : ViewStates.Gone;
            _fieldsTop.Visibility = group ? ViewStates.Visible : ViewStates.Gone;
            _send.Enabled = !_busy;
            _undo.Enabled = !_busy;
            _redo.Enabled = !_busy;
            _ab.Checked = on;
            _ab.Enabled = !_busy && _fun.CanSwitch(_key);
            _problem.Text = _fun.Problem ?? string.Empty;
            _problemBanner.Visibility = _fun.Problem is null || !chosen.IsAvailable ? ViewStates.Gone : ViewStates.Visible;

            var blip = group && _key == FunFeatures.Blip;
            _ratios.Visibility = blip ? ViewStates.Visible : ViewStates.Gone;
            if (blip) _ratioSet.Show(_fun.RatioSets.Select(set => set.Name).ToArray(), _fun.RatioSetIndex, other: "Other values");

            var fields = group ? _fun.FieldsOf(_key) : [];
            if (!ReferenceEquals(fields, _builtFor)) BuildFields(fields);
            foreach (var row in _rows) row.Refresh();

            _hardcut.Visibility = chosen.IsAvailable && hardcut ? ViewStates.Visible : ViewStates.Gone;
            _limiterState.Text = _fun.LimiterState;
            _gearbox.Text = _fun.LimiterIsAutomatic ? "Automatic gearbox limits" : "Manual gearbox limits";
            // The limiter fields are filled once the ECU's settings are known and again for another slot, never over what is being typed.
            if (_limiterSlot != _fun.ActiveSlot
                || _gears.All(gear => string.IsNullOrEmpty(gear.Text)) && _fun.LimiterGears.Any(gear => gear.Length > 0)) LoadLimiterFields();
        }
        finally
        {
            _syncing = false;
        }
    }

    /// <summary>The reason a feature is greyed, with what to do about it when the link is simply not up.</summary>
    private static string Unavailable(string why) => why == "Not connected."
        ? "Not connected. Connect to the car to see and change these settings."
        : why;

    private void BuildFields(IReadOnlyList<FieldEditor> fields)
    {
        _builtFor = fields;
        _fields.RemoveAllViews();
        _rows.Clear();
        foreach (var field in fields)
        {
            var row = new FieldRow(this, field);
            _rows.Add(row);
            _fields.AddView(row.View, Ui.Full(_activity));
            _fields.AddView(Ui.Rule(_activity));
        }
    }

    private void LoadLimiterFields()
    {
        _limiterSlot = _fun.ActiveSlot;
        for (var i = 0; i < 6; i++) _gears[i].Text = _fun.LimiterGears[i];
        _hysteresis.Text = _fun.LimiterHysteresis;
        _cut = _fun.LimiterMode;
        _cutMode.Show(CutModes, _cut);
        _limiterOn.Checked = _fun.LimiterEnabled;
    }

    private void SendLimiter()
    {
        for (var i = 0; i < 6; i++) _fun.LimiterGears[i] = _gears[i].Text ?? string.Empty;
        _fun.LimiterHysteresis = _hysteresis.Text ?? string.Empty;
        _fun.LimiterMode = _cut;
        _fun.LimiterEnabled = _limiterOn.Checked;
        Run(async () => { await _fun.SendLimiterAsync(); LoadLimiterFields(); });
    }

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

    private void Describe(FieldEditor field) =>
        new AlertDialog.Builder(_activity).SetTitle(field.Label)!.SetMessage(field.Description)!.SetPositiveButton("Close", (IDialogInterfaceOnClickListener?)null)!.Show();

    private static LinearLayout Labelled(Context c, string label, View view, string units)
    {
        var row = Ui.Row(c);
        row.AddView(Ui.Text(c, label, 16, Ui.Ink1), Ui.Sized(c, 104, -1));
        row.AddView(view, Ui.Sized(c, units.Length > 0 ? 120 : 190, 52, 8));
        if (units.Length > 0) row.AddView(Ui.Text(c, units, 13, Ui.Ink3), Ui.Wrap(c));
        return row;
    }

    /// <summary>
    /// One setting: a picker for a switch, else the value with − and + steps and a field to type one. Stacked (below the
    /// head unit's width) the name and caption take the full width and the controls the line under them.
    /// </summary>
    private sealed class FieldRow
    {
        private readonly FunPage _page;
        private readonly FieldEditor _field;
        private readonly TextView? _reading;
        private readonly TextView _message;
        private readonly Picker? _picker;
        private readonly EditText? _input;

        public FieldRow(FunPage page, FieldEditor field)
        {
            _page = page;
            _field = field;
            var c = page._activity;
            var column = Ui.Column(c);
            column.SetPadding(0, Ui.Dp(c, 10), 0, Ui.Dp(c, 10));
            var line = Ui.Row(c);

            var names = Ui.Column(c);
            names.Clickable = true;
            names.Focusable = true;
            names.Background = Ui.Pressable(c, global::Android.Graphics.Color.Transparent, 8);
            names.SetPadding(0, Ui.Dp(c, 6), Ui.Dp(c, 8), Ui.Dp(c, 6));
            names.AddView(Ui.Text(c, field.Label, 16, Ui.Ink1));
            var first = field.Description.Split('\n')[0].Trim();
            if (first.Length > 0)
            {
                var caption = Ui.Text(c, first, 13, Ui.Ink3);
                caption.SetSingleLine(true);
                caption.Ellipsize = TextUtils.TruncateAt.End;
                names.AddView(caption, Ui.Full(c, 3));
                names.Click += (_, _) => page.Describe(field);
            }
            var stacked = page._stacked;
            if (stacked)
            {
                column.AddView(names, Ui.Full(c));
                column.AddView(line, Ui.Full(c, 6));
            }
            else
            {
                line.AddView(names, new LinearLayout.LayoutParams(0, ViewGroup.LayoutParams.WrapContent, 1));
            }

            if (field.Choices is { } choices)
            {
                _picker = new Picker(c, field.Label, index =>
                {
                    _field.Choose(index);
                    _page.Refresh();
                });
                line.AddView(_picker.Button, stacked ? new LinearLayout.LayoutParams(0, Ui.Dp(c, 52), 1) : Ui.Sized(c, 300, 52));
            }
            else
            {
                // Stacked, the value and its unit take what the buttons leave, the value at the line's start.
                _reading = Ui.Number(c, string.Empty, 24, Ui.Ink1);
                _reading.Gravity = stacked ? GravityFlags.Start | GravityFlags.CenterVertical : GravityFlags.End;
                var units = Ui.Text(c, field.Units, 13, Ui.Ink3);
                units.SetPadding(Ui.Dp(c, 6), 0, 0, 0);
                units.SetSingleLine(true);
                if (stacked)
                {
                    // The value over its unit, so a long one ("72.000 °BTDC") keeps its digits on a phone.
                    var value = Ui.Column(c);
                    _reading.SetTextSize(global::Android.Util.ComplexUnitType.Sp, 20);
                    value.AddView(_reading, Ui.Full(c));
                    units.Ellipsize = TextUtils.TruncateAt.End;
                    units.SetPadding(0, 0, 0, 0);
                    value.AddView(units, Ui.Full(c, 1));
                    line.AddView(value, new LinearLayout.LayoutParams(0, ViewGroup.LayoutParams.WrapContent, 1) { MarginEnd = Ui.Dp(c, 6) });
                }
                else
                {
                    line.AddView(_reading, Ui.Sized(c, 84, -1));
                    line.AddView(units, Ui.Sized(c, 78, -1, 6));
                }
                var down = Ui.Button(c, "−", () => { _field.StepBy(-1); _page.Refresh(); });
                down.ContentDescription = $"Lower {field.Label} one step";
                down.SetTextSize(global::Android.Util.ComplexUnitType.Sp, 22);
                down.SetPadding(0, 0, 0, 0);
                line.AddView(down, Ui.Sized(c, 52, 52, 6));
                var up = Ui.Button(c, "+", () => { _field.StepBy(1); _page.Refresh(); });
                up.ContentDescription = $"Raise {field.Label} one step";
                up.SetTextSize(global::Android.Util.ComplexUnitType.Sp, 22);
                up.SetPadding(0, 0, 0, 0);
                line.AddView(up, Ui.Sized(c, 52, 52, stacked ? 8 : 14));
                _input = Ui.NumberField(c, signed: true);
                _input.Hint = "Value";
                _input.EditorAction += (_, e) => { if (e.ActionId == ImeAction.Done) Apply(); };
                // A narrower field stacked: a little less text size and padding, so "Value" still fits.
                if (stacked) Ui.Compact(c, _input);
                line.AddView(_input, Ui.Sized(c, stacked ? 68 : 92, 52, 6));
                line.AddView(Ui.Button(c, "Set", Apply), Ui.Wrap(c));
            }
            if (!stacked) column.AddView(line, Ui.Full(c));
            _message = Ui.Text(c, string.Empty, 13, Ui.Ink2);
            column.AddView(_message, Ui.Full(c, 4));
            View = column;
        }

        public View View { get; }

        private void Apply()
        {
            if (_input is null) return;
            if (_field.Apply(_input.Text ?? string.Empty)) _input.Text = string.Empty;
            _page.Refresh();
        }

        public void Refresh()
        {
            if (_reading is not null)
            {
                var display = _field.Current.Display.Replace('−', '-');
                if (_reading.Text != display) _reading.Text = display;
            }
            _message.Text = _field.Message ?? string.Empty;
            _message.Visibility = _field.Message is null ? ViewStates.Gone : ViewStates.Visible;
            if (_picker is null || _field.Choices is not { } choices) return;
            _picker.Show(choices.Select(choice => choice.Label).ToArray(), _field.ChoiceIndex, $"Other: {_field.Current.Display}");
        }
    }
}
