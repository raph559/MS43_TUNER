using MS43Logger.Core.LiveTuning;
using MS43Logger.Core.Tuning;

namespace MS43Logger.Mobile;

/// <summary>A Fun feature as the list shows it: why it is greyed (null when it is there) and what its switch reads.</summary>
public sealed record FunFeatureState(string Key, string Title, string? Unavailable, string SwitchText)
{
    public bool IsAvailable => Unavailable is null;
}

/// <summary>
/// The head unit's Fun tab, connected only: launch control, no-lift shift, rolling anti-lag, the hardcut, pops and the
/// downshift blip, edited on a live page and sent to the detected overlay. It follows the PC app's Fun and Live tuning tabs
/// (same session, same checks before a send, the main group sent last) with one difference: the page is built from the
/// ECU's own flash (the overlay's header and settings groups, read at detection) and the app's imported XDF, so no bin
/// file is needed in the car. Nothing reaches the ECU without Send, except the session putting back what was sent after
/// a stall or a key cycle, as on the PC.
/// </summary>
public sealed class FunController
{
    public static readonly IReadOnlyDictionary<string, string> Titles = new Dictionary<string, string>
    {
        [FunFeatures.LaunchControl] = "Launch control",
        [FunFeatures.NoLiftShift] = "No-lift shift",
        [FunFeatures.RollingAntiLag] = "Rolling anti-lag",
        [FunFeatures.Hardcut] = "Hardcut",
        [FunFeatures.Pops] = "Pops & Bangs",
        [FunFeatures.Blip] = "Downshift blip",
    };

    private readonly XdfDefinition _xdf;
    private readonly XdfCatalog _catalog;
    private readonly Func<IDs2Line, LiveTuningSession> _sessionFactory;
    private IDs2Line? _line;
    private LiveTuningSession? _session;
    private CalibrationDocument? _page;
    private EditHistory? _history;
    private IReadOnlyList<byte[]>? _flash;
    private int _pageSlot = 1;
    private byte[]? _lastHeader;
    private byte[]? _lastName;
    private IReadOnlyList<(int Offset, byte[] Bytes)>? _lastLinked;
    private int _attachments;
    private bool _ticking;
    private readonly Dictionary<string, IReadOnlyList<FieldEditor>> _fields = new();
    private readonly LiveEditStore? _store;
    private readonly Func<IReadOnlyDictionary<int, double>>? _speedPerRpm;
    private readonly Dictionary<int, byte[]?> _kept = new();

    /// <param name="store">
    /// Where the page's edits are kept between drives, in the PC app's own file format (live-edits.json), per map and
    /// against that map's flashed bytes. Null keeps nothing.
    /// </param>
    /// <param name="speedPerRpm">What the speedometer reads per rpm in each gear, from the speed calibration.</param>
    public FunController(XdfDefinition xdf, Func<IDs2Line, LiveTuningSession>? sessionFactory = null, LiveEditStore? store = null,
        Func<IReadOnlyDictionary<int, double>>? speedPerRpm = null)
    {
        _speedPerRpm = speedPerRpm;
        _xdf = xdf ?? throw new ArgumentNullException(nameof(xdf));
        _catalog = new XdfCatalog(xdf);
        _store = store;
        _sessionFactory = sessionFactory ?? (line => new LiveTuningSession(line));
        LimiterGears = Enumerable.Repeat(string.Empty, 6).ToArray();
    }

    /// <summary>Raised after anything the screen shows may have changed (a status, a send, an edit).</summary>
    public event EventHandler? Changed;

    /// <summary>Raised when the session stops (its link to the overlay failed): the logger should go quiet.</summary>
    public event EventHandler? SessionStopped;

    /// <summary>Raised when a stopped session is replaced by a new one on the line: the logger may talk to the overlay again.</summary>
    public event EventHandler? SessionRestarted;

    /// <summary>When and why the session last stopped ("12:19:03 The cable was disconnected."); null when it never has.</summary>
    public string? LastStop { get; private set; }

    /// <summary>How many times a stopped session was replaced since the app started.</summary>
    public int Restarts { get; private set; }

    /// <summary>
    /// How long after an attach ended the next one may start by itself, when the session stopped or the detection did
    /// not finish. Tests set it to 0.
    /// </summary>
    internal int RetryAfterMilliseconds { get; set; } = 3000;

