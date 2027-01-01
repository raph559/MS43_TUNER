using MS43Logger.Core.LiveTuning;

namespace MS43Logger.Core.Tests;

/// <summary>
/// The overlay the app talks to, V10.4: V9 plus the downshift blip (140, its gears and tap 141, its gear ratios 142), each
/// 8 bytes after pops' flashed defaults; 139 is reserved. The pops AFR target is the real AFR × 10; 141/6 is the blip lead
/// and 141/7 the spark above the blip's target. Any other version is refused.
/// </summary>
public sealed class CurrentOverlayTests
{
    private static readonly byte[] Defaults = OverlayV104Settings.Defaults;

    internal static FakeOverlayEcu Ecu() => new(FakeOverlayEcu.CurrentImage());

    private static byte[] Group(int table) => Defaults.AsSpan(8 * (table - OverlaySettings.Pops), 8).ToArray();

    private static byte[] With(int table, params (int Index, byte Value)[] changes)
    {
        var copy = Group(table);
        foreach (var (index, value) in changes) copy[index] = value;
        return copy;
    }

    private static OverlayScalar Field(int table, int offset) =>
        OverlayV10.Maps[table].ScalarGroup!.Fields.Single(field => field.Offset == offset);

    private static double Shown(OverlayScalarDefinition definition, byte raw) =>
        ExpressionEvaluator.Evaluate(definition.Equation, new Dictionary<string, double> { ["X"] = raw });

    [Fact]
    public void DetectionAcceptsCurrentOverlayWithValidMagic()
    {
        var ecu = Ecu(); var client = new OverlayClient(ecu); var detection = client.Detect();
        Assert.Null(detection.Problem);
        Assert.Equal("10.4", detection.Header!.Label);
        Assert.Equal(143, detection.Catalogue!.Count);
        Assert.Equal(OverlayV10.Maps, detection.Catalogue);
        Assert.Equal(Group(OverlayV10.Blip), detection.Flash[OverlayV10.Blip]);
        ecu.HeaderMagic = 0xC0D9; Assert.Equal("not understood", client.Detect().Problem);
    }

    public static TheoryData<int, int> OlderOverlays => new()
    {
        { 2, 0 }, { 3, 0 }, { 4, 0 }, { 5, 0 }, { 6, 0 }, { 7, 0 }, { 8, 0 }, { 8, 5 }, { 9, 0 }, { 10, 0 }, { 10, 1 }, { 10, 2 }, { 10, 3 }, { 11, 6 }, { 12, 0 }, { 10, 6 },
    };

    /// <summary>
    /// V10.5 is spoken, with its own layout: the Fun groups in the calibration. A header saying 10.5 over V10.4's
    /// directory (the groups at 0x4FF80) is not understood, and nothing is sent.
    /// </summary>
    [Fact]
    public void V105IsTakenOnlyWithItsOwnLayout()
    {
        var ecu = Ecu(); ecu.Minor = 5;
        var detection = new OverlayClient(ecu).Detect();
        Assert.Equal("not understood", detection.Problem);
        Assert.DoesNotContain(ecu.Requests, p => p[0] == 0x6D);
        Assert.Equal(0x71350, OverlayCatalogue.MapsV105.Single(m => m.Index == OverlaySettings.Pops).Address);
        Assert.Equal(0x71370, OverlayCatalogue.MapsV105.Single(m => m.Index == OverlaySettings.BlipRatios).Address);
        Assert.Equal(OverlayCatalogue.Maps.Where(m => m.Index < OverlaySettings.Pops), OverlayCatalogue.MapsV105.Where(m => m.Index < OverlaySettings.Pops));
    }

    [Theory, MemberData(nameof(OlderOverlays))]
    public void EveryOtherVersionIsRefusedAndSentNothing(int version, int minor)
    {
        var ecu = Ecu(); ecu.HeaderVersion = version; ecu.Minor = minor;
        var client = new OverlayClient(ecu); var detection = client.Detect();
        Assert.Contains($"overlay V{(minor == 0 ? version.ToString() : $"{version}.{minor}")}", detection.Problem);
        Assert.Contains("firmware 0.7, 0.6.5, 0.6.1, 0.6, 0.5, 0.4, 0.3, v10.5 or v10.4 only", detection.Problem);
        Assert.Empty(detection.Flash);
        Assert.Null(detection.Catalogue);
        Assert.Throws<InvalidOperationException>(() => client.Status());
        Assert.DoesNotContain(ecu.Requests, p => p[0] == 0x6D);
    }

    [Fact]
    public void V11RequiresItsOwnCatalogueAndConsistentLiveStatus()
    {
        var impostor = Ecu();
        impostor.HeaderVersion = 11;
        impostor.Minor = 0;
        Assert.Equal("not understood", new OverlayClient(impostor).Detect().Problem);
        Assert.All(impostor.Requests, packet => Assert.Equal(0x06, packet[0]));

        var ecu = FakeOverlayEcu.V11(FakeOverlayEcu.CurrentImage());
        var client = new OverlayClient(ecu);
        var detection = client.Detect();
        Assert.Null(detection.Problem);
        Assert.Equal(OverlayCatalogue.MapsV105, detection.Catalogue!.Take(143));
        Assert.Equal(151, detection.Flash.Count);
        var status = client.Status();
        Assert.Equal(11, status.Version);
        Assert.Equal(151, status.Tables.Count);
        var ve = detection.Flash[150];
        Assert.Throws<ArgumentException>(() => client.Send(150, ve, ve, status with { Version = 10 }));
        ecu.HeaderVersion = 10;
        Assert.Throws<InvalidDataException>(() => client.Status());
        Assert.All(ecu.Requests, packet => Assert.True(packet[0] == 0x06 || packet.SequenceEqual(OverlayContract.Status())));
    }

