using System.Globalization;
using MS43Logger.Core.LiveTuning;
using MS43Logger.Core.Tuning;

namespace MS43Logger.Mobile;

/// <summary>A live map in the list: its catalogue index, the XDF table's name, and its group ("Timing", "Fuel", "VANOS", …).</summary>
public sealed record LiveMapEntry(int Index, string Title, string Group, string Description, int Rows, int Cols)
{
    /// <summary>The XDF's categories of the map ("Ignition", "Warm Up", "Vanos"), the first being where it is browsed; never empty.</summary>
    public IReadOnlyList<string> Categories { get; init; } = [Group];

    public string Category => Categories[0];
}

/// <summary>
/// The head unit's Live tuning tab: the overlay's live maps, the selected one as a grid to edit, Send, the per-map
/// switch, Free, all on, all off and Revert all. It works on the session, the page and the history the Fun tab uses
/// (<see cref="FunController"/>), as the PC's Live tuning and Fun tabs share theirs, so there is one editing session
/// with the ECU. The page comes from the ECU's flash; a map's axis breakpoints are read from the ECU (DS2 command 06)
/// the first time it is opened, and until they are, the grid is headed by row and column numbers, never by made-up
/// values. Auto-send is opt-in per map. The V10 overlay sets no limit on how far a cell may move from its
/// flashed value, in either direction (the ±8 steps and the richer-only rule were protocol 2's): what a cell can hold
/// is the only bound, and the XDF's range is said, not enforced.
/// </summary>
public sealed class LiveMapsController
{
    private readonly FunController _owner;
    private readonly Dictionary<int, (OverlayMap Map, XdfTable Table)> _maps = new();
    private readonly HashSet<int> _axesRead = new();
    private int _selected = -1;
    private LiveAutoSend? _autoSend;

    public LiveMapsController(FunController owner)
    {
        _owner = owner ?? throw new ArgumentNullException(nameof(owner));
        RebuildMaps();
        owner.PageRebuilt += (_, _) => RebuildMaps();
        owner.LineChanging += (_, _) => StopAutoSend();
        owner.Changed += (_, _) =>
        {
            if (_autoSend is not null && (!_autoSend.IsCurrent || WhyNotSend is not null)) StopAutoSend();
            Changed?.Invoke(this, EventArgs.Empty);
        };
    }

    private void RebuildMaps()
    {
        StopAutoSend();
        _axesRead.Clear();
        _maps.Clear();
        var entries = new List<LiveMapEntry>();
        foreach (var map in _owner.Maps.Where(map => map.ScalarGroup is null && !map.Reserved))
        {
            if (TableFor(_owner.Xdf, map) is not { } table) continue;
            _maps[map.Index] = (map, table);
            var categories = table.CategoryIds.Select(id => _owner.Xdf.Categories.GetValueOrDefault(id))
                .OfType<string>().Where(name => name != "Axis").Distinct().ToArray();
            entries.Add(new LiveMapEntry(map.Index, map.DisplayTitle(table.Title), map.Group, table.Description, table.Z.Data.Rows, table.Z.Data.Cols)
            {
                Categories = map.Group == "VE" || categories.Length == 0 ? [map.Group] : categories,
            });
        }
        Entries = entries.OrderBy(entry => GroupOrder(entry.Group)).ThenBy(entry => entry.Index).ToArray();
        if (!_maps.ContainsKey(_selected)) _selected = Entries.Count > 0 ? Entries[0].Index : -1;
    }

    /// <summary>The maps this app can edit: those of the overlay's catalogue the XDF defines.</summary>
    public IReadOnlyList<LiveMapEntry> Entries { get; private set; } = [];

    /// <summary>Raised with the Fun controller's: a status, a send, an edit.</summary>
    public event EventHandler? Changed;

    public string? ReadOnlyReason => _owner.ReadOnlyReason;

    public bool IsLive => _owner.IsLive;

