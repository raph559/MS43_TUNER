using Android.Content;
using Android.Content.Res;
using Android.Graphics;
using Android.Graphics.Drawables;
using Android.Text;
using Android.Util;
using Android.Views;
using Android.Widget;

namespace MS43Logger.Android;

/// <summary>
/// The two themes of docs/design-system.md on Android, Night and Day: its colour tokens, type roles and control shapes.
/// One layout; the themes differ only in the tokens. Numbers are set in the condensed system face with tabular figures,
/// the stand-in for Bahnschrift (which Android does not have). Orange (<see cref="Now"/>, and <see cref="NowText"/>
/// for words) marks only what follows the engine and the link; no button is ever orange.
/// </summary>
internal static class Ui
{
    public static Color Frame { get; private set; }
    public static Color Pane { get; private set; }
    public static Color Fill { get; private set; }
    /// <summary>Dial and bar tracks: the tone that keeps the orange mark at 3:1 or more on top of it (Fill at Night, Frame by Day).</summary>
    public static Color Track { get; private set; }
    public static Color Hairline { get; private set; }
    public static Color Edge { get; private set; }
    public static Color ButtonFill { get; private set; }
    public static Color ButtonEdge { get; private set; }
    public static Color Ink1 { get; private set; }
    public static Color Ink2 { get; private set; }
    public static Color Ink3 { get; private set; }
    /// <summary>Live marks: arcs, bars, the gear slot, the connected dot.</summary>
    public static Color Now { get; private set; }
    /// <summary>Live words: Day's orange darkened to pass 4.5:1 as text; Night's already passes.</summary>
    public static Color NowText { get; private set; }
    public static Color Warn { get; private set; }
    /// <summary>Green: the link to the car is up. The header's link dot only, so it keeps that one meaning.</summary>
    public static Color Good { get; private set; }
    /// <summary>Amber: worth a look, not a danger. A banner's stripe, and a reading approaching its limit (4.7:1 or more on every surface).</summary>
    public static Color Caution { get; private set; }
    private static Color Pressed { get; set; }
    private static Color PressedOnInk { get; set; }

    public static bool IsDay { get; private set; }

    /// <summary>The ink of a reading against its limits: Warn past one, Caution (amber) approaching one, else <paramref name="inside"/>.</summary>
    public static Color LevelColor(MS43Logger.Mobile.LimitBreach level, Color inside) =>
        MS43Logger.Mobile.LimitBreachExtensions.IsOver(level) ? Warn : MS43Logger.Mobile.LimitBreachExtensions.IsNear(level) ? Caution : inside;

    static Ui() => Apply(day: false);

    /// <summary>Takes the tokens of a theme. Views read them when they are built, so the screen is built again after it.</summary>
    public static void Apply(bool day)
    {
        IsDay = day;
        static Color C(string hex) => Color.ParseColor(hex);
        (Frame, Pane, Fill, Track) = day ? (C("#F2F4F7"), C("#FFFFFF"), C("#E9ECF1"), C("#F2F4F7")) : (C("#101215"), C("#0A0B0D"), C("#1F2328"), C("#1F2328"));
        (Hairline, Edge) = day ? (C("#E1E5EA"), C("#727C8C")) : (C("#23272D"), C("#6E7681"));
        (ButtonFill, ButtonEdge) = day ? (C("#FFFFFF"), C("#CDD3DB")) : (C("#1F2328"), C("#30363D"));
        (Ink1, Ink2, Ink3) = day ? (C("#121826"), C("#3D4656"), C("#5B6576")) : (C("#F3F5F7"), C("#AEB4BD"), C("#858C97"));
        (Now, NowText) = day ? (C("#EA5B0C"), C("#B4470A")) : (C("#FF7A1A"), C("#FF7A1A"));
        (Warn, Caution) = day ? (C("#B42318"), C("#A15C00")) : (C("#FF6259"), C("#E8A33D"));
        Good = day ? C("#1A7F37") : C("#3FB950");
        (Pressed, PressedOnInk) = day ? (C("#1F121826"), C("#40FFFFFF")) : (C("#24F3F5F7"), C("#400A0B0D"));
    }

    /// <summary>The data face: condensed, DIN-like, with tabular figures so changing readings do not shift.</summary>
    public static readonly Typeface Data = Typeface.Create("sans-serif-condensed", TypefaceStyle.Normal)!;
    public static readonly Typeface DataBold = Typeface.Create("sans-serif-condensed", TypefaceStyle.Bold)!;
    public static readonly Typeface UiFace = Typeface.Create("sans-serif", TypefaceStyle.Normal)!;
    public static readonly Typeface UiBold = Typeface.Create("sans-serif-medium", TypefaceStyle.Normal)!;