    private bool _attaching;
    private long _attachEnded;

    /// <summary>The XDF built into the package; throws when built without it.</summary>
    public static XdfDefinition LoadBundledXdf()
    {
        var bytes = MobileDefinition.Bundled() ?? throw new FileNotFoundException("This build has no XDF of its own.");
        using var stream = new MemoryStream(bytes);
        return XdfDefinition.Load(stream, MobileDefinition.FileName);
    }

    /// <summary>Why nothing can be sent; null when the overlay is found and the page is ready.</summary>
    public string? ReadOnlyReason => (_line, _session) switch
    {
        (null, _) => "Not connected.",
        (_, null) => "Not connected.",
        (_, { IsStopped: true }) => $"The link to the overlay stopped: {_session!.Problem}",
        (_, { Detection.Problem: "not found" }) => "No live-tuning overlay on this ECU.",
        (_, { Detection.Problem: { } problem }) => problem,
        (_, { Detection: null }) => "Looking for the live-tuning overlay…",
        _ when _page is null => "Looking for the live-tuning overlay…",
        _ => null,
    };

    public bool IsLive => ReadOnlyReason is null;

    /// <summary>The last refusal, failure or note; null when the last action went through.</summary>
    public string? Problem { get; private set; }

    public OverlayStatus? Status => _line is null ? null : _session?.Last;

    public string? OverlayLabel => _session?.Detection?.Header?.Name;

    public MapSwitchInfo? MapSwitch => _session?.MapSwitch;

    public bool HasMapSwitch => MapSwitch is not null;

    public int ActiveSlot => _session?.ActiveSlot ?? 1;

    /// <summary>The ECU takes a slot change from the app.</summary>
    public bool OffersSlots => MapSwitch is { SupportsSelect: true };

    /// <summary>Nothing on this side stands in the way of one now; the ECU still has the last word.</summary>
    public bool CanSelectSlot => IsLive && SlotChange.CanSelect(MapSwitch, Status);

    public string SlotHint => SlotChange.Hint(MapSwitch, Status);

    public string SlotText => MapSwitch is { } mapSwitch ? $"Slot {ActiveSlot} of 3 · {mapSwitch.ModeLabel}" : string.Empty;

    /// <summary>The first gear's rev limit as flashed in this ECU, in rpm, for the dial's band; null until it is read.</summary>
    public double? FlashedRevLimit => _line is not null && _session?.Detection?.LimiterFlash is { GearLimits: [var first, ..] } ? first * 32 : null;

    /// <summary>"Firmware v10.4 found · engine running" or empty.</summary>
    public string LinkText => _line is not null && _session?.Detection?.Header is { } header
        ? $"{header.Title} found"
            + (HasMapSwitch ? $" · Slot {ActiveSlot}" : string.Empty)
            + (Status is { } status ? $" · engine {(status.Running ? "running" : "stopped")}" : string.Empty)
        : string.Empty;

    /// <summary>The live page: the ECU's flashed maps and groups with the edits made here.</summary>
    public CalibrationDocument? Page => _page;

    // ---- shared with the map editor (LiveMapsController): one session, one page and one history for both ----

    internal LiveTuningSession? Session => _session;

    internal EditHistory? History => _history;

    /// <summary>Every catalogue entry's bytes as the ECU's flash holds them, by index.</summary>
    internal IReadOnlyList<byte[]>? Flash => _flash;

    internal IDs2Line? Line => _line;

    /// <summary>The overlay's catalogue as the ECU announced it (the bundled one before the detection).</summary>
    internal IReadOnlyList<OverlayMap> Maps => Catalogue;

    internal XdfDefinition Xdf => _xdf;

    /// <summary>Raised when the page is built again (another flash, a first connect): what was read into the old one is gone.</summary>
    internal event EventHandler? PageRebuilt;
    internal event EventHandler? LineChanging;

    /// <summary>Says what an action of the map editor has to say, and tells the screens.</summary>
    internal void Notify(string? problem)
    {
        Problem = problem;
        Raise();
    }

