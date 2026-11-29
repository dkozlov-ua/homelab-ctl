using Avalonia;
using Avalonia.Controls;

namespace HomelabCtl.App.Views;

/// <summary>
/// Lays widgets out on a grid: as many columns as fit (at least <see cref="MinCellWidth"/> wide each, sharing the
/// width), rows <see cref="RowHeight"/> high. Each child takes <see cref="ColumnSpanProperty"/> by
/// <see cref="RowSpanProperty"/> cells (no more columns than there are), in order, at the first place after the
/// previous one where it fits, as CSS grids place items.
/// </summary>
public sealed class TilePanel : Panel
{
    /// <summary>A cell is at least this wide: narrower, a widget's value and its words would not fit.</summary>
    public const double MinCellWidth = 170;

    public const double RowHeight = 136;

    public static readonly AttachedProperty<int> ColumnSpanProperty = AvaloniaProperty.RegisterAttached<TilePanel, Control, int>("ColumnSpan", 1);

    public static readonly AttachedProperty<int> RowSpanProperty = AvaloniaProperty.RegisterAttached<TilePanel, Control, int>("RowSpan", 1);

    static TilePanel() => AffectsParentMeasure<TilePanel>(ColumnSpanProperty, RowSpanProperty);

    public static int GetColumnSpan(Control control) => control.GetValue(ColumnSpanProperty);
    public static void SetColumnSpan(Control control, int value) => control.SetValue(ColumnSpanProperty, value);
    public static int GetRowSpan(Control control) => control.GetValue(RowSpanProperty);
    public static void SetRowSpan(Control control, int value) => control.SetValue(RowSpanProperty, value);

    /// <summary>How wide a column is, as last laid out.</summary>
    public double CellWidth { get; private set; } = MinCellWidth;

    /// <summary>How many columns fit in a width (at least one).</summary>
    public static int ColumnsIn(double width) => Math.Max(1, (int)(width / MinCellWidth));

    /// <summary>
    /// Where each item goes (column, row), and how many columns and rows it takes: in order, each at the first place
    /// after the previous one where it fits, at most as wide as the grid.
    /// </summary>
    public static IReadOnlyList<(int Column, int Row, int Width, int Height)> Place(int columns, IEnumerable<(int Width, int Height)> spans)
    {
        var taken = new HashSet<(int, int)>();
        var places = new List<(int, int, int, int)>();
        var (row, column) = (0, 0);
        foreach (var (w, h) in spans)
        {
            var (width, height) = (Math.Clamp(w, 1, columns), Math.Max(1, h));
            while (!Fits(column, row, width, height))
            {
                if (++column + width > columns) (row, column) = (row + 1, 0);
            }
            for (var r = row; r < row + height; r++)
                for (var c = column; c < column + width; c++)
                    taken.Add((c, r));
            places.Add((column, row, width, height));
            column += width; // past the end: the next one looks on the next row
        }
        return places;

        bool Fits(int column, int row, int width, int height)
        {
            if (column + width > columns) return false;
            for (var r = row; r < row + height; r++)
                for (var c = column; c < column + width; c++)
                    if (taken.Contains((c, r))) return false;
            return true;
        }
    }

    private IReadOnlyList<(int Column, int Row, int Width, int Height)> Layout(double width, out int rows)
    {
        var columns = ColumnsIn(width);
        CellWidth = Math.Floor(width / columns);
        var places = Place(columns, Children.Select(c => (GetColumnSpan(c), GetRowSpan(c))));
        rows = places.Count == 0 ? 0 : places.Max(p => p.Row + p.Height);
        return places;
    }

    protected override Size MeasureOverride(Size availableSize)
    {
        // In a scroller that scrolls sideways there is no width to share: as one column.
        var width = double.IsInfinity(availableSize.Width) ? MinCellWidth : availableSize.Width;
        var places = Layout(width, out var rows);
        for (var i = 0; i < Children.Count; i++)
            Children[i].Measure(new Size(places[i].Width * CellWidth, places[i].Height * RowHeight));
        return new Size(width, rows * RowHeight);
    }

    protected override Size ArrangeOverride(Size finalSize)
    {
        var places = Layout(finalSize.Width, out _);
        for (var i = 0; i < Children.Count; i++)
        {
            var (column, row, width, height) = places[i];
            Children[i].Arrange(new Rect(column * CellWidth, row * RowHeight, width * CellWidth, height * RowHeight));
        }
        return finalSize;
    }
}
