using System.Globalization;
using Android.Content;
using Android.Graphics;
using Android.Views;
using MS43Logger.Mobile;

namespace MS43Logger.Android;

/// <summary>
/// The PC app's dial (Controls/Gauge.cs) for the head unit, showing whichever channel the driver put on it: a 270° Track
/// arc with a Now arc up to the value and a Now tip across the track (Ink3 once the link is not live), major and minor
/// ticks, labels in the data face, a cased zero mark on a scale that crosses zero, the channel's name and the reading
/// inside, and for engine speed the rev-limit band as an Ink2 arc outside the track. No face fill, no needle. The
/// geometry is the PC's 220 (large) and 184 (small) boxes, scaled to the view with its strokes and labels, since this
/// dial is read from the driver's seat.
/// </summary>
internal sealed class DialView : View
{
    private const float Start = 135, Sweep = 270;
    private readonly Paint _stroke = new(PaintFlags.AntiAlias) { StrokeCap = Paint.Cap.Butt };
    private readonly Paint _text = new(PaintFlags.AntiAlias) { FontFeatureSettings = "tnum" };
    private readonly RectF _oval = new();
    private readonly bool _large;
    private LiveChannel? _channel;
    private double _min, _max = 100, _major = 10, _minor = 5, _divisor = 1;
    private double? _zero;
    private List<double> _majors = [];
    private double? _value;
    private bool _live;
    private double? _redFrom;
    private ChannelLimit? _limit;
    private double? _peak;
    private LimitBreach _breach;

    public DialView(Context context, bool large) : base(context)
    {
        _large = large;
        _stroke.SetStyle(Paint.Style.Stroke);
    }

    /// <summary>
    /// Puts a channel on the dial. A small dial labels its ends and its middle only (its ends alone when zero is marked);
    /// a scale in the thousands is labelled in thousands, with the note "× 1000 rpm" in the dial's opening.
    /// </summary>
    public void Configure(LiveChannel channel, ChannelLimit? limit = null)
    {
        _channel = channel;
        _limit = limit;
        _peak = null;
        _breach = LimitBreach.None;
        var scale = channel.Scale;
        (_min, _max, _zero) = (scale.Min, scale.Max, scale.ZeroAt);
        _major = _large ? scale.Major : _zero is null ? (scale.Max - scale.Min) / 2 : scale.Max - scale.Min;
        _minor = _large ? scale.Minor : scale.Major;
        _divisor = scale.Max >= 2000 ? 1000 : 1;
        _majors = [];
        for (var tick = _min; tick < _max - _major / 2; tick += _major) _majors.Add(tick);
        _majors.Add(_max);
        _value = null;
        Invalidate();
    }

    public LiveChannel? Channel => _channel;

    /// <summary>Start of the rev-limit band, from the car's own limiter; null draws none.</summary>
    public double? RedFrom
    {
        get => _redFrom;
        set { if (_redFrom != value) { _redFrom = value; Invalidate(); } }
    }

    /// <summary>
    /// The reading; null shows n/a. Not live (the link is lost) turns the marks and the numerals Ink3. A value outside its
    /// limits draws its arc in Warn and says "above limit" or "below limit" in the dial's opening, one approaching a
    /// limit draws it in Caution and says "near limit"; <paramref name="peak"/>
    /// is the highest value since the peaks were reset, marked outside the track.
    /// </summary>
    public void Show(double? value, bool live, LimitBreach breach = LimitBreach.None, double? peak = null)
    {
        if (value is double v && !double.IsFinite(v)) value = null;
        if (_value == value && _live == live && _breach == breach && _peak == peak) return;
        _value = value;
        _live = live;
        _breach = breach;
        _peak = peak;
        Invalidate();
    }

    private float Angle(double value) => Start + Sweep * (float)Math.Clamp((value - _min) / (_max - _min), 0, 1);

