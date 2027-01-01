namespace MS43Logger.Core.LiveTuning;

/// <summary>
/// What detection found: the header, the supported maps' bytes as the ECU's flash holds them, and the problem when the
/// overlay is not there ("not found"), is an unsupported version, or is not the one this app knows ("not understood").
/// </summary>
/// <param name="Automatic">
/// The live limiter holds the limits of an automatic gearbox: firmware 0.7 on, with an ECU that has one on its CAN bus.
/// </param>
public sealed record OverlayDetection(OverlayHeader? Header, IReadOnlyList<byte[]> Flash, string? Problem,
    IReadOnlyList<OverlayMap>? Catalogue = null, LimiterSettings? LimiterFlash = null,
    MapSwitchInfo? MapSwitch = null, int ActiveSlot = 1, bool Automatic = false);

/// <summary>A send's outcome: null and null when the map is live; else the refusal, or the map to free first when it does not fit.</summary>
public sealed record SendResult(OverlayReason? Refused, int? FreeFirst);

/// <summary>
/// Talks to the live-tuning overlay over a DS2 line. Detection reads only (DS2 command 06); every other call sends
/// 0x6D, so it is for an ECU whose detection found the overlay. Any other version is refused at detection.
/// </summary>
public sealed class OverlayClient(IDs2Line line)
{
    private readonly IDs2Line _line = line ?? throw new ArgumentNullException(nameof(line));
    private byte[][]? _flash;
    private LimiterSettings? _limiterFlash;
    private MapSwitchInfo? _mapSwitch;
    private int _activeSlot = 1;
    private bool _automatic;
    private OverlaySessionClient? _client;
    private IReadOnlyList<OverlayMap> _maps = OverlayCatalogue.Maps;
    private OverlayStatus? _raw, _view;
    private readonly Dictionary<int, byte[]> _zones = new();

    /// <summary>Detected three-slot map-switch extension, or null on standard overlays.</summary>
    public MapSwitchInfo? MapSwitch => _mapSwitch;

    /// <summary>The active calibration slot (1..3) whose flashed baselines this client currently holds.</summary>
    public int ActiveSlot => _activeSlot;

    /// <summary>Reads the header, verified catalogue and flashed maps. Sends no 0x6D.</summary>
    public OverlayDetection Detect()
    {
        _flash = null;
        _limiterFlash = null;
        _mapSwitch = null;
        _activeSlot = 1;
        _client = null;
        _raw = _view = null;
        _zones.Clear();
        var headerBytes = _line.Read(OverlayContract.HeaderAddress, 16);
        var header = OverlayHeader.Parse(headerBytes);
        if (header is null)
        {
            return new OverlayDetection(null, Array.Empty<byte[]>(), "not found");
        }

        if (!OverlayProtocol.IsCurrent(header))
        {
            return new OverlayDetection(header, Array.Empty<byte[]>(), Outdated(header));
        }

        if (headerBytes[14] != OverlayProtocol.MagicLow(header) || headerBytes[15] != 0xC0)
            return new OverlayDetection(header, Array.Empty<byte[]>(), "not understood");

        _maps = OverlayCatalogue.For(header);

        var list = header.CodeStart >= 0xB554 && header.CodeEnd > header.CodeStart
            && header.DataEnd <= 0x10000 && header.DataEnd - header.CodeEnd >= _maps.Count * 8
            && header.TableCount == _maps.Count
            ? OverlayHeader.ParseTableList(_line.Read(0x0C0000 + header.CodeEnd, _maps.Count * 8))
            : Array.Empty<(int, int, int)>();
        if (!list.Select(t => (t.Address, t.Bytes, t.Flags)).SequenceEqual(_maps.Select(m => (m.Address, m.Bytes, m.Flags))))
        {
            return new OverlayDetection(header, Array.Empty<byte[]>(), "not understood");
        }

        _mapSwitch = OverlayMapSwitch.Detect(_line, header, out var switchProblem);
        if (switchProblem is not null)
        {
            return new OverlayDetection(header, Array.Empty<byte[]>(), switchProblem);
        }

        // Up to 0.6.5 the live limiter only serves the manual gearbox, and the ECU ignores it with an automatic one.
        _automatic = header is { Version: OverlayProtocol.VeVersion, Minor: >= 5 } && (_line.Read(GearboxAddress, 1)[0] & 1) != 0;
        if (_mapSwitch is { } mapSwitch)
        {
            header = header with { HasMapSwitch = true };
            _activeSlot = OverlayMapSwitch.ReadSlot(_line, mapSwitch);
            _flash = OverlayMapSwitch.ReadAllFlash(_line, _maps, mapSwitch, _activeSlot);
        }
        else
        {
            var flash = new byte[_maps.Count][];
            for (var i = 0; i < _maps.Count; i++)
                flash[i] = OverlayZones.IsZone(i)
                    ? flash[OverlayZones.VeOf(i)].AsSpan(0, _maps[i].Bytes).ToArray()
                    : _line.Read(_maps[i].Address, _maps[i].Bytes);
            _flash = flash;
        }

        _limiterFlash = OverlayMapSwitch.ReadLimiterFlash(_line, _mapSwitch, _activeSlot, _automatic);
        _client = new OverlaySessionClient(_line, header.Version, _maps, OverlayLayout.For(header), _mapSwitch is null ? null : _activeSlot);
        return new OverlayDetection(header, CloneFlash(), null, _maps, _limiterFlash, _mapSwitch, _activeSlot, _automatic);
    }

