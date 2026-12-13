using System.Globalization;
using Android.App;
using Android.Views;
using Android.Widget;
using MS43Logger.Mobile;

namespace MS43Logger.Android;

/// <summary>
/// The Faults tab: the ECU's stored faults, read only, as the PC's Fault memory dialog lists them. The P-code leads each
/// row, since it is what one looks up; the path's name and its state in words follow. The app never clears a fault.
/// </summary>
internal sealed class FaultsPage
{
    private readonly Activity _activity;
    private readonly FaultsController _faults;
    private readonly TextView _summary, _queues;
    private readonly Button _read;
    private readonly LinearLayout _list;
    private int _shown = -1;

    public FaultsPage(Activity activity, FaultsController faults)
    {
        _activity = activity;
        _faults = faults;
        var c = activity;
        var column = Ui.Column(c);
        column.SetPadding(Ui.Dp(c, 32), Ui.Dp(c, 18), Ui.Dp(c, 32), Ui.Dp(c, 32));

        var heading = Ui.Row(c);
        var titles = Ui.Column(c);
        titles.AddView(Ui.Text(c, "Fault memory", 22, Ui.Ink1, bold: true));
        titles.AddView(Ui.Text(c, "Read only: the app never clears the ECU's faults.", 14, Ui.Ink2), Ui.Full(c, 6));
        heading.AddView(titles, new LinearLayout.LayoutParams(0, ViewGroup.LayoutParams.WrapContent, 1));
        _read = Ui.Button(c, "Read", () => _ = _faults.ReadAsync(), Ui.ButtonKind.Primary);
        heading.AddView(_read, Ui.Wrap(c));
        column.AddView(heading, Ui.Full(c));

        _summary = Ui.Text(c, string.Empty, 17, Ui.Ink1);
        _summary.SetLineSpacing(Ui.Dp(c, 4), 1);
        column.AddView(_summary, Ui.Full(c, 18));
        _queues = Ui.Text(c, string.Empty, 14, Ui.Ink2);
        column.AddView(_queues, Ui.Full(c, 6));
        _list = Ui.Column(c);
        column.AddView(_list, Ui.Full(c, 14));

        var scroll = new ScrollView(c) { FillViewport = true };
        scroll.SetBackgroundColor(Ui.Pane);
        scroll.AddView(column);
        View = scroll;
        Refresh();
    }

    public View View { get; }

    /// <summary>The tab was opened: a first read is made by itself when the car is connected.</summary>
    public void Opened(bool connected)
    {
        if (connected && !_faults.HasRead && !_faults.IsReading) _ = _faults.ReadAsync();
        Refresh();
    }

    public void Refresh()
    {
        var c = _activity;
        var summary = _faults.Summary + (_faults.ReadAt is { } at && _faults.Problem is null && !_faults.IsReading
            ? $" Read at {at.ToLocalTime().ToString("HH:mm", CultureInfo.InvariantCulture)}." : string.Empty);
        if (_summary.Text != summary) _summary.Text = summary;
        _queues.Text = _faults.Queues ?? string.Empty;
        _queues.Visibility = _faults.Queues is null ? ViewStates.Gone : ViewStates.Visible;
        _read.Text = _faults.IsReading ? "Reading…" : _faults.HasRead ? "Read again" : "Read";
        _read.Enabled = !_faults.IsReading;

        var key = _faults.Faults.Count == 0 ? 0 : _faults.Faults.Aggregate(17, (hash, fault) => HashCode.Combine(hash, fault));
        if (key == _shown) return;
        _shown = key;
        _list.RemoveAllViews();
        foreach (var fault in _faults.Faults)
        {
            _list.AddView(Ui.Rule(c));
            var row = Ui.Row(c);
            row.SetGravity(GravityFlags.Top);
            row.SetPadding(0, Ui.Dp(c, 12), 0, Ui.Dp(c, 12));
            row.AddView(Ui.Number(c, fault.PCode, 20, Ui.Ink1, bold: true), Ui.Sized(c, 96, -1));
            var words = Ui.Column(c);
            words.AddView(Ui.Text(c, fault.Name, 16, Ui.Ink1));
            var detail = Ui.Text(c, fault.Detail, 14, Ui.Ink2);
            detail.SetLineSpacing(Ui.Dp(c, 3), 1);
            words.AddView(detail, Ui.Full(c, 4));
            row.AddView(words, new LinearLayout.LayoutParams(0, ViewGroup.LayoutParams.WrapContent, 1));
            _list.AddView(row, Ui.Full(c));
        }
        if (_faults.Faults.Count > 0) _list.AddView(Ui.Rule(c));
    }
}
