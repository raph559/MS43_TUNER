using System.Globalization;
using Android.Content;
using Android.Graphics;
using Android.Views;
using MS43Logger.Core.Tuning;

namespace MS43Logger.Android;

/// <summary>
/// A live map as a grid for a finger: cells at least 58 × 40 dp, coloured on the design system's cool ramp (low to high
/// by value, the only coloured area of the screen), each number black or white by its cell's fill. A drag pans, the
/// axis headings stay in place; a tap selects a cell, and in range mode the next tap is the opposite corner. A cell
/// that differs from the flashed map carries a corner mark, so an edit shows by shape and not by colour alone. Until
/// the breakpoints have been read from the ECU, the headings are row and column numbers. Rows or columns out of view
/// are counted on the headings ("↓ 5" at the foot of the row headings, "→ 2" at the end of the column headings); a tap
/// on a count scrolls a screenful that way.
/// </summary>
internal sealed class MapGridView : View
{
    private static readonly string[] NightRamp = ["#02423A", "#005C5E", "#077688", "#368EB3", "#68A4D9", "#97BDF4", "#C8D6FF"];
    private static readonly string[] DayRamp = ["#CCF1EA", "#9EDFE0", "#6DC7DB", "#4FAAD3", "#3D89C6", "#3568B2", "#324496"];
    private readonly Paint _fill = new(PaintFlags.AntiAlias);
    private readonly Paint _line = new(PaintFlags.AntiAlias);
    private readonly Paint _text = new(PaintFlags.AntiAlias) { TextAlign = Paint.Align.Center, FontFeatureSettings = "tnum" };
    private readonly global::Android.Graphics.Path _mark = new();
    private readonly Color[] _ramp;
    private readonly float _density;
    private readonly int _slop;
    private TableValues? _values;
    private string[,] _labels = new string[0, 0];
    private Color[,] _colours = new Color[0, 0];
    private bool[,] _edited = new bool[0, 0];
    private string[] _xLabels = [], _yLabels = [];
    private float _cellW, _cellH, _headW, _headH, _scrollX, _scrollY;
    private float _downX, _downY, _startX, _startY;
    private bool _panning, _touching;
    private (int Row, int Col)? _anchor;
    private MS43Logger.Mobile.MapCursorState? _cursor;
    private bool[,]? _visited;
    private KnockCell[,]? _knock;
    private readonly Paint _hintText = new(PaintFlags.AntiAlias) { TextAlign = Paint.Align.Center };
    // The counts drawn last, where a tap scrolls: up, down, left, right; empty when nothing is hidden that way.
    private readonly RectF[] _hints = [new(), new(), new(), new()];
    private global::Android.Animation.ValueAnimator? _glide;

    public MapGridView(Context context) : base(context)
    {
        _density = context.Resources!.DisplayMetrics!.Density;
        _slop = ViewConfiguration.Get(context)!.ScaledTouchSlop;
        _ramp = (Ui.IsDay ? DayRamp : NightRamp).Select(Color.ParseColor).ToArray();
        _line.SetStyle(Paint.Style.Stroke);
        Focusable = true;
        ContentDescription = "Map cells";
    }

    /// <summary>The selected cells; null before a tap.</summary>
    public CellRange? Selection { get; private set; }

    /// <summary>When on, a tap extends the selection from its first cell to the tapped one.</summary>
    public bool RangeMode { get; set; }

    public event EventHandler? SelectionChanged;

    /// <summary>When on, the grid scrolls by itself to keep the engine's position in view, except under a finger.</summary>
    public bool Follow { get; set; }

    /// <summary>
    /// The cells the engine has been on, each marked with a bar along its lower edge; null for none. The array is the
    /// cursor's own and fills as the engine moves: the grid reads it at every draw.
    /// </summary>
    public void ShowVisited(bool[,]? visited)
    {
        if (ReferenceEquals(visited, _visited)) return;
        _visited = visited;
        Invalidate();
    }

