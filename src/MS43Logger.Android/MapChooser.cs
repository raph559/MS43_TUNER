using Android.App;
using Android.Content;
using Android.Graphics.Drawables;
using Android.Text;
using Android.Views;
using Android.Widget;
using MS43Logger.Mobile;

namespace MS43Logger.Android;

/// <summary>
/// The list of live maps, for choosing one: over a hundred, so it is searched by name or description and can be cut
/// down to the maps that were sent or edited, and browsed by the XDF's categories (chips under the search). A row is the map's name, the first line of its description, and what the ECU reads
/// for it when that is not the flashed map; the rows are grouped as on the PC (Timing, Fuel, VANOS, …).
/// </summary>
internal static class MapChooser
{
    public static void Show(Activity activity, LiveMapsController maps, Action<int> chosen)
    {
        var c = activity;
        var column = Ui.Column(c);
        column.SetPadding(Ui.Dp(c, 20), Ui.Dp(c, 10), Ui.Dp(c, 20), 0);

        var bar = Ui.Row(c);
        var search = Ui.TextField(c, "Search by name or description");
        search.InputType = InputTypes.ClassText | InputTypes.TextFlagNoSuggestions;
        bar.AddView(search, new LinearLayout.LayoutParams(0, Ui.Dp(c, 52), 1) { MarginEnd = Ui.Dp(c, 16) });
        var loaded = Ui.Toggle(c, "Sent or edited only");
        bar.AddView(loaded, Ui.Wrap(c));
        column.AddView(bar, Ui.Full(c));

        // The XDF's own categories to browse by: the ones live tuning is mostly about first, then the most maps first.
        string[] first = ["Ignition", "Injection", "Vanos"];
        var categories = maps.Entries.GroupBy(entry => entry.Category)
            .OrderBy(group => Array.IndexOf(first, group.Key) is var at && at >= 0 ? at : first.Length)
            .ThenByDescending(group => group.Count()).ThenBy(group => group.Key)
            .Select(group => (group.Key, group.Count())).ToArray();
        CategoryChips? chips = null;

        var empty = Ui.Text(c, string.Empty, 15, Ui.Ink2);
        empty.SetPadding(0, Ui.Dp(c, 18), 0, Ui.Dp(c, 18));
        column.AddView(empty, Ui.Full(c));

        var rows = new List<object>();
        var adapter = new Adapter(c, maps, rows);
        var list = new ListView(c) { Adapter = adapter, Divider = new ColorDrawable(Ui.Hairline), DividerHeight = Math.Max(1, Ui.Dp(c, 1)) };
        list.SetHeaderDividersEnabled(false);
        column.AddView(list, Ui.Full(c, 8));
        chips = new CategoryChips(c, categories, _ => Fill());
        column.AddView(chips.View, 1, Ui.Full(c, 10));                     // under the search row

        void Fill()
        {
            var words = (search.Text ?? string.Empty).Split(' ', StringSplitOptions.RemoveEmptyEntries);
            bool Has(string text, string word) => text.Contains(word, StringComparison.OrdinalIgnoreCase);
            rows.Clear();
            var chosenGroup = chips?.Selected;
            var found = maps.Entries.Where(entry => (chosenGroup is null || entry.Categories.Contains(chosenGroup))
                && !(loaded.Checked && maps.StateText(entry.Index) == "As flashed")
                && words.All(word => Has(entry.Title, word) || Has(entry.Description, word) || entry.Categories.Any(name => Has(name, word))))
                .ToArray();
            if (chosenGroup is not null) rows.AddRange(found);
            else
                foreach (var (name, _) in categories)
                {
                    var inIt = found.Where(entry => entry.Category == name).ToArray();
                    if (inIt.Length == 0) continue;
                    rows.Add(name);
                    rows.AddRange(inIt);
                }
            adapter.NotifyDataSetChanged();
            empty.Text = rows.Count > 0 ? string.Empty
                : loaded.Checked && words.Length == 0 ? "No map is sent or edited: every map reads as flashed."
                : "No map matches. Search for part of a name (iga, vanos, lamb) or of a description.";
            empty.Visibility = rows.Count > 0 ? ViewStates.Gone : ViewStates.Visible;
            list.Visibility = rows.Count > 0 ? ViewStates.Visible : ViewStates.Gone;
        }

        var dialog = new AlertDialog.Builder(activity)
            .SetTitle("Live map")!
            .SetView(column)!
            .SetNegativeButton("Cancel", (IDialogInterfaceOnClickListener?)null)!
            .Create()!;
        search.TextChanged += (_, _) => Fill();
        loaded.CheckedChange += (_, _) => Fill();
        list.ItemClick += (_, e) =>
        {
            if (rows[e.Position] is not LiveMapEntry entry) return;
            dialog.Dismiss();
            chosen(entry.Index);
        };
        Fill();
        var at = rows.FindIndex(row => row is LiveMapEntry entry && entry.Index == maps.Selected?.Index);
        if (at > 0) list.SetSelection(at - 1);
        dialog.Show();
    }

