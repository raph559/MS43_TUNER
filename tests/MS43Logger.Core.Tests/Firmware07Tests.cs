using MS43Logger.Core.LiveTuning;
using MS43Logger.Core.Tuning;

namespace MS43Logger.Core.Tests;

/// <summary>Firmware 0.7 (LTOV 11.5, H4SW layout 2) from the app's side, on the fake ECU.</summary>
public sealed class Firmware07Tests
{
    private static (FakeOverlayEcu Ecu, byte[] Image) Ecu(int slot = 1, bool automatic = false)
    {
        var image = FakeOverlayEcu.MapSwitchImage(slots: SlotLayout.V2);
        return (FakeOverlayEcu.MapSwitchFw07(image, initialSlot: slot, automatic: automatic), image);
    }

    private static async Task<LiveTuningSession> Connected(FakeOverlayEcu ecu)
    {
        var session = new LiveTuningSession(ecu);
        Assert.Null((await session.StartAsync()).Problem);
        await session.TickAsync();
        return session;
    }

    private static byte[] Slot(byte[] image, int index, int slot)
    {
        var map = OverlayCatalogue.MapsFw07[index];
        return OverlayMapSwitch.ReadFromImage(image, map, OverlayMapSwitch.DetectInImage(image), slot);
    }

    [Fact]
    public async Task TheAppKnowsTheFirmwareAndReadsEverySettingOfTheActiveSlot()
    {
        var (ecu, image) = Ecu(slot: 2);
        var session = await Connected(ecu);
        var detection = session.Detection!;
        Assert.Equal("firmware 0.7", detection.Header!.Name);
        Assert.Equal(0xE0, OverlayProtocol.MagicLow(detection.Header));
        Assert.Equal(OverlayLayout.V115, OverlayLayout.For(detection.Header));
        Assert.Same(SlotLayout.V2, detection.MapSwitch!.Slots);
        Assert.Equal((203, 2), (detection.Catalogue!.Count, detection.ActiveSlot));
        Assert.Equal("launch_contact", detection.Catalogue[OverlaySettings.LaunchContact].Key);
        Assert.False(detection.Catalogue[OverlaySettings.LaunchContact].Reserved);

        foreach (var index in new[] { 0, 124, 126, 136, 137, 138, 139, 140, 142, 189, 190, 202 })
            Assert.Equal(Slot(image, index, 2), detection.Flash[index]);
        // The values are slot 2's own, and a shared map is the same for all.
        Assert.Equal(20, detection.Flash[OverlaySettings.Pops][1]);
        Assert.Equal(20, detection.Flash[OverlaySettings.LaunchControl][1]);
        Assert.NotEqual(Slot(image, 189, 1), detection.Flash[189]);
        Assert.Equal(Slot(image, 1, 1), detection.Flash[1]);
    }

    [Fact]
    public async Task TheSlotChangesFromTheAppWithTheEngineRunning()
    {
        var (ecu, image) = Ecu();
        var session = await Connected(ecu);
        Assert.True(session.Last!.Running);
        Assert.True(SlotChange.CanSelect(session.MapSwitch, session.Last));

        Assert.Null(await session.SelectSlotAsync(3));
        Assert.Equal((3, 3), (ecu.ActiveSlot, session.ActiveSlot));
        Assert.Equal(Slot(image, OverlaySettings.Blip, 3), session.Detection!.Flash[OverlaySettings.Blip]);
        Assert.Equal(30, session.Detection.Flash[OverlaySettings.Pops][1]);

        // The change ended the ECU's session: the next edit opens a new one, for the new slot.
        var pops = session.Detection.Flash[OverlaySettings.Pops].ToArray();
        pops[1] = 12;
        Assert.Null((await session.SendAsync(OverlaySettings.Pops, pops)).Refused);
        Assert.Equal(pops, session.SentCopy(OverlaySettings.Pops));

        // With an edit live the app does not offer a change, and the ECU would refuse one.
        Assert.False(SlotChange.CanSelect(session.MapSwitch, session.Last));
        Assert.Equal("Revert live edits before switching slots.", SlotChange.Hint(session.MapSwitch, session.Last));
        Assert.Equal(OverlayReason.TableOn, await session.SelectSlotAsync(1));
        Assert.Equal("Slot 1 was not selected: revert the live edits first.", session.Problem);
        Assert.Equal(3, session.ActiveSlot);
    }

