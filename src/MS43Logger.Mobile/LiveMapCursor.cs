using MS43Logger.Core;
using MS43Logger.Core.LiveTuning;
using MS43Logger.Core.Tuning;

namespace MS43Logger.Mobile;

/// <summary>What the grid draws for the engine's position: the fix, its fading trail, and whether it is an old one.</summary>
/// <param name="IsStale">The samples stopped, or the ECU is not reading the map now: the last position, drawn dim.</param>
public sealed record MapCursorState(CursorFix Fix, IReadOnlyList<TrailPoint> Trail, bool IsStale)
{
    /// <summary>An input is past the map's first or last breakpoint: the position is held at the edge.</summary>
    public bool IsOffMap => Fix.Inputs.Any(input => input.Clamped != 0);
}

/// <summary>
/// The engine's position on the Live tuning tab's map, as the PC app places it. With the overlay's watch (the tab asks
/// the ECU to record its reads of the map shown), the record gives the exact cell and its count says whether the ECU
/// is reading the map at all. Until the watch is acknowledged, a map whose axes are logged channels (engine speed,
/// load, …) is placed from the logger's sample through the firmware's input map. The map's breakpoints and their
/// counts come from the ECU (<see cref="LiveMapsController"/> reads them when a map is opened); no position is shown
/// before that. Which of two alternative maps the ECU has selected is not worked out here: that needs calibration
/// bytes this app does not read, so it is never guessed.
/// </summary>
public sealed class LiveMapCursor
{
    public static readonly TimeSpan StaleAfter = TimeSpan.FromSeconds(1);
    private const string NotReadSinceConnect = "Not read by the ECU since the connect";

    private readonly LiveMapsController _maps;
    private readonly AdxDefinition _definition;
    private readonly TimeProvider _time;
    private readonly DateTimeOffset _start;
    private readonly CursorTrail _trail = new(32, TimeSpan.FromSeconds(1.2));
    private readonly Dictionary<string, LiveInputMap?> _inputMaps = new(StringComparer.OrdinalIgnoreCase);
    private LiveTableBinding? _binding;
    private (CalibrationDocument? Page, int Index, bool Axes) _boundFor;
    private double[,]? _physical;
    private bool _valuesDirty = true;
    private LiveSample? _sample;
    private DateTimeOffset _sampleTime;
    private bool _pending;
    private bool _visible;
    private IWatchTarget? _sentTo;
    private uint? _sent;
    private int _sentSlot;
    private uint? _watchFor;
    private byte _watchCount;
    private DateTimeOffset _watchCountAt;
    private readonly Dictionary<int, bool[,]> _visited = new();
    private LiveTableBinding? _knockFor;
    private KnockCell[,]? _knockCells;
    private int _knockVersion;
    private DateTimeOffset _knockAt;

    public LiveMapCursor(LiveMapsController maps, AdxDefinition definition, TimeProvider? time = null)
    {
        _maps = maps ?? throw new ArgumentNullException(nameof(maps));
        _definition = definition ?? throw new ArgumentNullException(nameof(definition));
        _time = time ?? TimeProvider.System;
        _start = _time.GetUtcNow();
        maps.Changed += (_, _) => _valuesDirty = true;
    }

    /// <summary>The link's watch while connected; null otherwise.</summary>
    public Func<IWatchTarget?>? Watch { get; set; }

    /// <summary>The position as last placed; null when there is none to draw.</summary>
    public MapCursorState? State { get; private set; }

    /// <summary>
    /// "Live 2480 rpm · 112.4 mg/stk · map 27.5 °CRK", "Live exact cell · map 27.5 °CRK · in use", or why there is no
    /// position; null with nothing to say.
    /// </summary>
    public string? Text { get; private set; }

    /// <summary>The text follows the engine now (shown in the live colour); false for a reason or an old position.</summary>
    public bool TextIsLive { get; private set; }

    /// <summary>
    /// True while the Live tuning tab is in front. The ECU records its reads of the map only then: hiding the tab stops
    /// the watch.
    /// </summary>
    public bool IsVisible
    {
        get => _visible;
        set
        {
            _visible = value;
            if (value) _pending = _sample is not null;
            else Show(null, null, false);
            SyncWatch();
        }
    }

    /// <summary>
    /// The cells of the map shown that the engine has been on since the app started (every cell a placed position
    /// drew from, while it was live); null when it has been on none. Positions are only placed while the tab is in
    /// front, so this is what was seen there, not a record of the whole drive.
    /// </summary>
    public bool[,]? Visited => _maps.Selected is { } entry ? _visited.GetValueOrDefault(entry.Index) : null;