    /// <summary>What the ECU learned from the CAN bus: bit 0 is set with an automatic gearbox (FD9C).</summary>
    private const int GearboxAddress = 0x00FD9C;

    /// <summary>The refusal for an overlay of an unsupported version: the app sends it nothing.</summary>
    public static string Outdated(OverlayHeader header) =>
        $"The ECU runs {header.Name}; this app works with {OverlayProtocol.Labels} only. "
        + $"Flash firmware {OverlayProtocol.Label} to tune live. No live commands will be sent.";

    /// <summary>
    /// The ECU's live status. On firmware 0.4, a VE whose zone holds its edits shows the active zone's state, with the
    /// CRC of the 512 bytes rebuilt from the flash and the zone, <see cref="OverlayEntry.ViaZone"/> set and its active
    /// <see cref="OverlayEntry.ZoneId"/>; the zone keeps its own entry, which is what holds the RAM.
    /// </summary>
    public OverlayStatus Status()
    {
        var raw = Client().Status();
        if (_mapSwitch is { } mapSwitch)
            raw = raw with { ActiveSlot = OverlayMapSwitch.ReadSlot(_line, mapSwitch) };
        return View(raw);
    }

    /// <summary>Re-reads the flashed baselines and the limiter of <paramref name="slot"/> and binds future sessions to it.</summary>
    public (IReadOnlyList<byte[]> Flash, LimiterSettings LimiterFlash, int ActiveSlot) RefreshSlot(int slot)
    {
        if (_mapSwitch is not { } mapSwitch || _flash is null)
            throw new InvalidOperationException("No three-slot map-switch overlay was detected on this ECU.");
        OverlayMapSwitch.ValidateSlot(slot);
        OverlayMapSwitch.RefreshSwitchedFlash(_line, _maps, _flash, mapSwitch, slot);
        _limiterFlash = OverlayMapSwitch.ReadLimiterFlash(_line, mapSwitch, slot, _automatic);
        _activeSlot = slot;
        _zones.Clear();
        _raw = _view = null;
        var client = Client();
        client.ResetSession();
        client.ExpectedSlot = slot;
        return (CloneFlash(), _limiterFlash, _activeSlot);
    }

    /// <summary>Selects <paramref name="slot"/> via <c>6D 0D</c>, on a build that <see cref="MapSwitchInfo.SupportsSelect"/>.</summary>
    public OverlayReason? SelectSlot(int slot)
    {
        if (_mapSwitch is not { SupportsSelect: true } mapSwitch)
            throw new InvalidOperationException("This ECU's firmware does not let the app change the slot.");
        OverlayMapSwitch.ValidateSlot(slot);
        var refused = Client().SelectSlot(slot, () => OverlayMapSwitch.ReadSlot(_line, mapSwitch));
        if (refused is not null) return refused;
        RefreshSlot(slot);
        return null;
    }