    /// <summary>
    /// The drive's knock on each cell, null for none: an amber bar along the lower edge in a Pane casing, thick where knock
    /// started and thin where timing was only still held back, as long as the degrees taken back. A cell driven without any
    /// has the visited bar.
    /// </summary>
    public void ShowKnock(KnockCell[,]? knock)
    {
        if (ReferenceEquals(knock, _knock)) return;
        _knock = knock;
        Invalidate();
    }

    /// <summary>The engine's position to draw, or null for none.</summary>
    public void ShowCursor(MS43Logger.Mobile.MapCursorState? cursor)
    {
        if (cursor is null && _cursor is null) return;
        _cursor = cursor;
        if (cursor is { IsStale: false } && Follow && !_touching && _values is not null && _cellW > 0)
        {
            var (x, y) = Content(cursor.Fix);
            float wide = Width - _headW, high = Height - _headH;
            if (x < _scrollX + _cellW || x > _scrollX + wide - _cellW) _scrollX = x - wide / 2;
            if (y < _scrollY + _cellH || y > _scrollY + high - _cellH) _scrollY = y - high / 2;
            ClampScroll();
        }
        Invalidate();
    }

    /// <summary>A fix in the grid's own coordinates (before the scroll): the centre of cell 0, 0 is half a cell in.</summary>
    private (float X, float Y) Content(CursorFix fix)
    {
        var values = _values!;
        var col = fix.Col is { } c ? (c.Clamped < 0 ? 0 : c.Clamped > 0 ? values.Cols : Math.Clamp(c.Position, 0, values.Cols - 1) + 0.5) : 0.5;
        var row = fix.Row is { } r ? (r.Clamped < 0 ? 0 : r.Clamped > 0 ? values.Rows : Math.Clamp(r.Position, 0, values.Rows - 1) + 0.5) : 0.5;
        return ((float)(col * _cellW), (float)(row * _cellH));
    }

    /// <summary>Shows a map. The selection is kept while the map's shape is the same, else dropped.</summary>
    public void Show(TableValues? values, long[,]? flashRaw, bool axesRead)
    {
        var sameShape = _values is not null && values is not null && _values.Rows == values.Rows && _values.Cols == values.Cols
            && ReferenceEquals(_values.Table, values.Table);
        _values = values;
        if (values is null)
        {
            Selection = null;
            _anchor = null;
            Invalidate();
            return;
        }

        if (!sameShape)
        {
            Selection = null;
            _anchor = null;
            (_scrollX, _scrollY) = (0, 0);
        }

        var z = values.Table.Z;
        var range = MapColourRange.Compute(values);
        _labels = new string[values.Rows, values.Cols];
        _colours = new Color[values.Rows, values.Cols];
        _edited = new bool[values.Rows, values.Cols];
        for (var r = 0; r < values.Rows; r++)
        {
            for (var c = 0; c < values.Cols; c++)
            {
                _labels[r, c] = ValueCodec.Format(values.Physical[r, c], values.Raw[r, c], z.DecimalPlaces, z.OutputType, z.Data.ElementBits).Replace('−', '-');
                var share = range.IsConstant ? 0.5 : (values.Physical[r, c] - range.Min) / (range.Max - range.Min);
                _colours[r, c] = Ramp(double.IsFinite(share) ? share : 0.5);
                _edited[r, c] = flashRaw is not null && flashRaw[r, c] != values.Raw[r, c];
            }
        }
        _xLabels = axesRead ? values.X.Labels.Select(Clean).ToArray() : Enumerable.Range(1, values.Cols).Select(i => i.ToString(CultureInfo.InvariantCulture)).ToArray();
        _yLabels = axesRead ? values.Y.Labels.Select(Clean).ToArray() : Enumerable.Range(1, values.Rows).Select(i => i.ToString(CultureInfo.InvariantCulture)).ToArray();
        Layout();
        Invalidate();
    }