    [Fact]
    public void V111KeepsTwoVesLiveSideBySide()
    {
        var ecu = FakeOverlayEcu.V111(FakeOverlayEcu.CurrentImage());
        var client = new OverlayClient(ecu);
        var detection = client.Detect();
        Assert.Null(detection.Problem);
        Assert.Equal(OverlayLayout.V111, client.Layout);
        Assert.Equal(1264, client.Status().FreeBytes);
        foreach (var id in new[] { 149, 150 })
        {
            var bytes = WithSquares(detection.Flash[id], id, 0, 1, 2, 3, 4, 5, 6, 7, 8);     // nine squares: the full copy
            Assert.Equal(new SendResult(null, null), client.Send(id, bytes, detection.Flash[id], client.Status()));
            Assert.Equal(bytes, client.ReadCopy(id, client.Status().Tables[id]));
        }
        var status = client.Status();
        Assert.Equal(OverlayLayout.V111, status.Layout);
        Assert.Equal(1264 - 1024, status.FreeBytes);
        Assert.Equal(new[] { 0, 512 }, new[] { status.Tables[149].Offset, status.Tables[150].Offset }.Order());
        Assert.Null(OverlayMemory.Place(143, status));
        Assert.NotNull(OverlayMemory.Place(3, status));                                   // a VANOS map still fits in B
    }

    static byte[] WithSquares(byte[] ve, int seed, params int[] squares)
    {
        var copy = ve.ToArray(); var random = new Random(seed);
        foreach (var square in squares)
            for (var r = 0; r < 4; r++)
            for (var c = 0; c < 4; c++)
            {
                var cell = ((square >> 2) * 4 + r) * 16 + (square & 3) * 4 + c;
                System.Buffers.Binary.BinaryPrimitives.WriteUInt16LittleEndian(copy.AsSpan(2 * cell), (ushort)random.Next(0, 0x1200));
            }
        return copy;
    }

    [Fact]
    public void Fw04PutsASmallVeEditInItsZoneAndALargeOneInItsFullCopy()
    {
        var ecu = FakeOverlayEcu.V111(FakeOverlayEcu.CurrentImage());
        var client = new OverlayClient(ecu);
        var detection = client.Detect();
        Assert.Null(detection.Problem);
        Assert.Equal(183, detection.Catalogue!.Count);
        var flash = detection.Flash[150];
        var z2 = OverlayZones.ZoneId(150, 0);
        var z8 = OverlayZones.ZoneId(150, 3);
        var small = WithSquares(flash, 1, 0, 5);
        Assert.Equal(new SendResult(null, null), client.Send(150, small, flash, client.Status()));
        var status = client.Status();
        Assert.Equal(OverlayState.On, status.Tables[z2].State);
        Assert.True(status.Tables[150].ViaZone);
        Assert.Equal(z2, status.Tables[150].ZoneId);
        Assert.Equal(OverlayState.On, status.Tables[150].State);
        Assert.Equal(OverlayContract.Crc32(small), status.Tables[150].ContentCrc32);
        Assert.Equal(1264 - 80, status.FreeBytes);
        Assert.Equal(small, client.ReadCopy(150, status.Tables[150]));

        // Two squares still: the 2-slot zone stays in place, its slots patched.
        var stillTwo = WithSquares(flash, 11, 5, 12);
        Assert.Equal(new SendResult(null, null), client.Send(150, stillTwo, flash, client.Status()));
        status = client.Status();
        Assert.Equal(z2, status.Tables[150].ZoneId);
        Assert.Equal(stillTwo, client.ReadCopy(150, status.Tables[150]));

        // Eight squares: promotes live to the 8-square zone (272 B) and frees the 2-square zone.
        var more = WithSquares(flash, 2, 5, 6, 9, 10, 12, 13, 14, 15);
        Assert.Equal(new SendResult(null, null), client.Send(150, more, flash, client.Status()));
        status = client.Status();
        Assert.Equal(OverlayState.Free, status.Tables[z2].State);
        Assert.Equal(OverlayState.On, status.Tables[z8].State);
        Assert.True(status.Tables[150].ViaZone);
        Assert.Equal(z8, status.Tables[150].ZoneId);
        Assert.Equal(1264 - 272, status.FreeBytes);
        Assert.Equal(more, client.ReadCopy(150, status.Tables[150]));

        // Off and on through the VE reach the active 8-square zone.
        Assert.Null(client.Off(150));
        Assert.Equal(OverlayState.Ready, client.Status().Tables[z8].State);
        Assert.Null(client.On(150, OverlayContract.Crc32(more)));
        Assert.Equal(OverlayState.On, client.Status().Tables[z8].State);

        // Nine squares need the full copy: it goes live, then the 8-square zone is freed.
        var large = WithSquares(flash, 3, 0, 1, 2, 3, 4, 5, 6, 7, 8);
        Assert.Equal(new SendResult(null, null), client.Send(150, large, flash, client.Status()));
        status = client.Status();
        Assert.Equal(OverlayState.Free, status.Tables[z8].State);
        Assert.False(status.Tables[150].ViaZone);
        Assert.Equal(OverlayState.On, status.Tables[150].State);
        Assert.Equal(large, client.ReadCopy(150, status.Tables[150]));
        Assert.Equal(1264 - 512, status.FreeBytes);
    }