    /// <summary>Forgets the visited cells of every map.</summary>
    public void ClearVisited() => _visited.Clear();

    private void Visit(CursorFix fix, double[,] physical)
    {
        if (_maps.Selected is not { } entry) return;
        if (!_visited.TryGetValue(entry.Index, out var cells) || cells.GetLength(0) != physical.GetLength(0) || cells.GetLength(1) != physical.GetLength(1))
            _visited[entry.Index] = cells = new bool[physical.GetLength(0), physical.GetLength(1)];
        foreach (var cell in fix.Cells) cells[cell.Row, cell.Col] = true;
    }

    /// <summary>How often the knock marks follow a drive: they gather over minutes, so they need no more.</summary>
    public static readonly TimeSpan KnockInterval = TimeSpan.FromMilliseconds(250);

    /// <summary>Where the drive knocked. Every sample goes in, whatever screen is in front and whether the marks are on.</summary>
    public KnockRecord Knock { get; } = new();

    /// <summary>The map shown is an ignition map over engine speed and load: one the knock marks can be drawn on.</summary>
    public bool OffersKnock => KnockRecord.Fits(Bind());

    /// <summary>The knock marks on the map shown, the same array until they change; null for a map that takes none.</summary>
    public KnockCell[,]? KnockCells()
    {
        var binding = Bind();
        var now = _time.GetUtcNow();
        if (ReferenceEquals(binding, _knockFor) && (Knock.Version == _knockVersion || now - _knockAt < KnockInterval)) return _knockCells;
        (_knockFor, _knockVersion, _knockAt) = (binding, Knock.Version, now);
        return _knockCells = Knock.On(binding);
    }

    /// <summary>Forgets the knock seen so far, on every map; the marks go at once.</summary>
    public void ClearKnock()
    {
        Knock.Clear();
        _knockFor = null;
    }

    /// <summary>The data address of the map shown, as the watch takes it; null without one.</summary>
    public uint? WatchAddress => _maps.SelectedTable?.Z.Data.Address is long address and >= 0 and < 0x80000 ? (uint)address : null;

    /// <summary>The newest sample, on the UI thread.</summary>
    public void Push(LiveSample sample)
    {
        _sample = sample ?? throw new ArgumentNullException(nameof(sample));
        _sampleTime = _time.GetUtcNow();
        _pending = true;
    }

    /// <summary>The link dropped: no sample, no trail, no position.</summary>
    public void Clear()
    {
        _sample = null;
        _pending = false;
        _watchFor = null;
        _trail.Clear();
        Show(null, null, false);
    }

    /// <summary>Places the newest sample; the screen calls it on its own timer while the tab is in front.</summary>
    public MapCursorState? Tick()
    {
        SyncWatch();
        if (!_visible || Bind() is not { } binding || _physical is not { } physical || _sample is not { } sample || sample.Payload.IsEmpty)
            return Show(null, null, false);

        var now = _time.GetUtcNow();
        if (sample is { Watch: { } record, WatchedAddress: { } watched } && watched == WatchAddress)
            return TickWatched(binding, physical, sample, record, now);

        if (!binding.HasInput)
        {
            // While the watch asked for is not acknowledged yet, say nothing: the record is a poll or two away.
            var waiting = Watch?.Invoke() is { } target && WatchAddress is { } address && target.Watched != address;
            return Show(null, waiting ? null : binding.Reason, false);
        }

        var stale = now - _sampleTime > StaleAfter;
        if (!_pending)
        {
            if (stale && State is { IsStale: false } live) Show(live with { IsStale = true }, Format(live.Fix, binding.Table, stale: true), false);
            return State;
        }

        _pending = false;
        if (binding.CheckLogger(_definition) is { } problem) return Show(null, problem, false);
        CursorFix fix;
        try
        {
            fix = binding.Locate(_definition, sample.Payload.Span, physical);
        }
        catch (Exception error)
        {
            // This runs from a timer during a drive: a sample that cannot be placed must never take the app down.
            return Show(null, $"No live input: the last sample could not be read ({error.Message})", false);
        }

        var at = now - _start;
        _trail.Add(fix.Row?.Position ?? 0, fix.Col?.Position ?? 0, at);
        if (!stale) Visit(fix, physical);
        return Show(new MapCursorState(fix, _trail.Points(at), stale), Format(fix, binding.Table, stale), !stale);
    }

