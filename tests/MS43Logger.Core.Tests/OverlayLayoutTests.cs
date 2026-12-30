using MS43Logger.Core.LiveTuning;

namespace MS43Logger.Core.Tests;

/// <summary>V11.1's one block: offsets, fits and placement (tools/build_live_overlay_v111.py).</summary>
public sealed class OverlayLayoutTests
{
    static OverlayStatus Status(OverlayLayout layout, params (int Id, int Offset)[] loaded)
    {
        var maps = OverlayCatalogue.For(new OverlayHeader(OverlayProtocol.VeVersion, 0, 0, 0, 0, layout.Minor));
        var tables = maps.Select(_ => new OverlayEntry(OverlayState.Free, 0, 0)).ToArray();
        var slot = 0;
        foreach (var (id, offset) in loaded) tables[id] = new OverlayEntry(OverlayState.On, offset, 1, slot++);
        var used = loaded.Sum(l => maps[l.Id].Bytes);
        return new OverlayStatus(OverlayProtocol.VeVersion, true, false, tables, layout.Budget - used) { Layout = layout };
    }

    [Fact]
    public void TheHeaderMinorChoosesTheLayout()
    {
        Assert.Equal(28, OverlayLayout.V112.LookupBytes);
        Assert.Equal(24, OverlayLayout.V111.LookupBytes);
        Assert.Equal(20, OverlayLayout.Standard.LookupBytes);
        Assert.True(OverlayLayout.V112.HasZones);
        Assert.True(OverlayLayout.V111.HasZones);
        Assert.False(OverlayLayout.Standard.HasZones);
        Assert.Equal(OverlayLayout.V112, OverlayLayout.For(new OverlayHeader(11, 0xB554, 0xE136, 0xFE60, 198, 2)));
        Assert.Equal(OverlayLayout.V111, OverlayLayout.For(new OverlayHeader(11, 0xB554, 0xE136, 0xFE60, 183, 1)));
        Assert.Equal(OverlayLayout.Standard, OverlayLayout.For(new OverlayHeader(11, 0xB554, 0xE12C, 0xFE4C, 151, 0)));
        Assert.Equal(OverlayLayout.Standard, OverlayLayout.For(new OverlayHeader(10, 0xB554, 0xE000, 0xFE00, 143, 5)));
        Assert.True(OverlayProtocol.IsCurrent(new OverlayHeader(11, 0xB554, 0xE136, 0xFE60, 198, 2)));
        Assert.True(OverlayProtocol.IsCurrent(new OverlayHeader(11, 0xB554, 0xE136, 0xFE60, 183, 1)));
        Assert.Equal(0xDD, OverlayProtocol.MagicLow(new OverlayHeader(11, 0, 0, 0, 0, 2)));
        Assert.Equal(0xDC, OverlayProtocol.MagicLow(new OverlayHeader(11, 0, 0, 0, 0, 1)));
        Assert.Equal(0xDB, OverlayProtocol.MagicLow(new OverlayHeader(11, 0, 0, 0, 0, 0)));
    }

    /// <summary>
    /// Firmware 0.6.1 keeps 0.6's RAM and lookup index: only the table list tells them apart. Taken for each other, the
    /// app would refuse the four full-load VANOS curves on 0.6.1, or send them to a 0.6 that does not have them.
    /// </summary>
    [Fact]
    public void Firmware061HasTheRamOfFirmware06AndItsOwnTables()
    {
        var header = new OverlayHeader(11, 0xB554, 0xE136, 0xFE60, 202, 3);
        Assert.True(OverlayProtocol.IsCurrent(header));
        Assert.Equal(0xDE, OverlayProtocol.MagicLow(header));
        Assert.Equal(OverlayLayout.V113, OverlayLayout.For(header));
        Assert.Equal(OverlayLayout.V112 with { Minor = 3 }, OverlayLayout.V113);
        Assert.NotEqual(OverlayLayout.V112, OverlayLayout.V113);
        Assert.True(OverlayLayout.V113.HasZones);
        for (var id = 198; id <= 201; id++)
        {
            Assert.NotNull(OverlayMemory.Place(id, Status(OverlayLayout.V113)));
            Assert.Throws<ArgumentException>(() => OverlayMemory.Place(id, Status(OverlayLayout.V112)));
        }
    }

    [Theory]
    [InlineData(0, 151)]
    [InlineData(1, 183)]
    [InlineData(2, 198)]
    [InlineData(3, 202)]
    [InlineData(4, 203)]
    public void EachV11MinorHasItsOwnTableCount(int minor, int tables) =>
        Assert.Equal(tables, OverlayCatalogue.For(new OverlayHeader(11, 0xB554, 0xE136, 0xFE60, tables, minor)).Count);

