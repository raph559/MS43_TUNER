using System.Buffers.Binary;

namespace MS43Logger.Core.LiveTuning;

/// <summary>How a firmware 0.5 map-switch build changes slots (byte 5 of the <c>H4SW</c> marker).</summary>
public enum MapSwitchMode : byte
{
    /// <summary>Key-on stationary brake and accelerator sequence (<c>--map-switch pedal</c>).</summary>
    Pedal = 0x01,

    /// <summary>Steering-wheel cruise <c>+</c>/<c>-</c> buttons (default on <c>--version 0.5</c>).</summary>
    Live = 0x02,

    /// <summary>Steering-wheel controls plus stopped-engine diagnostic selector <c>6D 0D</c> (<c>--bench-select</c>).</summary>
    Bench = 0x82,
}

/// <summary>Detected firmware 0.5 three-slot map-switch layout (<c>H4SW</c>).</summary>
public sealed record MapSwitchInfo(int Layout, MapSwitchMode Mode, int SlotAddress)
{
    /// <summary>Whether the ECU accepts diagnostic slot selection (<c>6D 0D</c>, isolated bench build only).</summary>
    public bool SupportsBenchSelect => Mode == MapSwitchMode.Bench;

    /// <summary>Short user-facing description of the build's switch control.</summary>
    public string ModeLabel => Mode switch
    {
        MapSwitchMode.Pedal => "pedal switch",
        MapSwitchMode.Live => "steering-wheel switch",
        MapSwitchMode.Bench => "bench switch",
        _ => "map switch",
    };
}

/// <summary>
/// Three-slot map-switch layout of firmware 0.5 and later (<c>H4SW</c> layout 1, integrating HRT Performance R1.2): marker
/// detection, active slot reading, per-slot flash address translation for the switched live tables (8 on 0.5, 10 from
/// 0.6 on, with IDs 183 and 185), 3 switched settings groups and limiter hysteresis, and per-slot edit storage keys.
/// </summary>
public static class OverlayMapSwitch
{
    public const int LayoutVersion = 1;
    public const int MinSlot = 1, MaxSlot = 3;

    /// <summary>Where the 8-byte <c>H4SW</c> extension marker sits in program space (0C:B554, file 0x4B554).</summary>
    public const int ProgramMarkerAddress = 0x0CB554;
    public const int ProgramMarkerFileOffset = 0x4B554;

    /// <summary>Where the matching 8-byte calibration marker sits (0x71470).</summary>
    public const int CalibrationMarkerAddress = 0x071470;

    /// <summary>The 14-byte RAM block starts at 0x041AB8 with the little-endian slot word (<c>A500</c>.. <c>A502</c>).</summary>
    public const int SlotAddress = 0x041AB8;
    public const ushort SlotWordOffset = 0x9AB8;
    public const ushort SlotWordBase = 0xA500;

    /// <summary>Calibration banks for Slots 2 and 3 (each 32 bytes: 24 group bytes + 8 extra scalar bytes).</summary>
    public const int GroupsBase = 0x7132C;
    public const int Slot2Bank = 0x71410;
    public const int Slot3Bank = 0x71430;
    public const int BankStride = 0x20;
    public const int TablesStart = 0x71480;
    public const int CalibrationEnd = 0x721A0;

    /// <summary>Index of limiter hysteresis (<c>0x70BFF</c>) within the 8-byte <c>EXTRA</c> tail of each 32-byte bank.</summary>
    private const int HysteresisBankOffset = 24 + 1;

    private static readonly byte[] Signature = "H4SW"u8.ToArray();

    private sealed record SwitchedTableSpec(string Name, int Slot1Address, int Size, int? CatalogueIndex);

    private static readonly SwitchedTableSpec[] TableSpecs =
    [
        new("iga_ron98", 0x77315, 320, 0),
        new("iga_e85", 0x77494, 320, 44),
        new("af_target", 0x7D69C, 192, 2),
        new("af_e85", 0x7D75C, 192, 109),
        new("cam_ex", 0x76278, 36, 14),
        new("cam_in", 0x7636C, 36, 15),
        new("iga_min_puc", 0x76FC9, 4, null),
        new("ti_fac", 0x7D984, 16, null),
        new("bc_mreq98", 0x7DAFC, 144, null),
        new("bc_mreqE85", 0x7DB98, 144, null),
        new("bc_pilot", 0x7D9AC, 192, null),
        new("bc_fixpwm", 0x7D994, 24, 202),
        new("n_sp_is", 0x7B674, 12, 127),
        new("dri_n_sp_is", 0x79F74, 12, 183),
        new("acin_n_sp_is", 0x7955E, 12, 129),
        new("dri_acin_n_sp_is", 0x79F10, 12, 185),
        new("n_min_puc", 0x77CA7, 6, null),
        new("n_min_accin_puc", 0x77C9B, 6, null),
    ];