    /// <summary>
    /// The record's cell. While its count moves, the ECU is reading the map: "in use". When the count has not moved for
    /// <see cref="StaleAfter"/>, the last read's cell is kept, dim, with the time since; nothing before any read.
    /// </summary>
    private MapCursorState? TickWatched(LiveTableBinding binding, double[,] physical, LiveSample sample, WatchRecord record, DateTimeOffset now)
    {
        if (_watchFor != sample.WatchedAddress)
        {
            (_watchFor, _watchCount, _watchCountAt) = (sample.WatchedAddress, record.Count, now);
            _trail.Clear();
        }
        else if (record.Count != _watchCount)
        {
            (_watchCount, _watchCountAt) = (record.Count, now);
        }

        if (record.Kind == WatchKind.None)
        {
            _pending = false;
            return Show(null, NotReadSinceConnect, false);
        }

        CursorFix fix;
        try
        {
            fix = binding.LocateWatched(record, physical);
        }
        catch (Exception error)
        {
            return Show(null, $"No live input: the watch record could not be placed ({error.Message})", false);
        }

        var reading = now - _watchCountAt <= StaleAfter && now - _sampleTime <= StaleAfter;
        var at = now - _start;
        if (_pending && reading)
        {
            _trail.Add(fix.Row?.Position ?? 0, fix.Col?.Position ?? 0, at);
            Visit(fix, physical);
        }
        _pending = false;
        var text = reading
            ? Format(fix, binding.Table, stale: false) + " · in use"
            : $"Not read by the ECU now · last read {(int)Math.Round((now - _watchCountAt).TotalSeconds)} s ago";
        return Show(new MapCursorState(fix, reading ? _trail.Points(at) : [], !reading), text, reading);
    }

    private MapCursorState? Show(MapCursorState? state, string? text, bool live)
    {
        (State, Text, TextIsLive) = (state, text, live);
        return state;
    }

    /// <summary>The binding of the map shown, resolved again when the page, the map or its axes change.</summary>
    private LiveTableBinding? Bind()
    {
        if (_maps.Page is not { } page || _maps.Selected is not { } entry || _maps.SelectedTable is not { } table)
        {
            (_binding, _boundFor, _physical) = (null, default, null);
            return null;
        }

        var key = (page, entry.Index, _maps.AxesRead);
        if (_binding is null || !ReferenceEquals(key.page, _boundFor.Page) || key.Index != _boundFor.Index || key.AxesRead != _boundFor.Axes)
        {
            if (!ReferenceEquals(key.page, _boundFor.Page) || key.Index != _boundFor.Index)
            {
                _trail.Clear();
                State = null;
            }
            _boundFor = key;
            _binding = LiveTableBinding.Resolve(InputMap(page.Firmware.SoftwareId), page, table);
            _valuesDirty = true;
            _pending = _sample is not null;
        }

        if (_valuesDirty || _physical is null)
        {
            _physical = _maps.Values?.Physical;
            _valuesDirty = false;
        }
        return _binding;
    }

    private LiveInputMap? InputMap(string? firmware)
    {
        if (firmware is null) return null;
        if (!_inputMaps.TryGetValue(firmware, out var map)) _inputMaps[firmware] = map = LiveInputMap.LoadBundled(firmware);
        return map;
    }

    /// <summary>One watch, sent only when the link or the map changes: the map shown while the tab is in front, else none.</summary>
    private void SyncWatch()
    {
        if (Watch?.Invoke() is not { } target)
        {
            _sentTo = null;
            return;
        }

        var address = _visible ? WatchAddress : null;
        var slot = _maps.ActiveSlot;
        if (ReferenceEquals(target, _sentTo) && address == _sent && slot == _sentSlot) return;
        target.SetWatch(address);
        (_sentTo, _sent, _sentSlot) = (target, address, slot);
    }

    /// <summary>"Live 2480 rpm · 112.4 mg/stk · map 27.5 °CRK"; "exact cell" for a watched read, which has no logged inputs.</summary>
    private static string Format(CursorFix fix, XdfTable table, bool stale)
    {
        static string WithUnits(string text, string units) => units.Length > 0 ? text + " " + units : text;
        var inputs = fix.Inputs.Select(input => WithUnits(ValueCodec.Format(input.Physical, input.Input, input.DecimalPlaces, null, 16), input.Units)).ToList();
        var z = table.Z;
        var value = ValueCodec.Format(fix.Value, 0, z.DecimalPlaces, z.OutputType == 2 ? 2 : null, z.Data.ElementBits);
        var text = "Live " + (inputs.Count > 0 ? string.Join(" · ", inputs) : "exact cell") + " · map " + (fix.Approximate ? "about " : string.Empty) + WithUnits(value, z.Units);
        return text + (stale ? " (stale)" : fix.Inputs.Any(input => input.Clamped != 0) ? " (off the map)" : string.Empty);
    }
}
