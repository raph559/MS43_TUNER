using System.Globalization;

namespace MS43Logger.Core.LiveTuning;

/// <summary>
/// A gearbox's engine speed per km/h in 1st to 4th, in the steps of the blip's ratio settings (0.5 rpm per km/h). A gear
/// that is null is left as it is.
/// </summary>
/// <param name="Detail">Where the values come from, for the list.</param>
public sealed record GearRatioSet(string Name, string Detail, IReadOnlyList<byte?> Raw)
{
    private static readonly string[] Ordinals = ["1st", "2nd", "3rd", "4th"];

    /// <summary>
    /// The M54 cars with their five-speed gearbox. The M54B25 values are the firmware's own and the M54B22's were set on an
    /// E46 320i; both are the gearbox (4.23, 2.52, 1.66, 1.22) times the final drive, on the same wheels. The M54B30's are
    /// worked out from its gearbox (4.21, 2.49, 1.66, 1.24) on those wheels.
    /// </summary>
    public static IReadOnlyList<GearRatioSet> Engines { get; } =
    [
        new("M54B22, 5-speed, 3.38 final drive", "Set on an E46 320i", [242, 144, 95, 72]),
        new("M54B25, 5-speed, 3.15 final drive", "The firmware's own values", [226, 134, 89, 67]),
        new("M54B30, 5-speed, 2.93 final drive", "Worked out from the gearbox", [209, 124, 82, 62]),
    ];

    /// <summary>"1st 121.0, 2nd 72.0, 3rd 47.5, 4th 36.0 rpm per km/h"; the gears it leaves alone are not named.</summary>
    public string Values => string.Join(", ", Raw.Select((raw, i) => raw is { } value ? $"{Ordinals[i]} {(value * 0.5).ToString("0.0", CultureInfo.InvariantCulture)}" : null)
        .OfType<string>()) + " rpm per km/h";

    /// <summary>
    /// The car's own ratios from a speed calibration: what the speedometer reads per rpm in each gear, which is the speed the
    /// firmware works with too. Null without a usable gear; a gear outside the firmware's limits is left out.
    /// </summary>
    public static GearRatioSet? FromCalibration(IReadOnlyDictionary<int, double>? kmhPerRpm)
    {
        if (kmhPerRpm is null) return null;
        var limits = OverlaySettings.Limits[OverlaySettings.BlipRatios];
        var raw = Enumerable.Range(0, 4).Select(i =>
            kmhPerRpm.TryGetValue(i + 1, out var ratio) && ratio > 0 && Math.Round(2 / ratio) is var steps && steps >= limits[i].Low && steps <= limits[i].High
                ? (byte?)steps : null).ToArray();
        return raw.Any(value => value is not null) ? new("This car's speed calibration", "Measured on the Performance tab", raw) : null;
    }

    /// <summary>Whether a ratio group holds these values.</summary>
    public bool Matches(ReadOnlySpan<byte> group)
    {
        for (var i = 0; i < Raw.Count; i++)
            if (Raw[i] is { } value && group[i] != value) return false;
        return true;
    }
}
