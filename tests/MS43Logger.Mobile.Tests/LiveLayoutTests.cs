using MS43Logger.Core;
using MS43Logger.Mobile;

namespace MS43Logger.Mobile.Tests;

/// <summary>The Live screen's channels and the driver's layout: defaults, what is kept, what a bad saved line does.</summary>
public sealed class LiveLayoutTests
{
    private static readonly IReadOnlyList<LiveChannel> Channels = LiveChannels.Load(BundledDefinitions.Load(CarLink.Variant), CarLink.Variant);

    private static LiveLayout Load(string? saved) => LiveLayout.Load(saved, Channels.Select(c => c.Id));

    [Fact]
    public void EveryChannelOfTheDefinitionIsOffered()
    {
        Assert.Equal(BundledDefinitions.Load(CarLink.Variant).MatchChannels(Array.Empty<string>()).Count, Channels.Count);
        Assert.Equal("TOIL", Channels[0].Id);
        var oil = Channels.Single(c => c.Id == "TOIL");
        Assert.Equal(("Oil", "°C"), (oil.Title, oil.Unit));
        Assert.Equal(new ChannelScale(20, 140, 20, 10, 0), oil.Scale);
        Assert.Equal(0, Channels.Single(c => c.Id == "IGAAVG").Scale.ZeroAt);
        Assert.Null(oil.Scale.ZeroAt);
    }

    [Fact]
    public void AChannelWithoutAPresetTakesTheDefinitionsRange()
    {
        var idle = Channels.Single(c => c.Id == "ISAPWMIS");
        Assert.Equal("Idle PWM", idle.Title);
        Assert.Equal("%", idle.Unit);
        Assert.Equal(new ChannelScale(0, 200, 50, 25, 0), idle.Scale);
        Assert.Equal("Engine load VANOS idle", Channels.Single(c => c.Id == "MAFIVVTIS").Title);
    }

    [Theory]
    [InlineData(0, 100, 0, 100, 20)]
    [InlineData(-48, 142.5, -50, 150, 50)]
    [InlineData(0, 5, 0, 5, 1)]
    [InlineData(0, 543.4, 0, 600, 200)]
    public void NiceScalesEndOnRoundSteps(double low, double high, double min, double max, double major)
    {
        var scale = LiveChannels.Nice(low, high, 2);
        Assert.Equal((min, max, major), (scale.Min, scale.Max, scale.Major));
    }

    [Theory]
    [InlineData("TOIL", "Temperatures")]
    [InlineData("GEAR", "Engine and speed")]
    [InlineData("MAFIGA", "Load and air")]
    [InlineData("MAPVE3", "Load and air")]
    [InlineData("TIADFAC1", "Fuel")]
    [InlineData("AFTARGET", "Fuel")]
    [InlineData("FUELCONS", "Fuel")]
    [InlineData("FUELFLOW", "Fuel")]
    [InlineData("IGAKNK4", "Ignition and knock")]
    [InlineData("CAMAVEX", "VANOS")]
    [InlineData("ISAPWMISA", "Throttle and idle")]
    [InlineData("LSDOWNINPUT2", "Sensors and battery")]
    [InlineData("XVE4", "Map selection")]
    public void EveryReadingIsInAGroup(string id, string category)
    {
        Assert.Equal(category, LiveChannels.CategoryOf(id));
        Assert.All(Channels, channel => Assert.NotEqual("Other", LiveChannels.CategoryOf(channel.Id)));
    }

    [Fact]
    public void TheConsumptionIsOnTheFirstScreen()
    {
        var consumption = Channels.Single(c => c.Id == FuelUse.ConsumptionId);
        Assert.Equal(("Fuel consumption", "L/100 km", new ChannelScale(0, 30, 5, 2.5, 1)), (consumption.Title, consumption.Unit, consumption.Scale));
        var flow = Channels.Single(c => c.Id == FuelUse.FlowId);
        Assert.Equal(("Fuel flow", "L/h"), (flow.Title, flow.Unit));
        var layout = Load(null);
        Assert.Contains(FuelUse.ConsumptionId, layout.Slots.Select(slot => layout[slot]));
        // A layout saved before these channels existed keeps every reading it had.
        Assert.Equal("TIAVG", Load("template=big,rows=11,r6=TIAVG")[LiveLayout.Row(6)]);
    }

    [Fact]
    public void TheDefaultLeavesOutWhatTheDashShows()
    {
        var layout = Load(null);
        Assert.True(layout.IsDefault);
        Assert.Equal("big", layout.Template.Key);
        Assert.Equal("TOIL", layout[LiveLayout.Dial(1)]);
        Assert.Equal(3 + 1 + 11, layout.Slots.Count);
        Assert.DoesNotContain("N", LiveLayout.AllSlots.Select(slot => layout[slot]));
        Assert.DoesNotContain("VS", LiveLayout.AllSlots.Select(slot => layout[slot]));
        Assert.All(LiveLayout.AllSlots, slot => Assert.Contains(Channels, c => c.Id == layout[slot]));
    }

