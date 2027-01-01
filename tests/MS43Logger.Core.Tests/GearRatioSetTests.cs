using MS43Logger.Core.LiveTuning;

namespace MS43Logger.Core.Tests;

public sealed class GearRatioSetTests
{
    [Fact]
    public void EveryEnginesRatiosAreWithinTheFirmwaresLimitsAndFollowItsFinalDrive()
    {
        var limits = OverlaySettings.Limits[OverlaySettings.BlipRatios];
        foreach (var set in GearRatioSet.Engines)
            for (var gear = 0; gear < 4; gear++)
                Assert.InRange(set.Raw[gear]!.Value, limits[gear].Low, limits[gear].High);

        // The M54B25's are what the firmware is flashed with.
        Assert.Equal(OverlayV104Settings.Defaults.Skip(32).Take(4).Select(value => (byte?)value), GearRatioSet.Engines[1].Raw);
        Assert.Equal("1st 113.0, 2nd 67.0, 3rd 44.5, 4th 33.5 rpm per km/h", GearRatioSet.Engines[1].Values);

        // One wheel for all three: engine speed per km/h over the gear and the final drive is the same within 1 % in 1st to 3rd.
        var boxes = new[] { (Gears: new[] { 4.23, 2.52, 1.66 }, Final: 3.38), (Gears: new[] { 4.23, 2.52, 1.66 }, Final: 3.15), (Gears: new[] { 4.21, 2.49, 1.66 }, Final: 2.93) };
        for (var engine = 0; engine < 3; engine++)
            for (var gear = 0; gear < 3; gear++)
                Assert.InRange(GearRatioSet.Engines[engine].Raw[gear]!.Value * 0.5 / (boxes[engine].Gears[gear] * boxes[engine].Final), 8.47 * 0.99, 8.47 * 1.01);
    }

    [Fact]
    public void ACalibrationGivesTheGearsItHasAndLeavesTheOthers()
    {
        Assert.Null(GearRatioSet.FromCalibration(null));
        Assert.Null(GearRatioSet.FromCalibration(new Dictionary<int, double>()));
        // 5th has no ratio in the firmware, 1st is impossible for it.
        var set = GearRatioSet.FromCalibration(new Dictionary<int, double> { [1] = 1, [2] = 1 / 71.8, [3] = 1 / 47.3, [5] = 1 / 29.0 })!;
        Assert.Equal([null, 144, 95, null], set.Raw);
        Assert.Equal("2nd 72.0, 3rd 47.5 rpm per km/h", set.Values);
        Assert.True(set.Matches([1, 144, 95, 9, 0, 0, 0, 0]));
        Assert.False(set.Matches([1, 144, 94, 9, 0, 0, 0, 0]));
    }
}
