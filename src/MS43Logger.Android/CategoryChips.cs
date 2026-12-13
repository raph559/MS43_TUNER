using Android.Content;
using Android.Views;
using Android.Widget;

namespace MS43Logger.Android;

/// <summary>
/// A row of categories to browse by, scrolling sideways: "All" first, then each category with how many it holds. The
/// chosen one is filled in Ink1 with Pane text and bold, the others are the button surface with its edge, so the
/// choice never rests on colour alone. 48 dp tall, for a finger.
/// </summary>
internal sealed class CategoryChips
{
    private readonly Context _context;
    private readonly List<(string? Name, TextView Chip)> _chips = new();
    private readonly Action<string?> _changed;

    public CategoryChips(Context context, IEnumerable<(string Name, int Count)> categories, Action<string?> changed)
    {
        _context = context;
        _changed = changed;
        var row = Ui.Row(context);
        Add(row, null, "All");
        foreach (var (name, count) in categories) Add(row, name, $"{name}  {count}");
        var scroll = new HorizontalScrollView(context) { HorizontalScrollBarEnabled = false, FillViewport = false };
        scroll.AddView(row);
        View = scroll;
        Paint();
    }

    public View View { get; }

    /// <summary>The category shown; null for all of them.</summary>
    public string? Selected { get; private set; }

    private void Add(LinearLayout row, string? name, string label)
    {
        var c = _context;
        var chip = Ui.Text(c, label, 15, Ui.Ink1);
        chip.Gravity = GravityFlags.Center;
        chip.SetSingleLine(true);
        chip.SetPadding(Ui.Dp(c, 16), 0, Ui.Dp(c, 16), 0);
        chip.Clickable = true;
        chip.Focusable = true;
        chip.ContentDescription = name is null ? "Every category" : label;
        chip.Click += (_, _) =>
        {
            if (Selected == name) return;
            Selected = name;
            Paint();
            _changed(name);
        };
        row.AddView(chip, new LinearLayout.LayoutParams(ViewGroup.LayoutParams.WrapContent, Ui.Dp(c, 48)) { MarginEnd = Ui.Dp(c, 8) });
        _chips.Add((name, chip));
    }

    private void Paint()
    {
        foreach (var (name, chip) in _chips)
        {
            var on = name == Selected;
            chip.Background = Ui.Pressable(_context, on ? Ui.Ink1 : Ui.ButtonFill, 8, on ? null : Ui.ButtonEdge, onInk: on);
            chip.SetTextColor(on ? Ui.Pane : Ui.Ink1);
            chip.Typeface = on ? Ui.UiBold : Ui.UiFace;
            chip.Selected = on;
        }
    }
}