    public string? Problem => _owner.Problem;

    public MapSwitchInfo? MapSwitch => _owner.MapSwitch;

    public bool HasMapSwitch => _owner.HasMapSwitch;

    public int ActiveSlot => _owner.ActiveSlot;

    public bool OffersSlots => _owner.OffersSlots;

    public bool CanSelectSlot => _owner.CanSelectSlot;

    public string SlotHint => _owner.SlotHint;

    public string SlotText => _owner.SlotText;

    public bool IsSwitched(int index) => MapSwitch is { } mapSwitch && index >= 0 && index < _owner.Maps.Count && mapSwitch.Slots.IsSwitched(_owner.Maps[index]);

    public string SlotScopeText(int index) => !HasMapSwitch ? string.Empty : IsSwitched(index) ? $"Slot {ActiveSlot}" : "Shared";

    public Task<bool> SelectSlotAsync(int slot)
    {
        StopAutoSend();
        return _owner.SelectSlotAsync(slot);
    }

    public bool CanAutoSend => AutoSend || (Selected is not null && WhyNotSend is null && !HasUnsent(_selected));

    public bool AutoSend
    {
        get => _autoSend is not null;
        set
        {
            if (value == AutoSend) return;
            if (value)
            {
                if (!CanAutoSend || _owner.Session is not { } session) return;
                _autoSend = new LiveAutoSend(session, _selected, error =>
                {
                    if (error is not null) StopAutoSend();
                    _owner.SyncPageIfSlotChanged();
                    _owner.Notify(error);
                });
            }
            else StopAutoSend();
            Changed?.Invoke(this, EventArgs.Empty);
        }
    }

    private void StopAutoSend()
    {
        _autoSend?.Stop();
        _autoSend = null;
    }

    public LiveMapEntry? Selected => Entries.FirstOrDefault(entry => entry.Index == _selected);

    /// <summary>The selected map's XDF table, for the engine's position on it.</summary>
    internal XdfTable? SelectedTable => _maps.TryGetValue(_selected, out var map) ? map.Table : null;

    /// <summary>The live page the maps are read from; null before the first connect.</summary>
    internal CalibrationDocument? Page => _owner.Page;

    /// <summary>Opens a map: its axes are read from the ECU when they have not been.</summary>
    public async Task SelectAsync(int index)
    {
        if (!_maps.ContainsKey(index)) return;
        if (_selected != index) StopAutoSend();
        _selected = index;
        _owner.Notify(null);
        await ReadAxesAsync(index);
    }

    /// <summary>The selected map as the page holds it; null without a page.</summary>
    public TableValues? Values => _owner.Page is { } page && _maps.TryGetValue(_selected, out var map) ? page.Reader.ReadTable(map.Table) : null;

    /// <summary>The selected map's raw cells as flashed, to mark the edited ones; null without a page.</summary>
    public long[,]? FlashRaw
    {
        get
        {
            if (_owner.Flash is not { } flash || !_maps.TryGetValue(_selected, out var map)) return null;
            var data = map.Table.Z.Data;
            var bytes = flash[map.Map.Index];
            var raw = new long[data.Rows, data.Cols];
            for (var i = 0; i < data.Count; i++)
                raw[i / data.Cols, i % data.Cols] = data.ElementBits == 16 ? bytes[2 * i] | bytes[2 * i + 1] << 8 : bytes[i];
            return raw;
        }
    }

    /// <summary>Whether the selected map's breakpoints were read from the ECU; when not, its headings are positions.</summary>
    public bool AxesRead => _axesRead.Contains(_selected);

    // ---- state ----

    public OverlayState? StateOf(int index) =>
        _owner.Status is { } status && index < status.Tables.Count ? status.Tables[index].State : null;

    public bool IsOn(int index) => StateOf(index) == OverlayState.On;