    [Fact]
    public void Fw04NeverTrustsALoadedZoneLeftByAnInterruptedSend()
    {
        var ecu = FakeOverlayEcu.V111(FakeOverlayEcu.CurrentImage());
        var client = new OverlayClient(ecu);
        var detection = client.Detect();
        var flash = detection.Flash[150];
        var z2 = OverlayZones.ZoneId(150, 0);
        // What an interrupted send leaves: the 2-square zone loaded with flash bytes, never confirmed.
        detection.Flash[z2].CopyTo(ecu.Copies, 0);
        ecu.Entries[z2] = new OverlayEntry(OverlayState.Loaded, 0, 0, 0);
        var copy = WithSquares(flash, 7, 1, 3);
        Assert.Equal(new SendResult(null, null), client.Send(150, copy, flash, client.Status()));
        var status = client.Status();
        Assert.True(status.Tables[150].ViaZone);
        Assert.Equal(z2, status.Tables[150].ZoneId);
        Assert.Equal(copy, client.ReadCopy(150, status.Tables[150]));
    }

    [Fact]
    public void Fw04SwitchesTheZoneRightAfterASendWithoutAnotherStatus()
    {
        var ecu = FakeOverlayEcu.V111(FakeOverlayEcu.CurrentImage());
        var client = new OverlayClient(ecu);
        var flash = client.Detect().Flash[150];
        Assert.Equal(new SendResult(null, null), client.Send(150, WithSquares(flash, 8, 2), flash, client.Status()));
        Assert.Null(client.Off(150));
        Assert.Equal(OverlayState.Ready, ecu.Entries[OverlayZones.ZoneId(150, 0)].State);
        Assert.Equal(OverlayState.Free, ecu.Entries[150].State);
    }

    [Fact]
    public void FullVeWriteSplitsIntoAtMost64ByteChunks()
    {
        var ecu = FakeOverlayEcu.V111(FakeOverlayEcu.CurrentImage());
        var client = new OverlayClient(ecu);
        var flash = client.Detect().Flash[150];
        var edited = flash.Select(b => (byte)(b ^ 0xFF)).ToArray();
        Assert.Equal(new SendResult(null, null), client.Send(150, edited, flash, client.Status()));
        var writes = ecu.Requests.Where(r => r.Length > 13 && r[0] == 0x6D && r[1] == 0x02 && r[10] == 150).ToList();
        Assert.Equal(8, writes.Count);
        Assert.All(writes, w => Assert.InRange(w.Length - 13, 1, OverlayProtocol.MostWrite));
        var status = client.Status();
        Assert.Equal(OverlayState.On, status.Tables[150].State);
        Assert.Equal(edited, client.ReadCopy(150, status.Tables[150]));
    }

