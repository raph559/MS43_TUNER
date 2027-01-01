using Android.App;
using Android.Content;
using Android.Graphics.Drawables;
using Android.Text;
using Android.Views;
using Android.Widget;
using MS43Logger.Core;
using MS43Logger.Mobile;

namespace MS43Logger.Android;

/// <summary>
/// Every reading of the logger, to pick from: a search box (every word must be in the short name, the logger's full
/// name, the unit or the channel's id: "oil", "vanos in", "temp", "kpa") and the groups to browse by
/// (<see cref="LiveChannels.Categories"/>) as chips under it. The list is headed by group unless one group is chosen.
/// <see cref="Show"/> picks one reading and marks the one shown now; <see cref="ShowMany"/> ticks several, up to a
/// limit, and saves them together. The keyboard goes away when the list is scrolled or the search is done.
/// </summary>
internal static class ChannelChooser
{
    public static void Show(Activity activity, string title, IReadOnlyList<LiveChannel> channels, string? currentId, Action<LiveChannel> chosen)
    {
        bool Current(LiveChannel channel) => string.Equals(channel.Id, currentId, StringComparison.OrdinalIgnoreCase);
        AlertDialog? dialog = null;
        dialog = Open(activity, title, channels, new Adapter(activity, Current, ticks: false), null,
            channel => { dialog!.Dismiss(); chosen(channel); }, null);
    }

    /// <summary>
    /// Ticks up to <paramref name="max"/> readings, <paramref name="pickedIds"/> ticked at first; Save hands them over
    /// in the logger's order. A tick past the limit is refused with a word, and the line under the search says what is
    /// ticked, whatever the search or group shows.
    /// </summary>
    public static void ShowMany(Activity activity, string title, IReadOnlyList<LiveChannel> channels, IEnumerable<string> pickedIds, int max,
        Action<IReadOnlyList<LiveChannel>> saved)
    {
        var picked = new HashSet<string>(pickedIds, StringComparer.OrdinalIgnoreCase);
        picked.IntersectWith(channels.Select(channel => channel.Id));
        var adapter = new Adapter(activity, channel => picked.Contains(channel.Id), ticks: true);
        var summary = Ui.Text(activity, string.Empty, 14, Ui.Ink2);
        void Summarise()
        {
            var names = channels.Where(channel => picked.Contains(channel.Id)).Select(channel => channel.Title).ToArray();
            summary.Text = names.Length == 0 ? $"None ticked. Up to {max}." : $"{names.Length} of {max}: {string.Join(", ", names)}";
        }
        Summarise();
        Open(activity, title, channels, adapter, summary, channel =>
        {
            if (picked.Contains(channel.Id)) picked.Remove(channel.Id);
            else if (picked.Count >= max)
            {
                Toast.MakeText(activity, $"{max} readings at most. Untick one first.", ToastLength.Short)!.Show();
                return;
            }
            else picked.Add(channel.Id);
            adapter.NotifyDataSetChanged();
            Summarise();
        }, () => saved(channels.Where(channel => picked.Contains(channel.Id)).ToList()));
    }