    /// <summary>No cell selected; the next tap starts a new selection.</summary>
    public void ClearSelection()
    {
        if (Selection is null && _anchor is null) return;
        Selection = null;
        _anchor = null;
        SelectionChanged?.Invoke(this, EventArgs.Empty);
        Invalidate();
    }

    public void SelectAll()
    {
        if (_values is null) return;
        Selection = new CellRange(0, 0, _values.Rows - 1, _values.Cols - 1);
        _anchor = (0, 0);
        SelectionChanged?.Invoke(this, EventArgs.Empty);
        Invalidate();
    }

    private static string Clean(string label) => label.Replace('−', '-');

    private Color Ramp(double share)
    {
        var at = Math.Clamp(share, 0, 1) * (_ramp.Length - 1);
        var low = (int)Math.Floor(at);
        var high = Math.Min(low + 1, _ramp.Length - 1);
        var f = (float)(at - low);
        Color a = _ramp[low], b = _ramp[high];
        return Color.Rgb((int)(a.R + (b.R - a.R) * f), (int)(a.G + (b.G - a.G) * f), (int)(a.B + (b.B - a.B) * f));
    }

    /// <summary>Black on a light cell, white on a dark one: the number keeps 4.5:1 on every stop of the ramp.</summary>
    private static Color InkOn(Color fill)
    {
        static double Channel(int value) { var v = value / 255.0; return v <= 0.03928 ? v / 12.92 : Math.Pow((v + 0.055) / 1.055, 2.4); }
        var luminance = 0.2126 * Channel(fill.R) + 0.7152 * Channel(fill.G) + 0.0722 * Channel(fill.B);
        return luminance > 0.179 ? Color.Black : Color.White;
    }

    private void Layout()
    {
        if (_values is null || Width == 0) return;
        _headW = 64 * _density;
        _headH = 32 * _density;
        // Cells grow to fill a small map's space, up to a size that still reads as a grid.
        _cellW = Math.Clamp((Width - _headW) / _values.Cols, 58 * _density, 120 * _density);
        _cellH = Math.Clamp((Height - _headH) / _values.Rows, 40 * _density, 64 * _density);
        ClampScroll();
    }

    private void ClampScroll()
    {
        if (_values is null) return;
        _scrollX = Math.Clamp(_scrollX, 0, Math.Max(0, _values.Cols * _cellW - (Width - _headW)));
        _scrollY = Math.Clamp(_scrollY, 0, Math.Max(0, _values.Rows * _cellH - (Height - _headH)));
    }

    protected override void OnSizeChanged(int w, int h, int oldw, int oldh)
    {
        base.OnSizeChanged(w, h, oldw, oldh);
        Layout();
    }

    public override bool OnTouchEvent(MotionEvent? e)
    {
        if (e is null || _values is null) return false;
        switch (e.ActionMasked)
        {
            case MotionEventActions.Cancel:
                _touching = false;
                return true;
            case MotionEventActions.Down:
                _glide?.Cancel();
                _touching = true;
                (_downX, _downY, _startX, _startY, _panning) = (e.GetX(), e.GetY(), _scrollX, _scrollY, false);
                Parent?.RequestDisallowInterceptTouchEvent(true);
                return true;
            case MotionEventActions.Move:
                if (!_panning && Math.Abs(e.GetX() - _downX) < _slop && Math.Abs(e.GetY() - _downY) < _slop) return true;
                _panning = true;
                _scrollX = _startX - (e.GetX() - _downX);
                _scrollY = _startY - (e.GetY() - _downY);
                ClampScroll();
                Invalidate();
                return true;
            case MotionEventActions.Up:
                _touching = false;
                if (!_panning && HintAt(e.GetX(), e.GetY()) is { } hint)
                {
                    Glide(hint);
                    return true;
                }
                if (!_panning && CellAt(e.GetX(), e.GetY()) is var (row, col))
                {
                    if (RangeMode && _anchor is var (r0, c0)) Selection = new CellRange(Math.Min(r0, row), Math.Min(c0, col), Math.Max(r0, row), Math.Max(c0, col));
                    else
                    {
                        _anchor = (row, col);
                        Selection = new CellRange(row, col, row, col);
                    }
                    SelectionChanged?.Invoke(this, EventArgs.Empty);
                    Invalidate();
                }
                return true;
        }
        return base.OnTouchEvent(e);
    }

