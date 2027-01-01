using System.Globalization;
using System.Xml.Linq;
using MS43Logger.Core;

namespace MS43Logger.Mobile;

/// <summary>A dial's or a bar's scale: its ends, the labelled and the plain ticks, the glance precision, and zero when the scale crosses it.</summary>
public sealed record ChannelScale(double Min, double Max, double Major, double Minor, int Decimals)
{
    public double? ZeroAt => Min < 0 && Max > 0 ? 0 : null;
}

/// <summary>A logger channel as the Live screen shows it: a short title, its bare unit and its scale.</summary>
public sealed record LiveChannel(string Id, string Title, string Unit, ChannelScale Scale, AdxValueDefinition Definition);

/// <summary>
/// Every channel of the logging definition, ready for a dial or a row. The channels a driver looks at have a short
/// name and a scale over their working range; the others keep the definition's title and take a scale from its own
/// range (the ADX's <c>range</c> element), rounded to steps of 1, 2 or 5.
/// <para>
/// The working ranges are the reference E46 M54, from three drives:
/// oil 16 to 99 °C, coolant 92 to 96 °C warm, intake air 16 to 48 °C, ignition −24 to +36°, load to 507 mg/stroke,
/// pedal to 83 °PVS, injector duty to 73 %, VANOS intake 91 to 121° and exhaust −112 to −86°, battery 13.0 to
/// 14.6 V running, engine speed to 6,700 rpm. Each scale holds those with room for a harder drive, and the VANOS
/// scales reach the cams' stops (79.9°, −79.9°).
/// </para>
/// </summary>
public static class LiveChannels
{
    private static readonly Dictionary<string, (string Title, ChannelScale Scale)> Known = new(StringComparer.OrdinalIgnoreCase)
    {
        ["TOIL"] = ("Oil", new(20, 140, 20, 10, 0)),
        ["TCO"] = ("Coolant", new(20, 130, 10, 5, 0)),
        ["TIA"] = ("Intake air", new(-10, 70, 10, 5, 0)),
        ["TCOEX"] = ("Radiator outlet", new(0, 120, 20, 10, 0)),
        ["IGAAVG"] = ("Ignition", new(-30, 45, 15, 5, 1)),
        ["IGAKNKAVG"] = ("Knock correction", new(-10, 2, 2, 1, 1)),
        ["MAFIGA"] = ("Load", new(0, 550, 100, 50, 0)),
        ["PVS"] = ("Pedal", new(0, 90, 15, 5, 0)),
        ["TPS"] = ("Throttle", new(0, 90, 15, 5, 1)),
        ["AFTARGET"] = ("AFR target", new(8, 16, 2, 1, 1)),
        ["INJDC"] = ("Injector duty", new(0, 100, 20, 10, 0)),
        ["TIAVG"] = ("Injection time", new(0, 20, 5, 1, 1)),
        [FuelUse.ConsumptionId] = ("Fuel consumption", new(0, 30, 5, 2.5, 1)),
        [FuelUse.FlowId] = ("Fuel flow", new(0, 60, 10, 5, 1)),
        ["CAMAVIN"] = ("VANOS intake", new(75, 125, 10, 5, 1)),
        ["CAMAVEX"] = ("VANOS exhaust", new(-125, -75, 10, 5, 1)),
        ["VB"] = ("Battery", new(10, 16, 1, 0.5, 1)),
        ["MAF"] = ("Air mass flow", new(0, 800, 200, 100, 0)),
        ["MAP"] = ("Manifold pressure", new(0, 120, 20, 10, 0)),
        ["AMP"] = ("Air pressure", new(80, 110, 10, 5, 1)),
        ["TQITQR"] = ("Torque", new(0, 300, 50, 25, 0)),
        ["LAM1"] = ("Fuel trim, bank 1", new(-25, 25, 5, 2.5, 1)),
        ["LAM2"] = ("Fuel trim, bank 2", new(-25, 25, 5, 2.5, 1)),
        ["VS"] = ("Speed", new(0, 240, 20, 10, 0)),
        ["N"] = ("Engine speed", new(0, 7000, 1000, 500, 0)),
    };

