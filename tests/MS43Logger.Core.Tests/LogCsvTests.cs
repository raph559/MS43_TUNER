namespace MS43Logger.Core.Tests;

/// <summary>The columns every CSV log has in common.</summary>
public sealed class LogCsvTests
{
    [Theory]
    [InlineData("ms43x", "LAM1", "LAM1 (STFT bank 1)")]
    [InlineData("ms43x", "LAM2", "LAM2 (STFT bank 2)")]
    [InlineData("ms43x", "TIADFAC1", "TIADFAC1 (LTFT bank 1)")]
    [InlineData("ms43x", "TIADADD2", "TIADADD2 (LTFT additive bank 2)")]
    [InlineData("b30", "LAMBDA1%", "LAMBDA1% (STFT bank 1)")]
    [InlineData("ms43x", "N", "N")]
    [InlineData("ms43x", "AFTARGET", "AFTARGET")]
    public void AFuelTrimsUsualNameStandsBesideTheEcus(string variant, string id, string column) =>
        Assert.Equal(column, LogCsv.Column(BundledDefinitions.Load(variant).Values.Single(value => value.Id == id)));

    [Theory]
    [InlineData("ms43x")]
    [InlineData("b22")]
    [InlineData("b25")]
    [InlineData("b30")]
    public void EveryColumnIsOneCellWithANameOfItsOwn(string variant)
    {
        var columns = BundledDefinitions.Load(variant).Values.Select(LogCsv.Column).ToList();
        Assert.Equal(columns.Count, columns.Distinct(StringComparer.OrdinalIgnoreCase).Count());
        Assert.All(columns, column => Assert.DoesNotContain(',', column));
    }
}
