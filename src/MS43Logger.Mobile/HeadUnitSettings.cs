using System.Globalization;
using System.Text.Json;
using MS43Logger.Core.Performance;

namespace MS43Logger.Mobile;

/// <summary>
/// What the head unit remembers besides the Live layout: how the app behaves around the cable, and the car values and
/// calibrations the Performance tests use (the same ones the PC keeps in its settings: test mass, tyre size, gearbox,
/// the full-pedal reading and the speed per engine speed in each gear). Kept as one JSON text; an unreadable or missing
/// one gives the defaults.
/// </summary>
public sealed class HeadUnitSettings
{
    /// <summary>Connect as soon as the cable is plugged in or the app opens with it.</summary>
    public bool ConnectOnCable { get; set; } = true;

    /// <summary>Start a CSV log with every connect.</summary>
    public bool LogOnConnect { get; set; }

    /// <summary>Keep the head unit's screen on while the app is in front.</summary>
    public bool KeepScreenOn { get; set; } = true;

    /// <summary>
    /// Keep the link, the log and a running test alive while another app is in front (CarPlay): Android is told the app
    /// is in use, with a notification, for as long as the car is connected.
    /// </summary>
    public bool RunInBackground { get; set; } = true;

    /// <summary>Show a small strip of readings on top of other apps (CarPlay) while the car is connected.</summary>
    public bool ShowOverlay { get; set; } = true;

    /// <summary>The readings of the strip, up to four channel ids.</summary>
    public List<string> OverlayChannels { get; set; } = [.. OverlayStrip.DefaultChannels];

    /// <summary>Where the strip was dragged to, in pixels from the screen's top left; null until it is moved.</summary>
    public int? OverlayX { get; set; }

    public int? OverlayY { get; set; }

    /// <summary>Mark each dial's highest value since the peaks were reset.</summary>
    public bool ShowPeaks { get; set; } = true;

    /// <summary>Live tuning: the grid scrolls by itself to keep the engine's position in view.</summary>
    public bool FollowEngine { get; set; }

    /// <summary>Live tuning: the cells the engine has been on are marked on the grid.</summary>
    public bool MarkVisited { get; set; }

    /// <summary>Live tuning: on an ignition map, the cells where the ECU took timing back for knock are marked.</summary>
    public bool MarkKnock { get; set; }

    /// <summary>A pull's own band by preset ("pull-3": [2500, 6000]); a preset without one runs over its usual band.</summary>
    public Dictionary<string, double[]> PullBands { get; set; } = new();

    /// <summary>With the automatic theme: when Day starts and when Night starts, as "HH:mm" on the head unit's clock.</summary>
    public string DayFrom { get; set; } = "07:00";

    public string NightFrom { get; set; } = "18:00";

    /// <summary>Whether the screen is in Day at <paramref name="now"/>: the chosen theme, or the clock with the automatic one.</summary>
    public bool IsDayAt(DateTime now)
    {
        if (Theme != "auto") return Theme == "day";
        if (ParseTime(DayFrom) is not { } day || ParseTime(NightFrom) is not { } night || day == night) return false;
        var at = now.TimeOfDay;
        return day < night ? at >= day && at < night : at >= day || at < night;
    }

    /// <summary>Sets the two times of the automatic theme; the problem in words when one is not a time of day.</summary>
    public string? SetThemeTimes(string dayFrom, string nightFrom)
    {
        if (ParseTime(dayFrom) is not { } day || ParseTime(nightFrom) is not { } night) return "Write each time as hours and minutes, for example 07:30.";
        if (day == night) return "Day and Night cannot start at the same time.";
        (DayFrom, NightFrom) = (FormatTime(day), FormatTime(night));
        return null;
    }

    private static string FormatTime(TimeSpan time) => $"{time.Hours:00}:{time.Minutes:00}";

    private static TimeSpan? ParseTime(string? text)
    {
        var parts = (text ?? string.Empty).Trim().Replace('.', ':').Replace('h', ':').Split(':');
        if (parts.Length is < 1 or > 2 || !int.TryParse(parts[0], out var hours) || hours is < 0 or > 23) return null;
        var minutes = 0;
        if (parts.Length == 2 && parts[1].Length > 0 && (!int.TryParse(parts[1], out minutes) || minutes is < 0 or > 59)) return null;
        return new TimeSpan(hours, minutes, 0);
    }

    /// <summary>"night" or "day": the two themes of the design system.</summary>
    public string Theme { get; set; } = "night";

    public bool IsDay => IsDayAt(DateTime.Now);