    internal (IReadOnlyList<byte[]> Flash, LimiterSettings? LimiterFlash, int ActiveSlot) CurrentSlotState() =>
        (CloneFlash(), _limiterFlash, _activeSlot);

    private byte[][] CloneFlash() => _flash!.Select(bytes => (byte[])bytes.Clone()).ToArray();

    private OverlayStatus View(OverlayStatus raw)
    {
        _raw = raw;
        if (!OverlayZones.HasZones(raw))
        {
            _view = raw;
            return raw;
        }
        var tables = raw.Tables.ToArray();
        for (var i = 0; i < OverlayZones.VeCount; i++)
        {
            var ve = OverlayZones.VeFirst + i;
            if (tables[ve].State != OverlayState.Free || OverlayZones.ActiveZoneOf(ve, raw) is not { } zone)
                continue;
            // A Loaded zone holds whatever its load or an interrupted send left: it has no content to show yet.
            var crc = tables[zone].State == OverlayState.Loaded || ZoneBytes(zone, tables[zone]) is not { } bytes ? 0
                : OverlayContract.Crc32(OverlayZones.Expand(bytes, _flash![ve]));
            tables[ve] = tables[zone] with { ContentCrc32 = crc, ViaZone = true, ZoneId = zone };
        }
        _view = raw with { Tables = tables };
        return _view;
    }

    /// <summary>
    /// The bytes of a confirmed zone (Ready or On): the last ones sent while the ECU's CRC matches them, else read back
    /// and checked against that CRC. Null for a Loaded zone or one whose bytes do not match: nothing in it can be trusted.
    /// </summary>
    private byte[]? ZoneBytes(int zone, OverlayEntry entry)
    {
        if (entry.State is not (OverlayState.On or OverlayState.Ready)) return null;
        if (_zones.TryGetValue(zone, out var known) && OverlayContract.Crc32(known) == entry.ContentCrc32) return known;
        var read = _line.Read(OverlayMemory.Physical(entry.Offset, Layout), OverlayZones.BytesOf(zone));
        if (OverlayContract.Crc32(read) != entry.ContentCrc32) return null;
        _zones[zone] = read;
        return read;
    }

    /// <summary>The ECU's own entries behind <paramref name="current"/>: the last read when it is that read's view, else a fresh read.</summary>
    private OverlayStatus Raw(OverlayStatus current)
    {
        if (_raw is not null && (ReferenceEquals(current, _view) || ReferenceEquals(current, _raw))) return _raw;
        Status();
        return _raw!;
    }

    /// <summary>
    /// Puts <paramref name="copy"/> live: an active map is patched in checked eight-byte groups; a free one is loaded,
    /// written, read back and switched on with its CRC.
    /// </summary>
    public SendResult Send(int table, byte[] copy, byte[] flash, OverlayStatus current)
    {
        var client = Client();
        if (_mapSwitch is not null && current.ActiveSlot != _activeSlot)
            throw new InvalidDataException($"The ECU switched to Slot {current.ActiveSlot}. Reload the active slot before sending.");
        if (table < 0 || table >= _maps.Count || copy.Length != _maps[table].Bytes
            || !_flash![table].AsSpan().SequenceEqual(flash) || current.Version != client.Version
            || current.Tables.Count != _maps.Count)
        {
            throw new ArgumentException("The table, flashed baseline, size or overlay version is invalid.");
        }

        // An entry its catalogue reserves (139 before firmware 0.7) is never sent, whatever the copy holds.
        if (_maps[table].Reserved) return new SendResult(OverlayReason.Range, null);
        if (OverlaySettings.ValidateCopy(table, copy, flash) is { } invalid)
            return new SendResult(invalid, null);

        if (OverlayZones.HasZones(current) && OverlayZones.IsVe(table))
            return SendVe(table, (byte[])copy.Clone(), (byte[])flash.Clone(), Raw(current));
        return client.Send(table, (byte[])copy.Clone(), (byte[])flash.Clone(), current);
    }

