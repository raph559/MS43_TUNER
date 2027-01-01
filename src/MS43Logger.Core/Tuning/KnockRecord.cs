namespace MS43Logger.Core.Tuning;

/// <summary>What the ECU did about knock while the engine was on one cell of an ignition map.</summary>
/// <param name="Samples">Samples taken there; 0 for a cell the engine has not been on.</param>
/// <param name="Starts">How many times knock started there: one cylinder's timing taken back <see cref="KnockRecord.StartStep"/> or more at once.</param>
/// <param name="Retard">The most timing held back there on one cylinder, in °CRK, positive; 0 for none.</param>
/// <param name="Cylinder">The cylinder of <see cref="Retard"/>, 1 to 6; 0 for none.</param>
public readonly record struct KnockCell(int Samples, int Starts, double Retard, int Cylinder)
{
    /// <summary>"Knock started here 2 times: up to 3.0 °CRK taken back, cylinder 4."</summary>
    public string Describe()
    {
        var degrees = Retard.ToString("0.0", System.Globalization.CultureInfo.InvariantCulture);
        return Samples == 0 ? "The engine has not been on this cell."
            : Starts > 0 ? $"Knock started here {(Starts == 1 ? "once" : $"{Starts} times")}: up to {degrees} °CRK taken back, cylinder {Cylinder}."
            : Retard > 0 ? $"No knock started here. Up to {degrees} °CRK was still held back from elsewhere, cylinder {Cylinder}."
            : $"No knock here in {(Samples == 1 ? "1 sample" : $"{Samples} samples")}.";
    }

    internal KnockCell With(KnockCell other) => new(Samples + other.Samples, Starts + other.Starts,
        Math.Max(Retard, other.Retard), other.Retard > Retard ? other.Cylinder : Cylinder);
}

/// <summary>
/// Where the engine was when the ECU took timing back for knock, kept by engine speed and load so any ignition map can show
/// it on its own cells. The ECU gives the timing back slowly, so a cell can be driven with retard from a knock elsewhere:
/// <see cref="KnockCell.Starts"/> says where it began. Filled from any thread.
/// </summary>
public sealed class KnockRecord
{
    /// <summary>The rise between two samples that counts as a knock, as in the Performance results.</summary>
    public const double StartStep = 0.75;

    /// <summary>The ECU never takes this much back: a sample that says so was read before the ECU had filled it.</summary>
    private const double Impossible = 30;

    private const double Tolerance = 1e-9;
    private const int Cylinders = 6;

    // Places are 16 rpm by 2.7 mg/stk, far finer than any map's cells, so the record stays small however long the drive.
    private const int SpeedBits = 4, LoadBits = 6;

    /// <summary>A step across a longer pause than this (a dropped link, a key cycle) is not a knock.</summary>
    private static readonly TimeSpan Pause = TimeSpan.FromSeconds(1);

    private readonly Lock _lock = new();
    private readonly Dictionary<(int Speed, int Load), KnockCell> _places = new();
    private double[]? _previous;
    private DateTimeOffset _previousAt;
    private int _version;

    /// <summary>Changes with every sample taken and with <see cref="Clear"/>.</summary>
    public int Version => Volatile.Read(ref _version);

    /// <summary>Nothing taken yet, or since the last <see cref="Clear"/>.</summary>
    public bool IsEmpty { get { lock (_lock) return _places.Count == 0; } }

    /// <summary>Takes a sample of the running engine; one without the six knock corrections, speed and load is left out.</summary>
    public void Add(LiveSample sample)
    {
        ArgumentNullException.ThrowIfNull(sample);
        if (sample.Payload.IsEmpty) return;
        long speed = -1, load = -1;
        var retard = new double[Cylinders];
        var found = 0;
        foreach (var value in sample.Values)
        {
            var id = value.Definition.Id;
            if (id == "N") speed = AdxDefinition.ReadRaw(value.Definition, sample.Payload.Span) & 0x1FFF;      // the gear sits in the top bits
            else if (id == "MAFIGA") load = AdxDefinition.ReadRaw(value.Definition, sample.Payload.Span);
            else if (id.Length == 7 && id.StartsWith("IGAKNK", StringComparison.Ordinal) && id[6] is >= '1' and <= '6')
            {
                retard[id[6] - '1'] = Math.Max(0, -value.Value);
                found++;
            }
        }

        if (speed <= 0 || load < 0 || found < Cylinders || retard.Any(degrees => !(degrees < Impossible))) return;
        lock (_lock)
        {
            var starts = 0;
            if (_previous is { } before && sample.Time - _previousAt is var since && since >= TimeSpan.Zero && since <= Pause)
            {
                starts = Enumerable.Range(0, Cylinders).Count(cylinder => retard[cylinder] - before[cylinder] >= StartStep - Tolerance);
            }

            (_previous, _previousAt) = (retard, sample.Time);
            var most = retard.Max();
            var place = ((int)(speed >> SpeedBits), (int)(load >> LoadBits));
            var here = new KnockCell(1, starts, most, most > 0 ? Array.IndexOf(retard, most) + 1 : 0);
            _places[place] = _places.TryGetValue(place, out var kept) ? kept.With(here) : here;
            _version++;
        }
    }

    public void Clear()
    {
        lock (_lock)
        {
            _places.Clear();
            _previous = null;
            _version++;
        }
    }

    /// <summary>An ignition map over engine speed and the ignition's load: the maps this record can be shown on.</summary>
    public static bool Fits(LiveTableBinding? binding) =>
        binding is { HasInput: true, Row.Source.Channel: { } row, Col.Source.Channel: { } col }
        && binding.Table.Z.Units.Contains("CRK", StringComparison.OrdinalIgnoreCase)
        && (row, col) is ("N", "MAFIGA") or ("MAFIGA", "N");

    /// <summary>
    /// The record on a map's cells, each place on the cell nearest to it, as the ECU searches the axes; null for a map it does
    /// not fit.
    /// </summary>
    public KnockCell[,]? On(LiveTableBinding? binding)
    {
        if (!Fits(binding)) return null;
        var (row, col) = (binding!.Row!, binding.Col!);
        var cells = new KnockCell[row.Breakpoints.Count, col.Breakpoints.Count];
        lock (_lock)
        {
            foreach (var ((speed, load), place) in _places)
            {
                long middleSpeed = (speed << SpeedBits) + (1 << SpeedBits) / 2, middleLoad = (load << LoadBits) + (1 << LoadBits) / 2;
                var r = Nearest(row, row.Source.Channel == "N" ? middleSpeed : middleLoad);
                var c = Nearest(col, col.Source.Channel == "N" ? middleSpeed : middleLoad);
                cells[r, c] = cells[r, c].With(place);
            }
        }

        return cells;
    }

    private static int Nearest(LiveAxisBinding axis, long raw)
    {
        var at = AxisSearch.Find(axis.Breakpoints, axis.Source.Apply(raw), interpolate: true);
        return at.Fraction >= 0.5 ? at.Index + 1 : at.Index;
    }
}
