using MS43Logger.Core.LiveTuning;

namespace MS43Logger.Core.Tests;

public sealed class OverlayMapSwitchTests
{
    [Fact]
    public void TableAndScalarLayout_MatchesFirmwareMapSwitchSpec()
    {
        // Exact Slot 2 & Slot 3 addresses from MS43X001_CUSTOM/overlay/map_switch.py.
        Assert.Equal(0x71480, OverlayMapSwitch.TableAddress(0, 2));
        Assert.Equal(0x715C0, OverlayMapSwitch.TableAddress(0, 3));
        Assert.Equal(0x71700, OverlayMapSwitch.TableAddress(44, 2));
        Assert.Equal(0x71840, OverlayMapSwitch.TableAddress(44, 3));
        Assert.Equal(0x71980, OverlayMapSwitch.TableAddress(2, 2));
        Assert.Equal(0x71A40, OverlayMapSwitch.TableAddress(2, 3));
        Assert.Equal(0x71B00, OverlayMapSwitch.TableAddress(109, 2));
        Assert.Equal(0x71BC0, OverlayMapSwitch.TableAddress(109, 3));
        Assert.Equal(0x71C80, OverlayMapSwitch.TableAddress(14, 2));
        Assert.Equal(0x71CA4, OverlayMapSwitch.TableAddress(14, 3));
        Assert.Equal(0x71CC8, OverlayMapSwitch.TableAddress(15, 2));
        Assert.Equal(0x71CEC, OverlayMapSwitch.TableAddress(15, 3));
        Assert.Equal(0x72128, OverlayMapSwitch.TableAddress(127, 2));
        Assert.Equal(0x72134, OverlayMapSwitch.TableAddress(127, 3));
        Assert.Equal(0x72140, OverlayMapSwitch.TableAddress(183, 2));
        Assert.Equal(0x7214C, OverlayMapSwitch.TableAddress(183, 3));
        Assert.Equal(0x72158, OverlayMapSwitch.TableAddress(129, 2));
        Assert.Equal(0x72164, OverlayMapSwitch.TableAddress(129, 3));
        Assert.Equal(0x72170, OverlayMapSwitch.TableAddress(185, 2));
        Assert.Equal(0x7217C, OverlayMapSwitch.TableAddress(185, 3));
        Assert.True(OverlayMapSwitch.IsSwitched(183));
        Assert.True(OverlayMapSwitch.IsSwitched(185));
        Assert.False(OverlayMapSwitch.IsSwitched(184));
        Assert.False(OverlayMapSwitch.IsSwitched(189));

        // VE and other maps stay shared across all 3 slots.
        Assert.Null(OverlayMapSwitch.TableAddress(1, 2));
        Assert.Null(OverlayMapSwitch.TableAddress(143, 2));
        Assert.False(OverlayMapSwitch.IsSwitched(143));
        Assert.False(OverlayMapSwitch.IsSwitched(OverlaySettings.Pops));
        Assert.True(OverlayMapSwitch.IsSwitched(0));
        Assert.True(OverlayMapSwitch.IsSwitched(OverlaySettings.LaunchControl));
        Assert.True(OverlayMapSwitch.IsSwitched(OverlaySettings.NoLiftShift));
        Assert.True(OverlayMapSwitch.IsSwitched(OverlaySettings.RollingAntiLag));

        // Shared vs switched bytes across LC (124), NLS (125), RAL (126).
        Assert.Equal(0x71410, OverlayMapSwitch.EffectiveGroupByteAddress(124, 0, 2));
        Assert.Equal(0x7132D, OverlayMapSwitch.EffectiveGroupByteAddress(124, 1, 2));
        Assert.Equal(0x7132E, OverlayMapSwitch.EffectiveGroupByteAddress(124, 2, 2));
        Assert.Equal(0x71413, OverlayMapSwitch.EffectiveGroupByteAddress(124, 3, 2));
        Assert.Equal(0x71438, OverlayMapSwitch.EffectiveGroupByteAddress(125, 0, 3));
        Assert.Equal(0x7133C, OverlayMapSwitch.EffectiveGroupByteAddress(126, 0, 2));
        Assert.Equal(0x71423, OverlayMapSwitch.EffectiveGroupByteAddress(126, 3, 2));
        Assert.Equal(0x71444, OverlayMapSwitch.EffectiveGroupByteAddress(126, 4, 3));
        Assert.Equal(0x71343, OverlayMapSwitch.EffectiveGroupByteAddress(126, 7, 3)); // protected RAL neighbour stays global

        // Limiter hysteresis per slot.
        Assert.Equal(0x70BFF, OverlayMapSwitch.LimiterHysteresisAddress(1));
        Assert.Equal(0x71429, OverlayMapSwitch.LimiterHysteresisAddress(2));
        Assert.Equal(0x71449, OverlayMapSwitch.LimiterHysteresisAddress(3));
    }

