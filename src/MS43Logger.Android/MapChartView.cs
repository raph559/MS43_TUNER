using System.Globalization;
using Android.Content;
using Android.Graphics;
using Android.Views;
using MS43Logger.Core.Tuning;
using MS43Logger.Mobile;

namespace MS43Logger.Android;

/// <summary>
/// A live map as curves, to see its shape: one line per row across the columns (per column for a map of one column),
/// evenly spaced as on the grid. The lines are a quiet family in Ink3; the rows of the grid's selection are Ink1 and
/// heavier, with their headings named at the right; a cell that differs from the flashed map carries a square, so an
/// edit shows by shape. The engine's position is the same Now dot as on the grid, at the value the ECU reads there.
/// Nothing is edited here: the grid selects, the tools above act on its selection.
/// </summary>
internal sealed class MapChartView : View
{
    private readonly Paint _line = new(PaintFlags.AntiAlias);
    private readonly Paint _fill = new(PaintFlags.AntiAlias);
    private readonly Paint _text = new(PaintFlags.AntiAlias) { FontFeatureSettings = "tnum" };
    private readonly global::Android.Graphics.Path _path = new();
    private readonly float _density;
    private TableValues? _values;
    private long[,]? _flash;
    private bool _axesRead;
    private CellRange? _selection;
    private MapCursorState? _cursor;

    public MapChartView(Context context) : base(context)
    {
        _density = context.Resources!.DisplayMetrics!.Density;
        _line.SetStyle(Paint.Style.Stroke);
        _text.SetTypeface(Ui.Data);
        ContentDescription = "The map as curves";
    }

    public void Show(TableValues? values, long[,]? flashRaw, bool axesRead, CellRange? selection)
    {
        (_values, _flash, _axesRead, _selection) = (values, flashRaw, axesRead, selection);
        Invalidate();
    }

    public void ShowCursor(MapCursorState? cursor)
    {
        if (cursor is null && _cursor is null) return;
        _cursor = cursor;
        if (Visibility == ViewStates.Visible) Invalidate();
    }