    /// <summary>
    /// The window's shape, read when a screen is built (a turn builds it again). Narrow: under 600 dp across, a phone
    /// held upright; the pages stack what sits side by side on a wider screen. Wide: 960 dp or more, the head unit's
    /// 1024 × 600 and tablets on their side; in between (a phone on its side) the pages keep the side-by-side layout with
    /// the busiest rows split in two. Short: under 480 dp high, where the header gives up some height.
    /// </summary>
    public static bool Narrow(Context context) => context.Resources!.Configuration!.ScreenWidthDp < 600;

    /// <inheritdoc cref="Narrow"/>
    public static bool Wide(Context context) => context.Resources!.Configuration!.ScreenWidthDp >= 960;

    /// <inheritdoc cref="Narrow"/>
    public static bool Short(Context context) => context.Resources!.Configuration!.ScreenHeightDp < 480;

    /// <summary>The window's width in pixels, for a block sized from it (Live's dials on a narrow screen).</summary>
    public static int WindowWidth(Context context) => Dp(context, context.Resources!.Configuration!.ScreenWidthDp);

    /// <summary>
    /// The screen in a Frame-coloured band that keeps it clear of the status bar, the navigation or gesture bar, a
    /// camera cut-out and the keyboard. Android 15 and later draw every app edge to edge, under those bars; earlier
    /// versions (the head unit's Android 10) place the window between them already, and there it adds nothing.
    /// </summary>
    public static View ClearOfSystemBars(Context context, View screen)
    {
        if (!OperatingSystem.IsAndroidVersionAtLeast(35)) return screen;
        var band = new FrameLayout(context);
        band.SetBackgroundColor(Frame);
        band.AddView(screen, new FrameLayout.LayoutParams(ViewGroup.LayoutParams.MatchParent, ViewGroup.LayoutParams.MatchParent));
        band.SetOnApplyWindowInsetsListener(new BarsListener());
        return band;
    }

    [System.Runtime.Versioning.SupportedOSPlatform("android35.0")]
    private sealed class BarsListener : Java.Lang.Object, View.IOnApplyWindowInsetsListener
    {
        public WindowInsets OnApplyWindowInsets(View view, WindowInsets insets)
        {
            var bars = insets.GetInsets(WindowInsets.Type.SystemBars() | WindowInsets.Type.DisplayCutout());
            var keyboard = insets.GetInsets(WindowInsets.Type.Ime());
            view.SetPadding(bars.Left, bars.Top, bars.Right, Math.Max(bars.Bottom, keyboard.Bottom));
            return WindowInsets.Consumed!;
        }
    }

    public static int Dp(Context context, float dp) =>
        (int)Math.Round(TypedValue.ApplyDimension(ComplexUnitType.Dip, dp, context.Resources!.DisplayMetrics));

    public static TextView Text(Context context, string text, float sp, Color color, bool bold = false)
    {
        var view = new TextView(context) { Text = text };
        view.SetTextSize(ComplexUnitType.Sp, sp);
        view.SetTextColor(color);
        view.Typeface = bold ? UiBold : UiFace;
        view.SetIncludeFontPadding(false);
        return view;
    }

    /// <summary>A number: the data face with tabular figures.</summary>
    public static TextView Number(Context context, string text, float sp, Color color, bool bold = false)
    {
        var view = Text(context, text, sp, color);
        view.Typeface = bold ? DataBold : Data;
        view.FontFeatureSettings = "tnum";
        view.SetSingleLine(true);
        return view;
    }

    public enum ButtonKind { Primary, Secondary, Quiet }

    /// <summary>
    /// Primary: Ink1 fill with a Pane label, one per screen. Secondary: the button surface with its soft edge. Quiet: a
    /// label only. All are 52 dp tall and at least as wide, for a finger in a moving car.
    /// </summary>
    public static Button Button(Context context, string text, Action onClick, ButtonKind kind = ButtonKind.Secondary)
    {
        var button = new Button(context) { Text = text };
        button.SetAllCaps(false);
        button.SetTextSize(ComplexUnitType.Sp, 16);
        button.Typeface = kind == ButtonKind.Primary ? UiBold : UiFace;
        button.StateListAnimator = null;
        button.SetMinHeight(Dp(context, 52));
        button.SetMinimumHeight(Dp(context, 52));
        button.SetMinWidth(Dp(context, 52));
        button.SetMinimumWidth(Dp(context, 52));
        // Narrow, a little less padding beside the label, so a row of buttons fits a phone; the height stays.
        var side = Narrow(context) ? 12 : 18;
        button.SetPadding(Dp(context, side), 0, Dp(context, side), 0);
        Style(context, button, kind);
        button.Click += (_, _) => onClick();
        return button;
    }

