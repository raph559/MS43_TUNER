using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Avalonia.Threading;
using MS43Logger.Core;
using MS43Logger.Core.LiveTuning;
using MS43Logger.Core.Tuning;

namespace MS43Logger.AvaloniaApp;

/// <summary>
/// The Live tuning tab: the verified overlay catalogue with its state in the ECU, the selected map's grid
/// to edit, Send, the A/B switches and Revert all. The page edits a document of its own, made like a map window's: the
/// Tune tab's bin with the supported maps as the ECU's flash holds them, so the grid's changed cells are the edits against what
/// the ECU has, and each edit sum is taken against the ECU's bytes. Auto-send is opt-in per selected map. Manual sends
/// retain their normal restore behavior across a key cycle or a stall. The session and the page outlive the line: when
/// the app reconnects (a key cycle), the session is moved to the new line, detects again, and puts back what was sent.
/// </summary>
public sealed class LiveTuningViewModel : ViewModelBase, IDisposable
{
    public static readonly TimeSpan TickInterval = TimeSpan.FromSeconds(1);

    private readonly MainWindowViewModel _live;
    private readonly TuneViewModel _tune;
    private readonly LiveEditStore _store;
    private readonly TimeProvider _time;
    private readonly Func<IDs2Line, LiveTuningSession> _sessionFactory;
    private IDs2Line? _line;
    private LiveTuningSession? _session;
    private ITimer? _ticker;
    private LiveAutoSend? _autoSend;
    private readonly Dictionary<int, byte[]> _kept = new();
    private bool _ticking;
    private CalibrationDocument? _page;
    private CalibrationDocument? _pageBin;
    private IReadOnlyList<byte[]>? _pageFlash;
    private int _pageSlot = 1;
    private EditHistory? _history;
    private bool _pageAdopted;
    private string? _sessionProblemShown;
    private LiveMapRow? _selected;
    private TableEditorViewModel? _editor;
    private string? _readOnlyReason;
    private string? _binDiffers;
    private string? _keptForOtherFlash;
    private string _linkText = string.Empty;
    private string? _problem;
    private bool _allEdited;
    private int _attachments;
    private string _toolValue = string.Empty;
    private string _mapSearch = string.Empty;
    private bool _loadedOnly;
    private string _memoryText = "Connect to read live RAM usage.";
    private string _allocationText = string.Empty;
    private int _memoryUsed;
    private int _memoryCapacity = OverlayMemory.Budget;
    private string _limiterHysteresis = string.Empty;
    private int _limiterMode;
    private bool _limiterEnabled;
    private string _limiterState = string.Empty;
    private bool _limiterAdopted;
    private CalibrationDocument? _scalarPage;
    private int _scalarMapIndex = -1;

    public LiveTuningViewModel(MainWindowViewModel live, TuneViewModel tune, LiveEditStore store, TimeProvider? time = null,
        Func<IDs2Line, LiveTuningSession>? sessionFactory = null)
    {
        _live = live ?? throw new ArgumentNullException(nameof(live));
        _tune = tune ?? throw new ArgumentNullException(nameof(tune));
        _store = store ?? throw new ArgumentNullException(nameof(store));
        _time = time ?? TimeProvider.System;
        _sessionFactory = sessionFactory ?? (line => new LiveTuningSession(line));
        Maps = new ObservableCollection<LiveMapRow>(OverlayContract.Maps.Select(map => new LiveMapRow(this, map)));
        LimiterGears = new ObservableCollection<LimiterRpmRow>(Enumerable.Range(0, 6).Select(i => new LimiterRpmRow(i)));
        LiveCursor = new LiveCursorController(time);
        _live.LineChanged += OnLineChanged;
        _tune.PropertyChanged += OnTuneChanged;
        _selected = Maps[0];
        Refresh();
    }

    public ObservableCollection<LiveMapRow> Maps { get; }
    private IEnumerable<OverlayMap> MapDefinitions => Maps.Select(row => row.Map);
    public ObservableCollection<LiveMapRow> FilteredMaps { get; } = new();

    /// <summary>
    /// The list as shown, as the Tune rail: without a search, a <see cref="LiveRailCategory"/> per XDF category followed,
    /// when it is open, by its maps; with a search, the matching maps, best first.
    /// </summary>
    public ObservableCollection<object> Rail { get; } = new();

    private readonly HashSet<string> _expanded = new(StringComparer.Ordinal);
    private object? _describedFor;
    private LiveMapRow? _openedFor;
    public string MapSearch { get => _mapSearch; set { if (SetField(ref _mapSearch, value)) UpdateFilteredMaps(); } }
    public bool LoadedOnly { get => _loadedOnly; set { if (SetField(ref _loadedOnly, value)) UpdateFilteredMaps(); } }
    public bool HasVerifiedCatalogue => _line is not null && _page is not null
        && _session?.Detection is { Problem: null } detection && OverlayProtocol.IsCurrent(detection.Header);
    public MapSwitchInfo? MapSwitch => _session?.MapSwitch;
    public bool HasMapSwitch => MapSwitch is not null;
    public int ActiveSlot => _session?.ActiveSlot ?? 1;
    public bool IsSlot1 => ActiveSlot == 1;
    public bool IsSlot2 => ActiveSlot == 2;
    public bool IsSlot3 => ActiveSlot == 3;
    public bool CanShowBenchSlots => MapSwitch is { SupportsBenchSelect: true };
    public bool CanSelectBenchSlot => CanShowBenchSlots && !IsReadOnly
        && _session?.Last is { Running: false } status
        && status.Tables.All(entry => entry.State == OverlayState.Free)
        && status.Limiter is not { Confirmed: true };
    public string SlotText => MapSwitch is { } mapSwitch ? $"Slot {ActiveSlot} of 3 · {mapSwitch.ModeLabel}" : string.Empty;
    public string SlotHintText
    {
        get
        {
            if (MapSwitch is null) return string.Empty;
            var status = _line is null ? null : _session?.Last;
            var blocked = status is not null && (status.Tables.Any(entry => entry.State != OverlayState.Free) || status.Limiter is { Confirmed: true });
            if (blocked) return "Revert live edits before switching slots.";
            return CanShowBenchSlots
                ? "Diagnostic selector (6D 0D): isolated bench only, engine stopped."
                : "Switch slots on the car; the app reloads the active slot automatically.";
        }
    }
    public string SelectedHeaderText => Selected is not { } row ? string.Empty
        : !HasMapSwitch ? row.Title
        : OverlayMapSwitch.IsSwitched(row.Map.Index) ? $"{row.Title} · Slot {ActiveSlot}"
        : $"{row.Title} · Shared across all slots";
    public ObservableCollection<LiveScalarRow> ScalarFields { get; } = new();
    public bool HasScalarEditor => HasVerifiedCatalogue && ScalarFields.Count > 0;
    public bool HasTableEditor => HasVerifiedCatalogue && Editor is not null;
    public string? ScalarNote => Selected?.Map.ScalarGroup?.Note;