    [Theory]
    [InlineData(0, 0x41B90)]
    [InlineData(520, 0x41D98)]
    [InlineData(1035, 0x41F9B)]
    [InlineData(1040, 0xE6E0)]
    [InlineData(1267, 0xE7C3)]
    public void OffsetsMapToV111Ram(int offset, int physical) =>
        Assert.Equal(physical, OverlayMemory.Physical(offset, OverlayLayout.V111));

    [Fact]
    public void TheStandardLayoutIsUnchanged()
    {
        Assert.Equal(0x41D00, OverlayMemory.Physical(0));
        Assert.Equal(0xE6E0, OverlayMemory.Physical(704));
        Assert.Throws<ArgumentOutOfRangeException>(() => OverlayMemory.Physical(932));
        Assert.Throws<ArgumentOutOfRangeException>(() => OverlayMemory.Physical(1036, OverlayLayout.V111));
        Assert.False(OverlayMemory.Fits(512, 512));
    }

    [Theory]
    [InlineData(0, true)]
    [InlineData(520, true)]
    [InlineData(524, false)]
    [InlineData(528, false)]
    [InlineData(1040, false)]
    public void AVeMustLieWhollyInOnePool(int offset, bool fits) =>
        Assert.Equal(fits, OverlayMemory.Fits(offset, 512, OverlayLayout.V111));

    [Fact]
    public void TwoVesArePlacedSideBySideAndAThirdIsRefused()
    {
        var first = OverlayMemory.Place(149, Status(OverlayLayout.V111));
        Assert.NotNull(first);
        var second = OverlayMemory.Place(150, Status(OverlayLayout.V111, (149, first!.Offset)));
        Assert.NotNull(second);
        Assert.Equal(new[] { 0, 512 }, new[] { first.Offset, second!.Offset }.Order());
        var both = Status(OverlayLayout.V111, (149, first.Offset), (150, second.Offset));
        Assert.Null(OverlayMemory.Place(143, both));                                    // 12 bytes left: neither a copy nor a zone
        Assert.NotNull(OverlayMemory.LoadedVe(both));
        Assert.Null(OverlayMemory.Place(150, Status(OverlayLayout.Standard, (149, 0))));
    }

    [Fact]
    public void ThreeIgnitionMapsShareTheBlockAndStartsStayEightByteAligned()
    {
        var status = Status(OverlayLayout.V111);
        var placed = new List<(int, int)>();
        foreach (var id in new[] { 1, 0, 42, 44 })                                        // 36 bytes first, then 3 x 320
        {
            var at = OverlayMemory.Place(id, status with { Tables = status.Tables });
            Assert.NotNull(at);
            Assert.Equal(0, at!.Offset % 8);
            placed.Add((id, at.Offset));
            status = Status(OverlayLayout.V111, [.. placed]);
        }
        Assert.True(OverlayMemory.Fits(placed[^1].Item2, 320, OverlayLayout.V111));
    }

    [Fact]
    public void MultiSizeZonesFitTwoFullPlusSixZoneAndAllEightInFourSquareZones()
    {
        var twoFullAndOneZone = Status(OverlayLayout.V111, (149, 0), (150, 512));
        var sixthZone = OverlayZones.ZoneId(143, 2);                                      // 6-square zone (208 B)
        var placedSixth = OverlayMemory.Place(sixthZone, twoFullAndOneZone);
        Assert.NotNull(placedSixth);
        Assert.Equal(1040, placedSixth!.Offset);                                          // Pool B
        Assert.Equal(2, placedSixth.DirectorySlot);

        var eightStatus = Status(OverlayLayout.V111);
        for (var i = 0; i < OverlayZones.VeCount; i++)
        {
            var id = OverlayZones.ZoneId(OverlayZones.VeFirst + i, 1);                    // 4-square zone (144 B)
            var p = OverlayMemory.Place(id, eightStatus);
            Assert.NotNull(p);
            var tables = eightStatus.Tables.ToArray();
            tables[id] = new OverlayEntry(OverlayState.On, p!.Offset, 1, p.DirectorySlot);
            var recs = tables.Count(e => e.State != OverlayState.Free && e.DirectorySlot >= OverlayMemory.BaseSlots);
            var used = tables.Select((e, idx) => (e, idx)).Where(x => x.e.State != OverlayState.Free)
                .Sum(x => OverlayCatalogue.MapsFw04[x.idx].Bytes) + (recs == 0 ? 0 : recs * 8 + OverlayLayout.V111.LookupBytes);
            eightStatus = eightStatus with { Tables = tables, FreeBytes = OverlayLayout.V111.Budget - used };
        }
        Assert.Equal(64, eightStatus.FreeBytes);
        Assert.Contains(eightStatus.Tables, e => e.State != OverlayState.Free && e.Offset >= 1040);
    }
}