    /// <summary>The warning limits the driver set, by channel id.</summary>
    public Dictionary<string, ChannelLimit> Limits { get; set; } = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>
    /// The warning limits for the reference E46 M54, put in once over whatever those channels held (later changes are the
    /// driver's own). Oil above 130 °C and coolant above 112 °C (it runs 92 to 96 warm; the M54's map thermostat may
    /// let it reach about 110 at a light cruise); intake air above 60 °C; the battery below 11.8 V (a weak battery at
    /// rest, or no charge) or above 15.2 V (a faulty regulator); knock taking more than 5° on average; the injectors
    /// above 90 % duty (73 % is the most logged). The amber "near" band is a tenth of the dial below each, so it shows before the limit.
    /// </summary>
    public static IReadOnlyDictionary<string, ChannelLimit> CarLimits { get; } = new Dictionary<string, ChannelLimit>(StringComparer.OrdinalIgnoreCase)
    {
        ["TOIL"] = new(null, 130),
        ["TCO"] = new(null, 112),
        ["TIA"] = new(null, 60),
        ["VB"] = new(11.8, 15.2),
        ["IGAKNKAVG"] = new(-5, null),
        ["INJDC"] = new(null, 90),
    };

    /// <summary>Whether <see cref="CarLimits"/> have been put in; true from then on.</summary>
    public bool CarLimitsApplied { get; set; }

    /// <summary>The car with its driver, for the power estimate.</summary>
    public double TestMassKg { get; set; } = 1480;

    /// <summary>A size such as "205/55 R16".</summary>
    public string TyreSize { get; set; } = "205/55 R16";

    public bool Automatic { get; set; }

    /// <summary>The pedal reading (°PVS) with the pedal floored, from the Pedal test; null until calibrated.</summary>
    public double? FullPedal { get; set; }

    /// <summary>Speed per engine speed in each gear (km/h per rpm), from the speed calibration.</summary>
    public Dictionary<int, double> KmhPerRpm { get; set; } = new();

    /// <summary>What the speedometer read per rpm in each gear as captured, before a GPS correction.</summary>
    public Dictionary<int, double> SpeedometerKmhPerRpm { get; set; } = new();

    /// <summary>Whether each calibrated gear was corrected against a GPS speed.</summary>
    public Dictionary<int, bool> GpsChecked { get; set; } = new();

    public static HeadUnitSettings Load(string? json)
    {
        if (string.IsNullOrWhiteSpace(json))
        {
            var fresh = new HeadUnitSettings();
            fresh.Normalize();
            return fresh;
        }
        try
        {
            var settings = JsonSerializer.Deserialize<HeadUnitSettings>(json) ?? new HeadUnitSettings();
            settings.Normalize();
            return settings;
        }
        catch (Exception error) when (error is JsonException or NotSupportedException or InvalidOperationException)
        {
            var fresh = new HeadUnitSettings();
            fresh.Normalize();
            return fresh;
        }
    }

    public string Save() => JsonSerializer.Serialize(this);

    /// <summary>The inputs every test and comparison is computed with, as the settings are now.</summary>
    public AnalysisInputs Inputs() => new(
        new CarValues(TestMassKg, TyreSize, Automatic),
        new Dictionary<int, double>(KmhPerRpm),
        FullPedal ?? 0,
        new Dictionary<int, double>(SpeedometerKmhPerRpm),
        GpsChecked.Where(pair => pair.Value).Select(pair => pair.Key).Order().ToArray());

    /// <summary>Sets the test mass from typed text: 500 to 3000 kg. Returns the problem, or null.</summary>
    public string? SetMass(string text)
    {
        if (!double.TryParse((text ?? string.Empty).Trim().Replace(',', '.'), NumberStyles.Float, CultureInfo.InvariantCulture, out var kg) || kg < 500 || kg > 3000)
            return "The test mass is the car with its driver, between 500 and 3000 kg.";
        TestMassKg = Math.Round(kg);
        return null;
    }

    /// <summary>Sets the tyre size from typed text such as "225/45 R17". Returns the problem, or null.</summary>
    public string? SetTyre(string text)
    {
        var size = (text ?? string.Empty).Trim().ToUpperInvariant();
        if (RunMath.TyreCircumference(size) is null) return "Write the tyre size as on the sidewall, for example 225/45 R17.";
        TyreSize = size;
        return null;
    }

    private void Normalize()
    {
        if (!(TestMassKg >= 500 && TestMassKg <= 3000)) TestMassKg = 1480;
        if (RunMath.TyreCircumference(TyreSize ?? string.Empty) is null) TyreSize = "205/55 R16";
        if (FullPedal is { } full && !(full >= 10 && full <= 130)) FullPedal = null;
        if (Theme is not ("night" or "day" or "auto")) Theme = "night";
        if (ParseTime(DayFrom) is null || ParseTime(NightFrom) is null || ParseTime(DayFrom) == ParseTime(NightFrom)) (DayFrom, NightFrom) = ("07:00", "18:00");
        PullBands ??= new();
        OverlayChannels = (OverlayChannels ?? [.. OverlayStrip.DefaultChannels]).Where(id => !string.IsNullOrWhiteSpace(id))
            .Distinct(StringComparer.OrdinalIgnoreCase).Take(OverlayStrip.MaxCells).ToList();
        Limits = new Dictionary<string, ChannelLimit>(Limits ?? new(), StringComparer.OrdinalIgnoreCase);
        if (!CarLimitsApplied)
        {
            foreach (var (id, limit) in CarLimits) Limits[id] = limit;
            CarLimitsApplied = true;
        }
        KmhPerRpm ??= new();
        SpeedometerKmhPerRpm ??= new();
        GpsChecked ??= new();
    }
}