    [Fact]
    public void Fw04FitsFiveZonedVesAllEightSmallAndRefusesResizeSafely()
    {
        // 5 zoned VEs (8+8+8+6+6) across Pool A and Pool B, 0 overflow, 32 B spare.
        var ecu5 = FakeOverlayEcu.V111(FakeOverlayEcu.CurrentImage());
        var c5 = new OverlayClient(ecu5);
        var det5 = c5.Detect();
        var plans = new[]
        {
            (Ve: 143, Squares: new[] { 0, 1, 2, 3, 4, 5, 6, 7 }),
            (Ve: 144, Squares: new[] { 0, 1, 2, 3, 4, 5, 6, 7 }),
            (Ve: 145, Squares: new[] { 0, 1, 2, 3, 4, 5, 6, 7 }),
            (Ve: 146, Squares: new[] { 0, 1, 2, 3, 4, 5 }),
            (Ve: 147, Squares: new[] { 0, 1, 2, 3, 4, 5 }),
        };
        foreach (var p in plans)
        {
            var flash = det5.Flash[p.Ve];
            Assert.Equal(new SendResult(null, null), c5.Send(p.Ve, WithSquares(flash, p.Ve, p.Squares), flash, c5.Status()));
        }
        var s5 = c5.Status();
        Assert.All(plans, p => Assert.True(s5.Tables[p.Ve].ViaZone));
        Assert.Equal(32, s5.FreeBytes);

        // All 8 VEs simultaneously in 4-square (144 B) zones with 3 overflow records + 24 B lookup index.
        var ecu8 = FakeOverlayEcu.V111(FakeOverlayEcu.CurrentImage());
        var c8 = new OverlayClient(ecu8);
        var det8 = c8.Detect();
        for (var ve = 143; ve <= 150; ve++)
        {
            var flash = det8.Flash[ve];
            var copy = WithSquares(flash, ve, 0, 5, 10, 15);
            Assert.Equal(new SendResult(null, null), c8.Send(ve, copy, flash, c8.Status()));
        }
        var s8 = c8.Status();
        Assert.All(Enumerable.Range(143, 8), ve => Assert.True(s8.Tables[ve].ViaZone));
        Assert.Equal(1264 - 8 * 144 - 3 * 8 - 24, s8.FreeBytes);
        for (var ve = 143; ve <= 150; ve++)
            Assert.Equal(WithSquares(det8.Flash[ve], ve, 0, 5, 10, 15), c8.ReadCopy(ve, s8.Tables[ve]));

        // Refusal on resize when RAM cannot fit: full 512 B promotion fails with Overlap and keeps the 80 B zone On!
        var ecuRefuse = FakeOverlayEcu.V111(FakeOverlayEcu.CurrentImage());
        var cRefuse = new OverlayClient(ecuRefuse);
        var detR = cRefuse.Detect();
        foreach (var id in new[] { 0, 42 })                                              // 640 B in A (two IGN maps), 396 B left in A
            Assert.Equal(new SendResult(null, null), cRefuse.Send(id, detR.Flash[id], detR.Flash[id], cRefuse.Status()));
        var ve8Flash = detR.Flash[150];
        var smallVe8 = WithSquares(ve8Flash, 77, 0);
        Assert.Equal(new SendResult(null, null), cRefuse.Send(150, smallVe8, ve8Flash, cRefuse.Status()));
        var beforeRefuse = cRefuse.Status();
        Assert.True(beforeRefuse.Tables[150].ViaZone);
        var z2Id = beforeRefuse.Tables[150].ZoneId;
        var refused = cRefuse.Send(150, WithSquares(ve8Flash, 78, 0, 1, 2, 3, 4, 5, 6, 7, 8), ve8Flash, beforeRefuse);
        Assert.Equal(OverlayReason.Overlap, refused.Refused);
        Assert.NotNull(refused.FreeFirst);
        var afterRefuse = cRefuse.Status();
        Assert.Equal(OverlayState.On, afterRefuse.Tables[z2Id].State);
        Assert.Equal(smallVe8, cRefuse.ReadCopy(150, afterRefuse.Tables[150]));
    }

    [Fact]
    public void V11PlacementAccountsForBothPoolsAndChoosesTheRightMapToFree()
    {
        var ecu = FakeOverlayEcu.V11(FakeOverlayEcu.CurrentImage());
        var client = new OverlayClient(ecu);
        var detection = client.Detect();
        foreach (var id in new[] { 150, 3 })
        {
            var bytes = detection.Flash[id];
            Assert.Equal(new SendResult(null, null), client.Send(id, bytes, bytes, client.Status()));
        }
        var status = client.Status();
        Assert.Equal(192, status.FreeBytes);
        Assert.Equal(156, OverlayMemory.LargestBlock(status));
        Assert.Null(OverlayMemory.Place(143, status));
        Assert.Null(OverlayMemory.Place(0, status));
        Assert.Equal(150, OverlayMemory.FreeFirst(143, status));
        Assert.Equal(0, status.Tables[150].Offset);
        Assert.Equal(704, status.Tables[3].Offset);
    }

    [Fact]
    public void ABinCarriesTheCurrentOverlayAtTheSupportedVersions()
    {
        var image = FakeOverlayEcu.CurrentImage();
        Assert.False(OverlayV10.IsCurrent(image));                               // no header yet
        "LTOV"u8.CopyTo(image.AsSpan(0x4B544)); image[0x4B548] = 10; image[0x4B549] = 4;
        Assert.True(OverlayV10.IsCurrent(image));
        image[0x4B549] = 5; Assert.True(OverlayProtocol.IsCurrent(image));
        image[0x4B549] = 3; Assert.False(OverlayV10.IsCurrent(image));          // V10.3
        image[0x4B549] = 2; Assert.False(OverlayV10.IsCurrent(image));
        image[0x4B548] = 9; image[0x4B549] = 0; Assert.False(OverlayV10.IsCurrent(image));
        image[0x4B548] = 11; Assert.True(OverlayProtocol.IsCurrent(image));
        image[0x4B549] = 1; Assert.True(OverlayProtocol.IsCurrent(image));            // V11.1 (0.4 / 0.5)
        image[0x4B549] = 2; Assert.True(OverlayProtocol.IsCurrent(image));            // V11.2 (0.6)
        image[0x4B549] = 3; Assert.True(OverlayProtocol.IsCurrent(image));            // V11.3 (0.6.1)
        image[0x4B549] = 4; Assert.True(OverlayProtocol.IsCurrent(image));            // V11.4 (0.6.5)
        image[0x4B549] = 5; Assert.True(OverlayProtocol.IsCurrent(image));            // V11.5 (0.7)
        image[0x4B549] = 6; Assert.False(OverlayProtocol.IsCurrent(image));
    }