    public static IReadOnlyList<LiveChannel> Load(AdxDefinition definition, string variant)
    {
        ArgumentNullException.ThrowIfNull(definition);
        var ranges = Ranges(variant);
        var all = definition.MatchChannels(Array.Empty<string>()).Select(channel =>
        {
            var unit = UnitOf(channel.Units);
            if (Known.TryGetValue(channel.Id, out var known)) return new LiveChannel(channel.Id, known.Title, unit, known.Scale, channel);
            var (low, high) = ranges.TryGetValue(channel.Id, out var range) && range.High > range.Low ? range : (0, 100);
            return new LiveChannel(channel.Id, SentenceCase(channel.DisplayName), unit, Nice(low, high, channel.DigitCount), channel);
        }).ToList();
        // The named channels first, in the order above; then the rest by title.
        var order = Known.Keys.ToList();
        return all.OrderBy(c => order.FindIndex(id => id.Equals(c.Id, StringComparison.OrdinalIgnoreCase)) is var at && at >= 0 ? at : int.MaxValue)
            .ThenBy(c => c.Title, StringComparer.OrdinalIgnoreCase).ToArray();
    }

    /// <summary>
    /// The groups a driver browses the readings by, in this order. The logging definition has none of its own, so each
    /// reading goes by its channel's id: the first group whose rule takes it, else "Other".
    /// </summary>
    public static IReadOnlyList<string> Categories { get; } =
        ["Temperatures", "Engine and speed", "Load and air", "Fuel", "Ignition and knock", "VANOS", "Throttle and idle", "Sensors and battery", "Map selection", "Other"];

    private static readonly (string Category, Func<string, bool> Takes)[] CategoryRules =
    [
        ("Temperatures", id => id is "TIA" or "TCO" or "TOIL" or "TCOEX"),
        ("Engine and speed", id => id is "N" or "NIS" or "NPL" or "NFL" or "GEAR" or "VS" or "TQITQR"),
        ("Load and air", id => id.StartsWith("MAF", StringComparison.Ordinal) || id.StartsWith("MAP", StringComparison.Ordinal) || id is "AMP" or "BCDC"),
        ("Fuel", id => id.StartsWith("TI", StringComparison.Ordinal) || id.StartsWith("LAM", StringComparison.Ordinal) || id is "AFTARGET" or "INJDC" or "FFBLEND" or FuelUse.ConsumptionId or FuelUse.FlowId),
        ("Ignition and knock", id => id.StartsWith("IGA", StringComparison.Ordinal) || id == "RONADFAC"),
        ("VANOS", id => id.StartsWith("CAMAV", StringComparison.Ordinal)),
        ("Throttle and idle", id => id is "PVS" or "TPS" || id.StartsWith("ISAPWM", StringComparison.Ordinal)),
        ("Sensors and battery", id => id == "VB" || id.EndsWith("INPUT", StringComparison.Ordinal) || id.EndsWith("INPUT1", StringComparison.Ordinal) || id.EndsWith("INPUT2", StringComparison.Ordinal)),
        ("Map selection", id => id.StartsWith("LUT", StringComparison.Ordinal) || id.StartsWith("XVE", StringComparison.Ordinal) || id == "ACTIVEVE"),
    ];

    /// <summary>The group a reading is browsed under.</summary>
    public static string CategoryOf(string channelId)
    {
        var id = (channelId ?? string.Empty).ToUpperInvariant();
        foreach (var (category, takes) in CategoryRules)
            if (takes(id)) return category;
        return "Other";
    }

    /// <summary>"Engine Speed (rpm)" gives "rpm"; a unit without brackets is kept; "-" and blanks give none.</summary>
    public static string UnitOf(string? units)
    {
        if (string.IsNullOrWhiteSpace(units) || units.Trim() == "-") return string.Empty;
        var open = units.LastIndexOf('(');
        var close = units.LastIndexOf(')');
        return open >= 0 && close > open + 1 ? units[(open + 1)..close].Trim() : string.Empty;
    }