    public IReadOnlyList<FunFeatureState> Features => FunFeatures.Order.Select(key =>
    {
        var why = Available(key) ? null : WhyUnavailable(key);
        return new FunFeatureState(key, Titles[key], why, why is null ? SwitchText(key) : "Unavailable");
    }).ToArray();

    /// <summary>The note the overlay gives for the feature's main group.</summary>
    public string? NoteOf(string key) => FunFeatures.MapIndexOf(key) is { } index ? MapOf(index)?.ScalarGroup?.Note : null;

    /// <summary>The fields of the feature's groups, main group first; empty without a page or for the hardcut.</summary>
    public IReadOnlyList<FieldEditor> FieldsOf(string key)
    {
        if (_page is not { } page || _history is not { } history || key == FunFeatures.Hardcut) return [];
        if (_fields.TryGetValue(key, out var built)) return built;
        var fields = new List<FieldEditor>();
        foreach (var index in FunFeatures.MapIndicesOf(key))
        {
            if (MapOf(index) is not { ScalarGroup: { } group } map || LiveScalarDefinitions.ConstantsFor(map, _xdf) is not { } constants) continue;
            for (var i = 0; i < group.Fields.Count; i++)
            {
                var constant = constants[i];
                if (constant.Title == "c_conf_nls" && _catalog.Choices(constant)?.All(choice => choice.Value != 2) == true)
                    constant = constant with { Description = constant.Description + "\n2: No Lift Shift activated when cruise control LED is active and clutch is pressed" };
                fields.Add(new FieldEditor(page, history, group.Fields[i].Label, constant, _catalog));
            }
        }
        return _fields[key] = fields;
    }

    /// <summary>Gear ratios to fill in for the blip: this car's own when its speed is calibrated, then by engine.</summary>
    public IReadOnlyList<GearRatioSet> RatioSets =>
        [.. new[] { GearRatioSet.FromCalibration(_speedPerRpm?.Invoke()) }.OfType<GearRatioSet>(), .. GearRatioSet.Engines];

    /// <summary>The set whose ratios the page holds, or -1 for others.</summary>
    public int RatioSetIndex => _page is not null && MapOf(OverlaySettings.BlipRatios) is { } map
        ? RatioSets.ToList().FindIndex(set => set.Matches(PageCopy(map))) : -1;

    /// <summary>Writes a set's ratios on the page, as one undo step; Send puts them in the ECU.</summary>
    public bool FillRatios(int index)
    {
        if (_page is not { } page || _history is not { } history || MapOf(OverlaySettings.BlipRatios) is not { } map
            || LiveScalarDefinitions.ConstantsFor(map, _xdf) is not { } constants || index < 0 || index >= RatioSets.Count) return false;
        var set = RatioSets[index];
        history.Apply(constants.Zip(set.Raw).Where(pair => pair.Second is not null)
            .Select(pair => TableEdits.SetConstantRaw(page, pair.First, pair.Second!.Value)).ToList(), $"Gear ratios: {set.Name}");
        Raise();
        return true;
    }

    /// <summary>The feature is live in the ECU: its main group is on.</summary>
    public bool IsOn(string key) => FunFeatures.MapIndexOf(key) is { } index && StateOf(index) == OverlayState.On;

    /// <summary>The A/B switch can act: the overlay found, the engine running, the main group in the ECU (sent).</summary>
    public bool CanSwitch(string key) => IsLive && Status is { Running: true }
        && FunFeatures.MapIndexOf(key) is { } index && StateOf(index) is OverlayState.Ready or OverlayState.On;

    /// <summary>Whether the page holds changes for the feature that the ECU does not have.</summary>
    public bool HasUnsent(string key) => _page is not null && _flash is { } flash && _session is { } session
        && Groups(key).Any(map => !PageCopy(map).AsSpan().SequenceEqual(
            session.SentCopy(map.Index) is { } sent && session.Intent(map.Index) != MapIntent.None ? sent : flash[map.Index]));

    /// <summary>"Slot 2" for a feature the slots have of their own, "Shared" for one they share; empty without a map switch.</summary>
    public string SlotScopeOf(string key) => MapSwitch is not { } mapSwitch ? string.Empty
        : key == FunFeatures.Hardcut || Groups(key).Any(mapSwitch.Slots.IsSwitched) ? $"Slot {ActiveSlot}" : "Shared";