    public static void Style(Context context, Button button, ButtonKind kind)
    {
        var (fill, edge, label) = kind switch
        {
            ButtonKind.Primary => (Ink1, (Color?)null, Pane),
            ButtonKind.Secondary => (ButtonFill, ButtonEdge, Ink1),
            _ => (Color.Transparent, null, Ink2),
        };
        // Disabled: the primary keeps a Fill surface, the secondary loses its fill and keeps a hairline; both labels turn Ink3.
        var states = new StateListDrawable();
        states.AddState([global::Android.Resource.Attribute.StateEnabled], Box(context, fill, 8, edge));
        states.AddState([], kind switch
        {
            ButtonKind.Primary => Box(context, Fill, 8),
            ButtonKind.Secondary => Box(context, Color.Transparent, 8, Hairline),
            _ => Box(context, Color.Transparent, 8),
        });
        button.Background = new RippleDrawable(ColorStateList.ValueOf(kind == ButtonKind.Primary ? PressedOnInk : Pressed), states, Box(context, Color.White, 8));
        button.SetTextColor(new ColorStateList(
            [[global::Android.Resource.Attribute.StateEnabled], []],
            [label, Ink3]));
    }

    /// <summary>A quiet icon button, 52 dp square, named for screen readers by <paramref name="description"/>.</summary>
    public static ImageButton IconButton(Context context, Drawable icon, string description, Action onClick)
    {
        var button = new ImageButton(context) { ContentDescription = description };
        button.SetImageDrawable(icon);
        button.Background = Pressable(context, Color.Transparent, 8);
        button.SetMinimumWidth(Dp(context, 52));
        button.SetMinimumHeight(Dp(context, 52));
        button.Click += (_, _) => onClick();
        return button;
    }

    /// <summary>A surface that shows a press (and keyboard focus) as an overlay, as the design system's Pressed state.</summary>
    public static Drawable Pressable(Context context, Color fill, float radiusDp, Color? stroke = null, bool onInk = false)
    {
        var content = Box(context, fill, radiusDp, stroke);
        var mask = Box(context, Color.White, radiusDp);
        return new RippleDrawable(ColorStateList.ValueOf(onInk ? PressedOnInk : Pressed), content, mask);
    }

    public static GradientDrawable Box(Context context, Color fill, float radiusDp, Color? stroke = null)
    {
        var box = new GradientDrawable();
        box.SetColor(fill);
        box.SetCornerRadius(Dp(context, radiusDp));
        if (stroke is { } line) box.SetStroke(Dp(context, 1), line);
        return box;
    }

    /// <summary>A text field: Pane fill, Edge boundary, radius 8, digits in the data face.</summary>
    public static EditText NumberField(Context context, bool signed)
    {
        var input = new EditText(context) { InputType = InputTypes.ClassNumber | InputTypes.NumberFlagDecimal | (signed ? InputTypes.NumberFlagSigned : 0) };
        input.SetTextColor(Ink1);
        input.SetHintTextColor(Ink3);
        input.SetTextSize(ComplexUnitType.Sp, 18);
        input.Typeface = Data;
        input.FontFeatureSettings = "tnum";
        input.Background = Box(context, Pane, 8, Edge);
        input.SetPadding(Dp(context, 12), 0, Dp(context, 12), 0);
        input.SetMinHeight(Dp(context, 52));
        input.SetMinimumHeight(Dp(context, 52));
        input.Gravity = GravityFlags.CenterVertical;
        input.ImeOptions = global::Android.Views.InputMethods.ImeAction.Done;
        input.SetSingleLine(true);
        return input;
    }

    /// <summary>A field made for a phone's tight line: a little less text size and side padding, the height unchanged.</summary>
    public static EditText Compact(Context context, EditText field)
    {
        field.SetTextSize(ComplexUnitType.Sp, 16);
        field.SetPadding(Dp(context, 8), 0, Dp(context, 8), 0);
        return field;
    }

    /// <summary>A text field for a name: Pane fill, Edge boundary, radius 8.</summary>
    public static EditText TextField(Context context, string hint)
    {
        var input = NumberField(context, signed: false);
        input.InputType = InputTypes.ClassText | InputTypes.TextFlagCapSentences;
        input.Typeface = UiFace;
        input.FontFeatureSettings = null;
        input.Hint = hint;
        return input;
    }