    /// <summary>A scale over <paramref name="low"/>..<paramref name="high"/> with ends on a step of 1, 2 or 5 times a power of ten.</summary>
    public static ChannelScale Nice(double low, double high, int digits)
    {
        if (!(high > low)) (low, high) = (0, 100);
        var rough = (high - low) / 5;
        var power = Math.Pow(10, Math.Floor(Math.Log10(rough)));
        var step = new[] { 1.0, 2, 5, 10 }.Select(m => m * power).First(s => s >= rough * 0.999);
        var min = Math.Floor(low / step + 1e-9) * step;
        var max = Math.Ceiling(high / step - 1e-9) * step;
        return new ChannelScale(min, max, step, step / 2, max - min < 30 ? Math.Min(Math.Max(digits, 0), 1) : 0);
    }

    private static string SentenceCase(string title)
    {
        var words = title.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        for (var i = 1; i < words.Length; i++)
        {
            var word = words[i];
            var acronym = word.Length > 1 && word.All(c => !char.IsLetter(c) || char.IsUpper(c));
            if (!acronym) words[i] = char.ToLowerInvariant(word[0]) + word[1..];
        }
        return string.Join(' ', words);
    }

    /// <summary>The <c>range</c> of every value in the bundled definition, which the decoder does not keep.</summary>
    private static Dictionary<string, (double Low, double High)> Ranges(string variant)
    {
        var ranges = new Dictionary<string, (double, double)>(StringComparer.OrdinalIgnoreCase);
        var assembly = typeof(BundledDefinitions).Assembly;
        var file = BundledDefinitions.Load(variant).SourceName;
        var name = assembly.GetManifestResourceNames().FirstOrDefault(n => n.EndsWith(Path.GetFileName(file ?? string.Empty), StringComparison.OrdinalIgnoreCase));
        if (name is null) return ranges;
        using var stream = assembly.GetManifestResourceStream(name)!;
        foreach (var value in XDocument.Load(stream).Descendants("ADXVALUE"))
        {
            var range = value.Element("range");
            if (value.Attribute("id")?.Value is { } id && range is not null
                && double.TryParse(range.Attribute("low")?.Value, NumberStyles.Float, CultureInfo.InvariantCulture, out var low)
                && double.TryParse(range.Attribute("high")?.Value, NumberStyles.Float, CultureInfo.InvariantCulture, out var high))
                ranges[id] = (low, high);
        }
        return ranges;
    }
}

/// <summary>A dial arrangement of the Live screen: how many dials it shows and how many rows beside them.</summary>
public sealed record LiveTemplate(string Key, string Title, int Dials, int Rows);

/// <summary>A dial's size in the driver's own arrangement: its side in board cells.</summary>
public enum DialSize { Small = 2, Medium = 3, Large = 4 }

/// <summary>Where a dial sits on the board: its first column and row, and its side, in cells.</summary>
public sealed record DialSpot(string Slot, int Col, int Row, int Span);

/// <summary>
/// What the Live screen shows and how: the dial arrangement (<see cref="Templates"/>), the channel in each place (the
/// dials "d1".."d8", the reading beside the gear slots, the rows "r1".."r30"), how many rows the list has, and the
/// driver's own scale for any channel. The driver chooses, moves readings between places and adds or removes rows;
/// it is all kept as one line of text ("template=four,rows=14,d1=TOIL,…,scale.TOIL=60;140"). Every place keeps its
/// channel when the arrangement changes. The default leaves out what the car's own dash already shows (engine speed,
/// road speed).
/// </summary>
public sealed class LiveLayout
{
    public const string Strip = "strip";
    public const int MaxDials = 8, MaxRows = 30;

    public static IReadOnlyList<LiveTemplate> Templates { get; } =
    [
        new("big", "1 large dial, 2 small", 3, 11),
        new("four", "4 dials", 4, 11),
        new("six", "6 dials", 6, 11),
        new("eight", "8 dials, no list", 8, 0),
        new("list", "List only", 0, 22),
        new(LiveLayout.Custom, "Your own sizes", 3, 11),
    ];