    /// <summary>"LIVE", "Sent, off" or "As flashed", with "unsent changes" when the page differs.</summary>
    public string StateText(string key)
    {
        if (key == FunFeatures.Hardcut) return LimiterState;
        var state = FunFeatures.MapIndexOf(key) is { } index ? StateOf(index) : null;
        return (state switch { null or OverlayState.Free => "As flashed", OverlayState.On => "LIVE", _ => "Sent, off" })
            + (HasUnsent(key) ? " · unsent changes" : string.Empty);
    }

    // ---- connection ----

    /// <summary>
    /// Starts or moves the session onto <paramref name="line"/>; null (a drop, a disconnect) keeps the session and the
    /// page, read-only. A new line detects again before anything is sent, and puts back what had been sent.
    /// </summary>
    public async Task AttachAsync(IDs2Line? line)
    {
        LineChanging?.Invoke(this, EventArgs.Empty);
        var attachment = ++_attachments;
        _line = line;
        if (line is null)
        {
            Raise();
            return;
        }

        _attaching = true;
        try
        {
            if (_session is null || _session.IsStopped)
            {
                // A stopped session never sends again, by design. A new one starts from what the ECU holds: it reads,
                // adopts the copies that are there, and switches nothing on by itself.
                var restarted = _session is not null;
                _session = _sessionFactory(line);
                _session.Stopped += (_, error) =>
                {
                    LastStop = $"{DateTime.Now:HH:mm:ss} {error.Message}";
                    SessionStopped?.Invoke(this, EventArgs.Empty);
                };
                _shownProblem = null;
                if (restarted)
                {
                    Restarts++;
                    Problem = null;
                    SessionRestarted?.Invoke(this, EventArgs.Empty);
                }
            }
            else
            {
                await _session.RebindAsync(line);
                if (attachment != _attachments) return;
            }

            var session = _session;
            Raise();
            try
            {
                var detection = await session.StartAsync();
                if (attachment != _attachments) return;
                if (detection.Problem is null)
                {
                    var (header, name, linked) = await Task.Run(() => (line.Read(OverlayContract.HeaderAddress, 16), line.Read(CalibrationNameAddress, 16),
                        LinkedConstants.Select(data => (Offset: BinImage.ToOffset(data.Address!.Value),
                            Bytes: line.Read(BinImage.ToOffset(data.Address!.Value), data.Count * data.ElementBytes))).ToArray()));
                    if (attachment != _attachments) return;
                    _lastHeader = header;
                    _lastName = name;
                    _lastLinked = linked;
                    var built = _page is null || _flash is null || _pageSlot != detection.ActiveSlot || !SameFlash(_flash, detection.Flash);
                    if (built) BuildPage(detection, header, name, linked);
                    await session.TickAsync();
                    if (attachment != _attachments) return;
                    SyncPageIfSlotChanged();
                    if (built) AdoptWhatTheEcuHolds(session);
                }
            }
            catch (Exception error)
            {
                Problem = error.Message;
            }
        }
        finally
        {
            // A newer attach owns the flag: this one only ends it when it is still the latest.
            if (attachment == _attachments)
            {
                _attaching = false;
                _attachEnded = Environment.TickCount64;
            }
        }

        Raise();
    }

    /// <summary>
    /// One keep-alive: the host calls it every second while connected. When the session has stopped, or the detection
    /// did not finish (a frame lost on the way), it starts again on the same line a few seconds later, so one bad
    /// moment on the cable does not leave Fun and Live tuning dead until the app is restarted.
    /// </summary>
    public async Task TickAsync()
    {
        if (_line is { } line && !_attaching && (_session is null || _session.IsStopped || _session.Detection is null)
            && Environment.TickCount64 - _attachEnded >= RetryAfterMilliseconds)
        {
            await AttachAsync(line);
            return;
        }

        if (_session is not { } session || _ticking || _line is null || _page is null) return;
        _ticking = true;
        try
        {
            await session.TickAsync();
        }
        finally
        {
            _ticking = false;
        }

        SyncPageIfSlotChanged();
        if (session.Problem is { } problem && problem != _shownProblem)
        {
            Problem = problem;
            _shownProblem = problem;
        }
        Raise();
    }

    private string? _shownProblem;

    // ---- actions ----

