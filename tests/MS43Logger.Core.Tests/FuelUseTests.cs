namespace MS43Logger.Core.Tests;

/// <summary>The fuel flow and the consumption the app works out from each sample of the MS43X001 logging definition.</summary>
public sealed class FuelUseTests
{
    private static readonly AdxDefinition Ms43x = BundledDefinitions.Load("ms43x");

    /// <summary>A sample as the ECU sends it: 0.25 kg/h a bit, 0.1 AFR a bit, trims centred on 128.</summary>
    private static (double Flow, double Consumption) Of(double airKgH, double target, int kmh, int rpm = 2500, int shortTrim = 128, int longTrim = 128,
        byte states = 0x04)
    {
        var payload = LivePayloads.Build(Ms43x, [(0, states)], ("MAF", (long)Math.Round(airKgH * 4)), ("AFTARGET", (long)Math.Round(target * 10)),
            ("LAM1", shortTrim), ("LAM2", shortTrim), ("TIADFAC1", longTrim), ("TIADFAC2", longTrim), ("N", rpm), ("VS", kmh));
        var decoded = Ms43x.DecodePayload(payload, Ms43x.MatchChannels([FuelUse.FlowId, FuelUse.ConsumptionId]));
        Assert.Equal([FuelUse.FlowId, FuelUse.ConsumptionId], decoded.Select(value => value.Definition.Id));
        return (decoded[0].Value, decoded[1].Value);
    }

    [Fact]
    public void TheAirOverTheMixtureTargetGivesTheFuel()
    {
        // Idle of the reference car: 15.75 kg/h at 14.7 and 900 rpm is 1.07 kg of petrol an hour.
        var (idle, standing) = Of(15.75, 14.7, kmh: 0, rpm: 900);
        Assert.Equal(1.438, idle, 0.001);
        Assert.True(double.IsNaN(standing));

        // A steady 100 km/h: as many litres an hour as per 100 km.
        var (flow, cruise) = Of(60, 14.7, kmh: 100);
        Assert.Equal(5.479, flow, 0.001);
        Assert.Equal(5.479, cruise, 0.001);

        // Full load: 450 kg/h at 12.5.
        Assert.Equal(48.32, Of(450, 12.5, kmh: 150, rpm: 6000).Flow, 0.01);
    }

    [Fact]
    public void BothTrimsCount()
    {
        var plain = Of(60, 14.7, kmh: 100).Flow;
        // 153.6 is +10 %: 154 raw is 10.16 %.
        Assert.Equal(1.10156, Of(60, 14.7, kmh: 100, shortTrim: 154).Flow / plain, 0.0005);
        Assert.Equal(0.94922, Of(60, 14.7, kmh: 100, longTrim: 115).Flow / plain, 0.0005);
    }

    [Fact]
    public void E85TakesItsOwnLitresFromTheTargetAlone()
    {
        // The ECU gives its target on the scale of the fuel in use: 9.8 at lambda 1 on E85. The same air then takes 1.42 times the
        // litres, as its injection time does in the emulator (2.51 ms on petrol, 3.56 ms on E85 at the same idle).
        Assert.Equal(1.424, Of(60, 9.8, kmh: 100).Flow / Of(60, 14.7, kmh: 100).Flow, 0.002);
    }

    [Fact]
    public void TheOverrunCutAndAStoppedEngineBurnNothing()
    {
        // PUCSTATE: the ECU still sends an injection time of about 1.1 ms and air through a cut.
        Assert.Equal((0d, 0d), Of(17, 14.7, kmh: 60, states: 0x18));
        Assert.Equal((0d, 0d), Of(17, 14.7, kmh: 60, rpm: 0));
        Assert.Equal(0, Of(0.5, 0, kmh: 0, rpm: 0).Flow);
        // The trailing throttle without its cut still injects.
        Assert.True(Of(17, 14.7, kmh: 60, states: 0x08).Flow > 1);
    }

    [Fact]
    public void WhatTheSampleDoesNotSayIsMissing()
    {
        // No mixture target yet (the ECU sends 0): unknown, not a huge number.
        var (flow, consumption) = Of(17, 0, kmh: 60);
        Assert.True(double.IsNaN(flow) && double.IsNaN(consumption));
        Assert.True(double.IsNaN(Of(20, 14.7, kmh: 4).Consumption));
        Assert.False(double.IsNaN(Of(20, 14.7, kmh: 5).Consumption));
    }

    [Fact]
    public void OnlyTheMs43X001DefinitionHasThemAfterTheEcusOwnChannels()
    {
        Assert.Equal([FuelUse.FlowId, FuelUse.ConsumptionId], Ms43x.Values.TakeLast(2).Select(value => value.Id));
        Assert.Equal(96, Ms43x.Values.Count(value => value.Formula is null));
        Assert.Equal(["Fuel Flow (L/h)", "Fuel Consumption (L/100 km)"], Ms43x.Values.TakeLast(2).Select(value => value.Units));
        foreach (var stock in new[] { "b22", "b25", "b30" })
        {
            Assert.All(BundledDefinitions.Load(stock).Values, value => Assert.Null(value.Formula));
        }
    }

    [Fact]
    public void AMissingValueIsAnEmptyCellOfTheLog()
    {
        var flow = Ms43x.Values.Single(value => value.Id == FuelUse.FlowId);
        Assert.Equal("1.44", LogCsv.Cell(new DecodedValue(flow, 1.438)));
        Assert.Equal(string.Empty, LogCsv.Cell(new DecodedValue(flow, double.NaN)));
        Assert.Equal("5.5", LogCsv.Cell(new DecodedValue(Ms43x.Values.Single(value => value.Id == FuelUse.ConsumptionId), 5.479)));
    }
}
