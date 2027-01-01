using MS43Logger.Core.Tuning;

namespace MS43Logger.Core.LiveTuning;

/// <summary>What a slot's own item is about, in the order the app lists them.</summary>
public enum SlotTopic { Ignition, Mixture, Vanos, Boost, Idle, Overrun, Pedal, RevLimiter, LaunchControl, NoLiftShift, RollingAntiLag, Pops, Blip, FuelType }

/// <summary>An item each slot has its own copy of: the XDF title of slot 1's, and its place in the bin for each slot.</summary>
public sealed record SlotItem(string Name, SlotTopic Topic, int Slot1, int Slot2, int Slot3, int Bytes)
{
    public int At(int slot) => slot switch
    {
        1 => Slot1,
        2 => Slot2,
        3 => Slot3,
        _ => throw new ArgumentOutOfRangeException(nameof(slot)),
    };
}

/// <summary>
/// Where the three slots keep their values, for a layout of the <c>H4SW</c> marker. Slot 1 uses the original addresses.
/// Layout 1 is firmware 0.5 to 0.6.5. Layout 2, from firmware 0.7 on, keeps all of its addresses and adds the pedal tables,
/// the rev limits, the cut type, the fuel, the Fun groups and the launch settings that layout 1 shared.
/// </summary>
public sealed class SlotLayout
{
    private const int TablesStart = 0x71480, EndV1 = 0x721A0, EndV2 = 0x72930;
    private const int GroupsStart = 0x7132C, GroupsBytes = 24, FunStart = OverlayCatalogue.CalibrationDefaults, FunBytes = 40;

    // Each bank holds the 24 bytes of the launch groups, then 8 single values.
    private static readonly (int Slot2, int Slot3) Bank = (0x71410, 0x71430);

    // Layout 2's second banks: the 40 bytes of the Fun groups, then 5 single values.
    private static readonly (int Slot2, int Slot3) SecondBank = (0x728D0, 0x72900);

    /// <summary>The last byte of rolling anti-lag's group is the overboost threshold for E85, which the group only carries along.</summary>
    private const int AntiLagNeighbour = 0x71343;

    private static readonly int[] SharedInV1 = [0x7132D, 0x7132E, 0x7133C, 0x7133D, 0x7133E, 0x71341, 0x71342];

    private static readonly (string Name, SlotTopic Topic, int Address, int Bytes)[] TablesV1 =
    [
        ("ip_iga_ron98_pl__n__maf", SlotTopic.Ignition, 0x77315, 320),
        ("ip_iga_e85_pl__n__maf", SlotTopic.Ignition, 0x77494, 320),
        ("ip_af_target_ron98__maf__n", SlotTopic.Mixture, 0x7D69C, 192),
        ("ip_af_target_e85__maf__n", SlotTopic.Mixture, 0x7D75C, 192),
        ("ip_cam_sp_ron98_ex_is__n__maf_ivvt", SlotTopic.Vanos, 0x76278, 36),
        ("ip_cam_sp_ron98_in_is__n__maf_ivvt", SlotTopic.Vanos, 0x7636C, 36),
        ("ip_iga_min_puc__n", SlotTopic.Overrun, 0x76FC9, 4),
        ("ip_ti_fac_ti__ti", SlotTopic.Mixture, 0x7D984, 16),
        ("ip_bc_map_req_ron98__gear__n", SlotTopic.Boost, 0x7DAFC, 144),
        ("ip_bc_map_req_e85__gear__n", SlotTopic.Boost, 0x7DB98, 144),
        ("ip_bc_pwm_pilot__map_req__n", SlotTopic.Boost, 0x7D9AC, 192),
        ("ip_bc_fixed_pwm__n", SlotTopic.Boost, 0x7D994, 24),
        ("ip_n_sp_is__tco", SlotTopic.Idle, 0x7B674, 12),
        ("ip_dri_n_sp_is__tco", SlotTopic.Idle, 0x79F74, 12),
        ("ip_acin_n_sp_is__tco", SlotTopic.Idle, 0x7955E, 12),
        ("ip_dri_acin_n_sp_is__tco", SlotTopic.Idle, 0x79F10, 12),
        ("ip_n_min_puc__tco", SlotTopic.Overrun, 0x77CA7, 6),
        ("ip_n_min_accin_puc__tco", SlotTopic.Overrun, 0x77C9B, 6),
    ];