    /// <summary>The driver's own arrangement: each dial Small, Medium or Large, packed on the board in order.</summary>
    public const string Custom = "custom";

    /// <summary>The board the own arrangement packs its dials on: 6 cells across, 4 down.</summary>
    public const int BoardCols = 6, BoardRows = 4;

    private static readonly string[] DefaultDials = ["TOIL", "TCO", "IGAAVG", "MAFIGA", "AFTARGET", "VB", "TIA", "IGAKNKAVG"];

    private static readonly string[] DefaultRows =
    [
        "MAFIGA", "PVS", "TPS", "AFTARGET", "INJDC", FuelUse.ConsumptionId, "IGAKNKAVG", "CAMAVIN", "CAMAVEX", "VB", "MAF",
        "MAP", "TQITQR", "LAM1", "LAM2", "TCOEX", "AMP", "ISAPWMIS", "RONADFAC", "FFBLEND", "TOIL", "TCO",
        "IGA1", "IGA2", "IGA3", "IGA4", "IGA5", "IGA6", "TIAVG", FuelUse.FlowId,
    ];

    private readonly Dictionary<string, string> _ids = new();
    private readonly Dictionary<string, (double Min, double Max)> _scales = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, DialSize> _sizes = new();
    private readonly HashSet<string> _known;

    private LiveLayout(IEnumerable<string> known)
    {
        _known = new HashSet<string>(known, StringComparer.OrdinalIgnoreCase);
        Reset();
    }

    public static string Dial(int number) => "d" + number.ToString(CultureInfo.InvariantCulture);

    public static string Row(int number) => "r" + number.ToString(CultureInfo.InvariantCulture);

    /// <summary>Every place there is, whatever the arrangement shows.</summary>
    public static IReadOnlyList<string> AllSlots { get; } =
        [.. Enumerable.Range(1, MaxDials).Select(Dial), Strip, .. Enumerable.Range(1, MaxRows).Select(Row)];

    /// <summary>The default layout, with <paramref name="saved"/> applied where it names an arrangement, a place and a channel that exist.</summary>
    public static LiveLayout Load(string? saved, IEnumerable<string> knownChannelIds)
    {
        var layout = new LiveLayout(knownChannelIds);
        foreach (var pair in (saved ?? string.Empty).Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            var parts = pair.Split('=', 2);
            if (parts.Length != 2) continue;
            if (parts[0] == "template") layout.SetTemplate(parts[1]);
            else if (parts[0] == "rows") { if (int.TryParse(parts[1], NumberStyles.None, CultureInfo.InvariantCulture, out var rows)) layout.SetRowCount(rows); }
            else if (parts[0] == "dials") { if (int.TryParse(parts[1], NumberStyles.None, CultureInfo.InvariantCulture, out var dials) && dials is >= 1 and <= MaxDials) layout.DialCount = dials; }
            else if (parts[0].StartsWith("size.", StringComparison.Ordinal))
            {
                var slot = parts[0][5..];
                var size = parts[1] switch { "S" => DialSize.Small, "M" => DialSize.Medium, "L" => DialSize.Large, _ => (DialSize?)null };
                if (size is { } found && Enumerable.Range(1, MaxDials).Select(Dial).Contains(slot)) layout._sizes[slot] = found;
            }
            else if (parts[0].StartsWith("scale.", StringComparison.Ordinal))
            {
                var ends = parts[1].Split(';');
                if (ends.Length == 2) layout.SetScale(parts[0][6..], ends[0], ends[1]);
            }
            else layout.Set(parts[0], parts[1]);
        }
        // A saved own arrangement that no longer fits (a hand-edited line) loses dials from the end until it does.
        while (layout.IsCustom && layout.DialCount > 1 && layout.Pack() is null) layout.DialCount--;
        if (layout.IsCustom && layout.Pack() is null) layout._sizes.Clear();
        return layout;
    }

