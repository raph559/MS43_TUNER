using Android.Content;
using Android.Views;
using Android.Widget;

namespace MS43Logger.Android;

/// <summary>
/// A row of a left rail (Fun's features, Performance's tests): its title and, on the right, its state. Selected is a
/// Fill row with an Ink1 bar on its left edge and a bolder label; a live state reads in Now.
/// </summary>
internal sealed class RailRow
{
    private readonly Context _context;
    private readonly View _bar;
    private readonly TextView _title, _state;
    private int _shown = -1;

    public RailRow(Context context, string title, Action onClick)
    {
        _context = context;
        var row = Ui.Row(context);
        row.Clickable = true;
        row.Focusable = true;
        row.Click += (_, _) => onClick();
        _bar = new View(context);
        row.AddView(_bar, new LinearLayout.LayoutParams(Ui.Dp(context, 3), ViewGroup.LayoutParams.MatchParent));
        _title = Ui.Text(context, title, 16, Ui.Ink1);
        _title.SetPadding(Ui.Dp(context, 17), 0, 0, 0);
        _title.SetSingleLine(true);
        row.AddView(_title, new LinearLayout.LayoutParams(0, ViewGroup.LayoutParams.WrapContent, 1));
        _state = Ui.Text(context, string.Empty, 13, Ui.Ink2);
        _state.SetPadding(Ui.Dp(context, 8), 0, Ui.Dp(context, 16), 0);
        row.AddView(_state, Ui.Wrap(context));
        View = row;
    }

    public LinearLayout View { get; }

    public void Show(string state, bool selected, bool available, bool live)
    {
        if (_state.Text != state) _state.Text = state;
        var key = (selected ? 1 : 0) | (available ? 2 : 0) | (live ? 4 : 0);
        if (key == _shown) return;
        _shown = key;
        View.Background = Ui.Pressable(_context, selected ? Ui.Fill : global::Android.Graphics.Color.Transparent, 0);
        _bar.SetBackgroundColor(selected ? Ui.Ink1 : global::Android.Graphics.Color.Transparent);
        _title.Typeface = selected ? Ui.UiBold : Ui.UiFace;
        _title.SetTextColor(available ? Ui.Ink1 : Ui.Ink2);
        _state.SetTextColor(live ? Ui.NowText : Ui.Ink2);
    }
}
