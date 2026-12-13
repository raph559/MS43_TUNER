using System.Globalization;
using Android.Content;
using Android.Graphics;
using Android.Views;
using MS43Logger.Mobile;

namespace MS43Logger.Android;

/// <summary>
/// The PC's run chart (design-system.md 5.17) for the head unit: one or two runs against rpm or seconds on a Pane frame
/// with a hairline grid on the y ticks, Ink2 axes and tick labels in the data face. A is Ink1 solid, B is Ink2 dashed
/// and drawn under A: the stroke, not the hue, tells them apart. A run being recorded draws A in Ink2 with its newest
/// point as the Now dot. Traces are data, never orange. A gap in the samples breaks the line.
/// </summary>
internal sealed class ChartView : View
{
    private readonly Paint _paint = new(PaintFlags.AntiAlias);
    private readonly Paint _text = new(PaintFlags.AntiAlias) { FontFeatureSettings = "tnum" };
    private readonly global::Android.Graphics.Path _path = new();
    private IReadOnlyList<(double X, double Y)> _a = [], _b = [];
    private string _xUnit = string.Empty, _yUnit = string.Empty;
    private string? _labelA, _labelB;
    private (double From, double To)? _xRange, _yRange;
    private bool _live;

    public ChartView(Context context) : base(context)
    {
    }

    public void Show(IReadOnlyList<(double X, double Y)>? a, IReadOnlyList<(double X, double Y)>? b, string xUnit, string yUnit,
        string? labelA = null, string? labelB = null, bool live = false, (double From, double To)? xRange = null, (double From, double To)? yRange = null)
    {
        (_a, _b, _xUnit, _yUnit, _labelA, _labelB, _live, _xRange, _yRange) = (a ?? [], b ?? [], xUnit, yUnit, labelA, labelB, live, xRange, yRange);
        Invalidate();
    }

    protected override void OnDraw(Canvas canvas)
    {
        base.OnDraw(canvas);
        var d = Resources!.DisplayMetrics!.Density;
        float w = Width, h = Height;
        _paint.SetStyle(Paint.Style.Fill);
        _paint.Color = Ui.Pane;
        canvas.DrawRoundRect(0.5f, 0.5f, w - 0.5f, h - 0.5f, 8 * d, 8 * d, _paint);
        _paint.SetStyle(Paint.Style.Stroke);
        _paint.StrokeWidth = Math.Max(1, d);
        _paint.Color = Ui.Hairline;
        _paint.SetPathEffect(null);
        canvas.DrawRoundRect(0.5f, 0.5f, w - 0.5f, h - 0.5f, 8 * d, 8 * d, _paint);

        float left = 58 * d, right = w - 18 * d, top = 34 * d, bottom = h - 46 * d;
        if (right - left < 40 || bottom - top < 30) return;

        var points = _a.Concat(_b).Where(p => double.IsFinite(p.X) && double.IsFinite(p.Y)).ToList();
        var xs = _xRange ?? (points.Count > 0 ? (points.Min(p => p.X), points.Max(p => p.X)) : (0, 1));
        var ys = _yRange ?? (points.Count > 0 ? (points.Min(p => p.Y), points.Max(p => p.Y)) : (0, 1));
        var x = LiveChannels.Nice(xs.Item1, xs.Item2 > xs.Item1 ? xs.Item2 : xs.Item1 + 1, 2);
        var y = LiveChannels.Nice(ys.Item1, ys.Item2 > ys.Item1 ? ys.Item2 : ys.Item1 + 1, 2);
        float Px(double v) => left + (float)((v - x.Min) / (x.Max - x.Min)) * (right - left);
        float Py(double v) => bottom - (float)((v - y.Min) / (y.Max - y.Min)) * (bottom - top);

        _text.SetTypeface(Ui.Data);
        _text.TextSize = 12 * d;
        _text.Color = Ui.Ink3;
        for (var tick = y.Min; tick <= y.Max + y.Major / 2; tick += y.Major)
        {
            var py = Py(tick);
            _paint.Color = Ui.Hairline;
            canvas.DrawLine(left, py, right, py, _paint);
            _text.TextAlign = Paint.Align.Right;
            canvas.DrawText(Number(tick, y.Major), left - 8 * d, py - (_text.Ascent() + _text.Descent()) / 2, _text);
        }
        for (var tick = x.Min; tick <= x.Max + x.Major / 2; tick += x.Major)
        {
            _text.TextAlign = Paint.Align.Center;
            canvas.DrawText(Number(tick, x.Major), Px(tick), bottom + 18 * d, _text);
        }

        _paint.Color = Ui.Ink2;
        _paint.StrokeWidth = 1.5f * d;
        canvas.DrawLine(left, top, left, bottom, _paint);
        canvas.DrawLine(left, bottom, right, bottom, _paint);

        _text.SetTypeface(Ui.UiFace);
        _text.TextAlign = Paint.Align.Center;
        canvas.DrawText(_xUnit, (left + right) / 2, h - 8 * d, _text);
        _text.TextAlign = Paint.Align.Left;
        canvas.DrawText(_yUnit, 10 * d, 20 * d, _text);

        canvas.Save();
        canvas.ClipRect(left, top - 2 * d, right + 2 * d, bottom + 1);
        void Series(IReadOnlyList<(double X, double Y)> series, Color color, float width, bool dashed)
        {
            _path.Reset();
            var open = false;
            foreach (var (sx, sy) in series)
            {
                if (!double.IsFinite(sx) || !double.IsFinite(sy)) { open = false; continue; }
                if (open) _path.LineTo(Px(sx), Py(sy)); else _path.MoveTo(Px(sx), Py(sy));
                open = true;
            }
            _paint.Color = color;
            _paint.StrokeWidth = width * d;
            _paint.StrokeJoin = Paint.Join.Round;
            _paint.SetPathEffect(dashed ? new DashPathEffect([8 * d, 4 * d], 0) : null);
            canvas.DrawPath(_path, _paint);
            _paint.SetPathEffect(null);
        }
        Series(_b, Ui.Ink2, 1.5f, dashed: true);
        Series(_a, _live ? Ui.Ink2 : Ui.Ink1, 2, dashed: false);
        canvas.Restore();

        if (_live && _a.Any(p => double.IsFinite(p.X) && double.IsFinite(p.Y)))
        {
            var last = _a.Last(p => double.IsFinite(p.X) && double.IsFinite(p.Y));
            _paint.SetStyle(Paint.Style.Fill);
            _paint.Color = Ui.Pane;
            canvas.DrawCircle(Px(last.X), Py(last.Y), 7 * d, _paint);
            _paint.Color = Ui.Now;
            canvas.DrawCircle(Px(last.X), Py(last.Y), 4.5f * d, _paint);
            _paint.SetStyle(Paint.Style.Stroke);
        }

        // The legend: a sample of each stroke and its label.
        var lx = left + 70 * d;
        void Legend(string? label, Color color, float width, bool dashed)
        {
            if (string.IsNullOrEmpty(label) || lx > right - 60 * d) return;
            _paint.Color = color;
            _paint.StrokeWidth = width * d;
            _paint.SetPathEffect(dashed ? new DashPathEffect([8 * d, 4 * d], 0) : null);
            canvas.DrawLine(lx, 16 * d, lx + 22 * d, 16 * d, _paint);
            _paint.SetPathEffect(null);
            _text.Color = Ui.Ink2;
            _text.TextAlign = Paint.Align.Left;
            var room = (right - lx - 30 * d) / (_labelB is null || dashed ? 1 : 2) - 30 * d;
            var shown = label;
            while (shown.Length > 4 && _text.MeasureText(shown) > room) shown = shown[..^2] + "…";
            canvas.DrawText(shown, lx + 28 * d, 20 * d, _text);
            lx += 28 * d + _text.MeasureText(shown) + 22 * d;
        }
        Legend(_labelA, _live ? Ui.Ink2 : Ui.Ink1, 2, false);
        Legend(_labelB, Ui.Ink2, 1.5f, true);
    }

