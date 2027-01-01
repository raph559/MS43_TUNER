namespace MS43Logger.Core;

/// <summary>
/// The fuel the engine burns, worked out from each sample: the measured air over the ECU's own mixture target, corrected by
/// its short and long term trims, and nothing while the overrun cut is on. The injection time alone cannot say it without
/// the injectors' size, and the ECU keeps sending one (about 1.1 ms) through a cut.
/// <para>
/// The target is on the scale of the fuel in use (14.7 at lambda 1 on petrol, 9.8 on E85), so it already holds the larger
/// quantity E85 takes, with or without a flex-fuel sensor: only the density changes.
/// </para>
/// <para>
/// Checked on three drives of the reference car: from idle to full load (450 kg/h) this fuel over the injectors' open time
/// stays within 4 % of one constant, so it follows what the ECU injects; and in the emulator on petrol and on E85, where that
/// constant is the same within 2 %.
/// </para>
/// </summary>
public static class FuelUse
{
    /// <summary>Litres an hour.</summary>
    public const string FlowId = "FUELFLOW";

    /// <summary>Litres per 100 km; missing below <see cref="SlowestKmh"/>.</summary>
    public const string ConsumptionId = "FUELCONS";

    /// <summary>Below this speed a figure per 100 km means nothing: the one per hour does.</summary>
    public const double SlowestKmh = 5;

    /// <summary>A mixture target richer than this is a sample without one (the ECU sends 0 before its first calculation).</summary>
    private const double RichestTarget = 5;

    private const double PetrolKgPerLitre = 0.745, E85KgPerLitre = 0.785;

    /// <summary>Targets below this are E85's (9.8 at lambda 1); the richest petrol ones stay above it.</summary>
    private const double RichestPetrolTarget = 10.3;

    private const string Air = "MAF", Target = "AFTARGET", Rpm = "N", Speed = "VS", Cut = "PUCSTATE";

    private static readonly string[] Inputs = [Air, Target, "LAM1", "LAM2", "TIADFAC1", "TIADFAC2", Rpm, Speed];

    /// <summary>
    /// The two channels for a definition that carries everything they need (MS43X001's does); none otherwise: the stock
    /// logging definitions hold no mixture target.
    /// </summary>
    internal static IReadOnlyList<AdxValueDefinition> ChannelsOf(IReadOnlyList<AdxValueDefinition> values, IReadOnlyList<AdxBitmaskDefinition> bitmasks)
    {
        var inputs = new List<AdxVariableReference>();
        foreach (var id in Inputs)
        {
            if (values.FirstOrDefault(value => string.Equals(value.Id, id, StringComparison.OrdinalIgnoreCase)) is not { } found) return [];
            inputs.Add(new AdxVariableReference(id, AdxVariableKind.Link, found.IdHash));
        }

        if (!bitmasks.Any(bitmask => string.Equals(bitmask.Id, Cut, StringComparison.OrdinalIgnoreCase))) return [];
        inputs.Add(new AdxVariableReference(Cut, AdxVariableKind.Bit, Cut));
        return
        [
            Channel(FlowId, "Fuel Flow", "L/h", digits: 2, inputs, FlowOf),
            Channel(ConsumptionId, "Fuel Consumption", "L/100 km", digits: 1, inputs, v => Per100Km(FlowOf(v), v[Speed])),
        ];
    }

    /// <summary>Litres an hour, or NaN without a mixture target. The trims are in %.</summary>
    public static double Flow(double airKgPerHour, double airFuelTarget, double shortTrim, double longTrim, double rpm, bool isCut)
    {
        if (isCut || rpm <= 0) return 0;
        if (!(airFuelTarget >= RichestTarget)) return double.NaN;
        var kgPerHour = airKgPerHour / airFuelTarget * (1 + shortTrim / 100) * (1 + longTrim / 100);
        return kgPerHour / (airFuelTarget < RichestPetrolTarget ? E85KgPerLitre : PetrolKgPerLitre);
    }

    /// <summary>Litres per 100 km at this flow and speed, or NaN below <see cref="SlowestKmh"/>.</summary>
    public static double Per100Km(double litresPerHour, double kmh) => kmh >= SlowestKmh ? litresPerHour / kmh * 100 : double.NaN;

    private static double FlowOf(IReadOnlyDictionary<string, double> v) =>
        Flow(v[Air], v[Target], (v["LAM1"] + v["LAM2"]) / 2, (v["TIADFAC1"] + v["TIADFAC2"]) / 2, v[Rpm], v[Cut] > 0);

    private static AdxValueDefinition Channel(string id, string title, string unit, int digits, IReadOnlyList<AdxVariableReference> inputs,
        Func<IReadOnlyDictionary<string, double>, double> formula) =>
        new(id, id, title, $"{title} ({unit})", PacketOffset: 0, SizeInBits: 0, Signed: false, LsbFirst: false, FloatingPoint: false,
            DigitCount: digits, OutputType: 3, Equation: string.Empty, LookupIdHash: null, Variables: inputs) { Formula = formula };
}
