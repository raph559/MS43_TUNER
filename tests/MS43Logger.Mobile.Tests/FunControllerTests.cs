using MS43Logger.Core.LiveTuning;
using MS43Logger.Core.Tests;
using MS43Logger.Mobile;

namespace MS43Logger.Mobile.Tests;

/// <summary>
/// The head unit's Fun tab against the V10.4 test ECU: the page comes from the ECU's flash and the reference XDF, every
/// send passes the same checks as the PC's, and a refused setting sends nothing.
/// </summary>
public sealed class FunControllerTests
{
    private static readonly Lazy<Core.Tuning.XdfDefinition> Xdf = new(TestDefinition.Load);

    private static async Task<(FunController Fun, FakeOverlayEcu Ecu)> Connected()
    {
        var ecu = new FakeOverlayEcu(FakeOverlayEcu.CurrentImage());
        var fun = new FunController(Xdf.Value);
        await fun.AttachAsync(ecu);
        return (fun, ecu);
    }

    private static int Mutations(FakeOverlayEcu ecu) => ecu.Requests.Count(r => r is [0x6D, var sub, ..] && sub is >= 1 and <= 9);

    private static FieldEditor Field(FunController fun, string key, string label) => fun.FieldsOf(key).Single(f => f.Label == label);

    [XdfFact]
    public async Task EveryFeatureIsThereWithTheReferenceXdf()
    {
        var (fun, _) = await Connected();
        Assert.Null(fun.ReadOnlyReason);
        Assert.Equal("10.4", fun.OverlayLabel);
        Assert.Equal(FunFeatures.Order, fun.Features.Select(f => f.Key));
        Assert.All(fun.Features, f => Assert.True(f.IsAvailable, $"{f.Key}: {f.Unavailable}"));
        Assert.Equal(8, fun.FieldsOf("pops").Count);
        Assert.Equal(8 + 8 + 4, fun.FieldsOf("blip").Count);
        Assert.Equal(8, fun.FieldsOf("lc").Count);
        Assert.Equal("Off", fun.Features.Single(f => f.Key == "pops").SwitchText);
    }

    [XdfFact]
    public async Task PopsAreSentAndGoLive()
    {
        var (fun, ecu) = await Connected();
        var duration = Field(fun, "pops", "Duration");
        Assert.True(duration.Apply("3.0"), duration.Message);
        Assert.True(Field(fun, "pops", "Switch").Choose(1));
        Assert.True(fun.HasUnsent("pops"));
        Assert.Equal(0, Mutations(ecu));

        Assert.True(await fun.SendAsync("pops"), fun.Problem);

        var entry = ecu.Entries[OverlaySettings.Pops];
        Assert.Equal(OverlayState.On, entry.State);
        var copy = ecu.Copies.AsSpan(entry.Offset, 8).ToArray();
        Assert.Equal(1, copy[0]);
        Assert.Equal(30, copy[1]);
        Assert.True(fun.IsOn("pops"));
        Assert.False(fun.HasUnsent("pops"));
        Assert.Equal("On", fun.Features.Single(f => f.Key == "pops").SwitchText);
        Assert.StartsWith("LIVE", fun.StateText("pops"));
    }

    [XdfFact]
    public async Task APopsAngleAboveThirtyIsRefusedAndNothingIsSent()
    {
        var (fun, ecu) = await Connected();
        var before = Mutations(ecu);
        Field(fun, "pops", "Ignition angle").Apply("40");

        Assert.False(await fun.SendAsync("pops"));

        Assert.Equal("A pops setting is outside its limits. Nothing was sent.", fun.Problem);
        Assert.Equal(before, Mutations(ecu));
        Assert.Equal(OverlayState.Free, ecu.Entries[OverlaySettings.Pops].State);
    }

    [XdfFact]
    public async Task ABlipHoldAboveItsOpeningIsRefused()
    {
        var (fun, ecu) = await Connected();
        Field(fun, "blip", "Hold opening").Apply("25");
        Field(fun, "blip", "Blip opening").Apply("10");

        Assert.False(await fun.SendAsync("blip"));

        Assert.Equal("A blip setting is outside its limits: the hold opening is above the blip opening. Nothing was sent.", fun.Problem);
        Assert.Equal(0, Mutations(ecu));
    }

