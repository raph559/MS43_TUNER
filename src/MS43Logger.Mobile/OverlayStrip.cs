using MS43Logger.Core;

namespace MS43Logger.Mobile;

/// <summary>One reading of the strip: its short name, its value as shown ("n/a" without one), its unit, and whether it is outside its limits.</summary>
public sealed record OverlayCell(string Title, string Value, string Unit, bool Breach, bool Near = false);

/// <summary>
/// What the strip shows: its readings, the first warning in words (with how many more) when any reading is outside its
/// limits, and otherwise the first reading that is approaching one.
/// </summary>
public sealed record OverlayContent(IReadOnlyList<OverlayCell> Cells, string? Warning, string? Caution = null);

/// <summary>
/// The strip drawn over other apps (CarPlay) while the car is connected: up to four readings the driver chose, and the
/// warning limits in words. The warning covers every channel with a limit, on the strip or not.
/// </summary>
public static class OverlayStrip
{
    public const int MaxCells = 4;

    public static IReadOnlyList<string> DefaultChannels { get; } = ["TOIL", "TCO", "VB"];

    public static OverlayContent Build(IReadOnlyList<LiveChannel> channels, IReadOnlyList<string> ids, LiveSample? sample, LiveWatch watch)
    {
        ArgumentNullException.ThrowIfNull(channels);
        ArgumentNullException.ThrowIfNull(ids);
        ArgumentNullException.ThrowIfNull(watch);
        var values = new Dictionary<string, double>(StringComparer.OrdinalIgnoreCase);
        foreach (var value in sample?.Values ?? [])
            if (double.IsFinite(value.Value)) values[value.Definition.Id] = value.Value;

        var cells = new List<OverlayCell>();
        foreach (var id in ids.Distinct(StringComparer.OrdinalIgnoreCase).Take(MaxCells))
        {
            if (channels.FirstOrDefault(channel => channel.Id.Equals(id, StringComparison.OrdinalIgnoreCase)) is not { } channel) continue;
            double? value = values.TryGetValue(channel.Id, out var found) ? found : null;
            var level = watch.LevelOf(channel, value);
            cells.Add(new OverlayCell(channel.Title, value is { } v ? LiveWatch.Format(v, channel) : "n/a", channel.Unit, level.IsOver(), level.IsNear()));
        }

        var warnings = sample is null ? [] : watch.Warnings(channels);
        var warning = warnings.Count switch
        {
            0 => null,
            1 => warnings[0],
            _ => $"{warnings[0]}, and {warnings.Count - 1} more",
        };
        var cautions = sample is null || warning is not null ? [] : watch.Cautions(channels);
        var caution = cautions.Count switch
        {
            0 => null,
            1 => cautions[0],
            _ => $"{cautions[0]}, and {cautions.Count - 1} more",
        };
        return new OverlayContent(cells, warning, caution);
    }
}
