using MS43Logger.Core.Tuning;

namespace MS43Logger.Core.Tests;

/// <summary>Where knock started and where the ECU was still holding timing back, on the cells of the ignition maps.</summary>
public sealed class KnockRecordTests
{
    private static readonly AdxDefinition Ms43x = BundledDefinitions.Load("ms43x");
    private static readonly LiveInputMap Map = LiveInputMap.LoadBundled("43X001")!;
    private static readonly DateTimeOffset Start = new(2027, 1, 2, 12, 0, 0, TimeSpan.Zero);

    private static CalibrationDocument Car() => CalibrationDocument.Open(TestData.Find(TestData.CarBin)!, TestData.Find(TestData.Xdf)!);

    private static LiveTableBinding Bind(CalibrationDocument document, string title) =>
        LiveTableBinding.Resolve(Map, document, (XdfTable)document.Xdf.FindByTitle(title)!);

    /// <summary>A sample 26 ms after the one before; 0.375° a bit around 128, so 120 is 3° taken back. The gear sits above the speed.</summary>
    private static LiveSample Sample(int index, int rpm, double load, params (int Cylinder, double Degrees)[] back)
    {
        var knock = Enumerable.Range(1, 6).Select(cylinder =>
            ($"IGAKNK{cylinder}", 128 - (long)Math.Round(back.FirstOrDefault(b => b.Cylinder == cylinder).Degrees / 0.375)));
        var payload = LivePayloads.Build(Ms43x, [("N", rpm | 3 << 13), ("MAFIGA", (long)Math.Round(load / 0.04239)), .. knock]);
        return new LiveSample(Start.AddMilliseconds(26 * index), index, Ms43x.DecodePayload(payload), payload);
    }

    [RealFileFact(TestData.CarBin, TestData.Xdf)]
    public void KnockIsMarkedWhereItStartedAndWhereTimingWasStillHeldBack()
    {
        var document = Car();
        var binding = Bind(document, "ip_iga_ron98_pl__n__maf");
        var values = document.Reader.ReadTable(binding.Table);
        int Row(double rpm) => values.Y.Values.Select((value, i) => (Math.Abs(value - rpm), i)).Min().i;
        int Col(double load) => values.X.Values.Select((value, i) => (Math.Abs(value - load), i)).Min().i;
        var record = new KnockRecord();
        Assert.True(record.IsEmpty);

        for (var i = 0; i < 10; i++) record.Add(Sample(i, 3000, 200));
        record.Add(Sample(10, 4000, 300, (4, 3)));                    // cylinder 4 knocks
        record.Add(Sample(11, 4000, 300, (4, 3)));
        record.Add(Sample(12, 4000, 300, (4, 3), (2, 1.5)));          // then cylinder 2
        record.Add(Sample(13, 5000, 150, (4, 2.25), (2, 1.5)));       // the ECU gives the timing back while the engine moves on
        Assert.False(record.IsEmpty);

        var cells = record.On(binding)!;
        Assert.Equal((values.Rows, values.Cols), (cells.GetLength(0), cells.GetLength(1)));
        Assert.Equal(new KnockCell(10, 0, 0, 0), cells[Row(3000), Col(200)]);
        Assert.Equal(new KnockCell(3, 2, 3, 4), cells[Row(4000), Col(300)]);
        Assert.Equal(new KnockCell(1, 0, 2.25, 4), cells[Row(5000), Col(150)]);
        Assert.Equal(14, cells.Cast<KnockCell>().Sum(cell => cell.Samples));

        // The same record on the map for other petrol, and none on a map over something else.
        Assert.Equal(14, record.On(Bind(document, "ip_iga_ron91_pl__n__maf"))!.Cast<KnockCell>().Sum(cell => cell.Samples));
        foreach (var other in new[] { "ip_iga_pu__n__tco", "ip_iga_ch__n__maf", "ip_cam_sp_ron98_in_pl__n__maf_ivvt" })
        {
            if (document.Xdf.FindByTitle(other) is not XdfTable) continue;
            Assert.Null(record.On(Bind(document, other)));
        }

        record.Clear();
        Assert.True(record.IsEmpty);
        Assert.All(record.On(binding)!.Cast<KnockCell>(), cell => Assert.Equal(default, cell));
    }

    [RealFileFact(TestData.CarBin, TestData.Xdf)]
    public void WhatIsNoKnockIsNotCounted()
    {
        var document = Car();
        var binding = Bind(document, "ip_iga_ron98_pl__n__maf");
        KnockCell Total(KnockRecord record) => record.On(binding)!.Cast<KnockCell>().Aggregate(new KnockCell(0, 0, 0, 0),
            (a, b) => new KnockCell(a.Samples + b.Samples, a.Starts + b.Starts, Math.Max(a.Retard, b.Retard), 0));

        // One stored step (0.375°) is the ECU's own trimming, not a knock.
        var record = new KnockRecord();
        record.Add(Sample(0, 3000, 200));
        record.Add(Sample(1, 3000, 200, (1, 0.375)));
        Assert.Equal(new KnockCell(2, 0, 0.375, 0), Total(record));

        // The first sample after a pause has nothing to compare with: the rise may be minutes old.
        record = new KnockRecord();
        record.Add(Sample(0, 3000, 200));
        record.Add(Sample(200, 3000, 200, (1, 3)));
        Assert.Equal(new KnockCell(2, 0, 3, 0), Total(record));

        // The engine stopped, and a frame the ECU has not filled yet (every correction at its lowest).
        record = new KnockRecord();
        record.Add(Sample(0, 0, 0));
        record.Add(Sample(1, 800, 100, Enumerable.Range(1, 6).Select(cylinder => (cylinder, 48.0)).ToArray()));
        Assert.True(record.IsEmpty);
    }

    [Fact]
    public void AStockDefinitionWithoutTheCorrectionsLeavesTheRecordEmpty()
    {
        var stock = BundledDefinitions.Load("b30");
        var payload = new byte[stock.GetMonitorExchange().Response.PacketSize];
        Array.Fill(payload, (byte)0x10);
        var record = new KnockRecord();
        record.Add(new LiveSample(Start, 0, stock.DecodePayload(payload), payload));
        Assert.True(record.IsEmpty);
        Assert.Null(record.On(null));
    }

    [Theory]
    [InlineData(0, 0, 0, 0, "The engine has not been on this cell.")]
    [InlineData(1, 0, 0, 0, "No knock here in 1 sample.")]
    [InlineData(57, 0, 0, 0, "No knock here in 57 samples.")]
    [InlineData(57, 1, 3, 4, "Knock started here once: up to 3.0 °CRK taken back, cylinder 4.")]
    [InlineData(57, 2, 3.375, 4, "Knock started here 2 times: up to 3.4 °CRK taken back, cylinder 4.")]
    [InlineData(9, 0, 1.5, 2, "No knock started here. Up to 1.5 °CRK was still held back from elsewhere, cylinder 2.")]
    public void EachCellIsSaidInWords(int samples, int starts, double retard, int cylinder, string text) =>
        Assert.Equal(text, new KnockCell(samples, starts, retard, cylinder).Describe());
}