    public string LimiterScopeText =>
        "Launch control, no-lift shift and rolling anti-lag have separate optional settings groups. The hard fuel-cut limit keeps its flashed value.";
    public string CatalogueText
    {
        get
        {
            if (_line is null)
            {
                if (_live.IsReconnecting) return "Reconnecting to check live-map support…";
                if (_tune.Document is { } bin && OverlayHeader.Parse(bin.Image.Bytes.Slice(OverlayContract.HeaderAddress & 0x7FFFF, 16)) is null)
                    return "No live-tuning overlay in this BIN.";
                return "Connect to check live-map support.";
            }
            if (_tune.Document is null) return "Open a BIN to check live-map support.";
            if (_session?.Detection?.Problem == "not found") return "No live-tuning overlay on this ECU.";
            if (_session?.Detection is { Problem: not null, Header: { } other } && !OverlayProtocol.IsCurrent(other))
                return $"{other.Title} not supported: flash firmware {OverlayProtocol.Label}.";
            if (_session?.Detection?.Problem is not null) return "Live-tuning overlay not supported.";
            if (!HasVerifiedCatalogue) return "Checking live-map support…";
            return $"{Maps.Count(m => m.Map.ScalarGroup is null && !m.Map.Reserved)} supported maps + {Maps.Count(m => m.Map.ScalarGroup is not null)} settings groups · load while RAM fits";
        }
    }
    public string MemoryText { get => _memoryText; private set => SetField(ref _memoryText, value); }
    public string AllocationText { get => _allocationText; private set => SetField(ref _allocationText, value); }
    public int MemoryUsed { get => _memoryUsed; private set => SetField(ref _memoryUsed, value); }
    public int MemoryCapacity { get => _memoryCapacity; private set => SetField(ref _memoryCapacity, value); }
    public bool CanAutoSend => AutoSend || (CanSendSelected && _pageAdopted &&
        Selected is { HasUnsent: false, Map: { ScalarGroup: null, Reserved: false } });

    public bool AutoSend
    {
        get => _autoSend is not null;
        set
        {
            if (value == AutoSend) return;
            if (value)
            {
                if (!CanAutoSend || _session is null || Selected is not { } row) return;
                _autoSend = new LiveAutoSend(_session, row.Map.Index, error =>
                {
                    if (error is not null) AutoSend = false;
                    Problem = error;
                    SyncPageIfSlotChanged();
                    Refresh();
                }, _time);
            }
            else
            {
                _autoSend?.Stop();
                _autoSend = null;
            }
            OnPropertyChanged(nameof(AutoSend));
            OnPropertyChanged(nameof(CanAutoSend));
        }
    }

    public bool CanSendSelected => !IsReadOnly && Selected is { CanLoad: true };
    public ObservableCollection<LimiterRpmRow> LimiterGears { get; }
    public string LimiterHysteresis { get => _limiterHysteresis; set => SetField(ref _limiterHysteresis, value); }
    public int LimiterMode { get => _limiterMode; set => SetField(ref _limiterMode, value); }
    public bool LimiterEnabled { get => _limiterEnabled; set => SetField(ref _limiterEnabled, value); }
    public string LimiterState { get => _limiterState; private set => SetField(ref _limiterState, value); }

    public LiveMapRow? Selected
    {
        get => _selected;
        set
        {
            if (SetField(ref _selected, value))
            {
                AutoSend = false;
                RebuildEditor();
                OnPropertyChanged(nameof(CanAutoSend));
                OnPropertyChanged(nameof(CanSendSelected));
                OnPropertyChanged(nameof(SelectedHeaderText));
                RebuildRail();
            }
        }
    }

    /// <summary>The selected map's grid: editable once the overlay is found, a read-only view before and while reconnecting.</summary>
    public TableEditorViewModel? Editor { get => _editor; private set => SetField(ref _editor, value); }

    public LiveCursorController LiveCursor { get; }

    public bool IsReadOnly => ReadOnlyReason is not null;

    /// <summary>Why nothing can be sent: not connected, reconnecting, no bin, no overlay, an unknown overlay, a stopped link.</summary>
    public string? ReadOnlyReason
    {
        get => _readOnlyReason;
        private set
        {
            if (SetField(ref _readOnlyReason, value))
            {
                OnPropertyChanged(nameof(IsReadOnly));
            }
        }
    }

    /// <summary>Said when the ECU's flashed maps are not the open bin's: the edits start from the ECU's.</summary>
    public string? BinDiffers { get => _binDiffers; private set => SetField(ref _binDiffers, value); }

    /// <summary>Said when edits are kept for maps whose flashed bytes have changed since (another bin flashed): not applied.</summary>
    public string? KeptForOtherFlash { get => _keptForOtherFlash; private set => SetField(ref _keptForOtherFlash, value); }

    public string LinkText { get => _linkText; private set => SetField(ref _linkText, value); }

    /// <summary>The last refusal, failure or note, in a sentence; null when the last action went through.</summary>
    public string? Problem { get => _problem; private set => SetField(ref _problem, value); }

    /// <summary>The big A/B switch's position: true while any map is live in the ECU.</summary>
    public bool AllEdited { get => _allEdited; private set => SetField(ref _allEdited, value); }