    private sealed class Adapter(Context context, LiveMapsController maps, List<object> rows) : BaseAdapter
    {
        public override int Count => rows.Count;
        public override Java.Lang.Object? GetItem(int position) => null;
        public override long GetItemId(int position) => position;
        public override int ViewTypeCount => 2;
        public override int GetItemViewType(int position) => rows[position] is string ? 0 : 1;
        public override bool AreAllItemsEnabled() => false;
        public override bool IsEnabled(int position) => rows[position] is LiveMapEntry;

        public override View GetView(int position, View? convertView, ViewGroup? parent)
        {
            var c = context;
            if (rows[position] is string group)
            {
                // A group's caption: Ink2, smaller, not a row to tap.
                var caption = convertView as TextView ?? Ui.Text(c, string.Empty, 13, Ui.Ink2, bold: true);
                caption.SetPadding(Ui.Dp(c, 4), Ui.Dp(c, 16), 0, Ui.Dp(c, 8));
                caption.Text = group;
                return caption;
            }

            var entry = (LiveMapEntry)rows[position];
            var row = convertView as LinearLayout;
            if (row is null)
            {
                row = Ui.Row(c);
                row.SetMinimumHeight(Ui.Dp(c, 58));
                row.SetPadding(Ui.Dp(c, 4), Ui.Dp(c, 8), Ui.Dp(c, 4), Ui.Dp(c, 8));
                var names = Ui.Column(c);
                names.AddView(Ui.Text(c, string.Empty, 16, Ui.Ink1), Ui.Full(c));
                var about = Ui.Text(c, string.Empty, 13, Ui.Ink2);
                about.SetSingleLine(true);
                about.Ellipsize = TextUtils.TruncateAt.End;
                names.AddView(about, Ui.Full(c, 3));
                row.AddView(names, new LinearLayout.LayoutParams(0, ViewGroup.LayoutParams.WrapContent, 1) { MarginEnd = Ui.Dp(c, 12) });
                var reads = Ui.Text(c, string.Empty, 13, Ui.Ink2);
                reads.SetSingleLine(true);
                row.AddView(reads, Ui.Wrap(c));
            }

            var column = (LinearLayout)row.GetChildAt(0)!;
            var title = (TextView)column.GetChildAt(0)!;
            var description = (TextView)column.GetChildAt(1)!;
            var state = (TextView)row.GetChildAt(1)!;
            var chosen = maps.Selected?.Index == entry.Index;
            title.Text = entry.Title;
            title.Typeface = chosen ? Ui.UiBold : Ui.UiFace;
            var first = entry.Description.Split('\n')[0].Trim();
            description.Text = $"{entry.Cols} × {entry.Rows}" + (first.Length > 0 ? $"   ·   {first}" : string.Empty);
            var said = maps.StateText(entry.Index);
            state.Text = (chosen ? "shown" : string.Empty) + (said == "As flashed" ? string.Empty : (chosen ? "   ·   " : string.Empty) + said);
            state.SetTextColor(maps.IsOn(entry.Index) ? Ui.NowText : Ui.Ink2);
            return row;
        }
    }
}