    /// <summary>A byte lost on the fast line: the request never arrives, or the change is made and its reply goes missing.</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task ALostRequestOrReplyNeverLeavesTheSlotInDoubt(bool made)
    {
        var (ecu, _) = Ecu();
        var session = await Connected(ecu);
        var lost = 0;
        ecu.FailWhen = request =>
        {
            if (lost > 0 || request is not [0x6D, 13, ..]) return null;
            lost++;
            if (made) Assert.True(ecu.SwitchSlotOnCar(2));
            return new TimeoutException("lost");
        };
        Assert.Null(await session.SelectSlotAsync(2));
        Assert.Equal((1, 2, 2), (lost, ecu.ActiveSlot, session.ActiveSlot));
        // Sent once more only when the first one did not arrive.
        Assert.Equal(made ? 0 : 1, ecu.Requests.Count(request => request is [0x6D, 13, ..]));

        // The next edit opens a session again; that request may be lost as well.
        var opens = 0;
        ecu.FailWhen = request => request is [0x6D, 10, ..] && opens++ == 0 ? new TimeoutException("lost") : null;
        Assert.Null((await session.SendAsync(OverlaySettings.LaunchContact, [0, 2, 0, 0, 0, 0, 0, 0])).Refused);
        Assert.Equal(2, opens);
    }

    [Theory]
    [InlineData(OverlayReason.Pedal, "release the accelerator pedal")]
    [InlineData(OverlayReason.Busy, "a slot menu, cruise control, a launch feature, pops, a blip or a rev cut is active")]
    [InlineData(OverlayReason.Fuel, "that slot is for another fuel; stop the engine first")]
    [InlineData(OverlayReason.RpmLimit, "the engine is at that slot's rpm limit or above it; let the rpm drop first")]
    [InlineData(OverlayReason.NoSlots, "the calibration in the ECU has no slots 2 and 3 for this firmware; write the complete bin")]
    public async Task ARefusedChangeSaysWhatToDoAndKeepsTheSlot(OverlayReason reason, string why)
    {
        var (ecu, _) = Ecu();
        var session = await Connected(ecu);
        ecu.RefuseSlot = reason;
        Assert.Equal(reason, await session.SelectSlotAsync(2));
        Assert.Equal($"Slot 2 was not selected: {why}.", session.Problem);
        Assert.Equal((1, false), (session.ActiveSlot, session.IsStopped));
        ecu.RefuseSlot = null;
        Assert.Null(await session.SelectSlotAsync(2));
        Assert.Null(session.Problem);
    }

    [Fact]
    public async Task APedalTableIsRefusedUntilThePedalFollowsTheNewSlot()
    {
        var (ecu, image) = Ecu(slot: 2);
        var session = await Connected(ecu);
        ecu.PedalFollowsOldSlot = true;
        var edit = Slot(image, 189, 2);
        edit[10] ^= 2;
        Assert.Equal(OverlayReason.Busy, (await session.SendAsync(189, edit)).Refused);
        Assert.Contains("release it, then send again", OverlayRefusals.Of(OverlayReason.Busy), StringComparison.Ordinal);
        ecu.PedalFollowsOldSlot = false;
        Assert.Null((await session.SendAsync(189, edit)).Refused);
        Assert.Equal(OverlayState.On, session.Last!.Tables[189].State);
    }