    protected override void OnDraw(Canvas canvas)
    {
        base.OnDraw(canvas);
        var box = _large ? 220f : 184f;
        var side = Math.Min(Width, Height);
        if (side <= 0 || _max <= _min || _channel is null) return;
        var s = side / box;
        float cx = Width / 2f, cy = Height / 2f;
        var track = (_large ? 82 : 68) * s;
        var width = 6 * s;

        (float X, float Y) Polar(float degrees, float radius) =>
            (cx + radius * MathF.Cos(degrees * MathF.PI / 180), cy + radius * MathF.Sin(degrees * MathF.PI / 180));

        void Arc(float from, float to, float radius, Color color, float strokeWidth)
        {
            _stroke.Color = color;
            _stroke.StrokeWidth = strokeWidth;
            _oval.Set(cx - radius, cy - radius, cx + radius, cy + radius);
            canvas.DrawArc(_oval, from, to - from, false, _stroke);
        }

        void Line(float degrees, float from, float to, Color color, float strokeWidth)
        {
            _stroke.Color = color;
            _stroke.StrokeWidth = strokeWidth;
            var (x1, y1) = Polar(degrees, from);
            var (x2, y2) = Polar(degrees, to);
            canvas.DrawLine(x1, y1, x2, y2, _stroke);
        }

        void Label(string text, float x, float y, float size, Color color, Typeface face, bool left = false, float fit = 0)
        {
            _text.Color = color;
            _text.TextSize = size;
            _text.SetTypeface(face);
            _text.TextAlign = left ? Paint.Align.Left : Paint.Align.Center;
            if (fit > 0 && _text.MeasureText(text) > fit)
            {
                while (text.Length > 1 && _text.MeasureText(text + "…") > fit) text = text[..^1];
                text = text.TrimEnd() + "…";
            }
            canvas.DrawText(text, x, y - (_text.Ascent() + _text.Descent()) / 2, _text);
        }

        Arc(Start, Start + Sweep, track, Ui.Track, width);

        // Ticks inside the track, labels outside it.
        var outer = track - 5 * s;
        foreach (var major in _majors) Line(Angle(major), outer, outer - 7 * s, Ui.Ink3, 1.5f * s);
        if (_minor > 0)
        {
            for (var minor = _min + _minor; minor < _max - _minor / 2; minor += _minor)
                if (!_majors.Any(major => Math.Abs(major - minor) < 1e-9) && (_zero is not double zero || Math.Abs(zero - minor) > 1e-9))
                    Line(Angle(minor), outer, outer - 4 * s, Ui.Edge, 1f * s);
        }

        var labelRadius = (_large ? 100 : 84) * s;
        var labelled = _zero is double at && !_majors.Any(major => Math.Abs(major - at) < 1e-9) ? _majors.Append(at) : _majors;
        foreach (var label in labelled)
        {
            var (x, y) = Polar(Angle(label), labelRadius);
            Label((label / _divisor).ToString("0.##", CultureInfo.InvariantCulture), x, y, 12 * s, Ui.Ink3, Ui.Data);
        }

        var showsLimit = _channel.Id == "N" && RedFrom is double limit && limit < _max;
        if (showsLimit)
        {
            // The rev-limit band outside the track is a static zone: Ink2, never orange.
            Arc(Angle(Math.Max(RedFrom!.Value, _min)), Start + Sweep, (_large ? 90 : 76) * s, Ui.Ink2, 3 * s);
        }

        // The limits are static zones outside the track, in Ink2 like the rev-limit band.
        if (_limit is { } zone)
        {
            if (zone.High is { } high && high < _max) Arc(Angle(Math.Max(high, _min)), Start + Sweep, (_large ? 90 : 76) * s, Ui.Ink2, 3 * s);
            if (zone.Low is { } low && low > _min) Arc(Start, Angle(Math.Min(low, _max)), (_large ? 90 : 76) * s, Ui.Ink2, 3 * s);
        }

        if (_peak is double peak && _value is not null)
        {
            // The highest value since the reset: a short Ink1 mark across the outside of the track.
            Line(Angle(peak), track + 4 * s, track + 12 * s, _live ? Ui.Ink1 : Ui.Ink3, 2 * s);
        }

        if (_value is double value)
        {
            var now = !_live ? Ui.Ink3 : Ui.LevelColor(_breach, Ui.Now);
            var origin = _zero is double zero ? Angle(zero) : Start;
            var end = Angle(value);
            if (Math.Abs(end - origin) > 0.01f) Arc(Math.Min(origin, end), Math.Max(origin, end), track, now, width);
            Line(end, track - 8 * s, track + 3 * s, now, 3 * s);
        }

        if (_zero is double zeroAt)
        {
            // The zero mark crosses the track with a Pane casing, so it holds its contrast on the Now arc.
            var angle = Angle(zeroAt);
            Line(angle, track - 12 * s, track + 6 * s, Ui.Pane, 4 * s);
            Line(angle, track - 12 * s, track + 6 * s, Ui.Ink2, 2 * s);
        }

        // Inside: the channel's name, the reading a little under the centre, its unit; the scale note in the opening.
        var size = (_large ? 54 : 36) * s;
        var nameY = cy - (_large ? 40 : 30) * s;
        Label(_channel.Title, cx, nameY, (_large ? 13 : 12) * s, Ui.Ink2, Ui.UiFace, fit: (_large ? 104 : 84) * s);
        if (_value is double shown)
        {
            var text = shown.ToString("F" + _channel.Scale.Decimals, CultureInfo.InvariantCulture);
            if (text.StartsWith("-0", StringComparison.Ordinal) && text.Trim('-', '0', '.').Length == 0) text = text[1..];
            Label(text, cx, cy + 6 * s, size, _live ? Ui.Ink1 : Ui.Ink3, Ui.Data);
            if (_channel.Unit.Length > 0) Label(_channel.Unit, cx, cy + 6 * s + size * 0.64f, (_large ? 13 : 12) * s, Ui.Ink3, Ui.UiFace);
        }
        else
        {
            Label("n/a", cx, cy + 6 * s, (_large ? 22 : 18) * s, Ui.Ink3, Ui.UiFace);
        }

        // In the dial's opening: the breach in words (never colour alone), else the scale note.
        if (_breach != LimitBreach.None && _live)
            Label(_breach switch { LimitBreach.Above => "above limit", LimitBreach.Below => "below limit", _ => "near limit" },
                cx, cy + (_large ? 80 : 66) * s, (_large ? 12 : 11) * s, Ui.LevelColor(_breach, Ui.Ink2), Ui.UiBold);
        else if (_divisor > 1) Label($"× 1000 {_channel.Unit}".TrimEnd(), cx, cy + (_large ? 80 : 66) * s, 10 * s, Ui.Ink3, Ui.UiFace);

        if (showsLimit)
        {
            var (x, y) = Polar(Angle(Math.Max(RedFrom!.Value, _min)), (_large ? 96 : 82) * s);
            Label(RedFrom.Value.ToString("0", CultureInfo.InvariantCulture), x, y, 11 * s, Ui.Ink2, Ui.DataBold, left: true);
        }
    }
}

