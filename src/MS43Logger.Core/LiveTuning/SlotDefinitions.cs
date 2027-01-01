using MS43Logger.Core.Tuning;

namespace MS43Logger.Core.LiveTuning;

/// <summary>
/// The XDF items of slots 2 and 3. The XDF that the firmware's builder writes names them "Slot 2 - title"; with the plain
/// MS43X001 XDF they are made from slot 1's, with its axes and scaling.
/// </summary>
public static class SlotDefinitions
{
    /// <summary>"Slot 2 - " in front of <paramref name="title"/>, as the builder's XDF writes it; slot 1 keeps its title.</summary>
    public static string TitleOf(string title, int slot) => slot == 1 ? title : $"Slot {slot} - {title}";

    /// <summary>The title without its slot.</summary>
    public static string Plain(string title)
    {
        ArgumentNullException.ThrowIfNull(title);
        return title.Length > 9 && title.StartsWith("Slot ", StringComparison.Ordinal) && title[5] is '2' or '3'
            && title.AsSpan(6, 3).SequenceEqual(" - ") ? title[9..] : title;
    }

    /// <summary>Slot 1's table read and written at <paramref name="address"/>, the place of <paramref name="slot"/>.</summary>
    public static XdfTable At(XdfDefinition xdf, XdfTable original, int address, int slot)
    {
        ArgumentNullException.ThrowIfNull(xdf);
        ArgumentNullException.ThrowIfNull(original);
        var data = original.Z.Data;
        if (IsAt(data, address)) return original;
        return xdf.Tables.FirstOrDefault(table => IsAt(table.Z.Data, address) && Alike(table.Z.Data, data))
            ?? original with { Title = TitleOf(original.Title, slot), Z = original.Z with { Data = data with { Address = address } } };
    }

    /// <summary>Slot 1's constant read and written at <paramref name="address"/>, the place of <paramref name="slot"/>.</summary>
    public static XdfConstant At(XdfDefinition xdf, XdfConstant original, int address, int slot)
    {
        ArgumentNullException.ThrowIfNull(xdf);
        ArgumentNullException.ThrowIfNull(original);
        var data = original.Data;
        if (IsAt(data, address)) return original;
        return xdf.Constants.FirstOrDefault(constant => IsAt(constant.Data, address) && Alike(constant.Data, data))
            ?? original with { Title = TitleOf(original.Title, slot), Data = data with { Address = address } };
    }

    private static bool IsAt(XdfData data, int address) => data.Address is { } at && BinImage.ToOffset(at) == address;

    private static bool Alike(XdfData a, XdfData b) => a.IsSupported && a.ElementBits == b.ElementBits && a.Signed == b.Signed
        && a.LsbFirst == b.LsbFirst && a.Rows == b.Rows && a.Cols == b.Cols;
}
