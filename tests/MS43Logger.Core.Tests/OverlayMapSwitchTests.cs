using MS43Logger.Core.LiveTuning;

namespace MS43Logger.Core.Tests;

public sealed class OverlayMapSwitchTests
{
    /// <summary>
    /// Every byte the slots have of their own, from MS43X001_CUSTOM's overlay/map_switch.py (layout() and constants()): slot 1's
    /// address, slot 2's, slot 3's and the bytes that follow in the same order.
    /// </summary>
    private static readonly (int One, int Two, int Three, int Bytes)[] BothLayouts =
    [
        (0x77315, 0x71480, 0x715C0, 320), (0x77494, 0x71700, 0x71840, 320), (0x7D69C, 0x71980, 0x71A40, 192), (0x7D75C, 0x71B00, 0x71BC0, 192),
        (0x76278, 0x71C80, 0x71CA4, 36), (0x7636C, 0x71CC8, 0x71CEC, 36), (0x76FC9, 0x71D10, 0x71D14, 4), (0x7D984, 0x71D18, 0x71D28, 16),
        (0x7DAFC, 0x71D38, 0x71DC8, 144), (0x7DB98, 0x71E58, 0x71EE8, 144), (0x7D9AC, 0x71F78, 0x72038, 192), (0x7D994, 0x720F8, 0x72110, 24),
        (0x7B674, 0x72128, 0x72134, 12), (0x79F74, 0x72140, 0x7214C, 12), (0x7955E, 0x72158, 0x72164, 12), (0x79F10, 0x72170, 0x7217C, 12),
        (0x77CA7, 0x72188, 0x7218E, 6), (0x77C9B, 0x72194, 0x7219A, 6),
        (0x70BFD, 0x71428, 0x71448, 1), (0x70BFF, 0x71429, 0x71449, 1), (0x71344, 0x7142A, 0x7144A, 1), (0x71346, 0x7142B, 0x7144B, 1),
        (0x7132B, 0x7142C, 0x7144C, 1), (0x7132A, 0x7142D, 0x7144D, 1), (0x71343, 0x7142E, 0x7144E, 1), (0x71345, 0x7142F, 0x7144F, 1),
    ];

    private static readonly (int One, int Two, int Three, int Bytes)[] OnlyLayout1 =
        [(0x7132C, 0x71410, 0x71430, 1), (0x7132F, 0x71413, 0x71433, 13), (0x7133F, 0x71423, 0x71443, 2)];

    private static readonly (int One, int Two, int Three, int Bytes)[] OnlyLayout2 =
    [
        (0x7132C, 0x71410, 0x71430, 23),
        (0x7E4DC, 0x721A0, 0x722C0, 288), (0x7E5FC, 0x723E0, 0x72400, 32), (0x7E8D4, 0x72420, 0x72540, 288), (0x7BA6E, 0x72660, 0x72780, 288),
        (0x75D2C, 0x728A0, 0x728A6, 6), (0x75D3B, 0x728AC, 0x728B2, 6), (0x75D41, 0x728B8, 0x728BE, 6), (0x75D47, 0x728C4, 0x728CA, 6),
        (0x71350, 0x728D0, 0x72900, 40), (0x70A10, 0x728F8, 0x72928, 4), (0x7131E, 0x728FC, 0x7292C, 1),
    ];

    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    public void EveryCalibrationByteIsWhereTheFirmwareKeepsItForEachSlot(int version)
    {
        var slots = SlotLayout.For(version)!;
        Assert.Equal(version, slots.Version);
        var own = new Dictionary<int, (int Two, int Three)>();
        foreach (var (one, two, three, bytes) in BothLayouts.Concat(version == 1 ? OnlyLayout1 : OnlyLayout2))
            for (var i = 0; i < bytes; i++) own.Add(one + i, (two + i, three + i));
        for (var at = 0x70000; at < 0x80000; at++)
        {
            var (two, three) = own.GetValueOrDefault(at, (at, at));
            Assert.Equal((at, two, three), (slots.Address(at, 1), slots.Address(at, 2), slots.Address(at, 3)));
        }

        // The items the app lists are those bytes, less the unused ones of the Fun groups, each named as the XDF names it.
        var listed = slots.Items.SelectMany(item => Enumerable.Range(0, item.Bytes).Select(i => (item.Slot1 + i, (item.Slot2 + i, item.Slot3 + i)))).ToArray();
        Assert.All(listed, entry => Assert.Equal(own[entry.Item1], entry.Item2));
        Assert.Equal(listed.Length, listed.Distinct().Count());
        Assert.Equal(version == 1 ? own.Count : own.Count - 10, listed.Length);
        Assert.Equal(version == 1 ? 0x721A0 : 0x72930, slots.End);
        Assert.Null(SlotLayout.For(3));
    }