    private static readonly Dictionary<int, (int Slot1, int Slot2, int Slot3, int Size)> SwitchedLiveTables = BuildLiveTableMap();

    /// <summary>Canonical live catalogue indices of the switched tables (8 on firmware 0.5, 10 on 0.6 and 0.6.1, 11 on 0.6.5).</summary>
    public static IReadOnlyCollection<int> SwitchedTableIndices => SwitchedLiveTables.Keys;

    private static Dictionary<int, (int Slot1, int Slot2, int Slot3, int Size)> BuildLiveTableMap()
    {
        var map = new Dictionary<int, (int, int, int, int)>();
        var pos = TablesStart;
        foreach (var spec in TableSpecs)
        {
            if (spec.CatalogueIndex is { } index)
                map[index] = (spec.Slot1Address, pos, pos + spec.Size, spec.Size);
            pos += 2 * spec.Size;
        }
        if (pos != CalibrationEnd)
            throw new InvalidOperationException($"Unexpected map-switch table end 0x{pos:X} (expected 0x{CalibrationEnd:X}).");
        return map;
    }

    /// <summary>Whether <paramref name="bytes"/> begins with the <c>H4SW</c> extension signature.</summary>
    public static bool HasSignature(ReadOnlySpan<byte> bytes) => bytes.Length >= 4 && bytes[..4].SequenceEqual(Signature);

    /// <summary>Parses an 8-byte <c>H4SW</c> marker; null when the signature, layout, mode or slot address is unsupported.</summary>
    public static MapSwitchInfo? ParseMarker(ReadOnlySpan<byte> bytes)
    {
        if (bytes.Length < 8 || !HasSignature(bytes) || bytes[4] != LayoutVersion) return null;
        var mode = (MapSwitchMode)bytes[5];
        if (mode is not (MapSwitchMode.Pedal or MapSwitchMode.Live or MapSwitchMode.Bench)) return null;
        if (BinaryPrimitives.ReadUInt16LittleEndian(bytes[6..]) != SlotWordOffset) return null;
        return new MapSwitchInfo(LayoutVersion, mode, SlotAddress);
    }

    /// <summary>Encodes an 8-byte <c>H4SW</c> marker for <paramref name="mode"/>.</summary>
    public static byte[] Marker(MapSwitchMode mode)
    {
        var bytes = new byte[8];
        Signature.CopyTo(bytes, 0);
        bytes[4] = LayoutVersion;
        bytes[5] = (byte)mode;
        BinaryPrimitives.WriteUInt16LittleEndian(bytes.AsSpan(6), SlotWordOffset);
        return bytes;
    }

    /// <summary>
    /// Detects the map-switch extension on an ECU whose <c>LTOV</c> header has already been verified. Standard overlays
    /// (<c>CodeStart == 0xB554</c>) need no extra reads and return null with <paramref name="problem"/> null.
    /// </summary>
    public static MapSwitchInfo? Detect(IDs2Line line, OverlayHeader header, out string? problem)
    {
        ArgumentNullException.ThrowIfNull(line);
        ArgumentNullException.ThrowIfNull(header);
        problem = null;
        if (header is not { Version: OverlayProtocol.VeVersion, Minor: >= 1 } || header.CodeStart < 0xB55C) return null;

        var program = line.Read(ProgramMarkerAddress, 8);
        if (!HasSignature(program)) return null;

        var parsed = ParseMarker(program);
        var calibration = line.Read(CalibrationMarkerAddress, 8);
        if (parsed is null || !program.AsSpan().SequenceEqual(calibration))
        {
            problem = "Unsupported or mismatched three-slot map-switch layout.";
            return null;
        }
        return parsed;
    }

    /// <summary>Detects a valid, matching <c>H4SW</c> marker pair inside a 512 KiB bin image; null when absent or invalid.</summary>
    public static MapSwitchInfo? DetectInImage(ReadOnlySpan<byte> image)
    {
        if (image.Length < CalibrationEnd) return null;
        var program = image.Slice(ProgramMarkerFileOffset, 8);
        if (ParseMarker(program) is not { } parsed) return null;
        return program.SequenceEqual(image.Slice(CalibrationMarkerAddress, 8)) ? parsed : null;
    }

    /// <summary>Decodes the little-endian RAM slot word (<c>A500</c>.. <c>A502</c>); invalid words fall back to Slot 1.</summary>
    public static int DecodeSlot(ushort word)
    {
        var index = word - SlotWordBase;
        return index is >= 0 and <= 2 ? index + 1 : 1;
    }