    [Fact]
    public void Fw06Detects198MapsMatchesBundledXdfAndFitsAll15NewMapsAndEightVeZones()
    {
        var ecu = FakeOverlayEcu.V112(FakeOverlayEcu.CurrentImage());
        var client = new OverlayClient(ecu);
        var detection = client.Detect();
        Assert.Null(detection.Problem);
        Assert.Equal("firmware 0.6", detection.Header!.Name);
        Assert.Equal("Firmware 0.6", detection.Header.Title);
        Assert.Equal(OverlayLayout.V112, client.Layout);
        Assert.Equal(198, detection.Catalogue!.Count);
        Assert.Equal(1264, client.Status().FreeBytes);

        // Verify all 15 newly added maps (183..197) match the bundled MS43X001 XDF (address, byte count, element width).
        var xdf = BundledXdf();
        for (var id = 183; id <= 197; id++)
        {
            var map = detection.Catalogue[id];
            Assert.Equal(id, map.Index);
            var table = Assert.Single(xdf.Tables, t => t.Z.Data.Address == map.Address);
            Assert.Equal(map.Bytes, table.Z.Data.Count * table.Z.Data.ElementBytes);
            Assert.Equal(map.ElementBits, table.Z.Data.ElementBits);
        }

        // Send all 15 new maps simultaneously (932 data bytes + 10 overflow records * 8 + 28 B lookup index = 1,040 B).
        for (var id = 183; id <= 197; id++)
        {
            var copy = detection.Flash[id].ToArray();
            copy[0] ^= 0x15;
            Assert.Equal(new SendResult(null, null), client.Send(id, copy, detection.Flash[id], client.Status()));
        }
        var all15 = client.Status();
        Assert.Equal(OverlayLayout.V112, all15.Layout);
        Assert.Equal(1264 - 932 - 10 * 8 - 28, all15.FreeBytes);
        Assert.Null(client.Revert());

        // All 8 VEs still fit simultaneously in 4-square (144 B) zones with the 28-byte bitmap (60 B free).
        for (var ve = 143; ve <= 150; ve++)
        {
            var flash = detection.Flash[ve];
            var copy = WithSquares(flash, ve, 0, 5, 10, 15);
            Assert.Equal(new SendResult(null, null), client.Send(ve, copy, flash, client.Status()));
        }
        var eightVes = client.Status();
        Assert.All(Enumerable.Range(143, 8), ve => Assert.True(eightVes.Tables[ve].ViaZone));
        Assert.Equal(1264 - 8 * 144 - 3 * 8 - 28, eightVes.FreeBytes);
    }

    private static MS43Logger.Core.Tuning.XdfDefinition BundledXdf()
    {
        var path = Path.Combine(AppContext.BaseDirectory, "definitions", "Siemens_MS43_MS43X001_512K_v1.0.0.xdf");
        for (var dir = new DirectoryInfo(AppContext.BaseDirectory); !File.Exists(path) && dir is not null; dir = dir.Parent)
            path = Path.Combine(dir.FullName, "definitions", "Siemens_MS43_MS43X001_512K_v1.0.0.xdf");
        using var stream = File.OpenRead(path);
        return MS43Logger.Core.Tuning.XdfDefinition.Load(stream, path);
    }

    /// <summary>Firmware 0.6.1: firmware 0.6's 198 maps, then the four full-load VANOS curves, live together and freed.</summary>
    [Fact]
    public void Fw061AddsTheFourFullLoadVanosCurvesToFirmware06()
    {
        var client = new OverlayClient(FakeOverlayEcu.V113(FakeOverlayEcu.CurrentImage()));
        var detection = client.Detect();
        Assert.Null(detection.Problem);
        Assert.Equal("firmware 0.6.1", detection.Header!.Name);
        Assert.Equal("Firmware 0.6.1", detection.Header.Title);
        Assert.Equal(OverlayLayout.V113, client.Layout);
        Assert.Equal(1264, client.Status().FreeBytes);
        Assert.Equal(202, detection.Catalogue!.Count);
        Assert.Equal(OverlayCatalogue.MapsFw06, detection.Catalogue.Take(198));

        var xdf = BundledXdf();
        (int Id, string Name, int Address)[] curves =
        [
            (198, "ip_cam_sp_ron98_in_fl__n", 0x7635C), (199, "ip_cam_sp_ron98_ex_fl__n", 0x76268),
            (200, "ip_cam_sp_e85_in_fl__n", 0x76174), (201, "ip_cam_sp_e85_ex_fl__n", 0x76080),
        ];
        foreach (var (id, name, address) in curves)
        {
            var map = detection.Catalogue[id];
            Assert.Equal((id, name, "VANOS", address, 16, 8, false), (map.Index, map.Key, map.Group, map.Address, map.Bytes, map.ElementBits, map.Reserved));
            var table = Assert.Single(xdf.Tables, t => t.Z.Data.Address == address);
            Assert.Equal(name, table.Title);
            Assert.Equal((16, 8), (table.Z.Data.Count, table.Z.Data.ElementBits));
        }

        var sent = new Dictionary<int, byte[]>();
        foreach (var (id, _, _) in curves)
        {
            sent[id] = detection.Flash[id].Select(b => (byte)(b + id - 190)).ToArray();
            Assert.Equal(new SendResult(null, null), client.Send(id, sent[id], detection.Flash[id], client.Status()));
        }
        var status = client.Status();
        Assert.Equal(1264 - 4 * 16, status.FreeBytes);
        foreach (var (id, _, _) in curves)
        {
            Assert.Equal(OverlayState.On, status.Tables[id].State);
            Assert.Equal(sent[id], client.ReadCopy(id, status.Tables[id]));
        }
        Assert.Null(client.Revert());
        Assert.Equal(1264, client.Status().FreeBytes);
    }