    /// <summary>
    /// Sends every group of the feature once all of them pass the checks, the main group (its switch) last, so a refusal
    /// never leaves the feature on with settings it was not sent with. True when every group went live.
    /// </summary>
    public async Task<bool> SendAsync(string key)
    {
        if (!IsLive || _session is not { } session || _flash is not { } flash)
        {
            Problem = "Not sent: the ECU link is not ready for live edits.";
            Raise();
            return false;
        }

        var groups = Groups(key);
        if (groups.Count == 0) { Problem = "Nothing to send for this feature."; Raise(); return false; }
        foreach (var map in groups)
        {
            if (LiveScalarDefinitions.ConstantsFor(map, _xdf) is null)
            {
                Problem = "This item needs complete matching definitions in the imported XDF. Nothing was sent.";
                Raise();
                return false;
            }
            var copy = PageCopy(map);
            if (OverlaySettings.ValidateCopy(map.Index, copy, flash[map.Index]) is not null)
            {
                Problem = (OverlaySettings.Refusal(map.Index, copy)
                    ?? "The settings contain an unsupported activation mode or change a neighbouring calibration byte") + ". Nothing was sent.";
                Raise();
                return false;
            }
        }

        var live = new List<string>();
        foreach (var map in groups.Reverse())
        {
            var copy = PageCopy(map);
            string? failure = null;
            var slotBefore = ActiveSlot;
            try
            {
                var result = await session.SendAsync(map.Index, copy);
                SyncPageIfSlotChanged();
                if (result.Refused is { } reason)
                    failure = ActiveSlot != slotBefore && session.Problem is { } slotMsg ? slotMsg : $"The ECU refused: {Describe(reason)}.";
                else if (result.FreeFirst is not null) failure = session.Problem ?? "It does not fit in the ECU's copy area.";
            }
            catch (TimeoutException) { failure = "The ECU did not answer. Try again."; }
            catch (InvalidDataException) { failure = "The ECU's reply was not understood. Try again."; }
            catch (Exception error) { failure = session.Problem ?? error.Message; }

            if (failure is not null)
            {
                Problem = live.Count == 0 ? failure
                    : $"{failure} {string.Join(" and ", live)} went live; the rest, the switch included, was not sent.";
                Raise();
                return false;
            }
            live.Add(map.ScalarGroup?.Title ?? map.Key);
        }

        Problem = null;
        Raise();
        return true;
    }

    /// <summary>The feature's A/B: every sent group on (the live settings) or off (the flashed ones).</summary>
    public async Task SetOnAsync(string key, bool on)
    {
        if (_session is not { } session || !IsLive) return;
        foreach (var map in Groups(key).Where(map => StateOf(map.Index) is OverlayState.Ready or OverlayState.On))
        {
            try
            {
                if (await session.SetOnAsync(map.Index, on) is { } reason)
                {
                    Problem = $"The ECU refused: {Describe(reason)}.";
                    break;
                }
                Problem = null;
            }
            catch (Exception error) when (error is TimeoutException or InvalidDataException or InvalidOperationException)
            {
                Problem = error is TimeoutException ? "The ECU did not answer. Try again." : session.Problem ?? error.Message;
                break;
            }
        }
        Raise();
    }

    public bool Undo() { var done = IsLive && _history?.Undo() == true; Raise(); return done; }

    public bool Redo() { var done = IsLive && _history?.Redo() == true; Raise(); return done; }

    // ---- hardcut ----

    /// <summary>The six gear limits in rpm, as typed (multiples of 32, up to 8160).</summary>
    public string[] LimiterGears { get; }

    public string LimiterHysteresis { get; set; } = string.Empty;

    /// <summary>0: fuel cut, 1: ignition cut.</summary>
    public int LimiterMode { get; set; }

    public bool LimiterEnabled { get; set; }

    /// <summary>The live limiter holds the limits of an automatic gearbox (firmware 0.7 on).</summary>
    public bool LimiterIsAutomatic => _session?.Detection?.Automatic == true;