    public bool HasUnsent(int index)
    {
        if (_owner.Page is null || _owner.Flash is not { } flash || _owner.Session is not { } session || !_maps.TryGetValue(index, out var map)) return false;
        var against = session.SentCopy(index) is { } sent && session.Intent(index) != MapIntent.None ? sent : flash[index];
        return !PageCopy(map.Map).AsSpan().SequenceEqual(against);
    }

    /// <summary>"LIVE", "Sent, off" or "As flashed", with "unsent changes" when the page differs.</summary>
    public string StateText(int index) =>
        (StateOf(index) switch { null or OverlayState.Free => "As flashed", OverlayState.On => "LIVE", _ => "Sent, off" })
        + (HasUnsent(index) ? " · unsent changes" : string.Empty);

    /// <summary>The switch can act: the overlay found, the engine running, the map in the ECU.</summary>
    public bool CanSwitch(int index) => IsLive && _owner.Status is { Running: true } && StateOf(index) is OverlayState.Ready or OverlayState.On;

    /// <summary>Why the selected map cannot be sent now, or null when it can.</summary>
    public string? WhyNotSend => WhyNotSendOf(_selected);

    /// <summary>"320 of 896 bytes used · 576 free", or with the active slot on three-slot builds.</summary>
    public string MemoryText => _owner.Status is { } status
        ? (HasMapSwitch ? $"Slot {ActiveSlot} · " : string.Empty) + $"{status.Layout.Budget - status.FreeBytes} of {status.Layout.Budget} bytes used · {status.FreeBytes} free"
        : string.Empty;

    /// <summary>How many maps (not settings groups) the ECU holds now.</summary>
    public int LoadedCount => Entries.Count(entry => StateOf(entry.Index) is not (null or OverlayState.Free));