    [Fact]
    public void TheCatalogueMatchesTheEcusTableList()
    {
        // Expected V10.4 settings groups: ID, key, flash address, and field count.
        (int Id, string Key, int Address, int Fields)[] added =
            [(140, "blip", 0xCFF90, 8), (141, "blip_gears", 0xCFF98, 8), (142, "blip_ratios", 0xCFFA0, 4)];
        Assert.Equal(Enumerable.Range(0, 143), OverlayV10.Maps.Select(map => map.Index));
        foreach (var (id, key, address, fields) in added)
        {
            var map = OverlayV10.Maps[id];
            Assert.Equal((key, address, 8, 2, fields), (map.Key, map.Address, map.Bytes, map.Flags, map.ScalarGroup!.Fields.Count));
        }
        var reserved = OverlayV10.Maps[OverlayV10.Reserved];
        Assert.Equal(("reserved_139", 0xCFF88, 8, 2, true), (reserved.Key, reserved.Address, reserved.Bytes, reserved.Flags, reserved.Reserved));
        Assert.Null(reserved.ScalarGroup);
        Assert.Equal(1, OverlayV10.Maps.Count(m => m.Reserved));
    }

    [Fact]
    public void NoSettingMentionsTheStabs()
    {
        var fields = OverlayV10.Maps.Where(m => m.ScalarGroup is not null).SelectMany(m => m.ScalarGroup!.Fields);
        Assert.DoesNotContain(fields, f => f.Label.Contains("stab", StringComparison.OrdinalIgnoreCase)
            || f.Definition?.Description.Contains("stab", StringComparison.OrdinalIgnoreCase) == true);
    }

    [Fact]
    public void ThePopsGroupHasTheRealAfrAndThe20DegreeOpening()
    {
        var afr = Field(OverlaySettings.Pops, 3);
        Assert.Equal("AFR target (petrol)", afr.Label);
        Assert.Equal(("AFR", 5.0, 14.7, 1), (afr.Definition!.Units, afr.Definition.RangeLow, afr.Definition.RangeHigh, afr.Definition.Decimals));
        Assert.Equal(7.0, Shown(afr.Definition, 70), 9);
        Assert.Equal(5.0, Shown(afr.Definition, 50), 9);
        Assert.Equal(14.7, Shown(afr.Definition, 147), 9);
        Assert.Equal(20.0, Field(OverlaySettings.Pops, 6).Definition!.RangeHigh);
    }

    [Fact]
    public void TheGroupsAreTitledAndCategorisedAsTheAppShowsThem()
    {
        Assert.Equal(["Downshift blip", "Downshift blip: gears and tap", "Downshift blip: gear ratios"],
            OverlayV10.Maps.Skip(140).Select(map => map.ScalarGroup!.Title));
        Assert.All(OverlayV10.Maps.Skip(140).SelectMany(map => map.ScalarGroup!.Fields),
            field => Assert.Equal("Downshift blip", field.Definition!.Category));
        Assert.Equal(["5th → 4th", "4th → 3rd", "3rd → 2nd", "2nd → 1st", "Tap threshold", "Tap length", "Blip lead", "Spark above the target"],
            OverlayV10.Maps[OverlayV10.BlipGears].ScalarGroup!.Fields.Select(f => f.Label));
    }

    public static TheoryData<int, int, string, double, double> Ranges => new()
    {
        // table, byte, units, lowest and highest physical value: the firmware's limits through each equation
        { 138, 3, "AFR", 5.0, 14.7 }, { 138, 6, "°TPS", 0, 20.0 },
        { 140, 2, "km/h", 10, 255 }, { 140, 3, "rpm", 2016, 5984 }, { 140, 4, "s", 0.3, 3.0 }, { 140, 5, "°TPS", 0, 30.0 },
        { 140, 6, "°TPS", 0, 30.0 }, { 140, 7, "°BTDC", 0.0, 30.0 },
        { 141, 4, "°PVS", 5.15625, 39.84375 }, { 141, 5, "ms", 100, 600 }, { 141, 6, "ms", 0, 300 }, { 141, 7, "°BTDC", -23.625, 30.0 },
        { 142, 0, "rpm/(km/h)", 90, 127.5 }, { 142, 1, "rpm/(km/h)", 50, 80 }, { 142, 2, "rpm/(km/h)", 35, 55 },
        { 142, 3, "rpm/(km/h)", 25, 42.5 },
    };

    [Theory, MemberData(nameof(Ranges))]
    public void EachSettingShowsTheFirmwaresLimitsInItsUnits(int table, int offset, string units, double low, double high)
    {
        var definition = Field(table, offset).Definition!;
        Assert.Equal((units, low, high), (definition.Units, definition.RangeLow, definition.RangeHigh));
    }

