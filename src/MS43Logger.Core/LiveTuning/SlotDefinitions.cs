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

    /// <summary>The definition for a bin: with every item of its slots 2 and 3 when it has a map switch.</summary>
    public static XdfDefinition For(XdfDefinition xdf, BinImage image)
    {
        ArgumentNullException.ThrowIfNull(xdf);
        ArgumentNullException.ThrowIfNull(image);
        return OverlayMapSwitch.DetectInImage(image.Bytes) is { } mapSwitch ? WithSlots(xdf, mapSwitch.Slots) : xdf;
    }

    /// <summary>
    /// The definition with "Slot 2 - title" and "Slot 3 - title" for everything these slots have of their own, in categories
    /// "Slot 2" and "Slot 3". What the XDF defines already, as the one the firmware's builder writes, is left alone.
    /// </summary>
    public static XdfDefinition WithSlots(XdfDefinition xdf, SlotLayout slots)
    {
        ArgumentNullException.ThrowIfNull(xdf);
        ArgumentNullException.ThrowIfNull(slots);
        var added = new List<(XdfItem, string)>();
        foreach (var slot in new[] { 2, 3 })
        {
            foreach (var item in slots.Items)
            {
                if (Defines(xdf, item.At(slot))) continue;
                if (xdf.Tables.FirstOrDefault(table => IsAt(table.Z.Data, item.Slot1) && Size(table.Z.Data) == item.Bytes) is { } table)
                    added.Add((At(xdf, table, item.At(slot), slot), $"Slot {slot}"));
                else if (xdf.Constants.FirstOrDefault(constant => IsAt(constant.Data, item.Slot1) && Size(constant.Data) == item.Bytes) is { } constant)
                    added.Add((At(xdf, constant, item.At(slot), slot), $"Slot {slot}"));
            }
        }

        return xdf.With(added);
    }

    /// <summary>
    /// The definition for comparing two bins: <see cref="For"/> the first, and this app's own settings (pops, the blip, launch
    /// control's contact) by name when both bins keep them at the same places. An XDF does not know them.
    /// </summary>
    public static XdfDefinition ForComparison(XdfDefinition xdf, BinImage a, BinImage b)
    {
        var definition = For(xdf, a);
        ArgumentNullException.ThrowIfNull(b);
        if (!OverlayProtocol.IsCurrent(a.Bytes) || !OverlayProtocol.IsCurrent(b.Bytes)) return definition;
        var (ours, theirs) = (OwnSettings(a), OwnSettings(b));
        return definition.With(ours.Where(map => theirs.Any(other => other.Index == map.Index && other.Address == map.Address))
            .SelectMany(map => LiveScalarDefinitions.ConstantsFor(map, definition)!.Zip(map.ScalarGroup!.Fields,
                (constant, field) => ((XdfItem)constant, field.Definition!.Category)))
            .Where(pair => !Defines(definition, BinImage.ToOffset(((XdfConstant)pair.Item1).Data.Address!.Value))).ToList());
    }

    private static IReadOnlyList<OverlayMap> OwnSettings(BinImage image) =>
        OverlayCatalogue.For(OverlayHeader.Parse(image.Bytes.Slice(OverlayContract.HeaderAddress & 0x7FFFF, 16)))
            .Where(map => map.ScalarGroup?.Fields.All(field => field.Definition is not null) == true).ToList();

    private static bool Defines(XdfDefinition xdf, int address) =>
        xdf.Tables.Any(table => IsAt(table.Z.Data, address)) || xdf.Constants.Any(constant => IsAt(constant.Data, address));

    private static int Size(XdfData data) => data.Count * data.ElementBytes;

    private static bool IsAt(XdfData data, int address) => data.Address is { } at && BinImage.ToOffset(at) == address;

    private static bool Alike(XdfData a, XdfData b) => a.IsSupported && a.ElementBits == b.ElementBits && a.Signed == b.Signed
        && a.LsbFirst == b.LsbFirst && a.Rows == b.Rows && a.Cols == b.Cols;
}
