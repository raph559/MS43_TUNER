using MS43Logger.Core.Tuning;

namespace MS43Logger.Core.LiveTuning;

/// <summary>
/// The hardcut in a bin: the soft limits per gear (6 bytes, one table per kind of gearbox), the hysteresis and the cut mode.
/// </summary>
public static class LimiterInBin
{
    public const int GearsAt = 0x75D47, AutomaticGearsAt = 0x75D2C, HysteresisAt = 0x70BFF, ModeAt = 0x7131E;

    public sealed record Items(XdfTable Gears, XdfConstant Hysteresis, XdfConstant Mode);

    /// <summary>Where a slot's hardcut is for a manual or an automatic gearbox; without a map switch, the original places.</summary>
    public static (int Gears, int Hysteresis, int Mode) PlaceOf(SlotLayout? slots, int slot, bool automatic)
    {
        OverlayMapSwitch.ValidateSlot(slot);
        var gears = automatic ? AutomaticGearsAt : GearsAt;
        return slots is null ? (gears, HysteresisAt, ModeAt)
            : (slots.Address(gears, slot), slots.Address(HysteresisAt, slot), slots.Address(ModeAt, slot));
    }

    /// <summary>The three XDF items for a slot of a bin with <paramref name="slots"/>, or null when the XDF lacks one.</summary>
    public static Items? Find(XdfDefinition xdf, SlotLayout? slots = null, int slot = 1, bool automatic = false)
    {
        ArgumentNullException.ThrowIfNull(xdf);
        static bool At(XdfData data, int address, int count) => data is { ElementBits: 8, Signed: false, IsSupported: true }
            && data.Address is { } actual && BinImage.ToOffset(actual) == address && data.Count == count;
        var original = PlaceOf(null, 1, automatic);
        var place = PlaceOf(slots, slot, automatic);
        var gears = xdf.Tables.FirstOrDefault(t => At(t.Z.Data, original.Gears, 6));
        var hysteresis = xdf.Constants.FirstOrDefault(c => At(c.Data, original.Hysteresis, 1));
        var mode = xdf.Constants.FirstOrDefault(c => At(c.Data, original.Mode, 1));
        return gears is null || hysteresis is null || mode is null ? null
            : new Items(SlotDefinitions.At(xdf, gears, place.Gears, slot), SlotDefinitions.At(xdf, hysteresis, place.Hysteresis, slot),
                SlotDefinitions.At(xdf, mode, place.Mode, slot));
    }

    /// <summary>The flashed limiter as the bin holds it for <paramref name="slot"/> (the bin carries no "use live settings" flag).</summary>
    public static LimiterSettings Read(BinImage image, int slot = 1, bool automatic = false)
    {
        ArgumentNullException.ThrowIfNull(image);
        var place = PlaceOf(OverlayMapSwitch.DetectInImage(image.Bytes)?.Slots, slot, automatic);
        return new LimiterSettings(image.Bytes.Slice(place.Gears, 6).ToArray(), image.Bytes[place.Hysteresis], image.Bytes[place.Mode] != 0, false);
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
        var source = document.Image.ToArray();
        settings.GearLimits.CopyTo(source, BinImage.ToOffset(items.Gears.Z.Data.Address!.Value));
        var plans = new[] { TableEdits.CopyFrom(document, items.Gears, BinImage.FromBytes(source)),
            TableEdits.SetConstantRaw(document, items.Hysteresis, settings.Hysteresis),
            TableEdits.SetConstantRaw(document, items.Mode, settings.IgnitionCut ? 1 : 0) };
        foreach (var plan in plans.Where(p => p.Changes.Count > 0)) history.Apply(plan, $"{label}: {plan.Item.Title}");
    }
}