/// <summary>
/// A reading's bar: a Track line with a Now fill from the scale's start, or from zero on a scale that crosses it, up to
/// the value (Ink3 when not live). Square ends.
/// </summary>
internal sealed class BarView(Context context) : View(context)
{
    private readonly Paint _paint = new(PaintFlags.AntiAlias);
    private double _min, _max = 100;
    private double? _zero;
    private double? _value;
    private bool _live;
    private LimitBreach _breach;

    public void Configure(ChannelScale scale)
    {
        (_min, _max, _zero) = (scale.Min, scale.Max, scale.ZeroAt);
        _value = null;
        Invalidate();
    }

    public void Show(double? value, bool live, LimitBreach breach = LimitBreach.None)
    {
        if (_value == value && _live == live && _breach == breach) return;
        _value = value;
        _live = live;
        _breach = breach;
        Invalidate();
    }

    protected override void OnDraw(Canvas canvas)
    {
        base.OnDraw(canvas);
        var thickness = Ui.Dp(Context!, 6);
        var top = (Height - thickness) / 2f;
        _paint.Color = Ui.Track;
        canvas.DrawRect(0, top, Width, top + thickness, _paint);
        if (_max <= _min) return;
        float At(double v) => Width * (float)Math.Clamp((v - _min) / (_max - _min), 0, 1);
        if (_value is double value)
        {
            var origin = At(_zero ?? _min);
            var end = At(value);
            _paint.Color = !_live ? Ui.Ink3 : Ui.LevelColor(_breach, Ui.Now);
            canvas.DrawRect(Math.Min(origin, end), top, Math.Max(origin, end), top + thickness, _paint);
        }
        if (_zero is double zero)
        {
            _paint.Color = Ui.Ink2;
            var x = At(zero);
            canvas.DrawRect(x - 1, top - thickness / 2f, x + 1, top + thickness * 1.5f, _paint);
        }
    }
}

/// <summary>
/// The app mark: a small dial, a 270° arc open at the bottom and a needle. At rest the arc is Ink3 and the needle Ink2;
/// while connected both are Now and the needle sits at the engine speed (0 to 8000 rpm), drawn at the sample.
/// </summary>
internal sealed class MarkView(Context context) : View(context)
{
    private readonly Paint _paint = new(PaintFlags.AntiAlias) { StrokeCap = Paint.Cap.Butt };
    private readonly RectF _oval = new();
    private double? _rpm;

    public void Show(double? rpm)
    {
        if (rpm is double value) rpm = Math.Round(Math.Clamp(value, 0, 8000) / 50) * 50;
        if (_rpm == rpm) return;
        _rpm = rpm;
        Invalidate();
    }

    protected override void OnDraw(Canvas canvas)
    {
        base.OnDraw(canvas);
        var side = Math.Min(Width, Height);
        var stroke = side * 0.09f;
        var radius = side / 2f - stroke;
        float cx = Width / 2f, cy = Height / 2f;
        _paint.SetStyle(Paint.Style.Stroke);
        _paint.StrokeWidth = stroke;
        _paint.Color = _rpm is null ? Ui.Ink3 : Ui.Now;
        _oval.Set(cx - radius, cy - radius, cx + radius, cy + radius);
        canvas.DrawArc(_oval, 135, 270, false, _paint);
        var angle = (135 + 270 * (float)((_rpm ?? 0) / 8000)) * MathF.PI / 180;
        _paint.Color = _rpm is null ? Ui.Ink2 : Ui.Now;
        canvas.DrawLine(cx, cy, cx + radius * 0.72f * MathF.Cos(angle), cy + radius * 0.72f * MathF.Sin(angle), _paint);
    }
}
