using MS43Logger.Core.LiveTuning;
using MS43Logger.Core.Tuning;

namespace MS43Logger.Core.Tests;

/// <summary>Slots 2 and 3 as items and as views of a bin, with the XDF the app carries.</summary>
public sealed class SlotDefinitionsTests
{
    private static readonly Lazy<XdfDefinition> Xdf = new(() =>
    {
        for (var directory = new DirectoryInfo(AppContext.BaseDirectory); directory is not null; directory = directory.Parent)
            if (Path.Combine(directory.FullName, "definitions", "Siemens_MS43_MS43X001_512K_v1.0.0.xdf") is var path && File.Exists(path))
                return XdfDefinition.LoadFromFile(path);
        throw new FileNotFoundException("the bundled XDF");
    });

    private static BinImage Bin(SlotLayout slots, int minor, byte[]? bytes = null)
    {
        bytes ??= FakeOverlayEcu.MapSwitchImage(slots: slots);
        "LTOV"u8.CopyTo(bytes.AsSpan(0x4B544));
        (bytes[0x4B548], bytes[0x4B549]) = (11, (byte)minor);
        return BinImage.FromBytes(bytes, "slots.bin");
    }

    [Theory]
    [InlineData(1, 42)]
    [InlineData(2, 62)]
    public void AThreeSlotBinGetsTheItemsItsXdfLacks(int version, int perSlot)
    {
        var slots = SlotLayout.For(version)!;
        var image = Bin(slots, version == 1 ? 4 : 5);
        var xdf = SlotDefinitions.For(Xdf.Value, image);
        var catalog = new XdfCatalog(xdf);
        foreach (var slot in new[] { 2, 3 })
        {
            var items = catalog.InCategory($"Slot {slot}");
            Assert.Equal(perSlot, items.Count);
            Assert.All(items, item => Assert.StartsWith($"Slot {slot} - ", item.Title, StringComparison.Ordinal));
        }

        // Each is slot 1's item at the slot's own place: the same axes, scaling and choices, and an id nothing else has.
        var ignition = xdf.Tables.Single(table => table.Title == "Slot 2 - ip_iga_ron98_pl__n__maf");
        var original = Xdf.Value.Tables.Single(table => table.Title == "ip_iga_ron98_pl__n__maf");
        Assert.Equal(0x71480, BinImage.ToOffset(ignition.Z.Data.Address!.Value));
        Assert.Equal((original.X, original.Y, original.Z.Math, original.Z.Units), (ignition.X, ignition.Y, ignition.Z.Math, ignition.Z.Units));
        var ids = xdf.Tables.Cast<XdfItem>().Concat(xdf.Constants).Skip(Xdf.Value.Tables.Count).Where(item => item.Title.StartsWith("Slot ", StringComparison.Ordinal)).Select(item => item.UniqueId).ToArray();
        Assert.Equal(2 * perSlot, ids.Distinct().Count());
        Assert.DoesNotContain(Xdf.Value.Tables.Cast<XdfItem>().Concat(Xdf.Value.Constants), item => ids.Contains(item.UniqueId));
        var trigger = xdf.Constants.Single(constant => constant.Title == "Slot 3 - c_conf_lc");
        Assert.Equal(version == 2 ? "Always on" : "Clutch pressed", catalog.Choices(trigger, image.Bytes)![1].Label);

        // A definition that has them already, and a bin without slots, stay as they are.
        Assert.Same(xdf, SlotDefinitions.WithSlots(xdf, slots));
        Assert.Same(Xdf.Value, SlotDefinitions.For(Xdf.Value, BinImage.FromBytes(FakeOverlayEcu.CurrentImage())));
    }

    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    public void ASlotSeenAndPutBackIsTheSameBin(int version)
    {
        var slots = SlotLayout.For(version)!;
        var bytes = new byte[BinImage.Size];
        new Random(7).NextBytes(bytes);
        var image = BinImage.FromBytes(bytes);
        Assert.Same(image, slots.Seen(image, 1));
        foreach (var slot in new[] { 2, 3 })
        {
            var seen = slots.Seen(image, slot);
            foreach (var item in slots.Items)
                Assert.True(seen.Bytes.Slice(item.Slot1, item.Bytes).SequenceEqual(image.Bytes.Slice(item.At(slot), item.Bytes)), item.Name);
            // Only slot 1's places changed, and they go back where the slot keeps them.
            for (var at = 0; at < BinImage.Size; at++)
                if (slots.Address(at, 2) == at || at is < 0x70000 or >= 0x80000) Assert.True(seen.Bytes[at] == image.Bytes[at], $"{at:X}");
            var placed = slots.Placed(seen, slot);
            foreach (var item in slots.Items)
                Assert.True(placed.Bytes.Slice(item.At(slot), item.Bytes).SequenceEqual(image.Bytes.Slice(item.At(slot), item.Bytes)), item.Name);
        }
    }