    [Fact]
    public void MarkerAndSlotWord_ParseValidateAndFallback()
    {
        foreach (var mode in new[] { MapSwitchMode.Pedal, MapSwitchMode.Live, MapSwitchMode.Bench })
        {
            var marker = OverlayMapSwitch.Marker(mode);
            var parsed = OverlayMapSwitch.ParseMarker(marker);
            Assert.NotNull(parsed);
            Assert.Equal(1, parsed!.Layout);
            Assert.Equal(mode, parsed.Mode);
            Assert.Equal(OverlayMapSwitch.SlotAddress, parsed.SlotAddress);
            Assert.Equal(mode == MapSwitchMode.Bench, parsed.SupportsBenchSelect);
        }

        var badLayout = OverlayMapSwitch.Marker(MapSwitchMode.Live);
        badLayout[4] = 2;
        Assert.Null(OverlayMapSwitch.ParseMarker(badLayout));

        var badMode = OverlayMapSwitch.Marker(MapSwitchMode.Live);
        badMode[5] = 0x77;
        Assert.Null(OverlayMapSwitch.ParseMarker(badMode));

        var badSlotPtr = OverlayMapSwitch.Marker(MapSwitchMode.Live);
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

    [Fact]
    public void MismatchedCalibrationMarker_IsRejectedAtDetect()
    {
        var image = FakeOverlayEcu.MapSwitchImage(MapSwitchMode.Live);
        var ecu = FakeOverlayEcu.MapSwitch(image, MapSwitchMode.Live);
        ecu.CalibrationMarkerOverride = OverlayMapSwitch.Marker(MapSwitchMode.Pedal);

        var detection = new OverlayClient(ecu).Detect();
        Assert.NotNull(detection.Problem);
        Assert.Contains("map-switch", detection.Problem, StringComparison.OrdinalIgnoreCase);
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
        Assert.Equal(image[OverlayMapSwitch.TableAddress(0, 2)!.Value], detection.Flash[0][0]);
        Assert.NotEqual(image[OverlayCatalogue.MapsFw04[0].Address], detection.Flash[0][0]);
        Assert.Equal(image[OverlayMapSwitch.Slot2Bank + 3], detection.Flash[OverlaySettings.LaunchControl][3]);
        Assert.Equal(image[OverlayMapSwitch.LimiterHysteresisAddress(2)], detection.LimiterFlash!.Hysteresis);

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
        Assert.Equal(image[OverlayMapSwitch.TableAddress(0, 2)!.Value], session.Detection!.Flash[0][0]);
        Assert.Equal(image[OverlayMapSwitch.LimiterHysteresisAddress(2)], session.Detection.LimiterFlash!.Hysteresis);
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
        Assert.Equal(benchImage[OverlayMapSwitch.TableAddress(0, 2)!.Value], session.Detection!.Flash[0][0]);

        Assert.Null(await session.SelectSlotAsync(3));
        Assert.Equal(3, session.ActiveSlot);
        Assert.Equal(benchImage[OverlayMapSwitch.TableAddress(0, 3)!.Value], session.Detection!.Flash[0][0]);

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
        Assert.Equal(image[OverlayMapSwitch.TableAddress(183, 2)!.Value], detection.Flash[183][0]);
        Assert.NotEqual(image[OverlayCatalogue.MapsFw06[183].Address], detection.Flash[183][0]);
        Assert.Equal(image[OverlayMapSwitch.TableAddress(185, 2)!.Value], detection.Flash[185][0]);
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
        Assert.Equal(image[OverlayMapSwitch.TableAddress(183, 3)!.Value], session.Detection!.Flash[183][0]);
        Assert.Equal(image[OverlayMapSwitch.TableAddress(185, 3)!.Value], session.Detection.Flash[185][0]);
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
        Assert.Equal(image[OverlayMapSwitch.TableAddress(183, 2)!.Value], detection.Flash[183][0]);

        for (var id = 198; id <= 201; id++) Assert.False(OverlayMapSwitch.IsSwitched(id));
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
        byte[] Bank(int slot) => image.AsSpan(OverlayMapSwitch.TableAddress(202, slot)!.Value, 24).ToArray();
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
}
