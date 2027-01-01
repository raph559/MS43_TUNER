using System.Globalization;

namespace MS43Logger.Core;

/// <summary>What every CSV log (Windows, Linux, Android and the command line) writes alike: a channel's column name and its cell.</summary>
public static class LogCsv
{
    /// <summary>The channel's id, as the logging definition names it.</summary>
    public static string Column(AdxValueDefinition channel)
    {
        ArgumentNullException.ThrowIfNull(channel);
        return channel.Id;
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