    /// <summary>The count under a tap, slightly enlarged for a finger: 0 up, 1 down, 2 left, 3 right.</summary>
    private int? HintAt(float x, float y)
    {
        var reach = 8 * _density;
        for (var i = 0; i < _hints.Length; i++)
        {
            var r = _hints[i];
            if (!r.IsEmpty && x >= r.Left - reach && x <= r.Right + reach && y >= r.Top - reach && y <= r.Bottom + reach) return i;
        }
        return null;
    }

    /// <summary>Scrolls a screenful, less one row or column so the edge cells stay in sight, easing to a stop.</summary>
    private void Glide(int hint)
    {
        if (_values is null) return;
        float wide = Width - _headW, high = Height - _headH;
        float fromX = _scrollX, fromY = _scrollY, toX = _scrollX, toY = _scrollY;
        switch (hint)
        {
            case 0: toY -= Math.Max(_cellH, high - _cellH); break;
            case 1: toY += Math.Max(_cellH, high - _cellH); break;
            case 2: toX -= Math.Max(_cellW, wide - _cellW); break;
            default: toX += Math.Max(_cellW, wide - _cellW); break;
        }
        toX = Math.Clamp(toX, 0, Math.Max(0, _values.Cols * _cellW - wide));
        toY = Math.Clamp(toY, 0, Math.Max(0, _values.Rows * _cellH - high));
        _glide?.Cancel();
        var glide = global::Android.Animation.ValueAnimator.OfFloat(0f, 1f)!;
        glide.SetDuration(240);
        glide.SetInterpolator(new global::Android.Views.Animations.DecelerateInterpolator(1.5f));
        glide.Update += (_, e) =>
        {
            var f = (float)e.Animation.AnimatedValue!;
            _scrollX = fromX + (toX - fromX) * f;
            _scrollY = fromY + (toY - fromY) * f;
            ClampScroll();
            Invalidate();
        };
        _glide = glide;
        glide.Start();
    }

    private (int Row, int Col)? CellAt(float x, float y)
    {
        if (_values is null || x < _headW || y < _headH) return null;
        var col = (int)((x - _headW + _scrollX) / _cellW);
        var row = (int)((y - _headH + _scrollY) / _cellH);
        return row >= 0 && row < _values.Rows && col >= 0 && col < _values.Cols ? (row, col) : null;
    }