    /// <summary>
    /// A VE on firmware 0.4: 0..8 edited squares go to the smallest zone tier fitting them (2, 4, 6 or 8 squares) while
    /// keeping an already-large-enough zone in place; > 8 squares promote to the full 512 B copy. Promotions switch the
    /// larger tier On before freeing smaller ones when room allows, and keep the old zone intact if RAM cannot fit.
    /// </summary>
    private SendResult SendVe(int table, byte[] copy, byte[] flash, OverlayStatus raw)
    {
        var client = Client();
        var full = raw.Tables[table];
        var activeZones = OverlayZones.ActiveZonesOf(table, raw);

        if (full.State != OverlayState.Free)
        {
            var r = client.Send(table, copy, flash, raw);
            if (r is { Refused: null, FreeFirst: null } && activeZones.Count > 0) DropZones(activeZones, raw);
            return ForVe(r);
        }

        var changed = OverlayZones.ChangedSquares(copy, flash).Count;
        var needTier = OverlayZones.TierForSquares(changed);

        if (needTier is not { } minTier)
        {
            if (activeZones.Count == 0 || OverlayMemory.Place(table, raw) is not null)
            {
                var r = client.Send(table, copy, flash, raw);
                if (r is { Refused: null, FreeFirst: null } && activeZones.Count > 0) DropZones(activeZones, raw);
                return ForVe(r);
            }
            var without = Without(raw, activeZones);
            if (OverlayMemory.Place(table, without) is null)
                return ForVe(new SendResult(OverlayReason.Overlap, OverlayMemory.FreeFirst(table, without)));
            DropZones(activeZones, raw);
            return ForVe(client.Send(table, copy, flash, client.Status()));
        }

        var held = activeZones.Count > 0 ? activeZones[0] : -1;
        if (held >= 0 && OverlayZones.TierOf(held) >= minTier)
        {
            var (step, final) = OverlayZones.Encode(copy, flash, ZoneBytes(held, raw.Tables[held]), OverlayZones.SlotsOf(held))!.Value;
            if (step is not null)
            {
                var first = client.Send(held, step, _flash![held], raw);
                if (first.Refused is not null || first.FreeFirst is not null) return ForVe(first);
                _zones[held] = step;
                raw = client.Status();
            }
            var sent = client.Send(held, final, _flash![held], raw);
            if (sent is { Refused: null, FreeFirst: null })
            {
                _zones[held] = final;
                if (activeZones.Count > 1) DropZones(activeZones.Skip(1).ToArray(), raw);
            }
            return ForVe(sent);
        }

        var target = OverlayZones.ZoneId(table, minTier);
        var (_, encodedFinal) = OverlayZones.Encode(copy, flash, null, OverlayZones.SlotsOf(target))!.Value;
        if (activeZones.Count == 0 || OverlayMemory.Place(target, raw) is not null)
        {
            var sent = client.Send(target, encodedFinal, _flash![target], raw);
            if (sent is { Refused: null, FreeFirst: null })
            {
                _zones[target] = encodedFinal;
                if (activeZones.Count > 0) DropZones(activeZones, raw);
            }
            return ForVe(sent);
        }

        var withoutOld = Without(raw, activeZones);
        if (OverlayMemory.Place(target, withoutOld) is null)
            return ForVe(new SendResult(OverlayReason.Overlap, OverlayMemory.FreeFirst(target, withoutOld)));
        DropZones(activeZones, raw);
        var sentAfterDrop = client.Send(target, encodedFinal, _flash![target], client.Status());
        if (sentAfterDrop is { Refused: null, FreeFirst: null }) _zones[target] = encodedFinal;
        return ForVe(sentAfterDrop);
    }

    private static OverlayStatus Without(OverlayStatus raw, IReadOnlyList<int> dropIds)
    {
        var tables = raw.Tables.ToArray();
        foreach (var id in dropIds) tables[id] = new OverlayEntry(OverlayState.Free, 0, 0);
        return raw with { Tables = tables };
    }

    private void DropZones(IReadOnlyList<int> zoneIds, OverlayStatus raw)
    {
        foreach (var z in zoneIds)
        {
            if (raw.Tables[z].State is OverlayState.On or OverlayState.Ready) Run(OverlayContract.Off(z));
            Run(OverlayContract.Free(z));
            _zones.Remove(z);
        }
    }

    /// <summary>A map to free first is shown as its VE when it is a zone.</summary>
    private static SendResult ForVe(SendResult result) =>
        result.FreeFirst is { } free && OverlayZones.IsZone(free) ? result with { FreeFirst = OverlayZones.VeOf(free) } : result;