    /// <summary>Encodes slot 1..3 as its RAM word (<c>A500</c>.. <c>A502</c>).</summary>
    public static ushort EncodeSlot(int slot)
    {
        ValidateSlot(slot);
        return (ushort)(SlotWordBase + slot - 1);
    }

    /// <summary>Reads the active slot (1..3) from ECU RAM (<c>0x041AB8</c>).</summary>
    public static int ReadSlot(IDs2Line line, MapSwitchInfo info)
    {
        ArgumentNullException.ThrowIfNull(line);
        ArgumentNullException.ThrowIfNull(info);
        var bytes = line.Read(info.SlotAddress, 2);
        return DecodeSlot(BinaryPrimitives.ReadUInt16LittleEndian(bytes));
    }

    public static void ValidateSlot(int slot)
    {
        if (slot is < MinSlot or > MaxSlot)
            throw new ArgumentOutOfRangeException(nameof(slot), $"Map slot must be between {MinSlot} and {MaxSlot}.");
    }

    /// <summary>Whether <paramref name="tableIndex"/> is one of the 3 switched feature groups (LC, NLS, RAL).</summary>
    public static bool IsSwitchedGroup(int tableIndex) =>
        tableIndex is OverlaySettings.LaunchControl or OverlaySettings.NoLiftShift or OverlaySettings.RollingAntiLag;

    /// <summary>Whether <paramref name="tableIndex"/> has per-slot flash storage (switched live tables and three feature groups).</summary>
    public static bool IsSwitched(int tableIndex) => SwitchedLiveTables.ContainsKey(tableIndex) || IsSwitchedGroup(tableIndex);

    /// <summary>Whether byte <paramref name="groupOffset"/> (0..23 across LC/NLS/RAL) stays shared across all 3 slots.</summary>
    public static bool IsSharedGroupOffset(int groupOffset) => groupOffset is 1 or 2 or 16 or 17 or 18 or 21 or 22 or 23;

    /// <summary>Effective calibration address of a switched live table in <paramref name="slot"/>, or null for non-switched tables.</summary>
    public static int? TableAddress(int tableIndex, int slot)
    {
        ValidateSlot(slot);
        if (!SwitchedLiveTables.TryGetValue(tableIndex, out var addresses)) return null;
        return slot switch { 1 => addresses.Slot1, 2 => addresses.Slot2, _ => addresses.Slot3 };
    }

    /// <summary>Effective calibration address of byte <paramref name="byteOffset"/> (0..7) in group 124..126 for <paramref name="slot"/>.</summary>
    public static int EffectiveGroupByteAddress(int groupTableIndex, int byteOffset, int slot)
    {
        ValidateSlot(slot);
        if (!IsSwitchedGroup(groupTableIndex) || byteOffset is < 0 or >= 8)
            throw new ArgumentOutOfRangeException(nameof(groupTableIndex));
        var offset = (groupTableIndex - OverlaySettings.LaunchControl) * 8 + byteOffset;
        if (slot == 1 || IsSharedGroupOffset(offset)) return GroupsBase + offset;
        return BankAddress(slot) + offset;
    }

    /// <summary>Calibration address of the hardcut return hysteresis byte in <paramref name="slot"/>.</summary>
    public static int LimiterHysteresisAddress(int slot)
    {
        ValidateSlot(slot);
        return slot == 1 ? LimiterInBin.HysteresisAt : BankAddress(slot) + HysteresisBankOffset;
    }

    public static int BankAddress(int slot)
    {
        ValidateSlot(slot);
        return slot switch
        {
            2 => Slot2Bank,
            3 => Slot3Bank,
            _ => throw new ArgumentOutOfRangeException(nameof(slot), "Slot 1 uses donor calibration addresses."),
        };
    }

    /// <summary>Reads every catalogue entry's flashed baseline for <paramref name="slot"/> from the ECU.</summary>
    public static byte[][] ReadAllFlash(IDs2Line line, IReadOnlyList<OverlayMap> maps, int slot)
    {
        ArgumentNullException.ThrowIfNull(line);
        ArgumentNullException.ThrowIfNull(maps);
        ValidateSlot(slot);

        byte[]? baseGroups = null;
        byte[]? slotGroups = null;
        if (slot > 1)
        {
            baseGroups = line.Read(GroupsBase, 24);
            slotGroups = line.Read(BankAddress(slot), 24);
        }

        var flash = new byte[maps.Count][];
        for (var i = 0; i < maps.Count; i++)
        {
            var map = maps[i];
            if (OverlayZones.IsZone(i))
            {
                flash[i] = flash[OverlayZones.VeOf(i)].AsSpan(0, map.Bytes).ToArray();
            }
            else if (slot > 1 && IsSwitchedGroup(i))
            {
                flash[i] = AssembleGroup(i, baseGroups!, slotGroups!);
            }
            else if (TableAddress(i, slot) is { } address)
            {
                flash[i] = line.Read(address, map.Bytes);
            }
            else
            {
                flash[i] = line.Read(map.Address, map.Bytes);
            }
        }
        return flash;
    }