    [Fact]
    public void TwoSlotsCompareByName()
    {
        var image = Bin(SlotLayout.V2, 5);
        var (a, b) = (SlotLayout.V2.Seen(image, 2), SlotLayout.V2.Seen(image, 3));
        var result = BinComparer.Compare(SlotDefinitions.ForComparison(Xdf.Value, a, b), a, b);
        Assert.Empty(result.Unmapped);
        var byTitle = result.Items.ToDictionary(item => item.Item.Title);
        Assert.Equal(("2.0", "3.0", "Pops & Bangs"), (byTitle["Pops duration"].ValueA, byTitle["Pops duration"].ValueB, byTitle["Pops duration"].Category));
        Assert.Equal(("64", "96", "Launch Control"), (byTitle["Launch rpm per press of + or −"].ValueA, byTitle["Launch rpm per press of + or −"].ValueB, byTitle["Launch rpm per press of + or −"].Category));
        Assert.Equal(6, byTitle["id_n_max_mt__gear"].ChangedCells);
        Assert.Contains("ip_tqi_pvs__n__pvs", byTitle.Keys);
        Assert.Contains("c_ff_fac_ti_diag_sub", byTitle.Keys);
        // Without this app's own settings the same bytes have no name.
        Assert.NotEmpty(BinComparer.Compare(Xdf.Value, a, b).Unmapped);
        // A bin whose Fun settings are somewhere else (v10.4: in the program) is not read at the wrong place.
        var older = FakeOverlayEcu.CurrentImage();
        "LTOV"u8.CopyTo(older.AsSpan(0x4B544));
        (older[0x4B548], older[0x4B549]) = (10, 4);
        Assert.DoesNotContain(SlotDefinitions.ForComparison(Xdf.Value, image, BinImage.FromBytes(older)).Constants, constant => constant.Title == "Pops duration");
    }

    [Fact]
    public void SeveralItemsAreOneUndoStep()
    {
        var document = CalibrationDocument.Open(Xdf.Value, Bin(SlotLayout.V2, 5), null);
        var history = new EditHistory(document);
        var source = SlotLayout.V2.Placed(SlotLayout.V2.Seen(document.Image, 2), 3);
        var plans = document.Xdf.Tables.Cast<XdfItem>().Concat(document.Xdf.Constants).Where(item => item.Title.StartsWith("Slot 3 - ", StringComparison.Ordinal))
            .Select(item => TableEdits.CopyFrom(document, item, source)).ToList();
        var before = document.Image.ToArray();
        history.Apply(plans, "Copy slot 2 to slot 3");
        Assert.Equal((1, "Copy slot 2 to slot 3"), (history.UndoCount, history.NextUndoLabel));
        foreach (var item in SlotLayout.V2.Items.Where(item => item.Topic is not (SlotTopic.Pops or SlotTopic.Blip) && !item.Name.StartsWith("lc_", StringComparison.Ordinal)))
            Assert.True(document.Image.Bytes.Slice(item.Slot3, item.Bytes).SequenceEqual(document.Image.Bytes.Slice(item.Slot2, item.Bytes)), item.Name);
        Assert.True(history.Undo());
        Assert.Equal(before, document.Image.ToArray());
        history.Apply([], "nothing");
        Assert.False(history.CanUndo);
    }
}
