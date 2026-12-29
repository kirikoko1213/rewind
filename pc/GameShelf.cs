using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;

namespace Rewind.Pc;

// Virtualize entire rows so a large catalog only creates visible covers.
public sealed class GameShelf : ListBox
{
    private int count;
    private int columns;
    private double minWidth;
    private int maxColumns;
    private Func<int, FrameworkElement>? build;

    public GameShelf() => SizeChanged += (_, _) => LayoutRows();

    internal void ClearRows()
    {
        build = null;
        ItemsSource = null;
    }

    internal void Display(int items, double width, int limit, Func<int, FrameworkElement> factory)
    {
        count = items;
        minWidth = width;
        maxColumns = limit;
        build = factory;
        columns = 0;
        LayoutRows();
    }

    private void LayoutRows()
    {
        if (build is null) return;
        var next = Math.Clamp((int)(ActualWidth / minWidth), 1, maxColumns);
        if (next == columns) return;
        columns = next;
        ItemsSource = Enumerable.Range(0, (count + columns - 1) / columns).ToArray();
    }

    protected override void PrepareContainerForItemOverride(DependencyObject element, object item)
    {
        base.PrepareContainerForItemOverride(element, item);
        var row = new UniformGrid { Rows = 1, Columns = columns };
        var first = (int)item * columns;
        for (var i = first; i < Math.Min(count, first + columns); ++i)
            row.Children.Add(build!(i));
        ((ListBoxItem)element).Content = row;
    }
}
