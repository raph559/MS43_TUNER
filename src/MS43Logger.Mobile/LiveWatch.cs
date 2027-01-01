using System.Globalization;
using MS43Logger.Core;

namespace MS43Logger.Mobile;

/// <summary>A channel's warning limits; either end may be absent.</summary>
public sealed record ChannelLimit(double? Low, double? High);

/// <summary>Where a value stands against its limits: inside, outside (Below, Above), or inside but close to one (NearBelow, NearAbove).</summary>
public enum LimitBreach { None, Below, Above, NearBelow, NearAbove }

public static class LimitBreachExtensions
{
    public static bool IsOver(this LimitBreach level) => level is LimitBreach.Below or LimitBreach.Above;

    public static bool IsNear(this LimitBreach level) => level is LimitBreach.NearBelow or LimitBreach.NearAbove;
}

/// <summary>
/// What the app watches in every sample, whatever the screen shows: each channel's lowest and highest value since the
/// peaks were last reset, and whether a value is outside the limits the driver set for its channel. The limits live in
/// the settings; the peaks last as long as the app runs.
/// </summary>
public sealed class LiveWatch(HeadUnitSettings settings, Action saveSettings, TimeProvider? time = null)
{
    private readonly TimeProvider _time = time ?? TimeProvider.System;
    private readonly Dictionary<string, (double Min, double Max)> _peaks = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, double> _last = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>When the peaks were last reset (or the first sample came).</summary>
    public DateTimeOffset? Since { get; private set; }

    /// <summary>Takes a sample: the peaks follow it.</summary>
    public void Push(IReadOnlyList<DecodedValue> values)
    {
        ArgumentNullException.ThrowIfNull(values);
        Since ??= _time.GetLocalNow();
        foreach (var value in values)
        {
            var id = value.Definition.Id;
            if (!double.IsFinite(value.Value))
            {
                // Missing now (a consumption per 100 km at a standstill): the value before it no longer counts for a warning.
                _last.Remove(id);
                continue;
            }
            _last[id] = value.Value;
            _peaks[id] = _peaks.TryGetValue(id, out var peak)
                ? (Math.Min(peak.Min, value.Value), Math.Max(peak.Max, value.Value))
                : (value.Value, value.Value);
        }
    }

    /// <summary>The link is gone: the last values no longer count for warnings; the peaks stay.</summary>
    public void LinkLost() => _last.Clear();

    public (double Min, double Max)? PeakOf(string channelId) => _peaks.TryGetValue(channelId, out var peak) ? peak : null;

    /// <summary>Forgets one channel's peaks, or all of them; they start again from the next sample.</summary>
    public void ResetPeaks(string? channelId = null)
    {
        if (channelId is null)
        {
            _peaks.Clear();
            Since = null;
        }
        else
        {
            _peaks.Remove(channelId);
        }
    }

    public ChannelLimit? LimitOf(string channelId) => settings.Limits.TryGetValue(channelId, out var limit) ? limit : null;

    /// <summary>
    /// Sets a channel's limits from typed text; an empty box is no limit at that end, both empty removes the warning.
    /// Returns the problem, or null when saved.
    /// </summary>
    public string? SetLimit(string channelId, string? lowText, string? highText)
    {
        if (!TryParse(lowText, out var low) || !TryParse(highText, out var high)) return "A limit is a number, or empty for none.";
        if (low is { } l && high is { } h && l >= h) return "The lower limit must be below the upper one.";
        if (low is null && high is null) settings.Limits.Remove(channelId);
        else settings.Limits[channelId] = new ChannelLimit(low, high);
        saveSettings();
        return null;
    }

    public LimitBreach BreachOf(string channelId, double? value)
    {
        if (value is not { } v || !double.IsFinite(v) || LimitOf(channelId) is not { } limit) return LimitBreach.None;
        return limit.High is { } high && v > high ? LimitBreach.Above
            : limit.Low is { } low && v < low ? LimitBreach.Below
            : LimitBreach.None;
    }

    /// <summary>How close to a limit counts as approaching it: this share of the channel's scale (oil 40 to 160 °C: 12 °C).</summary>
    public const double NearShare = 0.10;