    protected override void OnDraw(Canvas canvas)
    {
        base.OnDraw(canvas);
        if (_values is not { } values || Width == 0) return;
        var d = _density;

        // A map of one column is drawn down its rows; every other map across its columns, a line per row.
        var across = values.Cols > 1;
        var points = across ? values.Cols : values.Rows;
        var lines = across ? values.Rows : 1;
        double At(int line, int point) => across ? values.Physical[line, point] : values.Physical[point, 0];
        bool Edited(int line, int point) => _flash is { } flash && (across ? flash[line, point] != values.Raw[line, point] : flash[point, 0] != values.Raw[point, 0]);
        var pointAxis = across ? values.X : values.Y;
        var lineAxis = values.Y;
        string PointLabel(int i) => _axesRead && i < pointAxis.Labels.Count ? pointAxis.Labels[i].Replace('−', '-') : (i + 1).ToString(CultureInfo.InvariantCulture);
        string LineLabel(int i) => _axesRead && i < lineAxis.Labels.Count ? lineAxis.Labels[i].Replace('−', '-') : (i + 1).ToString(CultureInfo.InvariantCulture);

        double min = double.MaxValue, max = double.MinValue;
        foreach (var value in values.Physical)
        {
            if (!double.IsFinite(value)) continue;
            min = Math.Min(min, value);
            max = Math.Max(max, value);
        }
        if (min > max) return;
        if (max - min < 1e-9) (min, max) = (min - 1, max + 1);
        var pad = (max - min) * 0.06;
        (min, max) = (min - pad, max + pad);

        float left = 64 * d, right = Width - 84 * d, top = 12 * d, bottom = Height - 30 * d;
        float X(double point) => points > 1 ? left + (float)(point / (points - 1)) * (right - left) : (left + right) / 2;
        float Y(double value) => bottom - (float)((value - min) / (max - min)) * (bottom - top);

        // The value scale: four hairlines with their values, in the cells' own format.
        var z = values.Table.Z;
        _text.TextSize = 13 * d;
        _text.Color = Ui.Ink2;
        _line.StrokeCap = Paint.Cap.Butt;
        // Round steps (1, 2 or 5 times a power of ten), about four of them.
        var rough = (max - min) / 4;
        var power = Math.Pow(10, Math.Floor(Math.Log10(rough)));
        var step = (rough / power) switch { < 1.5 => 1, < 3.5 => 2, < 7.5 => 5, _ => 10 } * power;
        for (var value = Math.Ceiling(min / step) * step; value <= max; value += step)
        {
            var y = Y(value);
            _line.Color = Ui.Hairline;
            _line.StrokeWidth = Math.Max(1, d);
            canvas.DrawLine(left, y, right, y, _line);
            _text.TextAlign = Paint.Align.Right;
            canvas.DrawText(ValueCodec.Format(value, 0, z.DecimalPlaces, z.OutputType == 2 ? 2 : null, z.Data.ElementBits).Replace('−', '-'), left - 8 * d, y + 4.5f * d, _text);
        }

        // The points' headings under the plot, as many as fit.
        _text.TextAlign = Paint.Align.Center;
        var every = Math.Max(1, (int)Math.Ceiling(points * 56 * d / Math.Max(1, right - left)));
        for (var i = 0; i < points; i += every) canvas.DrawText(PointLabel(i), X(i), bottom + 20 * d, _text);

        bool Chosen(int line) => across && _selection is { } s && line >= s.Row0 && line <= s.Row1;
        void Draw(int line, Color colour, float width)
        {
            _path.Reset();
            var started = false;
            for (var point = 0; point < points; point++)
            {
                var value = At(line, point);
                if (!double.IsFinite(value)) { started = false; continue; }
                if (started) _path.LineTo(X(point), Y(value));
                else _path.MoveTo(X(point), Y(value));
                started = true;
            }
            _line.Color = colour;
            _line.StrokeWidth = width;
            _line.StrokeJoin = Paint.Join.Round;
            canvas.DrawPath(_path, _line);
        }

        // The family first, then the chosen rows over it.
        var alone = lines == 1;
        for (var line = 0; line < lines; line++)
            if (!alone && !Chosen(line)) Draw(line, Ui.Ink3, 1.25f * d);
        var named = 0;
        for (var line = 0; line < lines; line++)
        {
            if (!alone && !Chosen(line)) continue;
            Draw(line, Ui.Ink1, 2.5f * d);
            if (alone || named++ >= 6) continue;
            _text.TextAlign = Paint.Align.Left;
            _text.Color = Ui.Ink1;
            canvas.DrawText(LineLabel(line), right + 8 * d, Y(At(line, points - 1)) + 4.5f * d, _text);
            _text.Color = Ui.Ink2;
        }

        // The family's ends, named when no row is chosen: which line is the first row and which the last.
        if (!alone && _selection is null)
        {
            _text.TextAlign = Paint.Align.Left;
            canvas.DrawText(LineLabel(0), right + 8 * d, Y(At(0, points - 1)) + 4.5f * d, _text);
            if (Math.Abs(Y(At(lines - 1, points - 1)) - Y(At(0, points - 1))) > 16 * d)
                canvas.DrawText(LineLabel(lines - 1), right + 8 * d, Y(At(lines - 1, points - 1)) + 4.5f * d, _text);
        }

        // Edited cells: a square in Ink1 with a Pane casing.
        for (var line = 0; line < lines; line++)
        {
            for (var point = 0; point < points; point++)
            {
                if (!Edited(line, point) || !double.IsFinite(At(line, point))) continue;
                float x = X(point), y = Y(At(line, point));
                _fill.Color = Ui.Pane;
                canvas.DrawRect(x - 5 * d, y - 5 * d, x + 5 * d, y + 5 * d, _fill);
                _fill.Color = Ui.Ink1;
                canvas.DrawRect(x - 3.5f * d, y - 3.5f * d, x + 3.5f * d, y + 3.5f * d, _fill);
            }
        }

        if (_cursor is not { } cursor || !double.IsFinite(cursor.Fix.Value)) return;
        var position = across ? cursor.Fix.Col?.Position ?? 0 : cursor.Fix.Row?.Position ?? 0;
        float cx = X(Math.Clamp(position, 0, points - 1)), cy = Y(Math.Clamp(cursor.Fix.Value, min, max));
        if (cursor.IsStale || cursor.IsOffMap)
        {
            _line.Color = Ui.Pane;
            _line.StrokeWidth = 6 * d;
            canvas.DrawCircle(cx, cy, 5 * d, _line);
            _line.Color = cursor.IsStale ? Ui.Ink3 : Ui.Now;
            _line.StrokeWidth = 2.5f * d;
            canvas.DrawCircle(cx, cy, 5 * d, _line);
            return;
        }
        _fill.Color = Ui.Now;
        canvas.DrawRect(cx - 2 * d, bottom, cx + 2 * d, bottom + 5 * d, _fill);
        _fill.Color = Ui.Pane;
        canvas.DrawCircle(cx, cy, 7.5f * d, _fill);
        _fill.Color = Ui.Now;
        canvas.DrawCircle(cx, cy, 5 * d, _fill);
    }
}
