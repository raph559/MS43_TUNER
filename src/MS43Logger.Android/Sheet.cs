using Android.App;
using Android.Content;
using Android.Graphics;
using Android.Graphics.Drawables;
using Android.Views;
using Android.Views.Animations;
using Android.Widget;

namespace MS43Logger.Android;

/// <summary>One action of a <see cref="Sheet"/>: its label, what it does, a value on the right, and how it reads.</summary>
/// <param name="Detail">A value shown on the right in Ink2 ("−30 to 50 °CRK", "Small").</param>
/// <param name="Danger">Takes something away: the label is Warn.</param>
/// <param name="Current">The choice in force now: an Ink1 outline and a check, so it is not colour alone.</param>
internal sealed record SheetAction(string Label, Action Run, string? Detail = null, bool Danger = false, bool Current = false);

/// <summary>
/// The app's own menu: a card in the theme's surfaces with each action a full-width button (the button surface, its
/// edge, 56 dp tall), drawn the same on any head unit, whatever its system dialogs look like. It fades and grows in
/// over 160 ms; a tap outside or Cancel closes it.
/// </summary>
internal static class Sheet
{
    public static void Show(Activity activity, string title, IReadOnlyList<SheetAction> actions, string? note = null)
    {
        var c = activity;
        var dialog = new Dialog(activity);
        dialog.RequestWindowFeature((int)WindowFeatures.NoTitle);

        var card = Ui.Column(c);
        card.Background = Ui.Box(c, Ui.Pane, 14, Ui.ButtonEdge);
        card.SetPadding(Ui.Dp(c, 20), Ui.Dp(c, 18), Ui.Dp(c, 20), Ui.Dp(c, 10));
        card.AddView(Ui.Text(c, title, 20, Ui.Ink1, bold: true), Ui.Full(c));
        if (note is { Length: > 0 })
        {
            var text = Ui.Text(c, note, 14, Ui.Ink2);
            text.SetLineSpacing(Ui.Dp(c, 3), 1);
            card.AddView(text, Ui.Full(c, 6));
        }

        var rows = Ui.Column(c);
        foreach (var action in actions)
        {
            var row = Ui.Row(c);
            row.Clickable = true;
            row.Focusable = true;
            row.ContentDescription = action.Detail is null ? action.Label : $"{action.Label}, {action.Detail}";
            row.Background = Ui.Pressable(c, Ui.ButtonFill, 10, action.Current ? Ui.Ink1 : Ui.ButtonEdge);
            row.SetPadding(Ui.Dp(c, 16), Ui.Dp(c, 8), Ui.Dp(c, 14), Ui.Dp(c, 8));
            row.SetMinimumHeight(Ui.Dp(c, 56));
            // Two lines before an ellipsis: on a phone with large text, "Switch everything sent on" and "… off"
            // must not end the same way.
            var label = Ui.Text(c, (action.Current ? "✓  " : string.Empty) + action.Label, 17, action.Danger ? Ui.Warn : Ui.Ink1, bold: action.Current);
            label.SetMaxLines(2);
            label.Ellipsize = global::Android.Text.TextUtils.TruncateAt.End;
            row.AddView(label, new LinearLayout.LayoutParams(0, ViewGroup.LayoutParams.WrapContent, 1) { MarginEnd = Ui.Dp(c, 12) });
            if (action.Detail is { } detail)
            {
                var value = Ui.Number(c, detail, 15, Ui.Ink2);
                row.AddView(value, Ui.Wrap(c, 10));
            }
            row.AddView(new Chevron(c), Ui.Sized(c, 10, 16));
            row.Click += (_, _) =>
            {
                dialog.Dismiss();
                action.Run();
            };
            rows.AddView(row, new LinearLayout.LayoutParams(ViewGroup.LayoutParams.MatchParent, ViewGroup.LayoutParams.WrapContent) { TopMargin = Ui.Dp(c, 8) });
        }

        // Many actions scroll inside the card, which never grows past most of the screen.
        var scroll = new ScrollView(c) { VerticalScrollBarEnabled = true };
        scroll.AddView(rows);
        var screen = c.Resources!.DisplayMetrics!.HeightPixels;
        var wanted = actions.Count * Ui.Dp(c, Ui.Narrow(c) ? 84 : 64) + Ui.Dp(c, 8);
        card.AddView(scroll, new LinearLayout.LayoutParams(ViewGroup.LayoutParams.MatchParent, Math.Min(wanted, (int)(screen * 0.62))) { TopMargin = Ui.Dp(c, 6) });

        var cancel = Ui.Button(c, "Cancel", dialog.Dismiss, Ui.ButtonKind.Quiet);
        var bottom = Ui.Row(c);
        bottom.AddView(new View(c), new LinearLayout.LayoutParams(0, 1, 1));
        bottom.AddView(cancel, Ui.Wrap(c));
        card.AddView(bottom, Ui.Full(c, 6));

        dialog.SetContentView(card);
        dialog.SetCanceledOnTouchOutside(true);
        var window = dialog.Window!;
        window.SetBackgroundDrawable(new ColorDrawable(Color.Transparent));
        window.SetLayout(Math.Min(Ui.Dp(c, 560), c.Resources.DisplayMetrics.WidthPixels - Ui.Dp(c, 32)), ViewGroup.LayoutParams.WrapContent);
        window.SetDimAmount(0.6f);
        card.Alpha = 0;
        card.ScaleX = card.ScaleY = 0.96f;
        dialog.Show();
        card.Animate()!.Alpha(1).ScaleX(1).ScaleY(1).SetDuration(160).SetInterpolator(new DecelerateInterpolator())!.Start();
    }

    /// <summary>A small chevron pointing right, Ink3: the row opens something.</summary>
    private sealed class Chevron(Context context) : View(context)
    {
        private readonly Paint _paint = new(PaintFlags.AntiAlias) { Color = Ui.Ink3, StrokeWidth = Ui.Dp(context, 2), StrokeCap = Paint.Cap.Round };

        protected override void OnDraw(Canvas canvas)
        {
            _paint.SetStyle(Paint.Style.Stroke);
            float w = Width, h = Height;
            canvas.DrawLine(w * 0.25f, h * 0.2f, w * 0.75f, h * 0.5f, _paint);
            canvas.DrawLine(w * 0.75f, h * 0.5f, w * 0.25f, h * 0.8f, _paint);
        }
    }
}