    private static readonly (string Name, SlotTopic Topic, int Address, int Bytes)[] TablesAddedInV2 =
    [
        ("ip_tps_sp_pvs__pvs__n", SlotTopic.Pedal, 0x7E4DC, 288),
        ("ip_tps_sp_pvs_add_low_n__n_dif__", SlotTopic.Pedal, 0x7E5FC, 32),
        ("ip_tqi_pvs__n__pvs", SlotTopic.Pedal, 0x7E8D4, 288),
        ("ip_pvs_tqi__n__tqi", SlotTopic.Pedal, 0x7BA6E, 288),
        ("id_n_max_at__gear", SlotTopic.RevLimiter, LimiterInBin.AutomaticGearsAt, 6),
        ("id_n_max_max_at__gear", SlotTopic.RevLimiter, 0x75D3B, 6),
        ("id_n_max_max_mt__gear", SlotTopic.RevLimiter, 0x75D41, 6),
        ("id_n_max_mt__gear", SlotTopic.RevLimiter, LimiterInBin.GearsAt, 6),
    ];

    // The single values behind the groups in each bank, in the bank's order.
    private static readonly (string Name, SlotTopic Topic, int Address)[] SinglesV1 =
    [
        ("c_n_max_hys", SlotTopic.RevLimiter, 0x70BFD),
        ("c_n_max_hys_max", SlotTopic.RevLimiter, LimiterInBin.HysteresisAt),
        ("c_ob_thr_ron98", SlotTopic.Boost, 0x71344),
        ("c_ob_thr_hys_ron98", SlotTopic.Boost, 0x71346),
        ("c_bc_scr_req_ofs_ron98", SlotTopic.Boost, 0x7132B),
        ("c_bc_scr_req_ofs_e85", SlotTopic.Boost, 0x7132A),
        ("c_ob_thr_e85", SlotTopic.Boost, AntiLagNeighbour),
        ("c_ob_thr_hys_e85", SlotTopic.Boost, 0x71345),
    ];

    private static readonly (string Name, SlotTopic Topic, int Address)[] SinglesAddedInV2 =
    [
        ("c_ff_fac_ti_diag_sub", SlotTopic.FuelType, 0x70A10),
        ("c_ff_fac_iga_diag_sub", SlotTopic.FuelType, 0x70A11),
        ("c_ff_fac_bc_diag_sub", SlotTopic.FuelType, 0x70A12),
        ("c_ff_fac_cam_diag_sub", SlotTopic.FuelType, 0x70A13),
        ("c_conf_n_max", SlotTopic.RevLimiter, LimiterInBin.ModeAt),
    ];

    /// <summary>Firmware 0.5 to 0.6.5.</summary>
    public static SlotLayout V1 { get; } = new(1, EndV1);

    /// <summary>Firmware 0.7.</summary>
    public static SlotLayout V2 { get; } = new(2, EndV2);

    /// <summary>The layout a marker names; null for one this app does not know.</summary>
    public static SlotLayout? For(int version) => version switch { 1 => V1, 2 => V2, _ => null };

    private readonly SlotItem[] _items;

    // Every byte that has a place of its own per slot, the unnamed ones of the Fun groups included. The first match counts.
    private readonly (int Slot1, int Slot2, int Slot3, int Bytes)[] _ranges;

    private SlotLayout(int version, int end)
    {
        Version = version;
        End = end;
        var items = new List<SlotItem>();
        var at = TablesStart;
        foreach (var (name, topic, address, bytes) in version == 1 ? TablesV1 : [.. TablesV1, .. TablesAddedInV2])
        {
            items.Add(new SlotItem(name, topic, address, at, at + bytes, bytes));
            at += 2 * bytes;
        }

        var wholeTables = version == 1 ? EndV1 : SecondBank.Slot2;
        if (at != wholeTables) throw new InvalidOperationException($"The slot tables end at 0x{at:X}, not 0x{wholeTables:X}.");

        foreach (var map in OverlaySettings.LaunchMaps)
        {
            foreach (var field in map.ScalarGroup!.Fields)
            {
                var address = map.Address + field.Offset;
                if (version == 1 && SharedInV1.Contains(address)) continue;
                items.Add(Single(field.Key, TopicOf(map.Index), address, Bank, address - GroupsStart));
            }
        }

        for (var i = 0; i < SinglesV1.Length; i++)
            items.Add(Single(SinglesV1[i].Name, SinglesV1[i].Topic, SinglesV1[i].Address, Bank, GroupsBytes + i));
        if (version >= 2)
        {
            foreach (var map in OverlayCatalogue.MapsFw07.Where(map => map.Index is >= OverlaySettings.Pops and <= OverlaySettings.BlipRatios))
                foreach (var field in map.ScalarGroup!.Fields)
                    items.Add(Single(field.Key, TopicOf(map.Index), map.Address + field.Offset, SecondBank, map.Address + field.Offset - FunStart));
            for (var i = 0; i < SinglesAddedInV2.Length; i++)
                items.Add(Single(SinglesAddedInV2[i].Name, SinglesAddedInV2[i].Topic, SinglesAddedInV2[i].Address, SecondBank, FunBytes + i));
        }

        _items = items.ToArray();
        _ranges =
        [
            .. items.Select(item => (item.Slot1, item.Slot2, item.Slot3, item.Bytes)),
            .. version >= 2 ? [(FunStart, SecondBank.Slot2, SecondBank.Slot3, FunBytes)] : Array.Empty<(int, int, int, int)>(),
        ];
    }