    protected override void OnDraw(Canvas canvas)
    {
        base.OnDraw(canvas);
        if (_values is not { } values || _cellW <= 0) return;
        var d = _density;
        var gutter = Math.Max(1, d);

        // Cells, under the headings.
        canvas.Save();
        canvas.ClipRect(_headW, _headH, Width, Height);
        _text.SetTypeface(Ui.Data);
        _text.TextSize = 15 * d;
        var firstCol = Math.Max(0, (int)(_scrollX / _cellW));
        var lastCol = Math.Min(values.Cols - 1, (int)((_scrollX + Width - _headW) / _cellW));
        var firstRow = Math.Max(0, (int)(_scrollY / _cellH));
        var lastRow = Math.Min(values.Rows - 1, (int)((_scrollY + Height - _headH) / _cellH));
        var baseline = -(_text.Ascent() + _text.Descent()) / 2;
        for (var r = firstRow; r <= lastRow; r++)
        {
            for (var c = firstCol; c <= lastCol; c++)
            {
                var left = _headW + c * _cellW - _scrollX;
                var top = _headH + r * _cellH - _scrollY;
                _fill.Color = _colours[r, c];
                canvas.DrawRoundRect(left + gutter, top + gutter, left + _cellW - gutter, top + _cellH - gutter, 4 * d, 4 * d, _fill);
                var ink = InkOn(_colours[r, c]);
                _text.Color = ink;
                canvas.DrawText(_labels[r, c], left + _cellW / 2, top + _cellH / 2 + baseline, _text);
                var knock = _knock is { } marks && r < marks.GetLength(0) && c < marks.GetLength(1) ? marks[r, c] : default;
                if (knock.Retard > 0)
                {
                    DrawKnock(canvas, knock, left + gutter + 8 * d, left + _cellW - gutter - 8 * d, top + _cellH - gutter - 2.5f * d);
                }
                else if (knock.Samples > 0 || _visited is { } visited && r < visited.GetLength(0) && c < visited.GetLength(1) && visited[r, c])
                {
                    // The engine has been on this cell: a bar along its lower edge, in the number's ink.
                    _fill.Color = ink;
                    canvas.DrawRect(left + gutter + 8 * d, top + _cellH - gutter - 5 * d, left + _cellW - gutter - 8 * d, top + _cellH - gutter - 2.5f * d, _fill);
                }
                if (_edited[r, c])
                {
                    // Edited against the flashed map: a corner mark in the number's ink.
                    _mark.Reset();
                    _mark.MoveTo(left + _cellW - gutter - 12 * d, top + gutter);
                    _mark.LineTo(left + _cellW - gutter, top + gutter);
                    _mark.LineTo(left + _cellW - gutter, top + gutter + 12 * d);
                    _mark.Close();
                    _fill.Color = ink;
                    canvas.DrawPath(_mark, _fill);
                }
            }
        }

        if (Selection is { } selection)
        {
            // The state line: Ink1, with a Pane casing so it holds on every cell colour.
            var left = _headW + selection.Col0 * _cellW - _scrollX;
            var top = _headH + selection.Row0 * _cellH - _scrollY;
            var right = _headW + (selection.Col1 + 1) * _cellW - _scrollX;
            var bottom = _headH + (selection.Row1 + 1) * _cellH - _scrollY;
            _line.Color = Ui.Pane;
            _line.StrokeWidth = 5 * d;
            canvas.DrawRoundRect(left, top, right, bottom, 5 * d, 5 * d, _line);
            _line.Color = Ui.Ink1;
            _line.StrokeWidth = 2.5f * d;
            canvas.DrawRoundRect(left, top, right, bottom, 5 * d, 5 * d, _line);
        }
        if (_cursor is { } cursor) DrawCursor(canvas, cursor);
        canvas.Restore();

        // Headings stay in place; those of the selection are Ink1 and bolder.
        _fill.Color = Ui.Pane;
        canvas.DrawRect(0, 0, Width, _headH, _fill);
        canvas.DrawRect(0, 0, _headW, Height, _fill);
        _text.TextSize = 13 * d;
        baseline = -(_text.Ascent() + _text.Descent()) / 2;
        canvas.Save();
        canvas.ClipRect(_headW, 0, Width, _headH);
        for (var c = firstCol; c <= lastCol; c++)
        {
            var on = Selection is { } s && c >= s.Col0 && c <= s.Col1;
            _text.Color = on ? Ui.Ink1 : Ui.Ink2;
            _text.SetTypeface(on ? Ui.DataBold : Ui.Data);
            canvas.DrawText(c < _xLabels.Length ? _xLabels[c] : string.Empty, _headW + (c + 0.5f) * _cellW - _scrollX, _headH / 2 + baseline, _text);
        }
        canvas.Restore();
        canvas.Save();
        canvas.ClipRect(0, _headH, _headW, Height);
        for (var r = firstRow; r <= lastRow; r++)
        {
            var on = Selection is { } s && r >= s.Row0 && r <= s.Row1;
            _text.Color = on ? Ui.Ink1 : Ui.Ink2;
            _text.SetTypeface(on ? Ui.DataBold : Ui.Data);
            canvas.DrawText(r < _yLabels.Length ? _yLabels[r] : string.Empty, _headW / 2, _headH + (r + 0.5f) * _cellH - _scrollY + baseline, _text);
        }
        canvas.Restore();
        _line.Color = Ui.Hairline;
        _line.StrokeWidth = Math.Max(1, d);
        canvas.DrawLine(_headW, _headH, Width, _headH, _line);
        canvas.DrawLine(_headW, _headH, _headW, Height, _line);

        // The position again on the fixed headings: a Now bar at its column and at its row, while they are in view.
        if (_cursor is { IsStale: false } live)
        {
            var (cx, cy) = Content(live.Fix);
            float x = _headW + cx - _scrollX, y = _headH + cy - _scrollY;
            _fill.Color = Ui.Now;
            if (values.Cols > 1 && x >= _headW && x <= Width) canvas.DrawRect(x - 2 * d, _headH - 5 * d, x + 2 * d, _headH + d, _fill);
            if (values.Rows > 1 && y >= _headH && y <= Height) canvas.DrawRect(_headW - 5 * d, y - 2 * d, _headW + d, y + 2 * d, _fill);
        }

        DrawHints(canvas, values);
    }

