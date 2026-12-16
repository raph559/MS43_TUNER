using MS43Logger.Core.Tuning;

namespace MS43Logger.Core.LiveTuning;

/// <summary>The hardcut in a bin: the manual gear limits (6 bytes at 0x75D47), the hysteresis (0x70BFF) and the cut mode (0x7131E).</summary>
public static class LimiterInBin
{
    public const int GearsAt = 0x75D47, HysteresisAt = 0x70BFF, ModeAt = 0x7131E;

    public sealed record Items(XdfTable Gears, XdfConstant Hysteresis, XdfConstant Mode);

    /// <summary>The three XDF items for <paramref name="slot"/> (1..3), or null when the XDF lacks one.</summary>
    public static Items? Find(XdfDefinition xdf, int slot = 1)
    {
        ArgumentNullException.ThrowIfNull(xdf);
        OverlayMapSwitch.ValidateSlot(slot);
        static bool At(XdfData data, int address, int count) => data is { ElementBits: 8, Signed: false, IsSupported: true }
            && data.Address is { } actual && BinImage.ToOffset(actual) == address && data.Count == count;
        var gears = xdf.Tables.FirstOrDefault(t => At(t.Z.Data, GearsAt, 6));
        var hysteresisAddress = OverlayMapSwitch.LimiterHysteresisAddress(slot);
        var hysteresis = xdf.Constants.FirstOrDefault(c => At(c.Data, hysteresisAddress, 1));
        if (hysteresis is null && slot > 1 && xdf.Constants.FirstOrDefault(c => At(c.Data, HysteresisAt, 1)) is { } slot1Hysteresis)
            hysteresis = slot1Hysteresis with { Title = $"{slot1Hysteresis.Title} (Slot {slot})", Data = slot1Hysteresis.Data with { Address = hysteresisAddress } };
        var mode = xdf.Constants.FirstOrDefault(c => At(c.Data, ModeAt, 1));
        return gears is null || hysteresis is null || mode is null ? null : new Items(gears, hysteresis, mode);
    }

    /// <summary>The flashed limiter as the bin holds it for <paramref name="slot"/> (the bin carries no "use live settings" flag).</summary>
    public static LimiterSettings Read(BinImage image, int slot = 1)
    {
        ArgumentNullException.ThrowIfNull(image);
        return OverlayMapSwitch.ReadLimiterFromImage(image.Bytes, slot);
    }

    /// <summary>
    /// Writes the settings into the document through its history, one step per changed item; <see cref="LimiterSettings.Payload"/>
    /// checks them first (each limit above the hysteresis).
    /// </summary>
    public static void Write(CalibrationDocument document, EditHistory history, Items items, LimiterSettings settings, string label)
    {
        ArgumentNullException.ThrowIfNull(document);
        ArgumentNullException.ThrowIfNull(history);
        ArgumentNullException.ThrowIfNull(items);
        ArgumentNullException.ThrowIfNull(settings);
        settings.Payload();
        var source = document.Image.ToArray(); settings.GearLimits.CopyTo(source, GearsAt);
        var plans = new[] { TableEdits.CopyFrom(document, items.Gears, BinImage.FromBytes(source)),
            TableEdits.SetConstantRaw(document, items.Hysteresis, settings.Hysteresis),
            TableEdits.SetConstantRaw(document, items.Mode, settings.IgnitionCut ? 1 : 0) };
        foreach (var plan in plans.Where(p => p.Changes.Count > 0)) history.Apply(plan, $"{label}: {plan.Item.Title}");
    }
}
