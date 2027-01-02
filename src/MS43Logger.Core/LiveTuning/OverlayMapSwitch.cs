using System.Buffers.Binary;

namespace MS43Logger.Core.LiveTuning;

/// <summary>How a three-slot build changes slots (byte 5 of the <c>H4SW</c> marker).</summary>
public enum MapSwitchMode : byte
{
    /// <summary>Key-on stationary brake and accelerator sequence (<c>--map-switch pedal</c>).</summary>
    Pedal = 0x01,

    /// <summary>Steering-wheel cruise <c>+</c>/<c>-</c> buttons (the default).</summary>
    Live = 0x02,

    /// <summary>Steering-wheel controls plus stopped-engine diagnostic selector <c>6D 0D</c> (<c>--bench-select</c>, up to firmware 0.6.5).</summary>
    Bench = 0x82,
}

/// <summary>The three-slot map switch of an ECU or a bin (<c>H4SW</c>): where its slots are, and how they are changed.</summary>
public sealed record MapSwitchInfo(SlotLayout Slots, MapSwitchMode Mode, int SlotAddress)
{
    /// <summary>
    /// Whether the app may change the slot (<c>6D 0D</c>): every build from firmware 0.7 on, with the engine stopped or running;
    /// before it, isolated bench builds only, with the engine stopped.
    /// </summary>
    public bool SupportsSelect => Slots.IsComplete || IsBench;

    /// <summary>An isolated bench build, whose selector only works with the engine stopped.</summary>
    public bool IsBench => Mode == MapSwitchMode.Bench;

    /// <summary>Short user-facing description of the build's switch control.</summary>
    public string ModeLabel => Mode switch
    {
        MapSwitchMode.Pedal => "pedal switch",
        MapSwitchMode.Live => "steering-wheel switch",
        MapSwitchMode.Bench => "bench switch",
        _ => "map switch",
    };

    /// <summary>The 8-byte marker this build carries twice.</summary>
    public byte[] Marker() => OverlayMapSwitch.Marker(Slots, Mode);
}

/// <summary>
/// The three-slot map switch of firmware 0.5 and later (<c>H4SW</c>, integrating HRT Performance R1.2): marker detection, the
/// active slot, and the flashed values of a slot, from the ECU or a bin. Every address comes from the marker's
/// <see cref="SlotLayout"/>.
/// </summary>
public static class OverlayMapSwitch
{
    public const int MinSlot = 1, MaxSlot = 3;

    /// <summary>Where the 8-byte <c>H4SW</c> extension marker sits in program space (0C:B554, file 0x4B554).</summary>
    public const int ProgramMarkerAddress = 0x0CB554;
    public const int ProgramMarkerFileOffset = 0x4B554;

    /// <summary>Where the matching 8-byte calibration marker sits (0x71470).</summary>
    public const int CalibrationMarkerAddress = 0x071470;

    /// <summary>The switch's RAM block starts at 0x041AB8 with the little-endian slot word (<c>A500</c>.. <c>A502</c>).</summary>
    public const int SlotAddress = 0x041AB8;
    public const ushort SlotWordOffset = 0x9AB8;
    public const ushort SlotWordBase = 0xA500;

    private static readonly byte[] Signature = "H4SW"u8.ToArray();

    /// <summary>Whether <paramref name="bytes"/> begins with the <c>H4SW</c> extension signature.</summary>
    public static bool HasSignature(ReadOnlySpan<byte> bytes) => bytes.Length >= 4 && bytes[..4].SequenceEqual(Signature);

    /// <summary>Parses an 8-byte <c>H4SW</c> marker; null when the signature, layout, mode or slot address is unsupported.</summary>
    public static MapSwitchInfo? ParseMarker(ReadOnlySpan<byte> bytes)
    {
        if (bytes.Length < 8 || !HasSignature(bytes) || SlotLayout.For(bytes[4]) is not { } slots) return null;
        var mode = (MapSwitchMode)bytes[5];
        if (mode is not (MapSwitchMode.Pedal or MapSwitchMode.Live or MapSwitchMode.Bench)) return null;
        if (BinaryPrimitives.ReadUInt16LittleEndian(bytes[6..]) != SlotWordOffset) return null;
        return new MapSwitchInfo(slots, mode, SlotAddress);
    }

    /// <summary>Encodes the 8-byte <c>H4SW</c> marker of a build.</summary>
    public static byte[] Marker(SlotLayout slots, MapSwitchMode mode)
    {
        ArgumentNullException.ThrowIfNull(slots);
        var bytes = new byte[8];
        Signature.CopyTo(bytes, 0);
        bytes[4] = (byte)slots.Version;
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

        if (ParseMarker(program) is not { } parsed)
            problem = $"This app does not know how {header.Name} on this ECU lays out its slots. Update MS43 Tuner. No live commands will be sent.";
        else if (!program.AsSpan().SequenceEqual(line.Read(CalibrationMarkerAddress, 8)))
            problem = $"The calibration in the ECU was made for another firmware: its slots are not where {header.Name} reads them. "
                + "Write the complete bin, then connect again. No live commands will be sent.";
        else return parsed;
        return null;
    }