    /// <summary>The retard whose bar is as long as the cell, as on the desktop: a knock takes back about 3°, a hard one 9°.</summary>
    private const float KnockFull = 9;

    private void DrawKnock(Canvas canvas, KnockCell knock, float left, float right, float bottom)
    {
        var d = _density;
        var high = (knock.Starts > 0 ? 5 : 2.5f) * d;
        var wide = Math.Max(8 * d, (right - left) * Math.Min(1, (float)knock.Retard / KnockFull));
        _fill.Color = Ui.Pane;
        canvas.DrawRect(left - 1.5f * d, bottom - high - 1.5f * d, left + wide + 1.5f * d, bottom + 1.5f * d, _fill);
        _fill.Color = Ui.Caution;
        canvas.DrawRect(left, bottom - high, left + wide, bottom, _fill);
    }

    /// <summary>
    /// How many rows and columns are out of view, on the headings beside the cells: a row is out of view when less than
    /// half of it shows. Each count is a Fill pill with Ink1 figures, on the side it would scroll to.
    /// </summary>
    private void DrawHints(Canvas canvas, TableValues values)
    {
        var d = _density;
        float wide = Width - _headW, high = Height - _headH;
        var above = (int)Math.Ceiling(_scrollY / _cellH - 0.5);
        var below = values.Rows - 1 - (int)Math.Floor((_scrollY + high) / _cellH - 0.5);
        var left = (int)Math.Ceiling(_scrollX / _cellW - 0.5);
        var right = values.Cols - 1 - (int)Math.Floor((_scrollX + wide) / _cellW - 0.5);
        float pillH = 26 * d, inset = 4 * d;
        _hints[0].Set(inset, _headH + inset, _headW - inset, _headH + inset + pillH);
        _hints[1].Set(inset, Height - inset - pillH, _headW - inset, Height - inset);
        _hints[2].Set(_headW + inset, (_headH - pillH) / 2, _headW + inset + 60 * d, (_headH + pillH) / 2);
        _hints[3].Set(Width - inset - 60 * d, (_headH - pillH) / 2, Width - inset, (_headH + pillH) / 2);
        int[] counts = [above, below, left, right];
        string[] arrows = ["\u2191", "\u2193", "\u2190", "\u2192"];
        _hintText.SetTypeface(Ui.DataBold);
        _hintText.TextSize = 14 * d;
        _hintText.Color = Ui.Ink1;
        var baseline = -(_hintText.Ascent() + _hintText.Descent()) / 2;
        for (var i = 0; i < counts.Length; i++)
        {
            if (counts[i] <= 0)
            {
                _hints[i].SetEmpty();
                continue;
            }
            var r = _hints[i];
            _fill.Color = Ui.Fill;
            canvas.DrawRoundRect(r, 6 * d, 6 * d, _fill);
            _line.Color = Ui.Edge;
            _line.StrokeWidth = Math.Max(1, d);
            canvas.DrawRoundRect(r, 6 * d, 6 * d, _line);
            canvas.DrawText($"{arrows[i]} {counts[i].ToString(CultureInfo.InvariantCulture)}", r.CenterX(), r.CenterY() + baseline, _hintText);
        }
    }