    [Theory]
    [InlineData("big", 3, 11)]
    [InlineData("four", 4, 11)]
    [InlineData("six", 6, 11)]
    [InlineData("eight", 8, 0)]
    [InlineData("list", 0, 22)]
    public void AnArrangementShowsItsDialsAndRows(string key, int dials, int rows)
    {
        var layout = Load(null);
        Assert.True(layout.SetTemplate(key));
        Assert.Equal(dials, layout.Slots.Count(slot => slot[0] == 'd'));
        Assert.Equal(rows, layout.Slots.Count(slot => slot[0] == 'r'));
        Assert.Contains(LiveLayout.Strip, layout.Slots);
        Assert.Equal(key, Load(layout.Save()).Template.Key);
        Assert.False(layout.SetTemplate("nope"));
        Assert.Equal(key, layout.Template.Key);
    }

    [Fact]
    public void AChoiceIsSavedAndReadAndOutlivesAnotherArrangement()
    {
        var layout = Load(null);
        Assert.True(layout.Set(LiveLayout.Dial(1), "AFTARGET"));
        Assert.True(layout.Set(LiveLayout.Row(11), "N"));
        Assert.True(layout.SetTemplate("eight"));
        Assert.False(layout.IsDefault);

        var again = Load(layout.Save());

        Assert.Equal("eight", again.Template.Key);
        Assert.Equal("AFTARGET", again[LiveLayout.Dial(1)]);
        Assert.Equal("N", again[LiveLayout.Row(11)]);
        Assert.Equal("TCO", again[LiveLayout.Dial(2)]);
        again.Reset();
        Assert.True(again.IsDefault);
    }

    [Fact]
    public void RowsAreAddedRemovedAndKeptAcrossArrangements()
    {
        var layout = Load(null);
        Assert.Equal(11, layout.RowCount);
        Assert.Equal(LiveLayout.Row(12), layout.AddRow("N"));
        Assert.Equal("N", layout[LiveLayout.Row(12)]);
        var second = layout[LiveLayout.Row(2)];
        var third = layout[LiveLayout.Row(3)];

        Assert.True(layout.RemoveRow(LiveLayout.Row(2)));
        Assert.Equal(11, layout.RowCount);
        Assert.Equal(third, layout[LiveLayout.Row(2)]);
        Assert.Equal("N", layout[LiveLayout.Row(11)]);
        Assert.NotEqual(second, layout[LiveLayout.Row(2)]);

        Assert.True(layout.SetTemplate("four"));
        Assert.Equal(11, layout.RowCount);
        Assert.NotNull(layout.AddRow("N"));
        Assert.True(layout.SetTemplate("six"));
        Assert.Equal(12, layout.RowCount);                                  // his own number is kept
        Assert.True(layout.SetTemplate("eight"));
        Assert.Equal(0, layout.RowCount);
        Assert.Null(layout.AddRow("N"));
        Assert.True(layout.SetTemplate("list"));
        Assert.Equal(22, layout.RowCount);

        Assert.True(layout.SetRowCount(LiveLayout.MaxRows));
        Assert.Null(layout.AddRow("N"));
        Assert.False(layout.SetRowCount(LiveLayout.MaxRows + 1));
        var again = Load(layout.Save());
        Assert.Equal(LiveLayout.MaxRows, again.RowCount);
        Assert.All(again.Slots, slot => Assert.Contains(Channels, c => c.Id == again[slot]));
    }

    [Fact]
    public void ResizingADialKeepsTheLookAndPacksTheBoard()
    {
        var layout = Load(null);
        // No room beside the large dial for a medium one: refused, but the screen is now the own arrangement as it was.
        Assert.NotNull(layout.SetSize(LiveLayout.Dial(2), DialSize.Medium));
        Assert.True(layout.IsCustom);
        Assert.Equal(3, layout.Dials);
        Assert.Equal(11, layout.RowCount);
        Assert.Equal([DialSize.Large, DialSize.Small, DialSize.Small], Enumerable.Range(1, 3).Select(i => layout.SizeOf(LiveLayout.Dial(i))));

        Assert.Null(layout.SetSize(LiveLayout.Dial(1), DialSize.Medium));
        Assert.Equal(DialSize.Medium, layout.SizeOf(LiveLayout.Dial(1)));
        Assert.NotNull(layout.SetSize(LiveLayout.Dial(2), DialSize.Medium));          // two medium leave no room for a small
        Assert.Null(layout.SetSize(LiveLayout.Dial(1), DialSize.Large));
        Assert.Equal(
            [new DialSpot("d1", 0, 0, 4), new DialSpot("d2", 4, 0, 2), new DialSpot("d3", 4, 2, 2)],
            layout.Pack()!);

        var again = Load(layout.Save());
        Assert.True(again.IsCustom);
        Assert.Equal(layout.Pack(), again.Pack());
        Assert.Equal("TOIL", again[LiveLayout.Dial(1)]);
    }