    [Theory]
    [InlineData(1, new[] { 0, 2, 14, 15, 44, 109, 124, 125, 126, 127, 129, 183, 185, 202 })]
    [InlineData(2, new[] { 0, 2, 14, 15, 44, 109, 124, 125, 126, 127, 129, 136, 137, 138, 139, 140, 141, 142, 183, 185, 189, 190, 202 })]
    public void OnlyTheseEntriesFollowTheSlot(int version, int[] switched)
    {
        var maps = version == 1 ? OverlayCatalogue.MapsFw065 : OverlayCatalogue.MapsFw07;
        Assert.Equal(switched, maps.Where(SlotLayout.For(version)!.IsSwitched).Select(map => map.Index));
    }

    [Fact]
    public void AGroupIsReadInTheRunsItsSlotHas()
    {
        var maps = OverlayCatalogue.MapsFw07;
        // Layout 1 shares two launch control bytes; layout 2 none. Anti-lag's last byte is its neighbour's, always slot 1's.
        Assert.Equal([(0x71410, 0, 1), (0x7132D, 1, 2), (0x71413, 3, 5)], SlotLayout.V1.Runs(maps[124], 2));
        Assert.Equal([(0x71430, 0, 8)], SlotLayout.V2.Runs(maps[124], 3));
        Assert.Equal([(0x7133C, 0, 3), (0x71423, 3, 2), (0x71341, 5, 3)], SlotLayout.V1.Runs(maps[126], 2));
        Assert.Equal([(0x71420, 0, 7), (0x71343, 7, 1)], SlotLayout.V2.Runs(maps[126], 2));
        Assert.Equal([(0x728D8, 0, 8)], SlotLayout.V2.Runs(maps[139], 2));
        Assert.Equal([(0x71350, 0, 8)], SlotLayout.V1.Runs(maps[138], 2));
        Assert.Equal([(0x72420, 0, 288)], SlotLayout.V2.Runs(maps[189], 2));
        Assert.Equal([(0x7E8D4, 0, 288)], SlotLayout.V2.Runs(maps[189], 1));
    }

    [Fact]
    public void MarkerAndSlotWord_ParseValidateAndFallback()
    {
        foreach (var slots in new[] { SlotLayout.V1, SlotLayout.V2 })
            foreach (var mode in new[] { MapSwitchMode.Pedal, MapSwitchMode.Live, MapSwitchMode.Bench })
            {
                var marker = OverlayMapSwitch.Marker(slots, mode);
                Assert.Equal((byte)slots.Version, marker[4]);
                var parsed = OverlayMapSwitch.ParseMarker(marker);
                Assert.NotNull(parsed);
                Assert.Same(slots, parsed!.Slots);
                Assert.Equal(mode, parsed.Mode);
                Assert.Equal(OverlayMapSwitch.SlotAddress, parsed.SlotAddress);
                Assert.Equal(marker, parsed.Marker());
                // The app changes the slot of every firmware 0.7 build, and of bench builds before it.
                Assert.Equal(slots == SlotLayout.V2 || mode == MapSwitchMode.Bench, parsed.SupportsSelect);
            }

        var badLayout = OverlayMapSwitch.Marker(SlotLayout.V1, MapSwitchMode.Live);
        badLayout[4] = 3;
        Assert.Null(OverlayMapSwitch.ParseMarker(badLayout));

        var badMode = OverlayMapSwitch.Marker(SlotLayout.V1, MapSwitchMode.Live);
        badMode[5] = 0x77;
        Assert.Null(OverlayMapSwitch.ParseMarker(badMode));

        var badSlotPtr = OverlayMapSwitch.Marker(SlotLayout.V1, MapSwitchMode.Live);
        badSlotPtr[6] = 0x00;
        Assert.Null(OverlayMapSwitch.ParseMarker(badSlotPtr));

        Assert.Equal(1, OverlayMapSwitch.DecodeSlot(0xA500));
        Assert.Equal(2, OverlayMapSwitch.DecodeSlot(0xA501));
        Assert.Equal(3, OverlayMapSwitch.DecodeSlot(0xA502));
        Assert.Equal(1, OverlayMapSwitch.DecodeSlot(0x0000));
        Assert.Equal(1, OverlayMapSwitch.DecodeSlot(0xA503));
    }