    public string LimiterState
    {
        get
        {
            if (Status?.Limiter is not { } hard) return string.Empty;
            var flashCut = _session?.Detection?.LimiterFlash?.IgnitionCut ?? hard.AppliedIgnitionCut;
            return (hard.Enabled ? "Live settings on" : "Flashed settings") + $" · now {(hard.AppliedIgnitionCut ? "ignition" : "fuel")} cut"
                + (hard.AppliedIgnitionCut != (hard.Enabled ? hard.IgnitionCut : flashCut) ? " · mode change waits for the limiter to release" : string.Empty);
        }
    }

    public async Task SendLimiterAsync()
    {
        if (_session is not { } session || !IsLive) { Problem = "Not sent: the ECU link is not ready for live edits."; Raise(); return; }
        try
        {
            static byte Raw(string value)
            {
                if (!int.TryParse(value?.Trim(), out var rpm) || rpm < 0 || rpm > 8160 || rpm % 32 != 0)
                    throw new ArgumentException("RPM values must be multiples of 32, between 0 and 8160.");
                return (byte)(rpm / 32);
            }

            var settings = new LimiterSettings(LimiterGears.Select(Raw).ToArray(), Raw(LimiterHysteresis), LimiterMode == 1, LimiterEnabled);
            settings.Payload();
            var slotBefore = ActiveSlot;
            var refused = await session.SendLimiterAsync(settings);
            SyncPageIfSlotChanged();
            Problem = refused is { } reason
                ? (ActiveSlot != slotBefore && session.Problem is { } slotMsg ? slotMsg : $"The ECU refused: {Describe(reason)}.")
                : null;
        }
        catch (Exception error) when (error is ArgumentException or EditRefusedException) { Problem = error.Message; }
        catch (TimeoutException) { Problem = "The ECU did not answer. Try again."; }
        catch (Exception error) when (error is InvalidDataException or InvalidOperationException) { Problem = session.Problem ?? error.Message; }
        Raise();
    }

    /// <summary>Asks the ECU to run slot 1, 2 or 3; true when it took it.</summary>
    public async Task<bool> SelectSlotAsync(int slot)
    {
        if (_session is not { } session || !IsLive || !OffersSlots)
        {
            Problem = "This ECU's firmware does not let the app change the slot.";
            Raise();
            return false;
        }

        string? failure = null;
        try
        {
            if (await session.SelectSlotAsync(slot) is not null) _shownProblem = failure = session.Problem;
            SyncPageIfSlotChanged();
        }
        catch (TimeoutException) { failure = "The ECU did not answer. Try again."; }
        catch (Exception error) when (error is InvalidDataException or InvalidOperationException or ArgumentOutOfRangeException) { failure = session.Problem ?? error.Message; }
        Problem = failure;
        Raise();
        return failure is null;
    }

    internal void SyncPageIfSlotChanged()
    {
        if (_session?.Detection is not { Problem: null } detection || _page is null || _lastHeader is null || _lastName is null || _lastLinked is null)
            return;
        if (_pageSlot == detection.ActiveSlot && _flash is not null && SameFlash(_flash, detection.Flash))
            return;
        BuildPage(detection, _lastHeader, _lastName, _lastLinked);
    }

    // ---- internals ----

    /// <summary>Where the calibration's name sits ("ca43X001.DAT"): the page takes its firmware from it, as a bin does.</summary>
    private const int CalibrationNameAddress = 0x70040;

    private IReadOnlyList<XdfData>? _linkedConstants;

    /// <summary>
    /// The constants other items' equations link to: the stoichiometric ratios the AFR target maps are shown with
    /// (their cells times c_af_stoich). Without their bytes on the page those maps would read 0 in every cell.
    /// </summary>
    private IReadOnlyList<XdfData> LinkedConstants => _linkedConstants ??= _xdf.Tables
        .SelectMany(table => new[] { table.Z.Math, table.X.Math, table.Y.Math })
        .Concat(_xdf.Constants.Select(constant => constant.Math))
        .SelectMany(math => math.Variables)
        .Where(variable => variable.Kind == XdfVariableKind.Link && variable.LinkId is not null)
        .Select(variable => _xdf.FindConstantById(variable.LinkId!.Value)?.Data)
        .OfType<XdfData>()
        .Where(data => data.IsSupported && data.Address is not null)
        .DistinctBy(data => data.Address)
        .ToArray();