    /// <summary>
    /// The engine's position, as on the PC: a Now dot with a Pane halo and a trail thinning with age; a Now ring held
    /// at the grid's edge when the engine is off the map; an Ink3 ring for an old position (the samples stopped, or the
    /// ECU is not reading this map now). Orange stays on what the engine is doing. When the position is outside the
    /// part of the grid in view, a Now arrowhead at that edge points to it.
    /// </summary>
    private void DrawCursor(Canvas canvas, MS43Logger.Mobile.MapCursorState cursor)
    {
        var d = _density;
        var (cx, cy) = Content(cursor.Fix);
        float x = _headW + cx - _scrollX, y = _headH + cy - _scrollY;

        void Ring(Color colour)
        {
            _line.Color = Ui.Pane;
            _line.StrokeWidth = 6 * d;
            canvas.DrawCircle(x, y, 5 * d, _line);
            _line.Color = colour;
            _line.StrokeWidth = 2.5f * d;
            canvas.DrawCircle(x, y, 5 * d, _line);
        }

        if (cursor.IsStale)
        {
            Ring(Ui.Ink3);
            return;
        }

        var trail = cursor.Trail;
        _line.StrokeCap = Paint.Cap.Round;
        for (var i = 1; i < trail.Count; i++)
        {
            // Age shows as width, so every segment keeps its contrast; each has a Pane casing.
            var width = (1.5f + 1.5f * i / (trail.Count - 1)) * d;
            float x0 = _headW + (float)((trail[i - 1].Col + 0.5) * _cellW) - _scrollX, y0 = _headH + (float)((trail[i - 1].Row + 0.5) * _cellH) - _scrollY;
            float x1 = _headW + (float)((trail[i].Col + 0.5) * _cellW) - _scrollX, y1 = _headH + (float)((trail[i].Row + 0.5) * _cellH) - _scrollY;
            _line.Color = Ui.Pane;
            _line.StrokeWidth = width + 3 * d;
            canvas.DrawLine(x0, y0, x1, y1, _line);
            _line.Color = Ui.Now;
            _line.StrokeWidth = width;
            canvas.DrawLine(x0, y0, x1, y1, _line);
        }
        _line.StrokeCap = Paint.Cap.Butt;

        if (cursor.IsOffMap)
        {
            Ring(Ui.Now);
        }
        else
        {
            _fill.Color = Ui.Pane;
            canvas.DrawCircle(x, y, 7.5f * d, _fill);
            _fill.Color = Ui.Now;
            canvas.DrawCircle(x, y, 5 * d, _fill);
        }

        // Out of view: an arrowhead on the nearest edge of what is shown, when there is room for one.
        if (MS43Logger.Mobile.EdgePointer.At(x, y, _headW, _headH, Width, Height, 12 * d) is not var (ex, ey)) return;
        var angle = Math.Atan2(y - ey, x - ex);
        float ux = (float)Math.Cos(angle), uy = (float)Math.Sin(angle);
        _mark.Reset();
        _mark.MoveTo(ex + ux * 9 * d, ey + uy * 9 * d);
        _mark.LineTo(ex - ux * 5 * d - uy * 8 * d, ey - uy * 5 * d + ux * 8 * d);
        _mark.LineTo(ex - ux * 5 * d + uy * 8 * d, ey - uy * 5 * d - ux * 8 * d);
        _mark.Close();
        _line.Color = Ui.Pane;
        _line.StrokeWidth = 3 * d;
        _line.StrokeJoin = Paint.Join.Round;
        canvas.DrawPath(_mark, _line);
        _fill.Color = Ui.Now;
        canvas.DrawPath(_mark, _fill);
    }
}