    [Fact]
    public void Protocol_EncodesExtendedOpenAndBenchSelect()
    {
        var legacyOpen = OverlayProtocol.Open(0x01020304);
        Assert.Equal([0x6D, 10, 1, 2, 3, 4], legacyOpen);

        var slotOpen = OverlayProtocol.Open(0x01020304, slot: 2);
        Assert.Equal([0x6D, 10, 1, 2, 3, 4, 2], slotOpen);

        var select = OverlayProtocol.SelectSlot(3, 0x01020304, 7);
        Assert.Equal([0x6D, 13, 1, 2, 3, 4, 0, 0, 0, 7, 3], select);

        var okReply = OverlayContract.Frame([0xA0, 3]);
        Assert.Equal((null, 3), OverlayProtocol.SelectSlotResponse(okReply));

        var refused = OverlayContract.Frame([0xB1, (byte)OverlayReason.TableOn]);
        Assert.Equal((OverlayReason.TableOn, 0), OverlayProtocol.SelectSlotResponse(refused));
    }

    [Fact]
    public void StandardFirmware04_DoesNotQueryMapSwitchOrSendExtendedOpen()
    {
        var image = FakeOverlayEcu.CurrentImage();
        var ecu = FakeOverlayEcu.V111(image);
        var client = new OverlayClient(ecu);

        var detection = client.Detect();
        Assert.Null(detection.Problem);
        Assert.Equal("firmware 0.4", detection.Header!.Name);
        Assert.Equal("Firmware 0.4", detection.Header!.Title);
        Assert.Null(detection.MapSwitch);
        Assert.Equal(1, detection.ActiveSlot);

        var edited = (byte[])detection.Flash[0].Clone();
        edited[0] ^= 1;
        var sent = client.Send(0, edited, detection.Flash[0], client.Status());
        Assert.Null(sent.Refused);

        var open = Assert.Single(ecu.Requests, r => r is [0x6D, 10, ..]);
        Assert.Equal(6, open.Length);
    }

    /// <summary>A calibration written on its own from another firmware, or a firmware newer than the app: each says what to do.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void ACalibrationOrALayoutTheAppCannotUse_IsNamedAtDetect(bool unknownLayout)
    {
        var image = FakeOverlayEcu.MapSwitchImage(slots: SlotLayout.V2);
        var ecu = FakeOverlayEcu.MapSwitchFw07(image);
        var marker = OverlayMapSwitch.Marker(SlotLayout.V2, MapSwitchMode.Live);
        if (unknownLayout)
        {
            marker[4] = 9;
            ecu.ProgramMarkerOverride = marker;
        }
        ecu.CalibrationMarkerOverride = unknownLayout ? marker : OverlayMapSwitch.Marker(SlotLayout.V1, MapSwitchMode.Live);

        var detection = new OverlayClient(ecu).Detect();
        Assert.Equal(unknownLayout
            ? "This app does not know how firmware 0.7 on this ECU lays out its slots. Update MS43 Tuner. No live commands will be sent."
            : "The calibration in the ECU was made for another firmware: its slots are not where firmware 0.7 reads them. "
                + "Write the complete bin, then connect again. No live commands will be sent.", detection.Problem);
        Assert.Null(detection.MapSwitch);
        Assert.DoesNotContain(ecu.Requests, request => request is [0x6D, ..]);
    }