    /// <summary>Re-reads only the switched tables and feature groups for <paramref name="slot"/> into <paramref name="flash"/>.</summary>
    public static void RefreshSwitchedFlash(IDs2Line line, IReadOnlyList<OverlayMap> maps, byte[][] flash, int slot)
    {
        ArgumentNullException.ThrowIfNull(line);
        ArgumentNullException.ThrowIfNull(maps);
        ArgumentNullException.ThrowIfNull(flash);
        ValidateSlot(slot);

        var baseGroups = line.Read(GroupsBase, 24);
        var slotGroups = slot > 1 ? line.Read(BankAddress(slot), 24) : null;

        foreach (var (index, addresses) in SwitchedLiveTables)
        {
            if (index >= maps.Count) continue;
            var address = slot switch { 1 => addresses.Slot1, 2 => addresses.Slot2, _ => addresses.Slot3 };
            flash[index] = line.Read(address, maps[index].Bytes);
        }
        for (var id = OverlaySettings.LaunchControl; id <= OverlaySettings.RollingAntiLag; id++)
        {
            if (id >= maps.Count) continue;
            flash[id] = slot == 1
                ? baseGroups.AsSpan((id - OverlaySettings.LaunchControl) * 8, 8).ToArray()
                : AssembleGroup(id, baseGroups, slotGroups!);
        }
    }

    /// <summary>Reads the flashed limiter baseline for <paramref name="slot"/> from the ECU.</summary>
    public static LimiterSettings ReadLimiterFlash(IDs2Line line, int slot)
    {
        ArgumentNullException.ThrowIfNull(line);
        ValidateSlot(slot);
        return LimiterSettings.Read([.. line.Read(LimiterInBin.GearsAt, 6), line.Read(LimiterHysteresisAddress(slot), 1)[0], line.Read(LimiterInBin.ModeAt, 1)[0]]);
    }

    /// <summary>Reads a catalogue entry's effective bytes for <paramref name="slot"/> from a 512 KiB bin image.</summary>
    public static byte[] ReadFromImage(ReadOnlySpan<byte> image, OverlayMap map, int slot)
    {
        ValidateSlot(slot);
        if (slot > 1 && IsSwitchedGroup(map.Index))
            return AssembleGroup(map.Index, image.Slice(GroupsBase, 24), image.Slice(BankAddress(slot), 24));
        if (TableAddress(map.Index, slot) is { } address)
            return image.Slice(address, map.Bytes).ToArray();
        return image.Slice(map.Address & 0x7FFFF, map.Bytes).ToArray();
    }

    /// <summary>Reads the flashed limiter settings for <paramref name="slot"/> from a 512 KiB bin image.</summary>
    public static LimiterSettings ReadLimiterFromImage(ReadOnlySpan<byte> image, int slot)
    {
        ValidateSlot(slot);
        return new LimiterSettings(image.Slice(LimiterInBin.GearsAt, 6).ToArray(), image[LimiterHysteresisAddress(slot)], image[LimiterInBin.ModeAt] != 0, false);
    }

    /// <summary>
    /// Key for <see cref="LiveEditStore"/>: keeps Slot 1 and shared maps compatible with existing <c>live-edits.json</c>
    /// entries while isolating Slot 2 and Slot 3 switched edits even when slots start with identical stock bytes.
    /// </summary>
    public static string KeepKey(OverlayMap map, byte[] flash, MapSwitchInfo? mapSwitch, int slot)
    {
        var hash = LiveEditStore.FlashKey([flash]);
        return mapSwitch is not null && slot > 1 && IsSwitched(map.Index)
            ? $"{map.Key}:slot{slot}:{hash}"
            : $"{map.Key}:{hash}";
    }

    private static byte[] AssembleGroup(int groupTableIndex, ReadOnlySpan<byte> baseGroups, ReadOnlySpan<byte> slotGroups)
    {
        var result = new byte[8];
        var start = (groupTableIndex - OverlaySettings.LaunchControl) * 8;
        for (var i = 0; i < 8; i++)
        {
            var offset = start + i;
            result[i] = IsSharedGroupOffset(offset) ? baseGroups[offset] : slotGroups[offset];
        }
        return result;
    }
}