    [XdfFact]
    public async Task TheBlipsMainGroupGoesLast()
    {
        var (fun, ecu) = await Connected();
        Field(fun, "blip", "Switch").Choose(1);

        Assert.True(await fun.SendAsync("blip"), fun.Problem);

        var loads = ecu.Requests.Where(r => r is [0x6D, 1, ..]).Select(r => (int)r[10]).ToArray();
        Assert.Equal(new[] { OverlaySettings.BlipRatios, OverlaySettings.BlipGears, OverlaySettings.Blip }, loads);
        Assert.True(fun.IsOn("blip"));
    }

    [XdfFact]
    public async Task TheAbSwitchTurnsTheLiveSettingsOffAndOn()
    {
        var (fun, ecu) = await Connected();
        Field(fun, "lc", "Engine speed limit").StepBy(1);
        Assert.True(await fun.SendAsync("lc"), fun.Problem);
        Assert.True(fun.CanSwitch("lc"));

        await fun.SetOnAsync("lc", false);
        Assert.Equal(OverlayState.Ready, ecu.Entries[OverlaySettings.LaunchControl].State);
        Assert.False(fun.IsOn("lc"));

        await fun.SetOnAsync("lc", true);
        Assert.Equal(OverlayState.On, ecu.Entries[OverlaySettings.LaunchControl].State);
    }

    [XdfFact]
    public async Task TheHardcutIsSent()
    {
        var (fun, ecu) = await Connected();
        Assert.Equal("7008", fun.LimiterGears[0]);
        for (var i = 0; i < 6; i++) fun.LimiterGears[i] = "6976";
        fun.LimiterHysteresis = "64";
        fun.LimiterMode = 1;
        fun.LimiterEnabled = true;

        await fun.SendLimiterAsync();

        Assert.Null(fun.Problem);
        Assert.True(ecu.Limiter.Confirmed);
        Assert.All(ecu.Limiter.GearLimits, raw => Assert.Equal(218, raw));
        Assert.True(ecu.Limiter.IgnitionCut);
    }

    [XdfFact]
    public async Task ABadHardcutRpmIsRefusedBeforeSending()
    {
        var (fun, ecu) = await Connected();
        fun.LimiterGears[2] = "7000";
        var before = ecu.Requests.Count;

        await fun.SendLimiterAsync();

        Assert.Equal("RPM values must be multiples of 32, between 0 and 8160.", fun.Problem);
        Assert.Equal(before, ecu.Requests.Count);
    }

    [XdfFact]
    public async Task WithoutTheOverlayNothingIsAvailable()
    {
        var ecu = new FakeOverlayEcu(FakeOverlayEcu.CurrentImage()) { HasOverlay = false };
        var fun = new FunController(Xdf.Value);
        await fun.AttachAsync(ecu);

        Assert.Equal("No live-tuning overlay on this ECU.", fun.ReadOnlyReason);
        Assert.All(fun.Features, f => Assert.False(f.IsAvailable));
        Assert.Empty(fun.FieldsOf("pops"));
        Assert.False(await fun.SendAsync("pops"));
        Assert.Equal(0, Mutations(ecu));
    }

    [XdfFact]
    public async Task ARestartedAppShowsWhatTheEcuHolds()
    {
        var (fun, ecu) = await Connected();
        Field(fun, "pops", "Duration").Apply("2.0");
        Field(fun, "pops", "Switch").Choose(1);
        Assert.True(await fun.SendAsync("pops"), fun.Problem);

        var restarted = new FunController(Xdf.Value);
        await restarted.AttachAsync(ecu);

        Assert.Equal("2.0", Field(restarted, "pops", "Duration").Current.Display);
        Assert.Equal(1, Field(restarted, "pops", "Switch").ChoiceIndex);
        Assert.True(restarted.IsOn("pops"));
        Assert.False(restarted.HasUnsent("pops"));
        Assert.Equal("On", restarted.Features.Single(f => f.Key == "pops").SwitchText);
    }

    [XdfFact]
    public async Task AKeyCyclePutsTheSentPopsBack()
    {
        var (fun, ecu) = await Connected();
        Field(fun, "pops", "Duration").Apply("2.0");
        Assert.True(await fun.SendAsync("pops"), fun.Problem);

        ecu.KeyCycle();
        await fun.AttachAsync(null);
        ecu.Running = true;
        await fun.AttachAsync(ecu);
        await fun.TickAsync();

        Assert.Equal(OverlayState.On, ecu.Entries[OverlaySettings.Pops].State);
        Assert.Equal(20, ecu.Copies[ecu.Entries[OverlaySettings.Pops].Offset + 1]);
    }
}
