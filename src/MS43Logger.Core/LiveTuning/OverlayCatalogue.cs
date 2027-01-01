using System.Text.Json;

namespace MS43Logger.Core.LiveTuning;

/// <summary>Live-map IDs and flash locations, including entry 139, reserved up to firmware 0.6.5.</summary>
public static class OverlayCatalogue
{
    public static IReadOnlyList<OverlayMap> BaseMaps { get; } = LoadCatalogue();

    private static IReadOnlyList<OverlayMap> WordMaps { get; } = Array.AsReadOnly(new[]
    {
        Word(127, "ip_n_sp_is__tco", "Idle speed", 0x7B674, 12),
        Word(128, "ip_isapwm__tco", "Idle airflow", 0x7A2E0, 12),
        Word(129, "ip_acin_n_sp_is__tco", "Idle speed", 0x7955E, 12),
        Word(130, "ip_n_vim_tia__tia", "DISA", 0x7B680, 16),
        Word(131, "ip_t_puc_deacc_1__n__maf_mmv", "Overrun fuel cut", 0x7C400, 48),
        Word(132, "ip_t_puc_deacc_2__n__maf_mmv", "Overrun fuel cut", 0x7C430, 48),
        Word(133, "ip_t_puc_deacc_3__n__maf_mmv", "Overrun fuel cut", 0x7C460, 48),
        Word(134, "ip_t_puc_deacc_4__n__maf_mmv", "Overrun fuel cut", 0x7C490, 48),
        Word(135, "ip_t_puc_deacc_5__n__maf_mmv", "Overrun fuel cut", 0x7C4C0, 48),
        Word(136, "ip_tps_sp_pvs__pvs__n", "Pedal / throttle", 0x7E4DC, 288),
        Word(137, "ip_tps_sp_pvs_add_low_n__n_dif__", "Pedal / throttle", 0x7E5FC, 32),
    });

    public static IReadOnlyList<OverlayMap> Maps { get; } = Array.AsReadOnly(BaseMaps
        .Concat(OverlaySettings.LaunchMaps)
        .Concat(WordMaps)
        .Append(new OverlayMap(OverlaySettings.Pops, "pops", "Pops & bangs", OverlaySettings.DefaultsAddress, 8, false, OverlaySettings.PopsGroup))
        .Append(new OverlayMap(OverlaySettings.LaunchContact, "reserved_139", "Reserved", 0xCFF88, 8, false, Reserved: true))
        .Append(new OverlayMap(OverlaySettings.Blip, "blip", "Downshift blip", 0xCFF90, 8, false, OverlaySettings.BlipGroup))
        .Append(new OverlayMap(OverlaySettings.BlipGears, "blip_gears", "Downshift blip: gears and tap", 0xCFF98, 8, false, OverlaySettings.BlipGearsGroup))
        .Append(new OverlayMap(OverlaySettings.BlipRatios, "blip_ratios", "Downshift blip: gear ratios", 0xCFFA0, 8, false, OverlaySettings.BlipRatiosGroup))
        .ToArray());

    /// <summary>V10.5's flashed Fun settings: groups 138..142, 8 bytes each from 0x71350, in the calibration.</summary>
    public const int CalibrationDefaults = 0x71350;

    /// <summary><see cref="Maps"/> as V10.5 lays them out: the same, with groups 138..142 in the calibration.</summary>
    public static IReadOnlyList<OverlayMap> MapsV105 { get; } = Array.AsReadOnly(Maps
        .Select(map => map.Index >= OverlaySettings.Pops ? map with { Address = CalibrationDefaults + (map.Index - OverlaySettings.Pops) * 8 } : map)
        .ToArray());

    /// <summary>V11 keeps every V10.5 ID and adds VE1 through VE8 as native 16-bit tables.</summary>
    public static IReadOnlyList<OverlayMap> MapsV11 { get; } = Array.AsReadOnly(MapsV105
        .Concat(Enumerable.Range(0, 8).Select(i => Word(143 + i, $"ip_map_ve_{i + 1}__map__n", "VE", 0x7EE20 + 512 * i, 512)
            with { ShortName = $"VE{i + 1}" }))
        .ToArray());