    public LiveTemplate Template { get; private set; } = Templates[0];

    public bool IsCustom => Template.Key == Custom;

    /// <summary>How many dials the own arrangement has, 1 to <see cref="MaxDials"/>.</summary>
    public int DialCount { get; private set; } = 3;

    /// <summary>How many dials the screen shows.</summary>
    public int Dials => IsCustom ? DialCount : Template.Dials;

    /// <summary>A dial's size in the own arrangement; Small when none was set.</summary>
    public DialSize SizeOf(string slot) => _sizes.TryGetValue(slot, out var size) ? size : DialSize.Small;

    /// <summary>Where every dial of the own arrangement sits; null when they do not all fit.</summary>
    public IReadOnlyList<DialSpot>? Pack() => Pack(Enumerable.Range(1, DialCount).Select(i => (Dial(i), SizeOf(Dial(i)))).ToList());

    /// <summary>
    /// Packs the dials in order: each takes the first place, row by row and then across, where its square of cells is
    /// free and the dials after it still fit; a dial that would leave no room for the next ones tries its next place.
    /// Null when there is no way to fit them all.
    /// </summary>
    public static IReadOnlyList<DialSpot>? Pack(IReadOnlyList<(string Slot, DialSize Size)> dials)
    {
        var used = new bool[BoardRows, BoardCols];
        var spots = new DialSpot[dials.Count];
        return Place(0) ? spots : null;

        bool Free(int row, int col, int span)
        {
            for (var r = row; r < row + span; r++)
                for (var c = col; c < col + span; c++)
                    if (used[r, c]) return false;
            return true;
        }

        void Mark(int row, int col, int span, bool on)
        {
            for (var r = row; r < row + span; r++)
                for (var c = col; c < col + span; c++) used[r, c] = on;
        }

        bool Place(int i)
        {
            if (i == dials.Count) return true;
            var span = (int)dials[i].Size;
            for (var row = 0; row + span <= BoardRows; row++)
                for (var col = 0; col + span <= BoardCols; col++)
                {
                    if (!Free(row, col, span)) continue;
                    Mark(row, col, span, true);
                    spots[i] = new DialSpot(dials[i].Slot, col, row, span);
                    if (Place(i + 1)) return true;
                    Mark(row, col, span, false);
                }
            return false;
        }
    }

    /// <summary>
    /// Gives one dial another size. Any other arrangement first becomes the own one with the same dials in the same
    /// sizes (the large dial of "1 large dial, 2 small" Large, every other Small; as many as the board holds). The
    /// problem in words when the new size leaves no room, and nothing changes then.
    /// </summary>
    public string? SetSize(string slot, DialSize size)
    {
        if (Dials == 0) return "This arrangement has no dials.";
        if (!IsCustom) MakeCustom();
        var number = Enumerable.Range(1, DialCount).FirstOrDefault(i => Dial(i) == slot);
        if (number == 0) return "That dial is not on the screen.";
        var before = SizeOf(slot);
        _sizes[slot] = size;
        if (Pack() is not null) return null;
        _sizes[slot] = before;
        return $"No room for a {size.ToString().ToLowerInvariant()} dial there: make another dial smaller or remove one.";
    }

    /// <summary>A small dial added after the others with <paramref name="channelId"/>; null when the board has no room.</summary>
    public string? AddDial(string channelId)
    {
        if (!_known.Contains(channelId) || DialCount >= MaxDials && IsCustom) return null;
        if (!IsCustom) MakeCustom();
        if (DialCount >= MaxDials) return null;
        var slot = Dial(DialCount + 1);
        DialCount++;
        _sizes[slot] = DialSize.Small;
        if (Pack() is null)
        {
            DialCount--;
            return null;
        }
        Set(slot, channelId);
        return slot;
    }