    /// <summary>Detects a valid, matching <c>H4SW</c> marker pair inside a 512 KiB bin image; null when absent or invalid.</summary>
    public static MapSwitchInfo? DetectInImage(ReadOnlySpan<byte> image)
    {
        if (image.Length < 0x80000) return null;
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

    /// <summary>Reads every catalogue entry's flashed baseline for <paramref name="slot"/> from the ECU.</summary>
    public static byte[][] ReadAllFlash(IDs2Line line, IReadOnlyList<OverlayMap> maps, MapSwitchInfo info, int slot)
    {
        ArgumentNullException.ThrowIfNull(line);
        ArgumentNullException.ThrowIfNull(maps);
        ArgumentNullException.ThrowIfNull(info);
        ValidateSlot(slot);
        var reader = new GroupReader(line);
        var flash = new byte[maps.Count][];
        for (var i = 0; i < maps.Count; i++)
            flash[i] = OverlayZones.IsZone(i)
                ? flash[OverlayZones.VeOf(i)].AsSpan(0, maps[i].Bytes).ToArray()
                : reader.Read(maps[i], info.Slots, slot);
        return flash;
    }

    /// <summary>Re-reads only what the slots have of their own for <paramref name="slot"/> into <paramref name="flash"/>.</summary>
    public static void RefreshSwitchedFlash(IDs2Line line, IReadOnlyList<OverlayMap> maps, byte[][] flash, MapSwitchInfo info, int slot)
    {
        ArgumentNullException.ThrowIfNull(line);
        ArgumentNullException.ThrowIfNull(maps);
        ArgumentNullException.ThrowIfNull(flash);
        ArgumentNullException.ThrowIfNull(info);
        ValidateSlot(slot);
        var reader = new GroupReader(line);
        foreach (var map in maps.Where(info.Slots.IsSwitched)) flash[map.Index] = reader.Read(map, info.Slots, slot);
    }

    /// <summary>Reads the flashed limiter of <paramref name="slot"/> from the ECU: the soft limits of its gearbox, the hysteresis and the cut.</summary>
    public static LimiterSettings ReadLimiterFlash(IDs2Line line, MapSwitchInfo? info, int slot, bool automatic)
    {
        ArgumentNullException.ThrowIfNull(line);
        var place = LimiterInBin.PlaceOf(info?.Slots, slot, automatic);
        return LimiterSettings.Read([.. line.Read(place.Gears, 6), line.Read(place.Hysteresis, 1)[0], line.Read(place.Mode, 1)[0]]);
    }

    /// <summary>Reads a catalogue entry's bytes for <paramref name="slot"/> from a 512 KiB bin image whose switch is <paramref name="info"/>.</summary>
    public static byte[] ReadFromImage(ReadOnlySpan<byte> image, OverlayMap map, MapSwitchInfo? info, int slot)
    {
        ArgumentNullException.ThrowIfNull(map);
        if (info is null) return image.Slice(map.Address & 0x7FFFF, map.Bytes).ToArray();
        var bytes = new byte[map.Bytes];
        foreach (var (address, offset, count) in info.Slots.Runs(map, slot)) image.Slice(address, count).CopyTo(bytes.AsSpan(offset));
        return bytes;
    }

    /// <summary>
    /// Key for <see cref="LiveEditStore"/>: keeps Slot 1 and shared maps compatible with existing <c>live-edits.json</c>
    /// entries while isolating Slot 2 and Slot 3 switched edits even when slots start with identical stock bytes.
    /// </summary>
    public static string KeepKey(OverlayMap map, byte[] flash, MapSwitchInfo? mapSwitch, int slot)
    {
        ArgumentNullException.ThrowIfNull(map);
        var hash = LiveEditStore.FlashKey([flash]);
        return mapSwitch is not null && slot > 1 && mapSwitch.Slots.IsSwitched(map)
            ? $"{map.Key}:slot{slot}:{hash}"
            : $"{map.Key}:{hash}";
    }

    /// <summary>
    /// Reads maps from the ECU, each as the runs its slot needs. The eight-byte settings groups come from the few blocks that
    /// hold them, each read once: a request per byte run would take most of a second on the slow line.
    /// </summary>
    private sealed class GroupReader(IDs2Line line)
    {
        private const int Block = 0x20;
        private readonly Dictionary<int, byte[]> _blocks = new();

        public byte[] Read(OverlayMap map, SlotLayout slots, int slot)
        {
            var bytes = new byte[map.Bytes];
            foreach (var (address, offset, count) in slots.Runs(map, slot))
            {
                if (map.ScalarGroup is null && !map.Reserved)
                {
                    line.Read(address, count).CopyTo(bytes, offset);
                    continue;
                }

                for (var i = 0; i < count; i++) bytes[offset + i] = ByteAt(address + i);
            }

            return bytes;
        }

        private byte ByteAt(int address)
        {
            var start = address / Block * Block;
            if (!_blocks.TryGetValue(start, out var block)) _blocks[start] = block = line.Read(start, Block);
            return block[address - start];
        }
    }
}