    [Theory]
    [InlineData(false, 219, 209, 199)]
    [InlineData(true, 210, 200, 190)]
    public async Task TheLiveLimiterStartsFromTheGearboxAndTheSlot(bool automatic, byte one, byte two, byte three)
    {
        var (ecu, _) = Ecu(automatic: automatic);
        var session = await Connected(ecu);
        Assert.Equal(automatic, session.Detection!.Automatic);
        foreach (var (slot, limit, ignition) in new[] { (1, one, false), (2, two, true), (3, three, false) })
        {
            if (slot > 1) Assert.Null(await session.SelectSlotAsync(slot));
            var flashed = session.Detection!.LimiterFlash!;
            Assert.All(flashed.GearLimits, gear => Assert.Equal(limit, gear));
            Assert.Equal((1 + slot, ignition), (flashed.Hysteresis, flashed.IgnitionCut));
            Assert.Equal(flashed.Payload(), ecu.Limiter.Payload());
        }

        // An ECU before 0.7 is not asked, whatever its gearbox: its live limiter only serves the manual one.
        var older = new FakeOverlayEcu(FakeOverlayEcu.MapSwitchImage(), OverlayCatalogue.MapsFw065)
            { HeaderVersion = 11, Minor = 4, Layout = OverlayLayout.V114, HeaderCodeStart = 0xB55C, SwitchMode = MapSwitchMode.Live, Automatic = true };
        var detection = new OverlayClient(older).Detect();
        Assert.Equal((null, false), (detection.Problem, detection.Automatic));
        Assert.DoesNotContain(older.Requests, request => request is [0x06, 0, 0, 0xFD, 0x9C, _]);
    }

    [Fact]
    public async Task LaunchControlsContactAndWheelStepAreASettingsGroupOfTheSlot()
    {
        var (ecu, _) = Ecu(slot: 3);
        var session = await Connected(ecu);
        var flash = session.Detection!.Flash[OverlaySettings.LaunchContact];
        Assert.Equal(3, flash[1]);
        Assert.Null((await session.SendAsync(OverlaySettings.LaunchContact, [1, 8, 0, 0, 0, 0, 0, 0])).Refused);
        foreach (var bad in new byte[][] { [2, 0, 0, 0, 0, 0, 0, 0], [0, 9, 0, 0, 0, 0, 0, 0], [0, 0, 1, 0, 0, 0, 0, 0] })
            Assert.Equal(OverlayReason.Range, (await session.SendAsync(OverlaySettings.LaunchContact, bad)).Refused);
        Assert.Equal([OverlaySettings.LaunchControl, OverlaySettings.LaunchContact], FunFeatures.MapIndicesOf(FunFeatures.LaunchControl));
        // The group alone does not make the feature: an XDF without launch control's own settings has no launch control.
        Assert.Empty(FunFeatures.Live([OverlaySettings.LaunchContact], limiter: false));
    }

    [Fact]
    public void LaunchControlsTriggersNoLongerNameTheClutch()
    {
        Assert.Equal(["Off", "Always on", "Cruise light on", "ASC off", "A/C on"],
            OverlayTriggers.For(OverlaySettings.LaunchControl, launchContact: true).Select(t => t.Label));
        Assert.Equal(OverlayTriggers.For(OverlaySettings.LaunchControl).Select(t => t.Value),
            OverlayTriggers.For(OverlaySettings.LaunchControl, launchContact: true).Select(t => t.Value));
        Assert.Contains("clutch", OverlayTriggers.For(OverlaySettings.NoLiftShift, launchContact: true)[1].Label, StringComparison.OrdinalIgnoreCase);
        var image = new byte[0x80000];
        "LTOV"u8.CopyTo(image.AsSpan(0x4B544));
        image[0x4B548] = 11;
        foreach (var (minor, contact) in new[] { (4, false), (5, true), (6, false) })
        {
            image[0x4B549] = (byte)minor;
            Assert.Equal(contact, OverlayProtocol.HasLaunchContact(image));
            Assert.Equal(minor <= 5, OverlayProtocol.IsCurrent(image));
        }
    }
}