    private void BuildPage(OverlayDetection detection, byte[] header, byte[] name, IReadOnlyList<(int Offset, byte[] Bytes)> linked)
    {
        // The ECU's own bytes where the page is read: the overlay header (the choices depend on it), the calibration's
        // name (the engine's position on a map needs the firmware's input map), the constants that equations link to,
        // and every catalogue entry as flashed (last, so nothing else lands on a map). The rest of the image is never
        // read or sent.
        var bytes = new byte[BinImage.Size];
        header.CopyTo(bytes, OverlayContract.HeaderAddress & 0x7FFFF);
        name.CopyTo(bytes, CalibrationNameAddress);
        foreach (var (offset, constant) in linked) constant.CopyTo(bytes, offset);
        foreach (var map in Catalogue) detection.Flash[map.Index].CopyTo(bytes, map.Address & 0x7FFFF);
        if (_page is not null) _page.Changed -= OnPageChanged;
        _page = CalibrationDocument.FromParts(_xdf, BinImage.FromBytes(bytes, "ecu"), null);
        _history = new EditHistory(_page);
        _flash = detection.Flash;
        _pageSlot = detection.ActiveSlot;
        _fields.Clear();
        RestoreKeptEdits(detection.Flash);
        _page.Changed += OnPageChanged;
        if (detection.LimiterFlash is { } limiter) ShowLimiter(limiter);
        _limiterAdopted = false;
        PageRebuilt?.Invoke(this, EventArgs.Empty);
    }

    private bool _limiterAdopted;

    /// <summary>
    /// How many maps and settings groups came back from the kept edits when the page was last built: they are on the
    /// page, not in the ECU, until they are sent again.
    /// </summary>
    public int RestoredCount { get; private set; }

    /// <summary>Why the edits could not be kept, when the last save failed; null otherwise.</summary>
    public string? KeepProblem { get; private set; }

    private string KeepKey(OverlayMap map, byte[] flash) => OverlayMapSwitch.KeepKey(map, flash, MapSwitch, _pageSlot);

    /// <summary>
    /// Edits are kept per map, against that map's flashed bytes: after another bin is flashed, the edits of the maps it
    /// did not change come back, and those of the maps it did stay in the file under their old flash, never applied.
    /// </summary>
    private void RestoreKeptEdits(IReadOnlyList<byte[]> flash)
    {
        _kept.Clear();
        RestoredCount = 0;
        if (_store is null || _page is not { } page) return;
        foreach (var map in Catalogue.Where(map => !map.Reserved))
        {
            if (!_store.Load(KeepKey(map, flash[map.Index])).TryGetValue(map.Key, out var copy) || copy.Length != map.Bytes
                || copy.AsSpan().SequenceEqual(flash[map.Index])) continue;
            for (var i = 0; i < copy.Length; i++)
                page.Image.WriteElement(new XdfData(map.Address + i, 8, false, true, 1, 1, null), 0, copy[i]);
            _kept[map.Index] = copy;
            RestoredCount++;
        }
    }

    /// <summary>Keeps what changed: one write of the file for every map whose page copy is no longer what the file holds.</summary>
    private void OnPageChanged(object? sender, EventArgs e)
    {
        if (_store is null || _page is null || _flash is not { } flash) return;
        var changed = new List<(string, IReadOnlyDictionary<string, byte[]>)>();
        foreach (var map in Catalogue.Where(map => !map.Reserved))
        {
            var copy = PageCopy(map);
            var edit = copy.AsSpan().SequenceEqual(flash[map.Index]) ? null : copy;
            var kept = _kept.GetValueOrDefault(map.Index);
            if (edit is null ? kept is null : kept is not null && edit.AsSpan().SequenceEqual(kept)) continue;
            changed.Add((KeepKey(map, flash[map.Index]), edit is null ? new Dictionary<string, byte[]>() : new Dictionary<string, byte[]> { [map.Key] = edit }));
            _kept[map.Index] = edit;
        }
        if (changed.Count == 0) return;
        try
        {
            _store.SaveMany(changed);
            KeepProblem = null;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            KeepProblem = $"The edits could not be kept: {error.Message}";
            _kept.Clear();
        }
    }

