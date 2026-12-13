using Android.Content;
using Android.Graphics;
using Android.Graphics.Drawables;
using Android.Widget;

namespace MS43Logger.Android;

/// <summary>The settings gear in the design system's icon style: a 1.5 px stroke with butt caps, a ring with eight teeth and a hub.</summary>
internal sealed class GearDrawable(int size) : Drawable
{
    private readonly Paint _paint = new(PaintFlags.AntiAlias) { StrokeCap = Paint.Cap.Butt };

    /// <summary>Ink2 at rest, Ink1 while the settings are open.</summary>
    public Color Ink
    {
        get => _paint.Color;
        set { _paint.Color = value; InvalidateSelf(); }
    }

    public override int IntrinsicWidth => size;
    public override int IntrinsicHeight => size;
    public override int Opacity => (int)Format.Translucent;

    public override void Draw(Canvas canvas)
    {
        _paint.SetStyle(Paint.Style.Stroke);
        _paint.StrokeWidth = Math.Max(1.5f, size / 12f);
        float cx = Bounds.ExactCenterX(), cy = Bounds.ExactCenterY();
        canvas.DrawCircle(cx, cy, size * 0.30f, _paint);
        canvas.DrawCircle(cx, cy, size * 0.11f, _paint);
        _paint.StrokeWidth = Math.Max(2.5f, size / 7f);
        for (var tooth = 0; tooth < 8; tooth++)
        {
            var angle = tooth * MathF.PI / 4;
            canvas.DrawLine(cx + size * 0.33f * MathF.Cos(angle), cy + size * 0.33f * MathF.Sin(angle),
                cx + size * 0.46f * MathF.Cos(angle), cy + size * 0.46f * MathF.Sin(angle), _paint);
        }
    }

    public override void SetAlpha(int alpha) => _paint.Alpha = alpha;
    public override void SetColorFilter(ColorFilter? colorFilter) => _paint.SetColorFilter(colorFilter);
}