    /// <summary>The layout byte of the marker.</summary>
    public int Version { get; }

    /// <summary>The first address behind the slots' area.</summary>
    public int End { get; }

    /// <summary>Everything a slot has of its own.</summary>
    public IReadOnlyList<SlotItem> Items => _items;

    /// <summary>Whether the slots have a pedal response, a cut type, a fuel and Fun settings of their own (from firmware 0.7 on).</summary>
    public bool IsComplete => Version >= 2;

    /// <summary>Where <paramref name="slot"/> keeps the byte that slot 1 has at <paramref name="address"/>: the same place when they share it.</summary>
    public int Address(int address, int slot)
    {
        OverlayMapSwitch.ValidateSlot(slot);
        var at = address & 0x7FFFF;
        if (slot == 1) return at;
        foreach (var range in _ranges)
            if (at >= range.Slot1 && at < range.Slot1 + range.Bytes) return (slot == 2 ? range.Slot2 : range.Slot3) + at - range.Slot1;
        return at;
    }

    /// <summary>Whether the slots each have their own copy of <paramref name="map"/>, or of some of a settings group's fields.</summary>
    public bool IsSwitched(OverlayMap map)
    {
        ArgumentNullException.ThrowIfNull(map);
        return map.ScalarGroup is { } group
            ? group.Fields.Any(field => Address(map.Address + field.Offset, 2) != (map.Address & 0x7FFFF) + field.Offset)
            : !map.Reserved && Address(map.Address, 2) != (map.Address & 0x7FFFF);
    }

    /// <summary>
    /// Where the overlay finds <paramref name="map"/> for <paramref name="slot"/>, as runs of neighbouring bytes: one run
    /// for a table, one or more for a settings group that the slots share in part.
    /// </summary>
    public IReadOnlyList<(int Address, int Offset, int Count)> Runs(OverlayMap map, int slot)
    {
        ArgumentNullException.ThrowIfNull(map);
        var runs = new List<(int Address, int Offset, int Count)>();
        var first = map.Address & 0x7FFFF;
        for (var i = 0; i < map.Bytes; i++)
        {
            var own = first + i;
            var at = map.Index == OverlaySettings.RollingAntiLag && own == AntiLagNeighbour ? own : Address(own, slot);
            if (runs.Count > 0 && runs[^1] is var last && last.Address + last.Count == at) runs[^1] = last with { Count = last.Count + 1 };
            else runs.Add((at, i, 1));
        }

        return runs;
    }

    /// <summary>The bin as <paramref name="slot"/> has it: its own values at slot 1's places, where every item and reader looks.</summary>
    public BinImage Seen(BinImage image, int slot)
    {
        ArgumentNullException.ThrowIfNull(image);
        OverlayMapSwitch.ValidateSlot(slot);
        if (slot == 1) return image;
        var bytes = image.ToArray();
        foreach (var range in _ranges) image.Bytes.Slice(slot == 2 ? range.Slot2 : range.Slot3, range.Bytes).CopyTo(bytes.AsSpan(range.Slot1));
        return BinImage.FromBytes(bytes, image.Name);
    }

    /// <summary>
    /// The reverse of <see cref="Seen"/>: <paramref name="seen"/>'s values of everything a slot has of its own, put where
    /// <paramref name="slot"/> keeps them.
    /// </summary>
    public BinImage Placed(BinImage seen, int slot)
    {
        ArgumentNullException.ThrowIfNull(seen);
        OverlayMapSwitch.ValidateSlot(slot);
        if (slot == 1) return seen;
        var bytes = seen.ToArray();
        foreach (var range in _ranges) seen.Bytes.Slice(range.Slot1, range.Bytes).CopyTo(bytes.AsSpan(slot == 2 ? range.Slot2 : range.Slot3));
        return BinImage.FromBytes(bytes, seen.Name);
    }

    private static SlotItem Single(string name, SlotTopic topic, int address, (int Slot2, int Slot3) bank, int offset) =>
        new(name, topic, address, bank.Slot2 + offset, bank.Slot3 + offset, 1);

    private static SlotTopic TopicOf(int group) => group switch
    {
        OverlaySettings.NoLiftShift => SlotTopic.NoLiftShift,
        OverlaySettings.RollingAntiLag => SlotTopic.RollingAntiLag,
        OverlaySettings.Pops => SlotTopic.Pops,
        OverlaySettings.Blip or OverlaySettings.BlipGears or OverlaySettings.BlipRatios => SlotTopic.Blip,
        _ => SlotTopic.LaunchControl,
    };
}