    /// <summary>
    /// Firmware 0.4 adds each VE's four zone tiers (2, 4, 6, 8 squares = 80, 144, 208, 272 bytes; IDs 151..182), the
    /// flash for the rest (OverlayZones). Zones are reserved: the client reaches them through their VE.
    /// </summary>
    public static IReadOnlyList<OverlayMap> MapsFw04 { get; } = Array.AsReadOnly(MapsV11
        .Concat(Enumerable.Range(0, OverlayZones.VeCount).SelectMany(i =>
            OverlayZones.Tiers.Select((slots, tier) => new OverlayMap(
                OverlayZones.ZoneId(OverlayZones.VeFirst + i, tier),
                $"ip_map_ve_{i + 1}__zone_{slots}", "VE zone",
                0x7EE20 + 512 * i, OverlayZones.BytesForSlots(slots), false,
                ElementBits: 16, Reserved: true) { ShortName = $"VE{i + 1} zone ({slots})" })))
        .ToArray());

    /// <summary>
    /// Firmware 0.6 (LTOV 11.2) adds 15 live-tunable tables (IDs 183..197): idle load compensation, ICV delete,
    /// torque management (8HP/DCT/auto) and tip-in / fast wall-film transients.
    /// </summary>
    private static IReadOnlyList<OverlayMap> ExtraMapsFw06 { get; } = Array.AsReadOnly(new[]
    {
        Word(183, "ip_dri_n_sp_is__tco", "Idle speed", 0x79F74, 12),
        Word(184, "ip_isapwm_dri__tco", "Idle airflow", 0x7A540, 12),
        Word(185, "ip_dri_acin_n_sp_is__tco", "Idle speed", 0x79F10, 12),
        Word(186, "ip_isapwm_acin__tco", "Idle airflow", 0x7A35C, 12),
        Word(187, "ip_isapwm_dri_acin__tco", "Idle airflow", 0x7A54C, 12),
        Word(188, "ip_pvs_isa_isapwm__isapwm", "Idle airflow", 0x7BA30, 24),
        Word(189, "ip_tqi_pvs__n__pvs", "Torque management", 0x7E8D4, 288),
        Word(190, "ip_pvs_tqi__n__tqi", "Torque management", 0x7BA6E, 288),
        new OverlayMap(191, "ip_iga_tqr__n__maf", "Torque management", 0x776C6, 72, false),
        new OverlayMap(192, "ip_iga_tqr_amt__n__maf", "Torque management", 0x7770E, 72, false),
        new OverlayMap(193, "ip_ti_pvs__pvs__n", "Wall-film / transients", 0x78CC6, 96, false),
        new OverlayMap(194, "ip_ti_pvs_cr_ae__n", "Wall-film / transients", 0x78D26, 8, false),
        new OverlayMap(195, "ip_ti_pvs_cr_pur__n", "Wall-film / transients", 0x78D2E, 8, false),
        new OverlayMap(196, "ip_ti_cr_pos_fast_wf__n", "Wall-film / transients", 0x78B2B, 8, false),
        new OverlayMap(197, "ip_ti_cr_neg_fast_wf__n", "Wall-film / transients", 0x78B23, 8, false),
    });

    /// <summary>Firmware 0.6 (LTOV 11.2, 198 catalogue entries): firmware 0.4/0.5 plus 15 additional live-tunable tables.</summary>
    public static IReadOnlyList<OverlayMap> MapsFw06 { get; } = Array.AsReadOnly(MapsFw04.Concat(ExtraMapsFw06).ToArray());

