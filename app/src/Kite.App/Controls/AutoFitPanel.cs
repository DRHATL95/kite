using Avalonia;
using Avalonia.Controls;

namespace Kite.App.Controls;

/// <summary>
/// 1.x's remap grid, CSS <c>repeat(auto-fit, minmax(280px, 1fr))</c> with a 6/16 px gap: as many
/// equal columns as fit at 280 px each (never more than there are children), filling the width.
/// </summary>
public sealed class AutoFitPanel : Panel
{
    private const double MinColumn = 280, ColumnGap = 16, RowGap = 6;

    private int Columns(double width) => double.IsInfinity(width)
        ? Math.Max(1, Children.Count)
        : Math.Clamp((int)((width + ColumnGap) / (MinColumn + ColumnGap)), 1, Math.Max(1, Children.Count));

    private static double ColumnWidth(double width, int columns) =>
        double.IsInfinity(width) ? MinColumn : Math.Max(0, (width - (columns - 1) * ColumnGap) / columns);

    protected override Size MeasureOverride(Size availableSize)
    {
        var cols = Columns(availableSize.Width);
        var colWidth = ColumnWidth(availableSize.Width, cols);
        foreach (var c in Children) c.Measure(new Size(colWidth, double.PositiveInfinity));
        var width = double.IsInfinity(availableSize.Width) ? cols * MinColumn + (cols - 1) * ColumnGap : availableSize.Width;
        return new Size(width, RowHeights(cols).Sum() + Math.Max(0, RowCount(cols) - 1) * RowGap);
    }

    protected override Size ArrangeOverride(Size finalSize)
    {
        var cols = Columns(finalSize.Width);
        var colWidth = ColumnWidth(finalSize.Width, cols);
        var heights = RowHeights(cols);
        double y = 0;
        for (var i = 0; i < Children.Count; i++)
        {
            var row = i / cols;
            if (i % cols == 0 && row > 0) y += heights[row - 1] + RowGap;
            Children[i].Arrange(new Rect((i % cols) * (colWidth + ColumnGap), y, colWidth, heights[row]));
        }
        return finalSize;
    }

    private int RowCount(int cols) => (Children.Count + cols - 1) / cols;

    private double[] RowHeights(int cols)
    {
        var heights = new double[RowCount(cols)];
        for (var i = 0; i < Children.Count; i++)
            heights[i / cols] = Math.Max(heights[i / cols], Children[i].DesiredSize.Height);
        return heights;
    }
}
