using System.Windows.Threading;

namespace ScheduleCreator.App.Views;

/// <summary>Общие помощники страниц с таблицами.</summary>
public static class RowFocus
{
    private static readonly System.Runtime.CompilerServices.ConditionalWeakTable<DataGrid, Action> Adders = [];

    /// <summary>Что делать по Enter в последней строке таблицы: список набирается подряд, без мыши.</summary>
    public static void OnLastRow(DataGrid grid, Action add) => Adders.AddOrUpdate(grid, add);

    /// <summary>Enter в ячейке: то же поле следующей строки, а в последней — новая строка.</summary>
    public static bool Next(TextBox box, DataGridColumn column)
    {
        DependencyObject? x = box;
        while (x is not null and not DataGridRow) x = System.Windows.Media.VisualTreeHelper.GetParent(x);
        if (x is not DataGridRow row || ItemsControl.ItemsControlFromItemContainer(row) is not DataGrid grid) return false;
        var i = grid.Items.IndexOf(row.Item);
        if (i < 0) return false;
        if (i == grid.Items.Count - 1)
        {
            // пустую строку второй раз не добавляем
            if (string.IsNullOrWhiteSpace(UiKit.FindChild<TextBox>(row)?.Text) || !Adders.TryGetValue(grid, out var add)) return false;
            add();
            return true;
        }
        var next = grid.Items[i + 1];
        grid.SelectedItem = next;
        grid.ScrollIntoView(next);
        grid.Dispatcher.BeginInvoke(DispatcherPriority.ContextIdle, () =>
        {
            grid.UpdateLayout();
            if (column.GetCellContent(next) is not { } cell) return;
            var tb = cell as TextBox ?? UiKit.FindChild<TextBox>(cell);
            tb?.Focus();
            tb?.SelectAll();
        });
        return true;
    }

    /// <summary>Выделяет новую строку и ставит курсор в первое поле ввода.</summary>
    public static void Apply(DataGrid grid, object item)
    {
        grid.SelectedItem = item;
        grid.ScrollIntoView(item);
        grid.Dispatcher.BeginInvoke(DispatcherPriority.ContextIdle, () =>
        {
            grid.UpdateLayout();
            if (grid.ItemContainerGenerator.ContainerFromItem(item) is not DependencyObject row) return;
            if (UiKit.FindChild<TextBox>(row) is { } tb) tb.Focus();
            else UiKit.FindChild<Picker>(row)?.Focus();
        });
    }
}