    /// <summary>
    /// Firmware 0.6.1 (LTOV 11.3, 202 catalogue entries): firmware 0.6 plus the four full-load VANOS curves (IDs
    /// 198..201), which the ECU follows above the load in <c>id_maf_fl_ivvt__n</c>.
    /// </summary>
    public static IReadOnlyList<OverlayMap> MapsFw061 { get; } = Array.AsReadOnly(MapsFw06.Concat(
    [
        new OverlayMap(198, "ip_cam_sp_ron98_in_fl__n", "VANOS", 0x7635C, 16, false),
        new OverlayMap(199, "ip_cam_sp_ron98_ex_fl__n", "VANOS", 0x76268, 16, false),
        new OverlayMap(200, "ip_cam_sp_e85_in_fl__n", "VANOS", 0x76174, 16, false),
        new OverlayMap(201, "ip_cam_sp_e85_ex_fl__n", "VANOS", 0x76080, 16, false),
    ]).ToArray());

    /// <summary>Firmware 0.6.5 adds the switched 12-point curve used by fixed-duty boost control.</summary>
    public static IReadOnlyList<OverlayMap> MapsFw065 { get; } = Array.AsReadOnly(MapsFw061
        .Append(Word(202, "ip_bc_fixed_pwm__n", "Boost control", 0x7D994, 24)).ToArray());

    /// <summary>Firmware 0.7: the same 203 entries, with launch control's contact and wheel step in group 139.</summary>
    public static IReadOnlyList<OverlayMap> MapsFw07 { get; } = Array.AsReadOnly(MapsFw065
        .Select(map => map.Index == OverlaySettings.LaunchContact
            ? map with { Key = "launch_contact", Group = "Launch control", ScalarGroup = OverlaySettings.LaunchContactGroup, Reserved = false }
            : map)
        .ToArray());

    /// <summary>Only use the catalogue matching the detected V11 minor.</summary>
    private static IReadOnlyList<OverlayMap>? ForV11(int minor) => minor switch
    {
        0 => MapsV11,
        1 => MapsFw04,
        2 => MapsFw06,
        3 => MapsFw061,
        4 => MapsFw065,
        5 => MapsFw07,
        _ => null,
    };

    // Status has no minor byte, so the V11 minor comes from the layout the header chose.
    // Both V10 layouts have the same IDs and lengths.
    internal static IReadOnlyList<OverlayMap> ForAllocation(int version, OverlayLayout? layout = null) => version switch
    {
        OverlayProtocol.Version => Maps,
        OverlayProtocol.VeVersion when ForV11(layout?.Minor ?? 0) is { } maps => maps,
        _ => throw new InvalidDataException("Unknown live allocation layout."),
    };

    /// <summary>The catalogue of the overlay of minor <paramref name="minor"/>: V10.5's from 5 on, V10.4's before.</summary>
    public static IReadOnlyList<OverlayMap> For(int minor) => minor >= 5 ? MapsV105 : Maps;

    /// <summary>The catalogue of the overlay in <paramref name="header"/>; V10.4's without one.</summary>
    public static IReadOnlyList<OverlayMap> For(OverlayHeader? header) =>
        header is { Version: OverlayProtocol.VeVersion } && ForV11(header.Minor) is { } maps ? maps : For(header?.Minor ?? 4);

    private static IReadOnlyList<OverlayMap> LoadCatalogue()
    {
        var assembly = typeof(OverlayCatalogue).Assembly;
        using var stream = assembly.GetManifestResourceStream(assembly.GetManifestResourceNames().Single(n => n.EndsWith("live_overlay_byte_maps.json")))!;
        using var doc = JsonDocument.Parse(stream);
        return Array.AsReadOnly(doc.RootElement.EnumerateArray().Select(e =>
        {
            var id = e.GetProperty("id").GetInt32();
            if (id < 5) return OverlayContract.Maps[id] with { RicherOnly = false };
            var name = e.GetProperty("name").GetString()!;
            var group = name.Contains("cam_") ? "VANOS" : name.Contains("iga_") ? "Timing" : "Other maps";
            return new OverlayMap(id, name, group, e.GetProperty("address").GetInt32(), e.GetProperty("bytes").GetInt32(), false);
        }).ToArray());
    }

    private static OverlayMap Word(int id, string name, string group, int address, int bytes) =>
        new(id, name, group, address, bytes, false, ElementBits: 16);
}