    [Fact]
    public async Task ConnectsInSlot2_ReadsSlot2Baselines_OpensWithSlot2_AndEditsLive()
    {
        var image = FakeOverlayEcu.MapSwitchImage(MapSwitchMode.Live, distinctBanks: true);
        var ecu = FakeOverlayEcu.MapSwitch(image, MapSwitchMode.Live, initialSlot: 2);
        var session = new LiveTuningSession(ecu);

        var detection = await session.StartAsync();
        Assert.Null(detection.Problem);
        Assert.Equal("firmware 0.5", detection.Header!.Name);
        Assert.Equal("Firmware 0.5", detection.Header!.Title);
        Assert.Equal(MapSwitchMode.Live, detection.MapSwitch?.Mode);
        Assert.Equal(2, detection.ActiveSlot);
        Assert.Equal(2, session.ActiveSlot);

        // Flash baselines match Slot 2 (not Slot 1) for switched maps, groups and limiter hysteresis.
        Assert.Equal(image[AddressOf(0, 2)], detection.Flash[0][0]);
        Assert.NotEqual(image[OverlayCatalogue.MapsFw04[0].Address], detection.Flash[0][0]);
        Assert.Equal(image[0x71413], detection.Flash[OverlaySettings.LaunchControl][3]);
        Assert.Equal(image[SlotLayout.V1.Address(LimiterInBin.HysteresisAt, 2)], detection.LimiterFlash!.Hysteresis);

        var edited = (byte[])detection.Flash[0].Clone();
        edited[0] ^= 0x05;
        var result = await session.SendAsync(0, edited);
        Assert.Null(result.Refused);
        Assert.Null(result.FreeFirst);
        Assert.Equal(OverlayState.On, ecu.Entries[0].State);
        Assert.Equal(edited, ecu.Copies.AsSpan(ecu.Entries[0].Offset, edited.Length).ToArray());

        var open = Assert.Single(ecu.Requests, r => r is [0x6D, 10, ..]);
        Assert.Equal(7, open.Length);
        Assert.Equal(2, open[6]);
    }

    [Fact]
    public async Task RuntimeSlotSwitch_ReloadsFlashClearsIntentsAndFiresSlotChanged()
    {
        var image = FakeOverlayEcu.MapSwitchImage(MapSwitchMode.Live, distinctBanks: true);
        var ecu = FakeOverlayEcu.MapSwitch(image, MapSwitchMode.Live, initialSlot: 1);
        var session = new LiveTuningSession(ecu);
        var switchedTo = new List<int>();
        session.SlotChanged += (_, slot) => switchedTo.Add(slot);

        var det1 = await session.StartAsync();
        Assert.Null(det1.Problem);
        await session.TickAsync();

        var editedSlot1 = (byte[])det1.Flash[0].Clone();
        editedSlot1[0] ^= 0x03;
        Assert.Null((await session.SendAsync(0, editedSlot1)).Refused);
        Assert.False(ecu.SwitchSlotOnCar(2)); // interlock blocks switch while map is loaded

        Assert.Null(await session.RevertAsync());
        Assert.True(ecu.SwitchSlotOnCar(2));

        await session.TickAsync();

        Assert.Equal([2], switchedTo);
        Assert.Equal(2, session.ActiveSlot);
        Assert.Equal(2, session.Last!.ActiveSlot);
        Assert.Equal(image[AddressOf(0, 2)], session.Detection!.Flash[0][0]);
        Assert.Equal(image[SlotLayout.V1.Address(LimiterInBin.HysteresisAt, 2)], session.Detection.LimiterFlash!.Hysteresis);
        Assert.Equal(MapIntent.None, session.Intent(0));

        // Editing in Slot 2 opens a fresh session bound to Slot 2.
        var editedSlot2 = (byte[])session.Detection.Flash[0].Clone();
        editedSlot2[0] ^= 0x07;
        Assert.Null((await session.SendAsync(0, editedSlot2)).Refused);
        var opens = ecu.Requests.Where(r => r is [0x6D, 10, ..]).ToArray();
        Assert.Equal(2, opens.Length);
        Assert.Equal(1, opens[0][6]);
        Assert.Equal(2, opens[1][6]);
    }