    /// <summary>Per map, in the overlay's order: "flashed", or "v" and the first 8 hex digits of its live copy's SHA-256 while it is on.</summary>
    public IReadOnlyList<string> Tags => Maps.Select(row =>
        row.State == OverlayState.On && _session?.SentCopy(row.Map.Index) is { } copy
            ? "v" + Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(copy))[..8].ToLowerInvariant()
            : "flashed").ToArray();

    /// <summary>The CSV's <c>live_maps</c> cell: "flashed", or each live map as key=version, separated by ";".</summary>
    public string CsvCell
    {
        get
        {
            var live = Maps.Zip(Tags).Where(pair => pair.Second != "flashed").Select(pair => pair.First.Map.Key + "=" + pair.Second).ToArray();
            if (HasMapSwitch)
                return live.Length > 0 ? $"slot={ActiveSlot};{string.Join(";", live)}" : $"slot={ActiveSlot}";
            return live.Length > 0 ? string.Join(";", live) : "flashed";
        }
    }

    /// <summary>The tags while any map is live; null while every map is the flashed one.</summary>
    public IReadOnlyList<string>? LiveTagsIfAnyLive => Tags is var tags && tags.Any(tag => tag != "flashed") ? tags : null;

    /// <summary>The toolbar's value box, read by Set, Add and Scale %.</summary>
    public string ToolValue { get => _toolValue; set => SetField(ref _toolValue, value ?? string.Empty); }

    /// <summary>A toolbar operation on the grid's selection; the page's own history takes it back.</summary>
    public bool ApplyTool(EditKind kind) => Editor is { IsReadOnly: false } editor && editor.ApplyTool(kind, ToolValue);

    public bool Undo() => !IsReadOnly && _history?.Undo() == true;

    public bool Redo() => !IsReadOnly && _history?.Redo() == true;

    /// <summary>The engine's position for the live cursor, fed by the shell on every tab.</summary>
    public void Push(LiveSample sample, AdxDefinition? definition) => LiveCursor.Push(sample, definition);

    public Task SendSelectedAsync() => Selected is { } row ? SendAsync(row) : Task.CompletedTask;

    public async Task SendAllAsync()
    {
        foreach (var row in Maps.Where(row => row.HasUnsent).ToList())
        {
            await SendAsync(row);
        }
    }

    public Task SetAllEditedAsync(bool on) => Act(session => session.SetAllAsync(on));

    public Task RevertAllAsync() => Act(session => session.RevertAsync());

    /// <summary>Selects calibration <paramref name="slot"/> (1..3) via <c>6D 0D</c> on isolated bench builds (<c>H4SW</c> mode <c>0x82</c>).</summary>
    public Task SelectSlotAsync(int slot) => !CanShowBenchSlots || slot == ActiveSlot
        ? Task.CompletedTask
        : Act(session => session.SelectSlotAsync(slot), clearProblem: true);

    public Task FreeAsync(LiveMapRow row) => Act(session => session.FreeAsync(row.Map.Index));

    /// <summary>Frees the selected map in the ECU (its room in the copy area); its edits stay here, unsent.</summary>
    public Task FreeSelectedAsync() => Selected is { } row ? FreeAsync(row) : Task.CompletedTask;

    /// <summary>The per-map switch. The row's switch is told its state again afterwards, so a refusal shows as off.</summary>
    internal async Task SetOnAsync(LiveMapRow row, bool on)
    {
        await Act(session => session.SetOnAsync(row.Map.Index, on));
        row.NotifyIsOn();
    }

    /// <summary>
    /// Writes the chosen maps as they were sent (what the ECU ran) into the Tune tab's open bin, one undoable step per map; a
    /// map never sent is not copied. No checksum is touched. Returns a warning when the open bin is not the overlay bin,
    /// whose flashing would take live tuning off the car; null otherwise.
    /// </summary>
    public Task<string?> CopyToTuneAsync(IReadOnlyList<LiveMapRow> rows)
    {
        if (_tune.Document is not { } bin || _tune.History is not { } history || _session is not { } session)
        {
            return Task.FromResult<string?>(null);
        }

        var slot = session.ActiveSlot;
        var mapSwitch = session.MapSwitch;
        if (mapSwitch is not null && slot > 1
            && rows.Any(row => session.SentCopy(row.Map.Index) is not null && OverlayMapSwitch.IsSwitched(row.Map.Index))
            && OverlayMapSwitch.DetectInImage(bin.Image.Bytes) is null)
        {
            return Task.FromResult<string?>($"Nothing was copied: the open bin does not have the three-slot map switch, so Slot {slot} maps cannot be copied into it.");
        }

        // Every settings group needs its definitions before anything is copied, so a refusal never leaves half the maps copied.
        if (rows.FirstOrDefault(row => row.Map.ScalarGroup is not null && session.SentCopy(row.Map.Index) is not null && ScalarsFor(row.Map) is null) is { } missing)
        {
            return Task.FromResult<string?>($"Nothing was copied: {missing.Title} needs complete matching definitions in the loaded XDF.");
        }

        var source = bin.Image.ToArray();
        foreach (var row in rows)
        {
            if (session.SentCopy(row.Map.Index) is not { } sent) continue;
            if (row.Map.ScalarGroup is { } group)
            {
                if (ScalarsFor(row.Map) is not { } constants)
                    return Task.FromResult<string?>("The settings group needs complete matching definitions in the loaded XDF.");
                var switchedGroup = mapSwitch is not null && slot > 1 && OverlayMapSwitch.IsSwitchedGroup(row.Map.Index);
                var plans = constants.Select((constant, i) =>
                {
                    var fieldOffset = group.Fields[i].Offset;
                    var target = switchedGroup
                        ? ConstantForSlot(bin.Xdf, constant, OverlayMapSwitch.EffectiveGroupByteAddress(row.Map.Index, fieldOffset, slot), slot)
                        : constant;
                    return TableEdits.SetConstantRaw(bin, target, sent[fieldOffset]);
                }).ToArray();
                var label = switchedGroup ? $"Copy live edits (Slot {slot}): {row.Title}" : $"Copy live edits: {row.Title}";
                foreach (var plan in plans) history.Apply(plan, $"{label} · {plan.Item.Title}");
            }
            else if (TableFor(row.Map) is { } table)
            {
                var targetAddress = mapSwitch is not null && slot > 1 && OverlayMapSwitch.TableAddress(row.Map.Index, slot) is { } slotAddr
                    ? slotAddr
                    : row.Map.Address & 0x7FFFF;
                var targetTable = targetAddress == (row.Map.Address & 0x7FFFF)
                    ? table
                    : TableForSlot(bin.Xdf, table, row.Map, targetAddress, slot);
                sent.CopyTo(source, targetAddress);
                var label = targetAddress == (row.Map.Address & 0x7FFFF)
                    ? $"Copy live edits: {row.Title}"
                    : $"Copy live edits (Slot {slot}): {row.Title}";
                history.Apply(TableEdits.CopyFrom(bin, targetTable, BinImage.FromBytes(source)), label);
            }
        }

        var overlay = bin.Image.Bytes.Slice(OverlayContract.HeaderAddress & 0x7FFFF, 4).SequenceEqual("LTOV"u8);
        return Task.FromResult(overlay ? null : "This bin is not the overlay bin: flashing it removes live tuning from the car.");
    }

    /// <summary>The page's Copy to Tune: every map with edits that was sent goes to the Tune tab's bin; the others are named.</summary>
    public async Task CopyEditedToTuneAsync()
    {
        if (_page is null || _pageFlash is not { } flash || _session is not { } session)
        {
            return;
        }

        var edited = Maps.Where(row => !PageCopy(row.Map).AsSpan().SequenceEqual(flash[row.Map.Index]) || session.SentCopy(row.Map.Index) is not null).ToList();
        var sent = edited.Where(row => session.SentCopy(row.Map.Index) is not null).ToList();
        var never = edited.Where(row => session.SentCopy(row.Map.Index) is null).ToList();
        if (sent.Count == 0)
        {
            Problem = edited.Count == 0 ? "No map has edits to copy." : "Nothing was sent yet: send a map before copying it.";
            return;
        }

        // The copy is what the ECU ran: edits made on the page after the last Send stay on the page, and are named.
        var later = sent.Where(row => !PageCopy(row.Map).AsSpan().SequenceEqual(session.SentCopy(row.Map.Index)!)).ToList();
        var warning = await CopyToTuneAsync(sent);
        if (warning?.StartsWith("Nothing was copied", StringComparison.Ordinal) == true)
        {
            Problem = warning;
            return;
        }

        var slotNote = HasMapSwitch && sent.Any(row => OverlayMapSwitch.IsSwitched(row.Map.Index)) ? $" (Slot {ActiveSlot})" : string.Empty;
        Problem = $"Copied {sent.Count} {(sent.Any(row => row.Map.ScalarGroup is not null) ? (sent.Count == 1 ? "item" : "items") : (sent.Count == 1 ? "map" : "maps"))}{slotNote} to the Tune tab: save the bin there."
            + (never.Count > 0 ? $" Not copied, never sent: {string.Join(", ", never.Select(row => row.Title))}." : string.Empty)
            + (later.Count > 0 ? $" Copied as last sent, without the edits made since: {string.Join(", ", later.Select(row => row.Title))}." : string.Empty)
            + (warning is null ? string.Empty : " " + warning);
    }

    /// <summary>
    /// Starts or moves the session onto <paramref name="line"/>. A line that goes (a drop, a disconnect) leaves the session
    /// and the page as they are, read-only; a new line (a reconnect) moves the session onto it, which detects again before
    /// anything is sent.
    /// </summary>
    internal async Task AttachLine(IDs2Line? line)
    {
        AutoSend = false;
        var attachment = ++_attachments;
        _ticker?.Dispose();
        _ticker = null;
        _line = line;
        if (_tune.Document is null)
        {
            StopSession();
        }

        if (line is null || _tune.Document is null)
        {
            Refresh();
            return;
        }

        if (_session is null)
        {
            _session = _sessionFactory(line);
            _live.QuietOverlay(false);
            _session.Stopped += (_, _) => _live.QuietOverlay(true);       // from the session's thread: two plain writes
        }
        else
        {
            await _session.RebindAsync(line);
            if (attachment != _attachments)
            {
                return;
            }
        }

        var session = _session;
        Refresh();
        try
        {
            var detection = await session.StartAsync();
            if (attachment != _attachments)
            {
                return;
            }

            if (detection.Problem is null)
            {
                ConfigureCatalogue(detection);
                if (_page is null || !ReferenceEquals(_pageBin, _tune.Document) || _pageSlot != detection.ActiveSlot || !SameFlash(_pageFlash, detection.Flash))
                {
                    BuildPage(detection);
                }

                await session.TickAsync();
                if (attachment != _attachments)
                {
                    return;
                }

                _ticker = _time.CreateTimer(_ => Dispatcher.UIThread.Post(() => _ = TickAsync()), null, TickInterval, TickInterval);
            }
        }
        catch (Exception error)
        {
            Problem = error.Message;
        }

        AfterTick();
    }

    /// <summary>One keep-alive, then the page follows the ECU's status.</summary>
    internal async Task TickAsync()
    {
        if (_session is not { } session || _ticking || _line is null)
        {
            return;
        }

        _ticking = true;
        try
        {
            await session.TickAsync();
        }
        finally
        {
            _ticking = false;
        }

        AfterTick();
    }

    public void Dispose()
    {
        _live.LineChanged -= OnLineChanged;
        _tune.PropertyChanged -= OnTuneChanged;
        StopSession();
        Editor?.Dispose();
    }

    private void AfterTick()
    {
        SyncPageIfSlotChanged();
        if (!_pageAdopted && _session?.Last is not null)
        {
            AdoptWhatTheEcuHolds();
            _pageAdopted = true;
        }

        // A reason the session found by itself (a map it could not put back) is shown once.
        if (_session?.Problem is { } problem && problem != _sessionProblemShown)
        {
            Problem = problem;
            _sessionProblemShown = problem;
        }

        Refresh();
    }

    private void SyncPageIfSlotChanged()
    {
        if (_session?.Detection is not { Problem: null } detection || _page is null || _tune.Document is null) return;
        if (_pageSlot == detection.ActiveSlot && SameFlash(_pageFlash, detection.Flash)) return;
        BuildPage(detection);
        RebuildEditor();
        if (_live.Watch is { Watched: { } watched } watch) watch.SetWatch(watched);
    }

    /// <summary>
    /// Sends one map or group, with every refusal of the page's own Send (the Fun tab sends this way). True only when it
    /// went out and the ECU took it; otherwise <see cref="Problem"/> says why.
    /// </summary>
    public async Task<bool> SendAsync(LiveMapRow row)
    {
        if (_session is null || _pageFlash is null || IsReadOnly || _page is null)
        {
            Problem = "Not sent: the ECU link is not ready for live edits.";
            return false;
        }

        if (RefusalFor(row) is { } refused) { Problem = refused; return false; }
        var index = row.Map.Index;
        var copy = PageCopy(row.Map);
        var sent = await Act(async session =>
        {
            var result = await session.SendAsync(index, copy);
            return result.Refused;
        }, clearProblem: true);
        if (_session?.Problem is { } problem && _session.Intent(index) != MapIntent.Live)
        {
            Problem = problem;
            _sessionProblemShown = problem;
            return false;
        }

        return sent;
    }

    /// <summary>
    /// Why the page's copy of <paramref name="row"/> would be refused before anything is sent (a missing definition, the
    /// overlay's rules), or null when it may be sent; the Fun tab checks every group of a page
    /// this way before it sends any.
    /// </summary>
    public string? RefusalFor(LiveMapRow row)
    {
        if (_session is null || _pageFlash is not { } flash || _page is null) return null;
        var index = row.Map.Index;
        if (!HasDefinition(row.Map)) return "This item needs complete matching definitions in the loaded XDF.";
        var copy = PageCopy(row.Map);
        if (OverlaySettings.ValidateCopy(index, copy, flash[index]) is not null)
            return (OverlaySettings.Refusal(index, copy)
                ?? "The settings contain an unsupported activation mode or change a neighbouring calibration byte") + ". Nothing was sent.";
        return null;
    }

    // True when the action ran and the ECU did not refuse it.
    private async Task<bool> Act(Func<LiveTuningSession, Task<OverlayReason?>> action, bool clearProblem = false)
    {
        AutoSend = false;
        if (_session is not { } session || IsReadOnly)
        {
            Refresh();
            return false;
        }

        var done = false;
        var slotBefore = session.ActiveSlot;
        try
        {
            var refused = await action(session);
            SyncPageIfSlotChanged();
            Problem = refused is { } reason
                ? (session.ActiveSlot != slotBefore && session.Problem is { } slotMsg ? slotMsg : $"The ECU refused: {Describe(reason)}.")
                : clearProblem || Problem is null ? null : Problem;
            _sessionProblemShown = session.Problem;
            done = refused is null;
        }
        catch (TimeoutException)
        {
            Problem = "The ECU did not answer. Try again.";
        }
        catch (System.IO.InvalidDataException)
        {
            Problem = "The ECU's reply was not understood. Try again.";
        }
        catch (Exception error)
        {
            Problem = session.Problem ?? error.Message;
        }

        Refresh();
        return done;
    }

    private void BuildPage(OverlayDetection detection)
    {
        AutoSend = false;
        _kept.Clear();
        if (_page is not null)
        {
            _page.Changed -= OnPageChanged;
        }

        var bin = _tune.Document!;
        var bytes = bin.Image.ToArray();
        foreach (var map in MapDefinitions)
        {
            detection.Flash[map.Index].CopyTo(bytes, map.Address & 0x7FFFF);
        }

        var binHasSwitch = OverlayMapSwitch.DetectInImage(bin.Image.Bytes) is not null;
        BinDiffers = detection.MapSwitch is not null && detection.ActiveSlot > 1 && !binHasSwitch
            ? $"The open bin does not have the three-slot map switch: edits start from the ECU's Slot {detection.ActiveSlot}."
            : MapDefinitions.Any(map =>
            {
                var binBytes = detection.MapSwitch is not null && binHasSwitch
                    ? OverlayMapSwitch.ReadFromImage(bin.Image.Bytes, map, detection.ActiveSlot)
                    : bin.Image.Bytes.Slice(map.Address & 0x7FFFF, map.Bytes).ToArray();
                return !binBytes.AsSpan().SequenceEqual(detection.Flash[map.Index]);
            })
            ? "The ECU's maps differ from the open bin: edits start from the ECU's."
            : null;
        _page = CalibrationDocument.FromParts(bin.Xdf, BinImage.FromBytes(bytes, "live"), null);
        _pageBin = bin;
        _pageFlash = detection.Flash;
        _pageSlot = detection.ActiveSlot;
        _history = new EditHistory(_page);
        _pageAdopted = false;

        // Edits are kept per map, against that map's flashed bytes (and active slot for switched maps in Slots 2/3):
        // flashing another bin keeps the edits of the maps it did not change, and those of the maps it did are kept apart
        // and named, never applied over the new flash.
        var other = new List<string>();
        foreach (var map in MapDefinitions)
        {
            var key = OverlayMapSwitch.KeepKey(map, detection.Flash[map.Index], detection.MapSwitch, detection.ActiveSlot);
            if (_store.Load(key).TryGetValue(map.Key, out var copy) && copy.Length == map.Bytes)
            {
                WriteCopy(map, copy);
            }

            var slotTag = detection.MapSwitch is not null && detection.ActiveSlot > 1 && OverlayMapSwitch.IsSwitched(map.Index)
                ? $"{map.Key}:slot{detection.ActiveSlot}:"
                : null;
            bool SameSlot(string held) => slotTag is not null
                ? held.StartsWith(slotTag, StringComparison.Ordinal)
                : !held.StartsWith($"{map.Key}:slot", StringComparison.Ordinal);
            if (_store.KeysHolding(map.Key).Any(held => held != key && SameSlot(held)))
            {
                other.Add(map.Key);
            }
        }

        KeptForOtherFlash = other.Count > 0 ? $"Edits made against other flashed maps are kept, not applied: {string.Join(", ", other)}." : null;
        foreach (var map in MapDefinitions.Where(map => !map.Reserved)) _kept[map.Index] = PageCopy(map);
        _page.Changed += OnPageChanged;
        PageRebuilt?.Invoke(this, EventArgs.Empty);
        _limiterAdopted = false;
        if (detection.LimiterFlash is { } limiter) ShowLimiter(limiter);
    }

    /// <summary>A map the ECU holds that the page has no edit for shows what the ECU holds (the app was restarted).</summary>
    private void AdoptWhatTheEcuHolds()
    {
        if (_page is null || _pageFlash is not { } flash || _session is null)
        {
            return;
        }

        var adopted = false;
        foreach (var map in MapDefinitions)
        {
            if (_session.SentCopy(map.Index) is { } held && PageCopy(map).AsSpan().SequenceEqual(flash[map.Index]) && !held.AsSpan().SequenceEqual(flash[map.Index]))
            {
                WriteCopy(map, held);
                adopted = true;
            }
        }

        if (adopted)
        {
            _page.RaiseChanged();
        }
    }

    private void OnPageChanged(object? sender, EventArgs e)
    {
        if (_page is null || _pageFlash is not { } flash)
        {
            return;
        }

        var changes = new List<(OverlayMap Map, byte[] Copy)>();
        foreach (var map in MapDefinitions)
        {
            if (map.Reserved) continue;
            var copy = PageCopy(map);
            if (!_kept.TryGetValue(map.Index, out var saved) || !copy.AsSpan().SequenceEqual(saved))
                changes.Add((map, copy));
        }

        if (changes.Count > 0)
        {
            try
            {
                _store.SaveMany(changes.Select(change =>
                {
                    var (map, copy) = change;
                    var key = OverlayMapSwitch.KeepKey(map, flash[map.Index], _session?.MapSwitch, _pageSlot);
                    IReadOnlyDictionary<string, byte[]> edits = copy.AsSpan().SequenceEqual(flash[map.Index])
                        ? new Dictionary<string, byte[]>() : new Dictionary<string, byte[]> { [map.Key] = copy };
                    return (key, edits);
                }));
                foreach (var (map, copy) in changes) _kept[map.Index] = copy;
                if (_pageAdopted && changes.Count == 1 && changes[0].Map.Index == Selected?.Map.Index)
                    _autoSend?.Edit(changes[0].Copy);
                else AutoSend = false;
            }
            catch (Exception error) when (error is System.IO.IOException or UnauthorizedAccessException)
            {
                AutoSend = false;
                Problem = $"The edits could not be kept: {error.Message}";
            }
        }

        Refresh();
    }

    private void Refresh()
    {
        var session = _session;
        ReadOnlyReason = (_line, session) switch
        {
            (null, _) when _live.IsReconnecting => "Reconnecting to the ECU…",
            (null, _) => "Not connected.",
            (_, null) => "Open the car's bin on the Tune tab.",
            (_, { IsStopped: true }) => $"The link to the overlay stopped: {session!.Problem}",
            (_, { Detection.Problem: "not found" }) => "No live-tuning overlay on this ECU.",
            (_, { Detection.Problem: { } problem }) => problem,
            (_, { Detection: null }) => "Looking for the live-tuning overlay…",
            _ when _page is null => "Looking for the live-tuning overlay…",
            _ => null,
        };
        var status = _line is null ? null : session?.Last;
        LinkText = _line is not null && session?.Detection?.Header is { } header
            ? $"{header.Title} found"
                + (session.MapSwitch is not null ? $" · Slot {session.ActiveSlot}" : string.Empty)
                + (status is null ? string.Empty
                    : $" · engine {(status.Running ? "running" : "stopped")} · {status.FreeBytes} bytes free")
            : string.Empty;
        foreach (var row in Maps)
        {
            var index = row.Map.Index;
            row.Title = row.Map.DisplayTitle(TableFor(row.Map)?.Title);
            row.State = status?.Tables[index].State;
            row.Intent = session?.Intent(index) ?? MapIntent.None;
            row.HasUnsent = _page is not null && _pageFlash is { } flash && !PageCopy(row.Map).AsSpan()
                .SequenceEqual(session?.SentCopy(index) is { } sent && row.Intent != MapIntent.None ? sent : flash[index]);
            row.CanSwitch = !IsReadOnly && status is { Running: true } && row.State is OverlayState.Ready or OverlayState.On;
            row.NotifyIsOn();
            var fits = status is not null && OverlayMemory.CanLoad(index, status);
            row.CanLoad = !IsReadOnly && status is { Running: true } && fits && HasDefinition(row.Map);
            var tracking = status is not null && row.State == OverlayState.Free && fits
                && OverlayMemory.Place(index, status)?.DirectorySlot >= OverlayMemory.BaseSlots
                    ? OverlayMemory.TrackingBytes(status) == 0 ? $" + {8 + status.Layout.LookupBytes} tracking" : " + 8 tracking" : string.Empty;
            row.CapacityText = $"{row.Map.Bytes} bytes{tracking}" + (!HasDefinition(row.Map) ? " · XDF definition missing"
                : status is null ? string.Empty : row.State != OverlayState.Free ? " · allocated" : fits ? " · fits"
                : row.Map.Group == "VE" && OverlayMemory.LoadedVe(status) is { } other ? $" · free {other.ShortName} first"
                : " · no room");
        }
        MemoryCapacity = status?.Layout.Budget ?? OverlayMemory.Budget;
        MemoryUsed = status is null ? 0 : MemoryCapacity - status.FreeBytes;
        MemoryText = status is null ? "Connect to read live RAM usage." : $"{MemoryUsed} / {MemoryCapacity} bytes used · {status.FreeBytes} free";
        var loadedGroups = status is null ? 0 : Maps.Count(row => row.Map.ScalarGroup is not null && status.Tables[row.Map.Index].State != OverlayState.Free);
        AllocationText = status is null ? string.Empty
            : $"{Maps.Count(row => row.Map.ScalarGroup is null && !row.Map.Reserved && status.Tables[row.Map.Index].State != OverlayState.Free)} maps + {loadedGroups} settings {(loadedGroups == 1 ? "group" : "groups")} loaded"
                + $" · {OverlayMemory.TrackingBytes(status)} bytes for extra tracking\nLargest free block: {OverlayMemory.LargestBlock(status)} bytes · hardcut: 8 bytes reserved.";
        if (status?.Limiter is { } hard)
        {
            if (!_limiterAdopted) { if (hard.Confirmed) ShowLimiter(hard); _limiterAdopted = true; }
            LimiterState = (hard.Enabled ? "Live settings enabled" : "Flashed settings selected")
                + $" · currently {(hard.AppliedIgnitionCut ? "ignition" : "fuel")} cut"
                + (hard.AppliedIgnitionCut != (hard.Enabled ? hard.IgnitionCut : session?.Detection?.LimiterFlash?.IgnitionCut ?? hard.AppliedIgnitionCut)
                    ? ". Mode change waits for the limiter to release." : string.Empty);
        }
        UpdateFilteredMaps();
        if (AutoSend && (!CanSendSelected || _autoSend is not { IsCurrent: true })) AutoSend = false;
        OnPropertyChanged(nameof(CanAutoSend));
        OnPropertyChanged(nameof(CanSendSelected));
        OnPropertyChanged(nameof(HasVerifiedCatalogue));
        OnPropertyChanged(nameof(MapSwitch));
        OnPropertyChanged(nameof(HasMapSwitch));
        OnPropertyChanged(nameof(ActiveSlot));
        OnPropertyChanged(nameof(IsSlot1));
        OnPropertyChanged(nameof(IsSlot2));
        OnPropertyChanged(nameof(IsSlot3));
        OnPropertyChanged(nameof(CanShowBenchSlots));
        OnPropertyChanged(nameof(CanSelectBenchSlot));
        OnPropertyChanged(nameof(SlotText));
        OnPropertyChanged(nameof(SlotHintText));
        OnPropertyChanged(nameof(SelectedHeaderText));
        OnPropertyChanged(nameof(LimiterScopeText));
        OnPropertyChanged(nameof(CatalogueText));
        OnPropertyChanged(nameof(HasScalarEditor));
        OnPropertyChanged(nameof(HasTableEditor));

        AllEdited = status?.Tables.Any(entry => entry.State == OverlayState.On) == true || status?.Limiter is { Enabled: true };
        var editable = !IsReadOnly && _page is not null;
        if (Selected?.Map.ScalarGroup is not null)
        {
            if (_scalarMapIndex != Selected.Map.Index || !ReferenceEquals(_scalarPage, _page)) RebuildEditor();
        }
        else if (Editor is null || Editor.IsReadOnly == editable)
        {
            RebuildEditor();
        }
    }

    private void RebuildEditor()
    {
        var old = Editor;
        ClearScalarEditors();
        if (Selected is { Map.ScalarGroup: not null } scalarRow && BuildScalarRows(scalarRow.Map) is { } rows)
        {
            foreach (var field in rows) ScalarFields.Add(field);
            _scalarPage = _page;
            _scalarMapIndex = scalarRow.Map.Index;
        }
        OnPropertyChanged(nameof(HasScalarEditor));
        OnPropertyChanged(nameof(ScalarNote));
        var table = Selected is { } row ? TableFor(row.Map) : null;
        if (table is null)
        {
            Editor = null;
        }
        else if (_page is not null && _history is not null && !IsReadOnly)
        {
            Editor = new TableEditorViewModel(_page, _history, table) { Selection = new CellRange(0, 0, 0, 0), ShowRaw = _tune.Settings.OpenMapsRaw };
        }
        else
        {
            // Read-only: the page's edits when there is a page (while reconnecting or looking again), the open bin's map before.
            var shown = (_page ?? _tune.Document)!;
            var values = shown.Reader.ReadTable(table);
            var marked = new HashSet<(int Row, int Col)>();
            if (_page is not null)
            {
                var flashed = new CalibrationReader(_page.Xdf, _page.Saved).ReadTable(table);
                for (var r = 0; r < values.Rows; r++)
                {
                    for (var c = 0; c < values.Cols; c++)
                    {
                        if (values.Raw[r, c] != flashed.Raw[r, c])
                        {
                            marked.Add((r, c));
                        }
                    }
                }
            }

            Editor = TableEditorViewModel.Snapshot(values, marked);
        }

        old?.Dispose();
        OnPropertyChanged(nameof(HasTableEditor));
        LiveCursor.Bind(_page ?? _tune.Document, Editor);
    }

    private void ClearScalarEditors()
    {
        foreach (var field in ScalarFields) field.Dispose();
        ScalarFields.Clear();
        _scalarPage = null;
        _scalarMapIndex = -1;
    }

    /// <summary>
    /// The rows of a settings group on the live page's copy, whatever is selected (the Fun tab uses them); null without a
    /// page or the group's definitions. The caller disposes them.
    /// </summary>
    public IReadOnlyList<LiveScalarRow>? BuildScalarRows(OverlayMap map) =>
        map.ScalarGroup is not null && ScalarsFor(map) is { } constants && _page is { } page && _history is { } history
            ? LiveScalarRow.Build(page, history, map, constants) : null;

    public string? OverlayLabel => _session?.Detection?.Header?.Name;

    /// <summary>The live page's copy of the ECU's maps; null without a verified connection.</summary>
    public CalibrationDocument? Page => _page;

    /// <summary>Raised when the page is built again or dropped: rows built on the old page must be rebuilt.</summary>
    public event EventHandler? PageRebuilt;

    private IReadOnlyList<XdfConstant>? ScalarsFor(OverlayMap map) =>
        _tune.Document is { } bin ? LiveScalarDefinitions.ConstantsFor(map, bin.Xdf) : null;

    private bool HasDefinition(OverlayMap map) => map.ScalarGroup is null ? TableFor(map) is not null : ScalarsFor(map) is not null;

    private XdfTable? TableFor(OverlayMap map) =>
        _tune.Document?.Xdf.Tables.FirstOrDefault(table => table.Z.Data.Address is { } address && BinImage.ToOffset(address) == map.Address
            && table.Z.Data is { Signed: false, IsSupported: true } && table.Z.Data.ElementBits == map.ElementBits
            && (map.ElementBits == 8 || table.Z.Data.LsbFirst) && table.Z.Data.Count * (map.ElementBits / 8) == map.Bytes);

    private byte[] PageCopy(OverlayMap map) => _page!.Image.Bytes.Slice(map.Address & 0x7FFFF, map.Bytes).ToArray();

    private void WriteCopy(OverlayMap map, byte[] copy)
    {
        for (var i = 0; i < copy.Length; i++)
        {
            _page!.Image.WriteElement(new XdfData(map.Address + i, 8, false, true, 1, 1, null), 0, copy[i]);
        }
    }

    private static XdfTable TableForSlot(XdfDefinition xdf, XdfTable slot1Table, OverlayMap map, int targetAddress, int slot) =>
        xdf.Tables.FirstOrDefault(table => table.Z.Data.Address is { } address && BinImage.ToOffset(address) == targetAddress
            && table.Z.Data is { Signed: false, IsSupported: true } && table.Z.Data.ElementBits == map.ElementBits
            && (map.ElementBits == 8 || table.Z.Data.LsbFirst) && table.Z.Data.Count * (map.ElementBits / 8) == map.Bytes)
        ?? slot1Table with
        {
            Title = $"{slot1Table.Title} (Slot {slot})",
            Z = slot1Table.Z with { Data = slot1Table.Z.Data with { Address = targetAddress } },
        };

    private static XdfConstant ConstantForSlot(XdfDefinition xdf, XdfConstant slot1Constant, int targetAddress, int slot)
    {
        if (slot1Constant.Data.Address is { } existing && BinImage.ToOffset(existing) == targetAddress) return slot1Constant;
        return xdf.Constants.FirstOrDefault(c => c.Data is { ElementBits: 8, Signed: false, IsSupported: true, Count: 1 }
                && c.Data.Address is { } addr && BinImage.ToOffset(addr) == targetAddress)
            ?? slot1Constant with
            {
                Title = $"{slot1Constant.Title} (Slot {slot})",
                Data = slot1Constant.Data with { Address = targetAddress },
            };
    }

    private static bool SameFlash(IReadOnlyList<byte[]>? a, IReadOnlyList<byte[]> b) =>
        a is not null && a.Count == b.Count && a.Zip(b).All(pair => pair.First.AsSpan().SequenceEqual(pair.Second));

    private void ConfigureCatalogue(OverlayDetection detection)
    {
        var definitions = detection.Catalogue ?? OverlayContract.Maps;
        if (!MapDefinitions.Select(m => m.Address).SequenceEqual(definitions.Select(m => m.Address)))
        {
            var selected = Selected?.Map.Address;
            Maps.Clear();
            foreach (var map in definitions) Maps.Add(new LiveMapRow(this, map));
            Selected = Maps.FirstOrDefault(row => row.Map.Address == selected) ?? Maps[0];
        }
        OnPropertyChanged(nameof(CatalogueText));
        UpdateFilteredMaps();
    }

    /// <summary>Opens or closes a category of the list.</summary>
    public void ToggleCategory(string name)
    {
        if (!_expanded.Remove(name)) _expanded.Add(name);
        RebuildRail();
    }

    /// <summary>Gives each row its XDF categories, description and search text, once per bin and catalogue.</summary>
    private void DescribeMaps()
    {
        var key = (object?)_tune.Document ?? this;
        if (ReferenceEquals(key, _describedFor) && Maps.All(row => row.Haystack.Length > 0)) return;
        _describedFor = key;
        var catalog = _tune.Document is { } bin ? new XdfCatalog(bin.Xdf) : null;
        foreach (var row in Maps)
        {
            var title = row.Map.DisplayTitle(TableFor(row.Map)?.Title);
            var categories = new List<string>();
            var units = new List<string>();
            string description;
            var shape = $"{row.Map.Bytes} bytes";
            if (row.Map.ScalarGroup is { } group)
            {
                var constants = ScalarsFor(row.Map) ?? (IReadOnlyList<XdfConstant>)Array.Empty<XdfConstant>();
                categories.AddRange(group.Fields.Select(field => field.Definition?.Category).OfType<string>());
                if (catalog is not null) categories.AddRange(constants.Where(constant => constant.UniqueId >= 0).SelectMany(catalog.CategoriesOf));
                units.AddRange(constants.Select(constant => constant.Units));
                description = string.Join("\n", new[] { group.Note }.Concat(constants.Select(constant =>
                    string.IsNullOrWhiteSpace(constant.Description) ? constant.Title : $"{constant.Title}: {constant.Description}"))
                    .Where(line => !string.IsNullOrWhiteSpace(line)));
                shape = $"{group.Fields.Count} settings · {shape}";
            }
            else if (TableFor(row.Map) is { } table)
            {
                if (row.Map.Group == "VE") categories.Add(row.Map.Group);
                else if (catalog is not null) categories.AddRange(catalog.CategoriesOf(table));
                units.AddRange(new[] { table.Z.Units, table.X.Units, table.Y.Units });
                description = table.Description;
                shape = $"{table.Z.Data.Rows} × {table.Z.Data.Cols} · {shape}";
            }
            else
            {
                description = string.Empty;
            }

            if (categories.Count == 0) categories.Add(XdfCatalog.OtherCategory);
            row.Categories = categories.Distinct().ToList();
            row.Description = description ?? string.Empty;
            row.Detail = $"{shape} · 0x{row.Map.Address:X}";
            row.Haystack = string.Join(" ", new[] { title, row.Map.Key, row.Map.Group, row.Description, $"0x{row.Map.Address:X} {row.Map.Address:X}" }
                .Concat(row.Categories).Concat(units.Where(unit => !string.IsNullOrWhiteSpace(unit)))
                .Concat(row.Map.ScalarGroup?.Fields.Select(field => field.Key) ?? Enumerable.Empty<string>()));
        }
    }

    /// <summary>How well a row matches the search, as the Tune rail ranks it: 0 best, 4 no match.</summary>
    private static int Rank(LiveMapRow row, string query, string[] words)
    {
        bool HasAll(string where) => words.All(word => where.Contains(word, StringComparison.OrdinalIgnoreCase));
        return row.Title.StartsWith(query, StringComparison.OrdinalIgnoreCase) ? 0
            : row.Title.Contains(query, StringComparison.OrdinalIgnoreCase) ? 1
            : HasAll(row.Title) || HasAll(row.Map.Key) ? 2
            : HasAll(row.Haystack) ? 3 : 4;
    }

    /// <summary>Builds the shown list again; it is left alone when nothing in it changed, as on most status polls.</summary>
    private void RebuildRail()
    {
        var rail = new List<object>();
        if (!string.IsNullOrWhiteSpace(MapSearch))
        {
            rail.AddRange(FilteredMaps);
        }
        else
        {
            if (Selected is { } current && !ReferenceEquals(current, _openedFor))
            {
                _expanded.UnionWith(current.Categories.Take(1));      // the selected map is always shown once
                _openedFor = current;
            }

            foreach (var category in FilteredMaps.SelectMany(row => row.Categories).Distinct().Order(StringComparer.OrdinalIgnoreCase))
            {
                var rows = FilteredMaps.Where(row => row.Categories.Contains(category)).ToList();
                var open = _expanded.Contains(category);
                rail.Add(new LiveRailCategory(category, rows.Count, open));
                if (open) rail.AddRange(rows);
            }
        }

        if (rail.SequenceEqual(Rail)) return;
        Rail.Clear();
        foreach (var entry in rail) Rail.Add(entry);
    }

    private void UpdateFilteredMaps()
    {
        DescribeMaps();
        var selected = Selected;
        var query = MapSearch.Trim();
        var words = XdfCatalog.Words(query);
        var wanted = Maps.Where(row => !row.Map.Reserved)
            .Where(row => !_loadedOnly || row.State is OverlayState.Loaded or OverlayState.Ready or OverlayState.On)
            .Select(row => (Row: row, Rank: query.Length == 0 ? 0 : Rank(row, query, words)))
            .Where(pair => pair.Rank < 4)
            .OrderBy(pair => pair.Rank)
            .Select(pair => pair.Row).ToArray();
        for (var i = 0; i < wanted.Length; i++)
        {
            if (i < FilteredMaps.Count && ReferenceEquals(FilteredMaps[i], wanted[i])) continue;
            var found = FilteredMaps.IndexOf(wanted[i]);
            if (found >= 0) FilteredMaps.Move(found, i); else FilteredMaps.Insert(i, wanted[i]);
        }
        while (FilteredMaps.Count > wanted.Length) FilteredMaps.RemoveAt(FilteredMaps.Count - 1);
        if (selected is not null && FilteredMaps.Contains(selected)) Selected = selected;
        else if (Selected is null || !FilteredMaps.Contains(Selected)) Selected = FilteredMaps.FirstOrDefault();
        RebuildRail();
    }

    private void ShowLimiter(LimiterSettings settings)
    {
        for (var i = 0; i < 6; i++) LimiterGears[i].Rpm = (settings.GearLimits[i] * 32).ToString();
        LimiterHysteresis = (settings.Hysteresis * 32).ToString();
        LimiterMode = settings.IgnitionCut ? 1 : 0;
        LimiterEnabled = settings.Enabled;
    }

    public async Task SendLimiterAsync()
    {
        if (!HasVerifiedCatalogue || IsReadOnly) return;
        try
        {
            static byte Raw(string value)
            {
                if (!int.TryParse(value, out var rpm) || rpm < 0 || rpm > 8160 || rpm % 32 != 0)
                    throw new ArgumentException("RPM values must be multiples of 32, between 0 and 8160.");
                return (byte)(rpm / 32);
            }
            var settings = new LimiterSettings(LimiterGears.Select(g => Raw(g.Rpm)).ToArray(), Raw(LimiterHysteresis), LimiterMode == 1, LimiterEnabled);
            settings.Payload();
            await Act(session => session.SendLimiterAsync(settings), clearProblem: true);
        }
        catch (Exception error) when (error is ArgumentException or EditRefusedException) { Problem = error.Message; }
    }

    public void CopyLimiterToTune()
    {
        if (_tune.Document is not { } bin || _tune.History is not { } history
            || _session?.Last?.Limiter is not { Confirmed: true } sent)
        {
            Problem = "Send the limiter settings before copying them to Tune.";
            return;
        }
        var slot = _session?.ActiveSlot ?? 1;
        if (_session?.MapSwitch is not null && slot > 1 && OverlayMapSwitch.DetectInImage(bin.Image.Bytes) is null)
        {
            Problem = $"Nothing was copied: the open bin does not have the three-slot map switch, so Slot {slot} limiter hysteresis cannot be copied into it.";
            return;
        }
        if (LimiterInBin.Find(bin.Xdf, slot) is not { } items)
        {
            Problem = "The loaded XDF needs the manual gear limits, limiter hysteresis and cut-mode definitions. Nothing was copied.";
            return;
        }
        try
        {
            var label = _session?.MapSwitch is not null && slot > 1 ? $"Copy live limiter (Slot {slot})" : "Copy live limiter";
            LimiterInBin.Write(bin, history, items, sent with { Enabled = false, Confirmed = false, AppliedIgnitionCut = false }, label);
            var slotNote = _session?.MapSwitch is not null ? $" (Slot {slot})" : string.Empty;
            Problem = $"Copied the confirmed limiter settings{slotNote} to Tune: save the bin there.";
            if (!bin.Image.Bytes.Slice(OverlayContract.HeaderAddress & 0x7FFFF, 4).SequenceEqual("LTOV"u8))
                Problem += " This bin has no live overlay; flashing it removes live tuning.";
        }
        catch (Exception error) when (error is ArgumentException or EditRefusedException) { Problem = error.Message; }
    }

    private void StopSession()
    {
        AutoSend = false;
        _kept.Clear();
        ClearScalarEditors();
        _ticker?.Dispose();
        _ticker = null;
        _session = null;
        if (_page is not null)
        {
            _page.Changed -= OnPageChanged;
        }

        _page = null;
        _pageBin = null;
        _pageFlash = null;
        _pageSlot = 1;
        _history = null;
        BinDiffers = null;
        KeptForOtherFlash = null;
        PageRebuilt?.Invoke(this, EventArgs.Empty);
    }

    private void OnLineChanged(object? sender, EventArgs e) => _ = AttachLine(_live.Line);

    private void OnTuneChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(TuneViewModel.Document))
        {
            _ = AttachLine(_live.Line);
        }
    }

    private static string Describe(OverlayReason reason) => reason switch
    {
        OverlayReason.NotRunning => "the engine is not running",
        OverlayReason.TableOn => "the map is on",
        OverlayReason.NotLoaded => "the map is not in the ECU",
        OverlayReason.Integrity => "the complete table did not match its expected content (readback or CRC-32 failed)",
        OverlayReason.Leaner => "a λ cell is leaner than flashed",
        OverlayReason.EditLimit => "a cell exceeds the firmware's limit relative to flashed values (±8 raw for ignition/cams; 0 to +8 for AFR)",
        OverlayReason.Session => "the ECU's editing session changed; reconnect before sending another edit",
        OverlayReason.Revision => "the ECU has a different map revision; refresh before sending another edit",
        OverlayReason.Overlap or OverlayReason.Range => "it does not fit in the ECU's copy area",
        _ => reason.ToString(),
    };
}
