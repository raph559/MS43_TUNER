using Android.App;
using Android.Content;
using Android.Graphics;
using Android.Graphics.Drawables;
using Android.Views;
using Android.Widget;

namespace MS43Logger.Android;

/// <summary>
/// A picker in the button look: the chosen label and a chevron. A tap opens the choices as a list of full-width rows,
/// easier to hit in a car than a drop-down.
/// </summary>
internal sealed class Picker
{
    private readonly Activity _activity;
    private readonly string _title;
    private IReadOnlyList<string> _choices = [];
    private int _index = -1;

    /// <param name="open">When given, a tap calls it in place of the list of choices: a picker with its own chooser.</param>
    public Picker(Activity activity, string title, Action<int> chosen, Action? open = null)
    {
        _activity = activity;
        _title = title;
        Button = Ui.Button(activity, string.Empty, () =>
        {
            if (open is not null)
            {
                open();
                return;
            }
            if (_choices.Count == 0) return;
            Sheet.Show(_activity, _title, _choices.Select((choice, i) => new SheetAction(choice, () => { if (i != _index) chosen(i); }, Current: i == _index)).ToArray());
        });
        Button.Gravity = GravityFlags.CenterVertical | GravityFlags.Start;
        Button.SetSingleLine(true);
        Button.Ellipsize = global::Android.Text.TextUtils.TruncateAt.End;
        var chevron = new Chevron(Ui.Dp(activity, 12));
        Button.SetCompoundDrawablesRelativeWithIntrinsicBounds(null, null, chevron, null);
        Button.CompoundDrawablePadding = Ui.Dp(activity, 10);
    }

    public Button Button { get; }

    /// <summary>
    /// The choices and the chosen one; <paramref name="other"/> is shown when the value has no named choice, and
    /// <paramref name="shown"/>, when given, is the button's label in place of the chosen row's text.
    /// </summary>
    public void Show(IReadOnlyList<string> choices, int index, string? other = null, string? shown = null)
    {
        _choices = choices;
        _index = index;
        var label = shown ?? (index >= 0 && index < choices.Count ? choices[index] : other ?? string.Empty);
        if (Button.Text != label) Button.Text = label;
    }

    /// <summary>A chevron pointing down, 1.5 px stroke, butt caps, Ink2.</summary>
    private sealed class Chevron(int size) : Drawable
    {
        private readonly Paint _paint = new(PaintFlags.AntiAlias) { Color = Ui.Ink2, StrokeWidth = Math.Max(1.5f, size / 8f), StrokeCap = Paint.Cap.Butt };

        public override int IntrinsicWidth => size;
        public override int IntrinsicHeight => size;
        public override int Opacity => (int)Format.Translucent;

        public override void Draw(Canvas canvas)
        {
            _paint.SetStyle(Paint.Style.Stroke);
            var b = Bounds;
            float cx = b.ExactCenterX(), cy = b.ExactCenterY(), half = size * 0.36f, rise = size * 0.2f;
            canvas.DrawLine(cx - half, cy - rise, cx, cy + rise, _paint);
            canvas.DrawLine(cx, cy + rise, cx + half, cy - rise, _paint);
        }

        public override void SetAlpha(int alpha) => _paint.Alpha = alpha;
        public override void SetColorFilter(ColorFilter? colorFilter) => _paint.SetColorFilter(colorFilter);
    }
}