    [Fact]
    public async Task SendAfterUnobservedSlotChange_RefusesSafelyWithoutWritingStaleSlotBytes()
    {
        var image = FakeOverlayEcu.MapSwitchImage(MapSwitchMode.Live, distinctBanks: true);
        var ecu = FakeOverlayEcu.MapSwitch(image, MapSwitchMode.Live, initialSlot: 1);
        var session = new LiveTuningSession(ecu);
        var det1 = await session.StartAsync();
        await session.TickAsync();

        // Car switches to Slot 2 before the next 1 s tick.
        Assert.True(ecu.SwitchSlotOnCar(2));
        var staleSlot1Edit = (byte[])det1.Flash[0].Clone();
        staleSlot1Edit[0] ^= 0x09;

        var mutationsBefore = ecu.Requests.Count(r => r is [0x6D, var sub, ..] && sub is >= 1 and <= 9);
        var result = await session.SendAsync(0, staleSlot1Edit);

        Assert.Equal(OverlayReason.Session, result.Refused);
        Assert.Equal(2, session.ActiveSlot);
        Assert.Equal(OverlayState.Free, ecu.Entries[0].State);
        Assert.Equal(mutationsBefore, ecu.Requests.Count(r => r is [0x6D, var sub, ..] && sub is >= 1 and <= 9));
        Assert.Contains("Slot 2", session.Problem, StringComparison.Ordinal);
    }

    [Fact]
    public async Task BenchSelectSlot_SwitchesOnBenchBuildAndRefusesWhenRunningOrNonBench()
    {
        var benchImage = FakeOverlayEcu.MapSwitchImage(MapSwitchMode.Bench, distinctBanks: true);
        var bench = FakeOverlayEcu.MapSwitch(benchImage, MapSwitchMode.Bench, initialSlot: 1);
        bench.Running = false;
        var session = new LiveTuningSession(bench);
        await session.StartAsync();
        await session.TickAsync();

        // Stopped & empty: 1 -> 2 -> 3 -> 1 succeeds and reloads flash each time.
        Assert.Null(await session.SelectSlotAsync(2));
        Assert.Equal(2, session.ActiveSlot);
        Assert.Equal(benchImage[AddressOf(0, 2)], session.Detection!.Flash[0][0]);

        Assert.Null(await session.SelectSlotAsync(3));
        Assert.Equal(3, session.ActiveSlot);
        Assert.Equal(benchImage[AddressOf(0, 3)], session.Detection!.Flash[0][0]);

        // While running, ECU refuses 6D 0D and slot stays 3.
        bench.Running = true;
        Assert.Equal(OverlayReason.TableOn, await session.SelectSlotAsync(1));
        Assert.Equal(3, session.ActiveSlot);

        // Non-bench Live build throws InvalidOperationException instead of ever sending 6D 0D.
        var live = FakeOverlayEcu.MapSwitch(FakeOverlayEcu.MapSwitchImage(MapSwitchMode.Live), MapSwitchMode.Live, initialSlot: 1);
        live.Running = false;
        var liveSession = new LiveTuningSession(live);
        await liveSession.StartAsync();
        await Assert.ThrowsAsync<InvalidOperationException>(() => liveSession.SelectSlotAsync(2));
        Assert.DoesNotContain(live.Requests, r => r is [0x6D, 13, ..]);
    }

    [Fact]
    public async Task Firmware06WithMapSwitch_Detects198TablesAndSwitchesIds183And185AcrossSlots()
    {
        var image = FakeOverlayEcu.MapSwitchImage(MapSwitchMode.Live, distinctBanks: true);
        var ecu = FakeOverlayEcu.MapSwitchFw06(image, MapSwitchMode.Live, initialSlot: 2);
        var session = new LiveTuningSession(ecu);

        var detection = await session.StartAsync();
        Assert.Null(detection.Problem);
        Assert.Equal("firmware 0.6", detection.Header!.Name);
        Assert.Equal("Firmware 0.6", detection.Header.Title);
        Assert.Equal(198, detection.Catalogue!.Count);
        Assert.Equal(MapSwitchMode.Live, detection.MapSwitch?.Mode);
        Assert.Equal(2, detection.ActiveSlot);

        // Both newly live-hooked switched idle curves (183 & 185) load Slot 2 baselines, not Slot 1.
        Assert.Equal(image[AddressOf(183, 2)], detection.Flash[183][0]);
        Assert.NotEqual(image[OverlayCatalogue.MapsFw06[183].Address], detection.Flash[183][0]);
        Assert.Equal(image[AddressOf(185, 2)], detection.Flash[185][0]);
        Assert.NotEqual(image[OverlayCatalogue.MapsFw06[185].Address], detection.Flash[185][0]);

        // Send live edits on 183 and non-switched 189 (torque map), then revert and switch to Slot 3.
        var edited183 = (byte[])detection.Flash[183].Clone();
        edited183[0] ^= 0x0A;
        Assert.Null((await session.SendAsync(183, edited183)).Refused);
        var edited189 = (byte[])detection.Flash[189].Clone();
        edited189[0] ^= 0x05;
        Assert.Null((await session.SendAsync(189, edited189)).Refused);

        Assert.Null(await session.RevertAsync());
        Assert.True(ecu.SwitchSlotOnCar(3));
        await session.TickAsync();

        Assert.Equal(3, session.ActiveSlot);
        Assert.Equal(image[AddressOf(183, 3)], session.Detection!.Flash[183][0]);
        Assert.Equal(image[AddressOf(185, 3)], session.Detection.Flash[185][0]);
    }