    /// <summary>A switch in the system's shape with the theme's inks: the knob moves and changes ink, so the state is never colour alone.</summary>
    public static Switch Toggle(Context context, string label)
    {
        var toggle = new Switch(context) { Text = label };
        toggle.SetTextColor(Ink1);
        toggle.SetTextSize(ComplexUnitType.Sp, 16);
        toggle.Typeface = UiFace;
        toggle.SwitchPadding = Dp(context, 12);
        toggle.SetMinHeight(Dp(context, 52));
        int[][] states = [[global::Android.Resource.Attribute.StateChecked], []];
        toggle.ThumbTintList = new ColorStateList(states, [Ink1, Ink3]);
        toggle.TrackTintList = new ColorStateList(states, [Ink2, Edge]);
        return toggle;
    }

    /// <summary>A 1 px hairline, horizontal or vertical: it separates areas, it never marks a control.</summary>
    public static View Rule(Context context, bool vertical = false)
    {
        var rule = new View(context);
        rule.SetBackgroundColor(Hairline);
        rule.LayoutParameters = vertical
            ? new LinearLayout.LayoutParams(Math.Max(1, Dp(context, 1)), ViewGroup.LayoutParams.MatchParent)
            : new LinearLayout.LayoutParams(ViewGroup.LayoutParams.MatchParent, Math.Max(1, Dp(context, 1)));
        return rule;
    }

    /// <summary>A banner: Fill surface; with <paramref name="warning"/>, the 3 dp Warn stripe that marks a real problem.</summary>
    public static (LinearLayout View, TextView Text) Banner(Context context, bool warning) => Banner(context, warning ? Warn : Edge);

    /// <summary>A banner with the stripe in <paramref name="stripeColor"/>: Warn for a failure, Caution for a doubt, Edge for a note.</summary>
    public static (LinearLayout View, TextView Text) Banner(Context context, Color stripeColor)
    {
        var row = Row(context);
        row.SetBackgroundColor(Fill);
        var stripe = new View(context);
        stripe.SetBackgroundColor(stripeColor);
        row.AddView(stripe, new LinearLayout.LayoutParams(Dp(context, 3), ViewGroup.LayoutParams.MatchParent));
        var text = Text(context, string.Empty, 15, Ink1);
        text.SetPadding(Dp(context, 14), Dp(context, 12), Dp(context, 16), Dp(context, 12));
        row.AddView(text, new LinearLayout.LayoutParams(0, ViewGroup.LayoutParams.WrapContent, 1));
        return (row, text);
    }

    public static LinearLayout Column(Context context) => new(context) { Orientation = global::Android.Widget.Orientation.Vertical };

    public static LinearLayout Row(Context context)
    {
        var row = new LinearLayout(context) { Orientation = global::Android.Widget.Orientation.Horizontal };
        row.SetGravity(GravityFlags.CenterVertical);
        return row;
    }

    public static LinearLayout.LayoutParams Weight(float weight, bool horizontal = true) =>
        horizontal ? new(0, ViewGroup.LayoutParams.MatchParent, weight) : new(ViewGroup.LayoutParams.MatchParent, 0, weight);

    public static LinearLayout.LayoutParams Wrap(Context context, float marginEndDp = 0, float marginTopDp = 0)
    {
        var layout = new LinearLayout.LayoutParams(ViewGroup.LayoutParams.WrapContent, ViewGroup.LayoutParams.WrapContent);
        layout.SetMargins(0, Dp(context, marginTopDp), Dp(context, marginEndDp), 0);
        return layout;
    }

    public static LinearLayout.LayoutParams Sized(Context context, float widthDp, float heightDp, float marginEndDp = 0)
    {
        var layout = new LinearLayout.LayoutParams(
            widthDp < 0 ? ViewGroup.LayoutParams.WrapContent : Dp(context, widthDp),
            heightDp < 0 ? ViewGroup.LayoutParams.WrapContent : Dp(context, heightDp));
        layout.SetMargins(0, 0, Dp(context, marginEndDp), 0);
        return layout;
    }

    public static LinearLayout.LayoutParams Full(Context context, float marginTopDp = 0)
    {
        var layout = new LinearLayout.LayoutParams(ViewGroup.LayoutParams.MatchParent, ViewGroup.LayoutParams.WrapContent);
        layout.SetMargins(0, Dp(context, marginTopDp), 0, 0);
        return layout;
    }
}