    /// <summary>Takes a dial out of the own arrangement: the dials after it move up one place, with their sizes.</summary>
    public bool RemoveDial(string slot)
    {
        if (!IsCustom || DialCount <= 1) return false;
        var number = Enumerable.Range(1, DialCount).FirstOrDefault(i => Dial(i) == slot);
        if (number == 0) return false;
        for (var i = number; i < DialCount; i++)
        {
            _ids[Dial(i)] = _ids[Dial(i + 1)];
            _sizes[Dial(i)] = SizeOf(Dial(i + 1));
        }
        _ids[Dial(DialCount)] = Default(Dial(DialCount));
        _sizes.Remove(Dial(DialCount));
        DialCount--;
        return true;
    }

    /// <summary>The own arrangement, looking as the current one does.</summary>
    private void MakeCustom()
    {
        var count = Template.Dials;
        _sizes.Clear();
        if (count == 0 || Template.Key == "big")
        {
            count = 3;
            _sizes[Dial(1)] = DialSize.Large;
        }
        DialCount = Math.Min(count, MaxDials);
        while (DialCount > 1 && Pack() is null) DialCount--;
        var hadList = Template.Rows > 0;
        var rows = RowCount;
        Template = Templates.First(template => template.Key == Custom);
        RowCount = hadList ? rows : Template.Rows;
    }

    /// <summary>How many rows the list shows (it scrolls); 0 with an arrangement that has no list.</summary>
    public int RowCount { get; private set; } = Templates[0].Rows;

    /// <summary>The places the chosen arrangement shows: its dials, the strip, its rows.</summary>
    public IReadOnlyList<string> Slots =>
        [.. Enumerable.Range(1, Dials).Select(Dial), Strip, .. Enumerable.Range(1, RowCount).Select(Row)];

    public string this[string slot] => _ids[slot];

    /// <summary>
    /// Another arrangement. A number of rows the driver set is kept between arrangements that have a list; otherwise
    /// the list has the arrangement's own number. The one without a list has none.
    /// </summary>
    public bool SetTemplate(string key)
    {
        if (Templates.FirstOrDefault(template => template.Key == key) is not { } found) return false;
        if (key == Custom)
        {
            if (!IsCustom) MakeCustom();
            return true;
        }
        // The driver's own number of rows is kept; one he never changed follows the arrangement.
        var own = Template.Rows > 0 && RowCount != Template.Rows;
        Template = found;
        RowCount = found.Rows == 0 ? 0 : own ? RowCount : found.Rows;
        return true;
    }

    /// <summary>Sets how many rows the list shows, 1 to <see cref="MaxRows"/>; false for an arrangement without a list.</summary>
    public bool SetRowCount(int rows)
    {
        if (Template.Rows == 0 || rows < 1 || rows > MaxRows) return false;
        RowCount = rows;
        return true;
    }

    /// <summary>A row added at the end of the list with <paramref name="channelId"/>; null when the list is full or there is none.</summary>
    public string? AddRow(string channelId)
    {
        if (Template.Rows == 0 || RowCount >= MaxRows || !_known.Contains(channelId)) return null;
        RowCount++;
        var slot = Row(RowCount);
        Set(slot, channelId);
        return slot;
    }

    /// <summary>Takes a row out of the list: the rows below move up one place. The list keeps one row at least.</summary>
    public bool RemoveRow(string slot)
    {
        if (slot.Length < 2 || slot[0] != 'r' || !int.TryParse(slot[1..], NumberStyles.None, CultureInfo.InvariantCulture, out var number)
            || number < 1 || number > RowCount || RowCount <= 1) return false;
        for (var i = number; i < RowCount; i++) _ids[Row(i)] = _ids[Row(i + 1)];
        _ids[Row(RowCount)] = Default(Row(RowCount));
        RowCount--;
        return true;
    }

    /// <summary>Swaps the channels of two places (a drag of one reading onto another); false for an unknown place.</summary>
    public bool Swap(string first, string second)
    {
        if (!_ids.ContainsKey(first) || !_ids.ContainsKey(second)) return false;
        // The places keep their sizes: the readings change places.
        (_ids[first], _ids[second]) = (_ids[second], _ids[first]);
        return true;
    }