    /// <summary>The table a VE's state lives in, from a fresh status: its highest-tier active zone when the full copy is Free.</summary>
    private (int Holder, OverlayStatus Raw) Holder(int table)
    {
        var raw = Client().Status();
        _raw = raw;
        var holder = OverlayZones.HasZones(raw) && OverlayZones.IsVe(table) && raw.Tables[table].State == OverlayState.Free
            && OverlayZones.ActiveZoneOf(table, raw) is { } zone ? zone : table;
        return (holder, raw);
    }

    public OverlayReason? On(int table, uint crc)
    {
        var probe = _raw ?? Client().Status();
        if (!OverlayZones.HasZones(probe) || !OverlayZones.IsVe(table)) return Run(OverlayContract.On(table, crc));
        var (holder, raw) = Holder(table);
        if (holder == table) return Run(OverlayContract.On(table, crc));
        if (ZoneBytes(holder, raw.Tables[holder]) is not { } bytes
            || OverlayContract.Crc32(OverlayZones.Expand(bytes, _flash![table])) != crc) return OverlayReason.Integrity;
        return Run(OverlayContract.On(holder, OverlayContract.Crc32(bytes)));
    }

    public OverlayReason? Off(int table) => Run(OverlayContract.Off(Routed(table)));

    /// <summary>The table to address: a VE's holder on firmware 0.4, any other table itself (no extra status read).</summary>
    private int Routed(int table)
    {
        var probe = _raw ?? Client().Status();
        return OverlayZones.HasZones(probe) && OverlayZones.IsVe(table) ? Holder(table).Holder : table;
    }

    public OverlayReason? AllOn() => Run(OverlayContract.AllOn());

    public OverlayReason? AllOff() => Run(OverlayContract.AllOff());

    public OverlayReason? Free(int table)
    {
        var probe = _raw ?? Client().Status();
        if (!OverlayZones.HasZones(probe) || !OverlayZones.IsVe(table))
            return Run(OverlayContract.Free(table));

        var raw = Client().Status();
        _raw = raw;
        var zones = OverlayZones.ActiveZonesOf(table, raw);
        var hasFull = raw.Tables[table].State != OverlayState.Free;
        if (!hasFull && zones.Count == 0) return Run(OverlayContract.Free(table));

        if (hasFull && Run(OverlayContract.Free(table)) is { } refusedFull) return refusedFull;
        foreach (var z in zones)
        {
            if (Run(OverlayContract.Free(z)) is { } refusedZone) return refusedZone;
            _zones.Remove(z);
        }
        return null;
    }

    public OverlayReason? Revert() => Run(OverlayContract.Revert());

    /// <summary>The bytes of a map's copy in the ECU, read back with DS2 command 06 (a read: no detection needed).</summary>
    public byte[] ReadCopy(int table, OverlayEntry entry)
    {
        if (entry.ViaZone && table >= 0 && table < _maps.Count && entry.State != OverlayState.Free)
        {
            var bytes = entry.ZoneId >= 0 ? OverlayZones.BytesOf(entry.ZoneId) : OverlayZones.MaxBytes;
            return OverlayZones.Expand(_line.Read(OverlayMemory.Physical(entry.Offset, Layout), bytes), _flash![table]);
        }
        if (table < 0 || table >= _maps.Count || entry.State == OverlayState.Free || !OverlayMemory.Fits(entry.Offset, _maps[table].Bytes, Layout))
            throw new InvalidDataException("Invalid map allocation.");
        return _line.Read(OverlayMemory.Physical(entry.Offset, Layout), _maps[table].Bytes);
    }

    private OverlayReason? Run(byte[] payload) => Client().Run(payload);

    public OverlayReason? SendLimiter(LimiterSettings settings) => Client().SendLimiter(settings);

    /// <summary>The pools of the detected overlay; V11.1 has a third.</summary>
    public OverlayLayout Layout => _client?.Layout ?? OverlayLayout.Standard;

    private OverlaySessionClient Client() => _client
        ?? throw new InvalidOperationException($"A supported overlay ({OverlayProtocol.Labels}) must be detected before sending live commands.");
}