    /// <summary>
    /// The maps that are on, for the CSV's live_maps cell, as the PC writes them: the map's key, "=v" and the first
    /// 8 hex digits of its sent copy's SHA-256 ("=on" when the copy is not known here).
    /// </summary>
    public IReadOnlyList<string> CsvTags
    {
        get
        {
            var maps = Entries.Where(entry => IsOn(entry.Index)).Select(entry =>
                _maps[entry.Index].Map.Key + (_owner.Session?.SentCopy(entry.Index) is { } copy
                    ? "=v" + Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(copy))[..8].ToLowerInvariant()
                    : "=on"));
            return HasMapSwitch ? [$"slot={ActiveSlot}", .. maps] : maps.ToArray();
        }
    }

    // ---- edits, on the page only ----

    /// <summary>Moves every selected cell by whole raw steps, up meaning a higher value.</summary>
    public bool Step(CellRange range, int rawSteps) => Edit(table => TableEdits.Step(_owner.Page!, table, range, rawSteps), "Step");

    public bool Set(CellRange range, string text) =>
        Parse(text) is { } value ? Edit(table => TableEdits.Set(_owner.Page!, table, range, value), $"Set to {text}") : NotANumber(text);

    public bool Add(CellRange range, string text) =>
        Parse(text) is { } value ? Edit(table => TableEdits.Add(_owner.Page!, table, range, value), $"Add {text}") : NotANumber(text);

    public bool Scale(CellRange range, string text) =>
        Parse(text) is { } value ? Edit(table => TableEdits.Scale(_owner.Page!, table, range, value), $"Scale by {text} %") : NotANumber(text);

    public bool Interpolate(CellRange range) => Edit(table => TableEdits.Interpolate(_owner.Page!, table, range), "Interpolate");

    public bool Smooth(CellRange range) => Edit(table => TableEdits.Smooth(_owner.Page!, table, range), "Smooth");

    /// <summary>
    /// The selected cells as text, one line per row, tabs between cells, at full precision: what the PC app and
    /// spreadsheets copy and paste. Null without a page.
    /// </summary>
    public string? Copy(CellRange range) => Values is { } values ? TableClipboard.Format(values, range) : null;

    /// <summary>
    /// Pastes copied cells with their top left corner on (<paramref name="row"/>, <paramref name="col"/>). Cells that
    /// would fall outside the map are refused as a whole; "n/a" cells are left as they are.
    /// </summary>
    public bool Paste(int row, int col, string? text)
    {
        double[,] cells;
        try
        {
            cells = TableClipboard.Parse(text ?? string.Empty);
        }
        catch (FormatException error)
        {
            _owner.Notify($"Not pasted: {error.Message}");
            return false;
        }
        return Edit(table => TableEdits.Paste(_owner.Page!, table, row, col, cells), "Paste");
    }

    public bool Undo() => ChangeHistory(_owner.Undo);

    public bool Redo() => ChangeHistory(_owner.Redo);

    private bool ChangeHistory(Func<bool> apply)
    {
        if (_autoSend is null || !_maps.TryGetValue(_selected, out var map)) return apply();
        var before = PageCopy(map.Map);
        if (!apply()) return false;
        var after = PageCopy(map.Map);
        if (!before.AsSpan().SequenceEqual(after)) QueueEdit(map.Map);
        return true;
    }

    private void QueueEdit(OverlayMap map)
    {
        if (_owner.KeepProblem is not null) AutoSend = false;
        else _autoSend?.Edit(PageCopy(map));
    }

    /// <summary>The selected map back to its flashed values on the page (one undo step); the ECU is not told.</summary>
    public bool ResetToFlash()
    {
        AutoSend = false;
        if (_owner.Page is not { } page || _owner.Flash is not { } flash || !_maps.TryGetValue(_selected, out var map)) return false;
        var source = page.Image.ToArray();
        flash[map.Map.Index].CopyTo(source, map.Map.Address & 0x7FFFF);
        return Edit(table => TableEdits.CopyFrom(page, table, BinImage.FromBytes(source)), "Back to flashed");
    }

    // ---- the ECU ----

    /// <summary>Sends the selected map and switches it on. True when the ECU took it.</summary>
    public async Task<bool> SendAsync()
    {
        AutoSend = false;
        var failure = await SendOneAsync(_selected);
        _owner.Notify(failure);
        return failure is null;
    }

    /// <summary>The maps whose page copy is not what the ECU reads: edited here, or kept from before and not sent again yet.</summary>
    public IReadOnlyList<LiveMapEntry> Unsent => Entries.Where(entry => HasUnsent(entry.Index)).ToArray();

    /// <summary>
    /// Sends every map with unsent changes, in the list's order, and stops at the first one the ECU does not take: the
    /// ones before it are live, that one and the rest are as they were. True when all went.
    /// </summary>
    public async Task<bool> SendAllUnsentAsync()
    {
        AutoSend = false;
        var unsent = Unsent;
        if (unsent.Count == 0)
        {
            _owner.Notify("Nothing to send: every map is as the ECU reads it.");
            return true;
        }

        var sent = 0;
        foreach (var entry in unsent)
        {
            if (await SendOneAsync(entry.Index) is { } failure)
            {
                _owner.Notify($"{entry.Title}: {failure}" + (sent > 0 ? $" {sent} of {unsent.Count} were sent before it." : string.Empty));
                return false;
            }
            sent++;
        }
        _owner.Notify(null);
        return true;
    }

    /// <summary>Why map <paramref name="index"/> cannot be sent now, or null when it can.</summary>
    private string? WhyNotSendOf(int index)
    {
        if (ReadOnlyReason is { } why) return why;
        if (_owner.Status is not { } status) return "Waiting for the ECU's status.";
        if (!status.Running) return "Start the engine: the ECU takes live maps only while it runs.";
        if (StateOf(index) is null or OverlayState.Free && !OverlayMemory.CanLoad(index, status))
        {
            if (_maps.TryGetValue(index, out var item) && item.Map.Group == "VE" && OverlayMemory.LoadedVe(status) is { } other)
                return status.Layout.HasZones
                    ? $"The live RAM has no room for another VE. Free {other.ShortName} first."
                    : $"Only one VE map fits in RAM. Free {other.ShortName} first.";
            return "No room in the ECU for this map: free another map first.";
        }
        return null;
    }

    /// <summary>Sends one map; the failure in words, or null when the ECU took it.</summary>
    private async Task<string?> SendOneAsync(int index)
    {
        if (WhyNotSendOf(index) is { } why) return $"Not sent: {why}";
        if (_owner.Session is not { } session || !_maps.TryGetValue(index, out var map)) return "Not sent: the ECU link is not ready for live edits.";

        string? failure = null;
        var slotBefore = ActiveSlot;
        try
        {
            var result = await session.SendAsync(map.Map.Index, PageCopy(map.Map));
            _owner.SyncPageIfSlotChanged();
            if (result.Refused is { } reason)
                failure = ActiveSlot != slotBefore && session.Problem is { } slotMsg
                    ? slotMsg
                    : $"The ECU refused: {Describe(reason)}. Nothing changed in the ECU.";
            else if (result.FreeFirst is not null) failure = session.Problem ?? "It does not fit in the ECU's copy area.";
        }
        catch (TimeoutException) { failure = "The ECU did not answer. Try again."; }
        catch (InvalidDataException) { failure = "The ECU's reply was not understood. Try again."; }
        catch (Exception error) { failure = session.Problem ?? error.Message; }
        return failure;
    }

    /// <summary>The selected map's switch: on reads the sent copy, off the flashed map.</summary>
    public Task<bool> SetOnAsync(bool on) => Run(session => session.SetOnAsync(_selected, on));

    /// <summary>Frees the selected map in the ECU (its room in the copy area); its edits stay here, unsent.</summary>
    public Task<bool> FreeAsync() => Run(session => session.FreeAsync(_selected));

    /// <summary>The big switch: every map and group that was sent goes on, or off.</summary>
    public Task<bool> SetAllAsync(bool on) => Run(session => session.SetAllAsync(on));

    /// <summary>Everything back to flashed in the ECU; nothing is put back after it. The edits stay on the page.</summary>
    public Task<bool> RevertAllAsync() => Run(session => session.RevertAsync());

    private async Task<bool> Run(Func<LiveTuningSession, Task<OverlayReason?>> action)
    {
        AutoSend = false;
        if (!IsLive || _owner.Session is not { } session)
        {
            _owner.Notify(ReadOnlyReason ?? "The ECU link is not ready.");
            return false;
        }

        string? failure = null;
        try
        {
            if (await action(session) is { } reason) failure = $"The ECU refused: {Describe(reason)}.";
        }
        catch (TimeoutException) { failure = "The ECU did not answer. Try again."; }
        catch (Exception error) when (error is InvalidDataException or InvalidOperationException) { failure = session.Problem ?? error.Message; }
        _owner.Notify(failure);
        return failure is null;
    }

    // ---- internals ----

    private bool Edit(Func<XdfTable, EditPlan> plan, string label)
    {
        if (!IsLive || _owner.Page is null || _owner.History is not { } history || !_maps.TryGetValue(_selected, out var map))
        {
            _owner.Notify(ReadOnlyReason ?? "Connect to the car to edit a live map.");
            return false;
        }

        try
        {
            var edit = plan(map.Table);
            history.Apply(edit, $"{label}: {map.Table.Title}");
            if (edit.Changes.Count > 0) QueueEdit(map.Map);
            _owner.Notify(edit.Warnings.Count > 0 ? string.Join(" ", edit.Warnings) : edit.Changes.Count == 0 ? "Nothing changed: the cells already hold that." : null);
            return edit.Changes.Count > 0;
        }
        catch (EditRefusedException error)
        {
            _owner.Notify(error.Message);
            return false;
        }
    }

    private bool NotANumber(string text)
    {
        _owner.Notify(string.IsNullOrWhiteSpace(text) ? "Type a value first." : $"'{text}' is not a number.");
        return false;
    }

    private static double? Parse(string? text) =>
        double.TryParse((text ?? string.Empty).Trim().Replace('−', '-').Replace(',', '.'), NumberStyles.Float, CultureInfo.InvariantCulture, out var value)
            && double.IsFinite(value) ? value : null;

    /// <summary>
    /// Reads the map's axis breakpoints from the ECU into the page, once per page. They sit in the calibration beside the
    /// map; a failed read leaves the headings as positions and is tried again when the map is opened again.
    /// </summary>
    private async Task ReadAxesAsync(int index)
    {
        if (_axesRead.Contains(index) || _owner.Page is not { } page || _owner.Line is not { } line || !_maps.TryGetValue(index, out var map)) return;
        var table = map.Table;
        var ranges = new[] { AxisData(table.X, table.Z.Data.Cols), AxisData(table.Y, table.Z.Data.Rows) }.OfType<XdfData>()
            .Where(data => data.IsSupported && data.Address is not null && page.Image.Contains(data)).ToArray();
        try
        {
            // With each axis, the element before its first breakpoint: the ECU keeps the axis's point count there, and
            // the engine's position is only placed on an axis whose count matches the map.
            var read = await Task.Run(() => ranges.Select(data =>
            {
                var first = BinImage.ToOffset(data.Address!.Value);
                var from = Math.Max(0, first - data.ElementBytes);
                return (Offset: from, Bytes: line.Read(from, first - from + data.Count * data.ElementBytes));
            }).ToArray());
            if (!ReferenceEquals(page, _owner.Page)) return;
            // Never over a live map's own cells: the page may hold edits there, and these bytes are the flashed ones.
            bool InAMap(int at) => _owner.Maps.Any(live => at >= (live.Address & 0x7FFFF) && at < (live.Address & 0x7FFFF) + live.Bytes);
            foreach (var (offset, bytes) in read)
                for (var i = 0; i < bytes.Length; i++)
                    if (!InAMap(offset + i)) page.Image.WriteElement(new XdfData(offset + i, 8, false, true, 1, 1, null), 0, bytes[i]);
            _axesRead.Add(index);
            _owner.Notify(_owner.Problem);
        }
        catch (Exception error) when (error is TimeoutException or InvalidDataException or IOException or Ds2RefusedException or InvalidOperationException)
        {
            // The headings stay positions.
        }
    }

    private XdfData? AxisData(XdfAxis axis, int count) =>
        axis.LinkedTableId is int link && _owner.Xdf.FindTableById(link) is { } linked ? linked.Z.Data
        : axis.Data is { } data ? data with { Rows = count, Cols = 1 }
        : null;

    private byte[] PageCopy(OverlayMap map) => _owner.Page!.Image.Bytes.Slice(map.Address & 0x7FFFF, map.Bytes).ToArray();

    /// <summary>The XDF table of a live map: at its address, unsigned, of its cell size and byte count (as the PC matches them).</summary>
    internal static XdfTable? TableFor(XdfDefinition xdf, OverlayMap map) =>
        xdf.Tables.FirstOrDefault(table => table.Z.Data.Address is { } address && BinImage.ToOffset(address) == map.Address
            && table.Z.Data is { Signed: false, IsSupported: true } && table.Z.Data.ElementBits == map.ElementBits
            && (map.ElementBits == 8 || table.Z.Data.LsbFirst) && table.Z.Data.Count * (map.ElementBits / 8) == map.Bytes);

    private static int GroupOrder(string group) => group switch { "Timing" => 0, "Fuel" => 1, "VANOS" => 2, _ => 3 };

    private static string Describe(OverlayReason reason) => FunController.Describe(reason);
}