    /// <summary>The channel with the driver's own scale when one is set; the channel as it is otherwise.</summary>
    public LiveChannel Scaled(LiveChannel channel)
    {
        ArgumentNullException.ThrowIfNull(channel);
        return _scales.TryGetValue(channel.Id, out var own) ? channel with { Scale = OwnScale(own.Min, own.Max, channel.Scale.Decimals) } : channel;
    }

    /// <summary>Whether the driver set a scale for this channel.</summary>
    public bool HasOwnScale(string channelId) => _scales.ContainsKey(channelId);

    /// <summary>
    /// The driver's scale for a channel, from what was typed; returns the problem, or null. The ends are kept as typed;
    /// the ticks fall on round steps between them. Dials, bars and the yellow margin before a limit all use it.
    /// </summary>
    public string? SetScale(string channelId, string? minText, string? maxText)
    {
        if (!_known.Contains(channelId)) return "That reading is not in the definition.";
        static double? Parse(string? text) =>
            double.TryParse((text ?? string.Empty).Trim().Replace('\u2212', '-').Replace(',', '.'), NumberStyles.Float, CultureInfo.InvariantCulture, out var value)
            && double.IsFinite(value) ? value : null;
        if (Parse(minText) is not { } min || Parse(maxText) is not { } max) return "Type a number at both ends.";
        if (!(max > min)) return "The top must be above the bottom.";
        _scales[_known.First(id => id.Equals(channelId, StringComparison.OrdinalIgnoreCase))] = (min, max);
        return null;
    }

    /// <summary>Back to the channel's own scale.</summary>
    public bool ClearScale(string channelId) => _scales.Remove(channelId);

    /// <summary>A scale with the driver's exact ends and ticks on a step of 1, 2 or 5 times a power of ten, about five of them.</summary>
    public static ChannelScale OwnScale(double min, double max, int decimals)
    {
        var rough = (max - min) / 5;
        var power = Math.Pow(10, Math.Floor(Math.Log10(rough)));
        var step = new[] { 1.0, 2, 5, 10 }.Select(m => m * power).First(s => s >= rough * 0.999);
        return new ChannelScale(min, max, step, step / 2, decimals);
    }

    /// <summary>Puts a channel in a place; false (and nothing changes) for an unknown place or channel.</summary>
    public bool Set(string slot, string channelId)
    {
        if (!_ids.ContainsKey(slot) || !_known.Contains(channelId)) return false;
        _ids[slot] = _known.First(id => id.Equals(channelId, StringComparison.OrdinalIgnoreCase));
        return true;
    }

    /// <summary>The default arrangement and the default channel in every place.</summary>
    public void Reset()
    {
        Template = Templates[0];
        RowCount = Template.Rows;
        DialCount = 3;
        _sizes.Clear();
        _scales.Clear();
        foreach (var slot in AllSlots) _ids[slot] = Default(slot);
    }

    public bool IsDefault => Template == Templates[0] && RowCount == Template.Rows && _scales.Count == 0
        && AllSlots.All(slot => _ids[slot] == Default(slot));

    public string Save() => $"template={Template.Key},rows={RowCount.ToString(CultureInfo.InvariantCulture)},"
        + (IsCustom ? $"dials={DialCount.ToString(CultureInfo.InvariantCulture)}," : string.Empty)
        + string.Concat(_sizes.Select(pair => $"size.{pair.Key}={pair.Value.ToString()[0]},"))
        + string.Join(',', AllSlots.Select(slot => $"{slot}={_ids[slot]}"))
        + string.Concat(_scales.Select(pair => string.Create(CultureInfo.InvariantCulture, $",scale.{pair.Key}={pair.Value.Min:R};{pair.Value.Max:R}")));

    private string Default(string slot)
    {
        var number = slot == Strip ? 0 : int.Parse(slot[1..], CultureInfo.InvariantCulture);
        var id = slot == Strip ? "TIA"
            : slot[0] == 'd' ? DefaultDials[number - 1]
            : DefaultRows[number - 1];
        return _known.Contains(id) ? id : _known.FirstOrDefault() ?? id;
    }
}