    /// <summary>As <see cref="BreachOf"/>, and NearBelow or NearAbove for a value still inside its limits but within <see cref="NearShare"/> of one.</summary>
    public LimitBreach LevelOf(LiveChannel channel, double? value)
    {
        ArgumentNullException.ThrowIfNull(channel);
        var breach = BreachOf(channel.Id, value);
        if (breach != LimitBreach.None || value is not { } v || !double.IsFinite(v) || LimitOf(channel.Id) is not { } limit) return breach;
        var margin = (channel.Scale.Max - channel.Scale.Min) * NearShare;
        return limit.High is { } high && v >= high - margin ? LimitBreach.NearAbove
            : limit.Low is { } low && v <= low + margin ? LimitBreach.NearBelow
            : LimitBreach.None;
    }

    /// <summary>A sentence for every channel approaching a limit without being past it: "Oil 121 °C: near 125 °C".</summary>
    public IReadOnlyList<string> Cautions(IReadOnlyList<LiveChannel> channels)
    {
        if (settings.Limits.Count == 0 || _last.Count == 0) return [];
        var cautions = new List<string>();
        foreach (var channel in channels)
        {
            if (!_last.TryGetValue(channel.Id, out var value)) continue;
            var level = LevelOf(channel, value);
            if (!level.IsNear()) continue;
            var limit = LimitOf(channel.Id)!;
            var unit = channel.Unit.Length > 0 ? " " + channel.Unit : string.Empty;
            var edge = level == LimitBreach.NearAbove ? limit.High!.Value : limit.Low!.Value;
            cautions.Add($"{channel.Title} {Format(value, channel)}{unit}: near {Format(edge, channel)}{unit}");
        }
        return cautions;
    }

    /// <summary>
    /// A sentence for every channel now outside its limits, whether it is on screen or not: "Oil 127 °C: above 125 °C".
    /// </summary>
    public IReadOnlyList<string> Warnings(IReadOnlyList<LiveChannel> channels)
    {
        if (settings.Limits.Count == 0 || _last.Count == 0) return [];
        var warnings = new List<string>();
        foreach (var channel in channels)
        {
            if (!_last.TryGetValue(channel.Id, out var value)) continue;
            var breach = BreachOf(channel.Id, value);
            if (breach == LimitBreach.None) continue;
            var limit = LimitOf(channel.Id)!;
            var unit = channel.Unit.Length > 0 ? " " + channel.Unit : string.Empty;
            warnings.Add($"{channel.Title} {Format(value, channel)}{unit}: "
                + (breach == LimitBreach.Above ? $"above {Format(limit.High!.Value, channel)}{unit}" : $"below {Format(limit.Low!.Value, channel)}{unit}"));
        }
        return warnings;
    }

    /// <summary>"above 125 °C", "below 12 V", "40 to 125 °C", or null without limits.</summary>
    public string? LimitText(LiveChannel channel)
    {
        if (LimitOf(channel.Id) is not { } limit) return null;
        var unit = channel.Unit.Length > 0 ? " " + channel.Unit : string.Empty;
        return (limit.Low, limit.High) switch
        {
            ({ } low, { } high) => $"outside {Format(low, channel)} to {Format(high, channel)}{unit}",
            (null, { } high) => $"above {Format(high, channel)}{unit}",
            ({ } low, null) => $"below {Format(low, channel)}{unit}",
            _ => null,
        };
    }

    public static string Format(double value, LiveChannel channel)
    {
        var text = value.ToString("F" + channel.Scale.Decimals, CultureInfo.InvariantCulture);
        return text.StartsWith('-') && text.Trim('-', '0', '.').Length == 0 ? text[1..] : text;
    }

    private static bool TryParse(string? text, out double? value)
    {
        value = null;
        if (string.IsNullOrWhiteSpace(text)) return true;
        if (!double.TryParse(text.Trim().Replace(',', '.').Replace('−', '-'), NumberStyles.Float, CultureInfo.InvariantCulture, out var parsed) || !double.IsFinite(parsed))
            return false;
        value = parsed;
        return true;
    }
}