    [Fact]
    public void DialsAreAddedRemovedAndMoveWithTheirSize()
    {
        var layout = Load(null);
        Assert.True(layout.SetTemplate("six"));
        Assert.Null(layout.AddDial("VB"));                                          // six small fill the board
        Assert.True(layout.IsCustom);
        Assert.Equal(6, layout.Dials);

        Assert.True(layout.RemoveDial(LiveLayout.Dial(1)));
        Assert.Equal(5, layout.Dials);
        Assert.Equal("TCO", layout[LiveLayout.Dial(1)]);
        Assert.True(layout.RemoveDial(LiveLayout.Dial(1)));
        Assert.NotNull(layout.SetSize(LiveLayout.Dial(4), DialSize.Large));         // four dials: no room for a large one
        Assert.True(layout.RemoveDial(LiveLayout.Dial(1)));

        // A large last dial still fits: the small ones stack on the left, the large one beside them.
        Assert.Null(layout.SetSize(LiveLayout.Dial(3), DialSize.Large));
        Assert.Equal([new DialSpot("d1", 0, 0, 2), new DialSpot("d2", 0, 2, 2), new DialSpot("d3", 2, 0, 4)], layout.Pack()!);
        Assert.Null(layout.AddDial("N"));                                           // the board is full

        // Dragging swaps the readings; the places keep their sizes.
        var first = layout[LiveLayout.Dial(1)];
        Assert.True(layout.Swap(LiveLayout.Dial(3), LiveLayout.Dial(1)));
        Assert.Equal(first, layout[LiveLayout.Dial(3)]);
        Assert.Equal(DialSize.Large, layout.SizeOf(LiveLayout.Dial(3)));
    }

    [Fact]
    public void EightDialsBecomeAsManyAsTheBoardHolds()
    {
        var layout = Load(null);
        Assert.True(layout.SetTemplate("eight"));
        Assert.Null(layout.SetSize(LiveLayout.Dial(1), DialSize.Small));
        Assert.Equal(6, layout.Dials);
        Assert.Equal(11, layout.RowCount);
        Assert.True(Load("template=custom,dials=8").Dials <= 6);
    }

    [Fact]
    public void ADraggedReadingSwapsPlaces()
    {
        var layout = Load(null);
        Assert.True(layout.Swap(LiveLayout.Dial(1), LiveLayout.Row(4)));
        Assert.Equal("AFTARGET", layout[LiveLayout.Dial(1)]);
        Assert.Equal("TOIL", layout[LiveLayout.Row(4)]);
        Assert.False(layout.Swap(LiveLayout.Dial(1), "nowhere"));
        Assert.Equal("TOIL", Load(layout.Save())[LiveLayout.Row(4)]);
    }

    [Fact]
    public void TheDriversOwnScaleIsUsedAndKept()
    {
        var layout = Load(null);
        var oil = Channels.Single(c => c.Id == "TOIL");
        Assert.Same(oil, layout.Scaled(oil));
        Assert.Equal("The top must be above the bottom.", layout.SetScale("TOIL", "140", "60"));
        Assert.Equal("Type a number at both ends.", layout.SetScale("TOIL", "60", ""));

        Assert.Null(layout.SetScale("TOIL", "60", "135"));

        var scale = layout.Scaled(oil).Scale;
        Assert.Equal((60.0, 135.0, 20.0, 10.0, 0), (scale.Min, scale.Max, scale.Major, scale.Minor, scale.Decimals));
        Assert.False(layout.IsDefault);
        Assert.Equal(scale, Load(layout.Save()).Scaled(oil).Scale);
        Assert.Null(layout.SetScale("AFTARGET", "10,5", "15.5"));
        Assert.Equal(10.5, Load(layout.Save()).Scaled(Channels.Single(c => c.Id == "AFTARGET")).Scale.Min);

        Assert.True(layout.ClearScale("TOIL"));
        Assert.Same(oil, layout.Scaled(oil));
    }

    [Theory]
    [InlineData("d1=NOPE,r1=VB")]
    [InlineData("garbage")]
    [InlineData("r99=VB,,=,d1,template=zzz,rows=99,rows=x,scale.TOIL=1,scale.NOPE=1;2,scale.TOIL=5;1")]
    [InlineData("hero=AFTARGET,dial1=VB")]
    public void ABadSavedLineKeepsTheDefaultsWhereItIsWrong(string saved)
    {
        var layout = Load(saved);
        Assert.Equal("TOIL", layout[LiveLayout.Dial(1)]);
        Assert.Equal("big", layout.Template.Key);
        Assert.False(layout.Set("r99", "VB"));
        Assert.False(layout.Set(LiveLayout.Dial(1), "NOPE"));
        Assert.All(LiveLayout.AllSlots, slot => Assert.Contains(Channels, c => c.Id == layout[slot]));
    }
}