    [Fact]
    public void TheNewerSettingsSayWhatTheyDo()
    {
        var lead = Field(OverlayV10.BlipGears, 6).Definition!.Description;
        Assert.Contains("192 rpm", lead);
        Assert.Contains("0 waits for the engine speed itself", lead);
        var cap = Field(OverlayV10.BlipGears, 7).Definition!;
        Assert.Equal(-23.625, Shown(cap, 0), 9);
        Assert.Equal(30.0, Shown(cap, 143), 9);
    }

    [Fact]
    public void TheBlipsChoicesAreNamed()
    {
        static string Description(int table, int offset) => Field(table, offset).Definition!.Description;
        foreach (var (value, label, _) in OverlayTriggers.Pops) Assert.Contains($"\n{value}: {label}", Description(140, 0));
        Assert.EndsWith("1: While braking\n2: On a pedal tap\n3: Braking or tap", Description(140, 1));
        for (var gear = 0; gear < 4; gear++) Assert.EndsWith("\n0: Off\n1: On", Description(141, gear));
        Assert.Contains("tap only", Description(141, 3));
    }

    public static TheoryData<int, int, byte> OutOfRange => new()
    {
        { 138, 3, 49 }, { 138, 3, 148 }, { 138, 3, 210 }, { 138, 6, 201 },
        { 139, 0, 2 }, { 139, 1, 9 }, { 139, 4, 15 },
        { 140, 0, 3 }, { 140, 0, 0x7F }, { 140, 0, 0xA0 }, { 140, 0, 0xFF }, { 140, 1, 0 }, { 140, 1, 4 },
        { 140, 2, 9 }, { 140, 3, 62 }, { 140, 3, 188 }, { 140, 4, 2 }, { 140, 4, 31 }, { 140, 5, 151 },
        { 140, 6, 151 }, { 140, 7, 62 }, { 140, 7, 144 },
        { 141, 0, 2 }, { 141, 1, 2 }, { 141, 2, 2 }, { 141, 3, 2 }, { 141, 4, 10 }, { 141, 4, 86 }, { 141, 5, 9 },
        { 141, 5, 61 }, { 141, 6, 31 }, { 141, 7, 144 },
        { 142, 0, 179 }, { 142, 1, 99 }, { 142, 1, 161 }, { 142, 2, 69 }, { 142, 2, 111 }, { 142, 3, 49 }, { 142, 3, 86 },
        { 142, 4, 1 }, { 142, 7, 1 },
    };

    [Theory, MemberData(nameof(OutOfRange))]
    public void ValidateRefusesEveryOutOfRangeByte(int table, int index, byte value) =>
        Assert.Equal(OverlayReason.Range, OverlayV10.ValidateCopy(table, With(table, (index, value)), Group(table)));

    public static TheoryData<int, int, byte> AtTheLimits => new()
    {
        { 138, 3, 50 }, { 138, 3, 70 }, { 138, 3, 147 }, { 138, 6, 200 }, { 138, 0, 0x97 },
        { 139, 0, 0 }, { 139, 0, 1 }, { 139, 1, 8 },
        { 140, 0, 0 }, { 140, 0, 2 }, { 140, 0, 0x80 }, { 140, 0, 0x97 }, { 140, 0, 0x9F }, { 140, 1, 1 }, { 140, 1, 3 },
        { 140, 2, 10 }, { 140, 2, 255 }, { 140, 3, 63 }, { 140, 3, 187 }, { 140, 4, 3 }, { 140, 4, 30 }, { 140, 5, 150 },
        { 140, 6, 0 }, { 140, 7, 63 }, { 140, 7, 143 },
        { 141, 0, 0 }, { 141, 3, 1 }, { 141, 4, 11 }, { 141, 4, 85 }, { 141, 5, 10 }, { 141, 5, 60 },
        { 141, 6, 0 }, { 141, 6, 30 }, { 141, 7, 0 }, { 141, 7, 143 },
        { 142, 0, 180 }, { 142, 0, 255 }, { 142, 1, 100 }, { 142, 1, 160 }, { 142, 2, 70 }, { 142, 2, 110 },
        { 142, 3, 50 }, { 142, 3, 85 },
    };

    [Theory, MemberData(nameof(AtTheLimits))]
    public void ValidateAcceptsEveryByteAtItsLimits(int table, int index, byte value) =>
        Assert.Null(OverlayV10.ValidateCopy(table, With(table, (index, value)), Group(table)));

    [Fact]
    public void TheFlashedGroupsAreValid()
    {
        foreach (var table in new[] { 138, 139, 140, 141, 142 })
            Assert.Null(OverlayV10.ValidateCopy(table, Group(table), Group(table)));
    }

    [Fact]
    public void LcTakesItsTriggers()
    {
        var flash = FakeOverlayEcu.Image().AsSpan(0x7132C, 8).ToArray(); var trigger = flash.ToArray(); trigger[0] = OverlayTriggers.AirConOn;
        Assert.Null(OverlayV10.ValidateCopy(OverlaySettings.LaunchControl, trigger, flash));
    }

