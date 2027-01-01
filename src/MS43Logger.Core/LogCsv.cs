using System.Globalization;

namespace MS43Logger.Core;

/// <summary>What every CSV log (Windows, Linux, Android and the command line) writes alike: a channel's column name and its cell.</summary>
public static class LogCsv
{
    // The ECU's names for the fuel trims say little; these are what every other tool calls them.
    private static readonly Dictionary<string, string> Trims = new(StringComparer.OrdinalIgnoreCase)
    {
        ["LAM1"] = "STFT bank 1", ["LAM2"] = "STFT bank 2",
        ["LAMBDA1%"] = "STFT bank 1", ["LAMBDA2%"] = "STFT bank 2",
        ["TIADFAC1"] = "LTFT bank 1", ["TIADFAC2"] = "LTFT bank 2",
        ["TIADADD1"] = "LTFT additive bank 1", ["TIADADD2"] = "LTFT additive bank 2",
    };

    /// <summary>"STFT bank 1" for LAM1, "LTFT bank 2" for TIADFAC2; null for a channel that is no fuel trim.</summary>
    public static string? TrimName(string channelId) => Trims.GetValueOrDefault(channelId ?? string.Empty);

    /// <summary>The channel's id, as the logging definition names it, with a fuel trim's usual name beside it: "LAM1 (STFT bank 1)".</summary>
    public static string Column(AdxValueDefinition channel)
    {
        ArgumentNullException.ThrowIfNull(channel);
        return TrimName(channel.Id) is { } name ? $"{channel.Id} ({name})" : channel.Id;
    }

    /// <summary>The value with the channel's decimals, or an empty cell for a value the sample does not give.</summary>
    public static string Cell(DecodedValue value)
    {
        ArgumentNullException.ThrowIfNull(value);
        return double.IsFinite(value.Value)
            ? value.Value.ToString($"F{Math.Clamp(value.Definition.DigitCount, 0, 6)}", CultureInfo.InvariantCulture)
            : string.Empty;
    }
}