    private static AlertDialog Open(Activity activity, string title, IReadOnlyList<LiveChannel> channels, Adapter adapter, TextView? summary,
        Action<LiveChannel> tapped, Action? save)
    {
        var c = activity;
        var column = Ui.Column(c);
        column.SetPadding(Ui.Dp(c, 20), Ui.Dp(c, 10), Ui.Dp(c, 20), 0);
        var search = Ui.TextField(c, "Search: oil, vanos, knock, kPa…");
        search.InputType = InputTypes.ClassText | InputTypes.TextFlagNoSuggestions;
        column.AddView(search, new LinearLayout.LayoutParams(ViewGroup.LayoutParams.MatchParent, Ui.Dp(c, 52)));

        var counts = channels.GroupBy(channel => LiveChannels.CategoryOf(channel.Id)).ToDictionary(group => group.Key, group => group.Count());
        var rows = adapter.Rows;
        CategoryChips? chips = null;

        if (summary is not null) column.AddView(summary, Ui.Full(c, 8));
        var empty = Ui.Text(c, string.Empty, 15, Ui.Ink2);
        empty.SetPadding(0, Ui.Dp(c, 18), 0, Ui.Dp(c, 18));
        column.AddView(empty, Ui.Full(c));
        var list = new ListView(c) { Adapter = adapter, Divider = new ColorDrawable(Ui.Hairline), DividerHeight = Math.Max(1, Ui.Dp(c, 1)) };
        column.AddView(list, Ui.Full(c, 4));
        chips = new CategoryChips(c, LiveChannels.Categories.Where(counts.ContainsKey).Select(name => (name, counts[name])), _ => Refill());
        column.AddView(chips.View, 1, Ui.Full(c, 10));                     // under the search box

        void Refill()
        {
            var words = (search.Text ?? string.Empty).Split(' ', StringSplitOptions.RemoveEmptyEntries);
            static bool Has(string text, string word) => text.Contains(word, StringComparison.OrdinalIgnoreCase);
            var group = chips?.Selected;
            // The short name, the logger's full name ("Oil" is "Oil temperature" there), the unit and the log's column: the channel's
            // id, with "STFT" or "LTFT" beside a fuel trim's.
            var found = channels.Where(channel => (group is null || LiveChannels.CategoryOf(channel.Id) == group)
                && words.All(word => Has(channel.Title, word) || Has(channel.Definition.DisplayName, word) || Has(channel.Unit, word) || Has(LogCsv.Column(channel.Definition), word)))
                .ToArray();
            rows.Clear();
            if (group is not null) rows.AddRange(found);
            else
                foreach (var category in LiveChannels.Categories)
                {
                    var inIt = found.Where(channel => LiveChannels.CategoryOf(channel.Id) == category).ToArray();
                    if (inIt.Length == 0) continue;
                    rows.Add(category);
                    rows.AddRange(inIt);
                }
            adapter.NotifyDataSetChanged();
            list.SetSelection(0);
            empty.Text = found.Length > 0 ? string.Empty : "No reading matches. Try part of its name or its unit, or another group.";
            empty.Visibility = found.Length > 0 ? ViewStates.Gone : ViewStates.Visible;
        }

        var builder = new AlertDialog.Builder(activity)
            .SetTitle(title)!
            .SetView(column)!
            .SetNegativeButton("Cancel", (IDialogInterfaceOnClickListener?)null)!;
        if (save is not null) builder.SetPositiveButton("Save", (_, _) => save());
        var dialog = builder.Create()!;
        search.TextChanged += (_, _) => Refill();
        // On a 600-pixel screen the keyboard leaves room for a row or two: it goes away when the results are scrolled
        // or the search is done, and comes back with a tap on the box.
        void HideKeyboard() =>
            (activity.GetSystemService(Context.InputMethodService) as global::Android.Views.InputMethods.InputMethodManager)
                ?.HideSoftInputFromWindow(search.WindowToken, global::Android.Views.InputMethods.HideSoftInputFlags.None);
        search.ImeOptions = global::Android.Views.InputMethods.ImeAction.Done;
        search.EditorAction += (_, e) => { HideKeyboard(); search.ClearFocus(); e.Handled = true; };
        list.ScrollStateChanged += (_, e) => { if (e.ScrollState != ScrollState.Idle) HideKeyboard(); };
        list.ItemClick += (_, e) =>
        {
            if (rows[e.Position] is LiveChannel channel) tapped(channel);
        };
        Refill();
        dialog.Show();
        return dialog;
    }

    /// <summary>The rows: group captions and readings; a marked reading is bold, with "shown here" or a tick.</summary>
    private sealed class Adapter(Context context, Func<LiveChannel, bool> marked, bool ticks) : BaseAdapter
    {
        public List<object> Rows { get; } = [];
        public override int Count => Rows.Count;
        public override Java.Lang.Object? GetItem(int position) => null;
        public override long GetItemId(int position) => position;
        public override int ViewTypeCount => 2;
        public override int GetItemViewType(int position) => Rows[position] is string ? 0 : 1;
        public override bool AreAllItemsEnabled() => false;
        public override bool IsEnabled(int position) => Rows[position] is LiveChannel;

        public override View GetView(int position, View? convertView, ViewGroup? parent)
        {
            var c = context;
            if (Rows[position] is string group)
            {
                var caption = convertView as TextView ?? Ui.Text(c, string.Empty, 13, Ui.Ink2, bold: true);
                caption.SetPadding(Ui.Dp(c, 4), Ui.Dp(c, 16), 0, Ui.Dp(c, 6));
                caption.Text = group;
                return caption;
            }

            var row = convertView as LinearLayout;
            if (row is null)
            {
                row = Ui.Row(c);
                row.SetMinimumHeight(Ui.Dp(c, 52));
                row.SetPadding(Ui.Dp(c, 4), Ui.Dp(c, 6), Ui.Dp(c, 4), Ui.Dp(c, 6));
                if (ticks)
                {
                    // The row takes the tap; the box only shows the state.
                    var box = new CheckBox(c) { Clickable = false, Focusable = false };
                    box.ButtonTintList = new global::Android.Content.Res.ColorStateList(
                        [[global::Android.Resource.Attribute.StateChecked], []], [Ui.Ink1, Ui.Edge]);
                    row.AddView(box, Ui.Wrap(c));
                }
                row.AddView(Ui.Text(c, string.Empty, 16, Ui.Ink1), new LinearLayout.LayoutParams(0, ViewGroup.LayoutParams.WrapContent, 1) { MarginEnd = Ui.Dp(c, 12) });
                row.AddView(Ui.Text(c, string.Empty, 13, Ui.Ink2), Ui.Wrap(c));
            }
            var channel = (LiveChannel)Rows[position];
            var on = marked(channel);
            var first = ticks ? 1 : 0;
            if (ticks) ((CheckBox)row.GetChildAt(0)!).Checked = on;
            var name = (TextView)row.GetChildAt(first)!;
            name.Text = channel.Title;
            name.Typeface = on ? Ui.UiBold : Ui.UiFace;
            ((TextView)row.GetChildAt(first + 1)!).Text = (on && !ticks ? "shown here   ·   " : string.Empty) + channel.Unit;
            return row;
        }
    }
}
