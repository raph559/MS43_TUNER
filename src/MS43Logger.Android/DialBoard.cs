using Android.Content;
using Android.Views;
using MS43Logger.Mobile;

namespace MS43Logger.Android;

/// <summary>
/// The driver's own dial arrangement: a board of <see cref="LiveLayout.BoardCols"/> by <see cref="LiveLayout.BoardRows"/>
/// cells, each dial on the square of cells its size takes (<see cref="LiveLayout.Pack()"/> says where). The cells
/// stretch to the space there is; a dial draws itself in the middle of its square.
/// </summary>
internal sealed class DialBoard(Context context) : ViewGroup(context)
{
    private readonly List<(View View, DialSpot Spot)> _items = new();

    public void Add(View view, DialSpot spot)
    {
        _items.Add((view, spot));
        AddView(view);
    }

    protected override void OnMeasure(int widthMeasureSpec, int heightMeasureSpec)
    {
        var width = MeasureSpec.GetSize(widthMeasureSpec);
        var height = MeasureSpec.GetSize(heightMeasureSpec);
        SetMeasuredDimension(width, height);
        var (cellW, cellH) = (width / (float)LiveLayout.BoardCols, height / (float)LiveLayout.BoardRows);
        foreach (var (view, spot) in _items)
            view.Measure(MeasureSpec.MakeMeasureSpec((int)(cellW * spot.Span), MeasureSpecMode.Exactly),
                MeasureSpec.MakeMeasureSpec((int)(cellH * spot.Span), MeasureSpecMode.Exactly));
    }

    protected override void OnLayout(bool changed, int l, int t, int r, int b)
    {
        var (cellW, cellH) = ((r - l) / (float)LiveLayout.BoardCols, (b - t) / (float)LiveLayout.BoardRows);
        foreach (var (view, spot) in _items)
        {
            var (x, y) = ((int)(cellW * spot.Col), (int)(cellH * spot.Row));
            view.Layout(x, y, x + (int)(cellW * spot.Span), y + (int)(cellH * spot.Span));
        }
    }
}