    private static string Number(double value, double step) =>
        value.ToString(step >= 1 ? "0" : step >= 0.1 ? "0.0" : "0.00", CultureInfo.InvariantCulture);
}

/// <summary>
/// Knock retard per cylinder: six Track bars numbered 1 to 6, a bar full at 4 degrees, filled Now while a run is live
/// and Ink2 in a stored result. A cylinder without a value draws no fill.
/// </summary>
internal sealed class KnockView(Context context) : View(context)
{
    private readonly Paint _paint = new(PaintFlags.AntiAlias);
    private readonly Paint _text = new(PaintFlags.AntiAlias) { FontFeatureSettings = "tnum", TextAlign = Paint.Align.Center };
    private IReadOnlyList<double?> _knock = [];
    private bool _live;

    public void Show(IReadOnlyList<double?> knock, bool live)
    {
        _knock = knock;
        _live = live;
        Invalidate();
    }

    protected override void OnDraw(Canvas canvas)
    {
        base.OnDraw(canvas);
        var d = Resources!.DisplayMetrics!.Density;
        var slot = Width / 6f;
        var bar = Math.Min(22 * d, slot * 0.6f);
        float top = 2 * d, bottom = Height - 20 * d;
        _text.SetTypeface(Ui.Data);
        _text.TextSize = 12 * d;
        _text.Color = Ui.Ink3;
        for (var i = 0; i < 6; i++)
        {
            var cx = slot * (i + 0.5f);
            _paint.Color = Ui.Track;
            canvas.DrawRect(cx - bar / 2, top, cx + bar / 2, bottom, _paint);
            if (i < _knock.Count && _knock[i] is { } retard && double.IsFinite(retard))
            {
                var share = (float)Math.Clamp(retard / 4, 0, 1);
                _paint.Color = _live ? Ui.Now : Ui.Ink2;
                canvas.DrawRect(cx - bar / 2, bottom - (bottom - top) * share, cx + bar / 2, bottom, _paint);
            }
            canvas.DrawText((i + 1).ToString(CultureInfo.InvariantCulture), cx, Height - 4 * d, _text);
        }
    }
}

/// <summary>A progress line: a Track bar with a Now fill for the share done, square ends.</summary>
internal sealed class ProgressView(Context context) : View(context)
{
    private readonly Paint _paint = new(PaintFlags.AntiAlias);
    private double _share;
    private bool _live;

    public void Show(double share, bool live)
    {
        if (Math.Abs(share - _share) < 0.002 && live == _live) return;
        _share = share;
        _live = live;
        Invalidate();
    }

    protected override void OnDraw(Canvas canvas)
    {
        base.OnDraw(canvas);
        _paint.Color = Ui.Track;
        canvas.DrawRect(0, 0, Width, Height, _paint);
        _paint.Color = _live ? Ui.Now : Ui.Ink3;
        canvas.DrawRect(0, 0, Width * (float)Math.Clamp(_share, 0, 1), Height, _paint);
    }
}