    [Fact]
    public void AHoldOpeningAboveTheBlipOpeningIsRefused()
    {
        Assert.Equal(OverlayReason.Range, OverlayV10.ValidateCopy(OverlayV10.Blip, With(140, (5, 50), (6, 51)), Group(140)));
        Assert.Null(OverlayV10.ValidateCopy(OverlayV10.Blip, With(140, (5, 50), (6, 50)), Group(140)));
    }

    [Fact]
    public void TheRefusalSaysWhichRuleAGroupBroke()
    {
        Assert.Equal("A pops setting is outside its limits", OverlayV10.Refusal(OverlaySettings.Pops, With(138, (6, 201))));
        Assert.Equal("A blip setting is outside its limits", OverlayV10.Refusal(OverlayV10.Blip, With(140, (5, 151))));
        Assert.Equal("A blip setting is outside its limits: the hold opening is above the blip opening",
            OverlayV10.Refusal(OverlayV10.Blip, With(140, (5, 40), (6, 41))));
        Assert.Equal("A blip setting is outside its limits", OverlayV10.Refusal(OverlayV10.BlipGears, With(141, (3, 2))));
        Assert.Equal("A blip setting is outside its limits", OverlayV10.Refusal(OverlayV10.BlipRatios, With(142, (0, 179))));
        Assert.Null(OverlayV10.Refusal(OverlaySettings.LaunchControl, new byte[8]));
    }

    [Fact]
    public void ACopyOfAnotherLengthIsRefused() =>
        Assert.Equal(OverlayReason.Range, OverlayV10.ValidateCopy(OverlayV10.Blip, Group(140).AsSpan(0, 4), Group(140)));

    [Fact]
    public void PlannerKeepsPoolAWithin668()
    {
        Assert.Equal(896, OverlayMemory.Budget);
        Assert.Equal(668, OverlayMemory.PoolAEnd);
        Assert.True(OverlayMemory.Fits(660, 8));
        Assert.False(OverlayMemory.Fits(664, 8));
    }

    public static TheoryData<int[]> FittingSets => new() { new[] { 1, 2, 3, 4 }, new[] { 0, 1, 3, 4 }, new[] { 0, 1, 2, 4 }, new[] { 0, 1, 2, 3 } };

    [Theory, MemberData(nameof(FittingSets))]
    public void ThePlannerFitsFourOfTheFirstFiveMaps(int[] tables)
    {
        var ecu = Ecu(); var client = new OverlayClient(ecu); var detection = client.Detect();
        foreach (var table in tables)
        {
            var copy = detection.Flash[table].ToArray(); copy[0] = (byte)(copy[0] == 255 ? 254 : copy[0] + 1);
            Assert.Null(client.Send(table, copy, detection.Flash[table], client.Status()).Refused);
        }
    }

    [Fact]
    public void TheSettingsGoLiveAndReadBack()
    {
        var ecu = Ecu(); var client = new OverlayClient(ecu); var detection = client.Detect();
        foreach (var (table, copy) in new[] { (140, With(140, (0, 1), (5, 100))), (141, With(141, (6, 30), (7, 40))), (138, With(138, (3, 147))) })
        {
            Assert.Null(client.Send(table, copy, detection.Flash[table], client.Status()).Refused);
            var entry = client.Status().Tables[table];
            Assert.Equal(OverlayState.On, entry.State);
            Assert.Equal(copy, client.ReadCopy(table, entry));
        }
    }

    [Fact]
    public void AnInvalidCopyIsRefusedBeforeSending()
    {
        var ecu = Ecu(); var client = new OverlayClient(ecu); var detection = client.Detect();
        var requests = ecu.Requests.Count;
        Assert.Equal(OverlayReason.Range, client.Send(OverlayV10.Blip, With(140, (5, 40), (6, 41)), detection.Flash[OverlayV10.Blip], client.Status()).Refused);
        Assert.Equal(OverlayReason.Range, client.Send(OverlaySettings.Pops, With(138, (3, 210)), detection.Flash[OverlaySettings.Pops], client.Status()).Refused);
        Assert.Equal(OverlayReason.Range, client.Send(OverlayV10.Reserved, With(139, (0, 1)), detection.Flash[OverlayV10.Reserved], client.Status()).Refused);
        Assert.DoesNotContain(ecu.Requests.Skip(requests), p => p[0] == 0x6D && p[1] is 1 or 2 or 3 or 9);
    }

    [Theory] // V10.4: the pops spark angle at most +30.0 °BTDC (143), as the firmware's pops_limits
    [InlineData(0, true)] [InlineData(143, true)] [InlineData(144, false)] [InlineData(255, false)]
    public void ThePopsAngleIsLimitedToPlus30(byte angle, bool accepted)
    {
        Assert.Equal(((byte)0, (byte)143), OverlayV10.PopsLimits[2]);
        var pops = OverlayV10.PopsGroup.Fields.Single(field => field.Offset == 2).Definition!;
        Assert.Equal(30.0, pops.RangeHigh);
        var copy = OverlayV104Settings.Defaults[..8];
        copy[2] = angle;
        Assert.Equal(accepted ? null : OverlayReason.Range, OverlayV10.ValidateCopy(OverlaySettings.Pops, copy, OverlayV104Settings.Defaults[..8]));
    }
}