    /// <summary>Firmware 0.6.1's full-load VANOS curves belong to all three slots, as the part-load maps do.</summary>
    [Fact]
    public async Task Firmware061WithMapSwitch_SharesTheFullLoadVanosCurvesBetweenSlots()
    {
        var image = FakeOverlayEcu.MapSwitchImage(MapSwitchMode.Live, distinctBanks: true);
        for (var i = 0; i < 16; i++) image[0x7635C + i] = (byte)(140 + i);
        var ecu = FakeOverlayEcu.MapSwitchFw061(image, MapSwitchMode.Live, initialSlot: 2);
        var session = new LiveTuningSession(ecu);

        var detection = await session.StartAsync();
        Assert.Null(detection.Problem);
        Assert.Equal("firmware 0.6.1", detection.Header!.Name);
        Assert.Equal(202, detection.Catalogue!.Count);
        Assert.Equal(MapSwitchMode.Live, detection.MapSwitch?.Mode);
        Assert.Equal(2, detection.ActiveSlot);
        Assert.Equal(image[AddressOf(183, 2)], detection.Flash[183][0]);

        for (var id = 198; id <= 201; id++) Assert.False(SlotLayout.V1.IsSwitched(OverlayCatalogue.MapsFw061[id]));
        Assert.Equal(image.AsSpan(0x7635C, 16).ToArray(), detection.Flash[198]);
        var edited = (byte[])detection.Flash[198].Clone();
        edited[7] += 8;
        Assert.Null((await session.SendAsync(198, edited)).Refused);
        Assert.Equal(OverlayState.On, session.Last!.Tables[198].State);
        Assert.Null(await session.RevertAsync());

        Assert.True(ecu.SwitchSlotOnCar(3));
        await session.TickAsync();
        Assert.Equal(3, session.ActiveSlot);
        Assert.Equal(image.AsSpan(0x7635C, 16).ToArray(), session.Detection!.Flash[198]);
    }

    [Fact]
    public async Task Firmware065FixedBoostEditsFollowTheSelectedBank()
    {
        var image = FakeOverlayEcu.MapSwitchImage(MapSwitchMode.Live, distinctBanks: true);
        var ecu = FakeOverlayEcu.MapSwitchFw065(image, initialSlot: 2);
        var session = new LiveTuningSession(ecu);
        var detection = await session.StartAsync();
        Assert.Null(detection.Problem);
        Assert.Equal("firmware 0.6.5", detection.Header!.Name);
        Assert.Equal(0xDF, OverlayProtocol.MagicLow(detection.Header));
        Assert.Equal(OverlayLayout.V114, OverlayLayout.For(detection.Header));
        Assert.Equal(203, detection.Catalogue!.Count);
        Assert.Equal("ip_bc_fixed_pwm__n", detection.Catalogue[202].Key);
        Assert.Equal(16, detection.Catalogue[202].ElementBits);
        byte[] Bank(int slot) => image.AsSpan(AddressOf(202, slot), 24).ToArray();
        Assert.Equal(Bank(2), detection.Flash[202]);
        var edit = Bank(2);
        edit[8] ^= 1;
        Assert.Null((await session.SendAsync(202, edit)).Refused);
        Assert.Equal(OverlayState.On, session.Last!.Tables[202].State);
        Assert.Null(await session.RevertAsync());
        Assert.True(ecu.SwitchSlotOnCar(3));
        await session.TickAsync();
        Assert.Equal(Bank(3), session.Detection!.Flash[202]);
        Assert.NotEqual(Bank(2), Bank(3));
    }

    private static int AddressOf(int index, int slot) => SlotLayout.V1.Address(OverlayCatalogue.MapsFw065[index].Address, slot);
}
