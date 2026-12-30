using MS43Logger.Core.LiveTuning;

namespace MS43Logger.Core.Tests;

public class FuelTrimTests
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void AdditiveWordsArriveBankTwoFirstButFactorsArriveBankOneFirst(bool watch)
    {
        // MS43X001 DS2 capture with distinct RAM values injected during serialization.
        var frame = Convert.FromHexString(watch
            ? "1258A0000000000000002C74296CB8AEAF000000010000000000000000000000008080817EF67F198000000000000AB0B0B0B0B0B0808080808080A0780AA60000007C0000001717000000000000000000000000000000A2"
            : "124DA0000000000000002C74296CB8AEAF000000010000000000000000000000008080817EF67F198000000000000AB0B0B0B0B0B0808080808080A0780AA60000007C000000171700000000B7");
        if (watch)
        {
            Assert.NotNull(OverlayWatch.ParseLogReply(frame, out var inner));
            frame = inner.ToArray();
        }
        else frame = frame[3..^1];

        var definition = BundledDefinitions.Load("ms43x");
        var channels = definition.MatchChannels(["TIADADD1", "TIADADD2", "TIADFAC1", "TIADFAC2"]);
        var result = definition.DecodePayload(frame, channels).ToDictionary(x => x.Definition.Id, x => x.Value);
        Assert.Equal(0.100, result["TIADADD1"], 3);
        Assert.Equal(-0.040, result["TIADADD2"], 3);
        Assert.Equal(0.391, result["TIADFAC1"], 3);
        Assert.Equal(-0.781, result["TIADFAC2"], 3);
    }
}