    /// <summary>
    /// A map or group the ECU already holds (the app was restarted, or the laptop sent it) shows as the ECU holds it, as the PC's
    /// live page does: the fields then read what a Send or the switch would act on, not the flashed values.
    /// </summary>
    private void AdoptWhatTheEcuHolds(LiveTuningSession session)
    {
        if (_page is not { } page || _flash is not { } flash) return;
        var adopted = false;
        foreach (var map in Catalogue.Where(map => !map.Reserved))
        {
            if (session.SentCopy(map.Index) is not { } held || held.Length != map.Bytes || held.AsSpan().SequenceEqual(flash[map.Index])) continue;
            // An edit kept from before stays: what the ECU holds is adopted only where the page has none, as on the PC.
            if (!PageCopy(map).AsSpan().SequenceEqual(flash[map.Index])) continue;
            for (var i = 0; i < held.Length; i++)
                page.Image.WriteElement(new XdfData(map.Address + i, 8, false, true, 1, 1, null), 0, held[i]);
            adopted = true;
        }
        if (adopted) page.RaiseChanged();
    }

    private void Raise()
    {
        if (!_limiterAdopted && Status?.Limiter is { Confirmed: true } live)
        {
            ShowLimiter(live);
            _limiterAdopted = true;
        }
        Changed?.Invoke(this, EventArgs.Empty);
    }

    private void ShowLimiter(LimiterSettings settings)
    {
        for (var i = 0; i < 6; i++) LimiterGears[i] = (settings.GearLimits[i] * 32).ToString();
        LimiterHysteresis = (settings.Hysteresis * 32).ToString();
        LimiterMode = settings.IgnitionCut ? 1 : 0;
        LimiterEnabled = settings.Enabled;
    }

    private IReadOnlyList<OverlayMap> Catalogue => _session?.Detection?.Catalogue ?? OverlayCatalogue.Maps;

    private OverlayMap? MapOf(int index) => Catalogue.FirstOrDefault(map => map.Index == index && !map.Reserved);

    private IReadOnlyList<OverlayMap> Groups(string key) =>
        FunFeatures.MapIndicesOf(key).Select(MapOf).OfType<OverlayMap>().ToArray();

    private OverlayState? StateOf(int index) => Status is { } status && index < status.Tables.Count ? status.Tables[index].State : null;

    private bool Available(string key)
    {
        if (!IsLive) return false;
        if (key == FunFeatures.Hardcut) return _session?.Detection?.LimiterFlash is not null;
        return FunFeatures.MapIndexOf(key) is { } index && MapOf(index) is { } map && LiveScalarDefinitions.ConstantsFor(map, _xdf) is not null;
    }

    private string WhyUnavailable(string key)
    {
        if (ReadOnlyReason is { } why) return why;
        if (key == FunFeatures.Hardcut) return "The ECU's overlay has no live limiter.";
        return "The imported XDF and the ECU's overlay do not agree on these settings.";
    }

    private string SwitchText(string key)
    {
        if (_page is not { } page) return string.Empty;
        if (key == FunFeatures.Hardcut)
            return Status?.Limiter is { } hard ? (hard.AppliedIgnitionCut ? "Ignition cut" : "Fuel cut") : LimiterMode == 1 ? "Ignition cut" : "Fuel cut";
        if (FunFeatures.MapIndexOf(key) is not { } index || MapOf(index) is not { } map) return string.Empty;
        var value = page.Image.Bytes[map.Address & 0x7FFFF];
        if (key is FunFeatures.Pops or FunFeatures.Blip && OverlayTriggers.Pops.FirstOrDefault(t => t.Value == value) is { Short: { } named })
            return named;
        if (OverlayTriggers.For(index, OverlayProtocol.HasLaunchContact(page.Image.Bytes)).FirstOrDefault(t => t.Value == value) is { Short: { } trigger }) return trigger;
        return value switch { 0 => "Off", 1 => "On", 2 => "Cruise", _ => value.ToString() };
    }

    private byte[] PageCopy(OverlayMap map) => _page!.Image.Bytes.Slice(map.Address & 0x7FFFF, map.Bytes).ToArray();

    private static bool SameFlash(IReadOnlyList<byte[]> a, IReadOnlyList<byte[]> b) =>
        a.Count == b.Count && a.Zip(b).All(pair => pair.First.AsSpan().SequenceEqual(pair.Second));

    public static string Describe(OverlayReason reason) => OverlayRefusals.Of(reason);
}
