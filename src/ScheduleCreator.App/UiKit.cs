using System.Runtime.InteropServices;
using System.Windows.Controls.Primitives;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;
using Ui = Wpf.Ui.Controls;

namespace ScheduleCreator.App;

/// <summary>Общие мелочи интерфейса: поведение списков и полей, меню по правой кнопке.</summary>
public static class UiKit
{
    /// <summary>Подключает поведение ко всем элементам программы (вызывается один раз при запуске).</summary>
    public static void Register()
    {
        // колесо над закрытым списком не меняет значение, а прокручивает страницу
        EventManager.RegisterClassHandler(typeof(ComboBox), UIElement.PreviewMouseWheelEvent, new MouseWheelEventHandler(OnComboWheel));
        // список открывается под полем и никогда его не закрывает
        EventManager.RegisterClassHandler(typeof(ComboBox), UIElement.PreviewMouseLeftButtonDownEvent, new MouseButtonEventHandler((s, _) => FitDropDown((ComboBox)s)));
        EventManager.RegisterClassHandler(typeof(ComboBox), UIElement.PreviewKeyDownEvent, new KeyEventHandler((s, _) => FitDropDown((ComboBox)s)));
        // пункт выбирается, только если нажатие началось на нём самом
        EventManager.RegisterClassHandler(typeof(ComboBoxItem), UIElement.PreviewMouseLeftButtonDownEvent, new MouseButtonEventHandler((s, _) => _pressed = s));
        EventManager.RegisterClassHandler(typeof(ComboBoxItem), UIElement.PreviewMouseLeftButtonUpEvent, new MouseButtonEventHandler((s, e) =>
        {
            if (!ReferenceEquals(_pressed, s)) e.Handled = true;
            _pressed = null;
        }));
        // вход в поле ввода выделяет весь текст, повторный щелчок ставит курсор
        EventManager.RegisterClassHandler(typeof(TextBox), UIElement.PreviewMouseLeftButtonDownEvent, new MouseButtonEventHandler(OnTextMouseDown), true);
        EventManager.RegisterClassHandler(typeof(TextBox), UIElement.GotKeyboardFocusEvent, new KeyboardFocusChangedEventHandler(OnTextFocus), true);
        // горизонтальная прокрутка таблицы появляется, только когда колонки действительно не помещаются
        EventManager.RegisterClassHandler(typeof(DataGrid), FrameworkElement.SizeChangedEvent, new SizeChangedEventHandler((s, _) => FitColumns((DataGrid)s)));
        // переход по ячейкам таблицы клавишей Tab попадает сразу в поле
        EventManager.RegisterClassHandler(typeof(DataGridCell), UIElement.GotKeyboardFocusEvent, new KeyboardFocusChangedEventHandler(OnCellFocus));
    }

    private static object? _pressed;

    private static void FitColumns(DataGrid g)
    {
        var need = g.Columns.Where(c => c.Visibility == Visibility.Visible).Sum(c => c.Width.IsAbsolute ? c.Width.Value : Math.Max(c.MinWidth, 20)) + 16;
        g.HorizontalScrollBarVisibility = need > g.ActualWidth ? ScrollBarVisibility.Auto : ScrollBarVisibility.Disabled;
    }

    private static void OnComboWheel(object sender, MouseWheelEventArgs e)
    {
        var combo = (ComboBox)sender;
        if (combo.IsDropDownOpen || e.Handled) return;
        e.Handled = true;
        if (VisualTreeHelper.GetParent(combo) is UIElement parent)
            parent.RaiseEvent(new MouseWheelEventArgs(e.MouseDevice, e.Timestamp, e.Delta) { RoutedEvent = UIElement.MouseWheelEvent, Source = combo });
    }

    private static void FitDropDown(ComboBox c)
    {
        if (c.IsDropDownOpen) return;
        var (above, below) = FreeSpace(c);
        c.MaxDropDownHeight = Math.Clamp(Math.Max(above, below) - 24, 90, 420);
    }

    /// <summary>Свободное место на экране над и под элементом (в единицах WPF).</summary>
    public static (double above, double below) FreeSpace(FrameworkElement e)
    {
        if (PresentationSource.FromVisual(e) is not HwndSource src || src.CompositionTarget is null) return (300, 300);
        var info = new MonitorInfo { Size = Marshal.SizeOf<MonitorInfo>() };
        if (!GetMonitorInfo(MonitorFromWindow(src.Handle, 2), ref info)) return (300, 300);
        var scale = src.CompositionTarget.TransformToDevice.M22;
        var top = e.PointToScreen(new Point(0, 0)).Y;
        var bottom = e.PointToScreen(new Point(0, e.ActualHeight)).Y;
        return ((top - info.Work.Top) / scale, (info.Work.Bottom - bottom) / scale);
    }

    private static void OnTextMouseDown(object sender, MouseButtonEventArgs e)
    {
        var tb = (TextBox)sender;
        if (tb.IsKeyboardFocusWithin || tb.AcceptsReturn || !tb.Focusable) return;
        tb.Focus();
        e.Handled = true;
    }

    private static void OnTextFocus(object sender, KeyboardFocusChangedEventArgs e)
    {
        var tb = (TextBox)sender;
        if (!tb.AcceptsReturn)
        {
            tb.SelectAll();
            // поле WPF-UI при получении фокуса само ставит курсор в конец — выделяем ещё раз после этого
            tb.Dispatcher.BeginInvoke(DispatcherPriority.Input, () => { if (tb.IsKeyboardFocused) tb.SelectAll(); });
        }
        if (FindParent<DataGridRow>(tb) is { } row) row.IsSelected = true;
    }

    private static void OnCellFocus(object sender, KeyboardFocusChangedEventArgs e)
    {
        var cell = (DataGridCell)sender;
        if (!ReferenceEquals(e.NewFocus, cell) || Mouse.LeftButton == MouseButtonState.Pressed) return;
        if (FindChild<Control>(cell, c => c is TextBox or Picker or ComboBox or CheckBox && c.IsEnabled) is { } target)
            target.Dispatcher.BeginInvoke(() => target.Focus());
    }

    public static T? FindParent<T>(DependencyObject? d) where T : DependencyObject
    {
        while (d != null && d is not T) d = d is Visual ? VisualTreeHelper.GetParent(d) : LogicalTreeHelper.GetParent(d);
        return d as T;
    }

    public static T? FindChild<T>(DependencyObject d, Func<T, bool>? filter = null) where T : DependencyObject
    {
        for (var i = 0; i < VisualTreeHelper.GetChildrenCount(d); i++)
        {
            var c = VisualTreeHelper.GetChild(d, i);
            if (c is T t && (filter is null || filter(t))) return t;
            if (FindChild(c, filter) is { } r) return r;
        }
        return null;
    }

    // ------------------------------------------------------------------ меню

    /// <summary>Меню строки таблицы или списка по правой кнопке.</summary>
    public static void RowMenu<T>(ItemsControl list, Func<T, IEnumerable<object>> build) where T : class
    {
        list.PreviewMouseRightButtonDown += (_, e) =>
        {
            // строка выделяется, чтобы было видно, к чему относится меню
            if ((e.OriginalSource as DependencyObject) is { } src && FindParent<DataGridRow>(src) is { } row) row.IsSelected = true;
        };
        list.PreviewMouseRightButtonUp += (_, e) =>
        {
            if (DataOf<T>(e.OriginalSource as DependencyObject) is not { } item) return;
            e.Handled = true;
            Open(list, build(item));
        };
    }

    private static T? DataOf<T>(DependencyObject? d) where T : class
    {
        while (d != null)
        {
            if (d is FrameworkElement { DataContext: T t }) return t;
            d = d is Visual ? VisualTreeHelper.GetParent(d) : LogicalTreeHelper.GetParent(d);
        }
        return null;
    }

    /// <summary>Последнее открытое меню (для самопроверки).</summary>
    internal static ContextMenu? LastMenu { get; private set; }

    public static void Open(UIElement target, IEnumerable<object> items)
    {
        var menu = new ContextMenu { PlacementTarget = target, Placement = PlacementMode.MousePoint };
        foreach (var i in items) menu.Items.Add(i);
        if (menu.Items.Count > 0) menu.IsOpen = true;
        LastMenu = menu;
    }

    public static MenuItem Item(string text, Ui.SymbolRegular icon, Action action, bool enabled = true, string? gesture = null, string? tip = null)
    {
        var m = new MenuItem { Header = text.Replace("_", "__"), Icon = new Ui.SymbolIcon { Symbol = icon }, IsEnabled = enabled, InputGestureText = gesture ?? "", ToolTip = tip };
        m.Click += (_, _) => action();
        return m;
    }

    public static MenuItem Sub(string text, Ui.SymbolRegular icon, IEnumerable<object> items)
    {
        var m = new MenuItem { Header = text.Replace("_", "__"), Icon = new Ui.SymbolIcon { Symbol = icon } };
        foreach (var i in items) m.Items.Add(i);
        m.IsEnabled = m.Items.Count > 0;
        return m;
    }

    public static MenuItem Plain(string text, Action action, bool isChecked = false)
    {
        var m = new MenuItem { Header = text.Replace("_", "__"), IsChecked = isChecked };
        m.Click += (_, _) => action();
        return m;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct Rect4 { public int Left, Top, Right, Bottom; }

    [StructLayout(LayoutKind.Sequential)]
    private struct MonitorInfo { public int Size; public Rect4 Monitor, Work; public int Flags; }

    [DllImport("user32.dll")] private static extern IntPtr MonitorFromWindow(IntPtr hwnd, int flags);
    [DllImport("user32.dll", CharSet = CharSet.Auto)] private static extern bool GetMonitorInfo(IntPtr monitor, ref MonitorInfo info);
}

/// <summary>Поле времени «ГГ:ХХ»: вводятся только цифры, двоеточие ставится само, неправильное время не вводится.</summary>
public sealed class TimeBox : Ui.TextBox
{
    public static readonly DependencyProperty TimeProperty = DependencyProperty.Register(nameof(Time), typeof(string), typeof(TimeBox),
        new FrameworkPropertyMetadata("", FrameworkPropertyMetadataOptions.BindsTwoWayByDefault, (d, e) => ((TimeBox)d).Show(e.NewValue as string ?? "")));

    private bool _inner;

    public string Time { get => (string)GetValue(TimeProperty); set => SetValue(TimeProperty, value); }

    public TimeBox()
    {
        SetResourceReference(StyleProperty, typeof(Ui.TextBox));
        PlaceholderText = L.T("ГГ:ХХ");
        ClearButtonEnabled = false;
        MaxLength = 5;
        ContextMenu = null;
        DataObject.AddPastingHandler(this, (_, e) =>
        {
            e.CancelCommand();
            if (e.DataObject.GetData(typeof(string)) is string s && BellTime.Normalize(s) is { } t) Show(t, true);
        });
    }

    private static string Digits(string s) => new(s.Where(char.IsDigit).ToArray());

    /// <summary>Добавляет цифру, если время остаётся возможным: «9» → «09», «6» в десятках минут не принимается.</summary>
    internal static string Append(string digits, char c)
    {
        if (digits.Length >= 4 || !char.IsDigit(c)) return digits;
        var next = digits.Length switch
        {
            0 when c > '2' => "0" + c,
            1 when digits[0] == '2' && c > '3' => digits,
            2 when c > '5' => digits,
            _ => digits + c,
        };
        return next;
    }

    internal static string Format(string digits) => digits.Length < 2 ? digits : digits[..2] + ":" + digits[2..];

    private void Show(string text, bool push = false)
    {
        if (_inner) return;
        _inner = true;
        Text = text;
        CaretIndex = Text.Length;
        if (push) Time = text;
        _inner = false;
    }

    protected override void OnPreviewTextInput(TextCompositionEventArgs e)
    {
        e.Handled = true;
        var digits = SelectionLength == Text.Length ? "" : Digits(Text);
        foreach (var c in e.Text) digits = Append(digits, c);
        Show(Format(digits), digits.Length is 4 or 0);
        // время введено целиком — переходим к следующему полю
        if (digits.Length == 4 && e.Text.Length > 0 && char.IsDigit(e.Text[0]))
            MoveFocus(new TraversalRequest(FocusNavigationDirection.Next));
    }

    protected override void OnPreviewKeyDown(KeyEventArgs e)
    {
        if (e.Key is Key.Back or Key.Delete)
        {
            e.Handled = true;
            var digits = Digits(Text);
            digits = SelectionLength > 0 || digits.Length == 0 ? "" : digits[..^1];
            Show(Format(digits), digits.Length == 0);
        }
        else if (e.Key == Key.Space) e.Handled = true;
        else base.OnPreviewKeyDown(e);
    }

    protected override void OnLostKeyboardFocus(KeyboardFocusChangedEventArgs e)
    {
        base.OnLostKeyboardFocus(e);
        // «09:3» → «09:30», «9» → «09:00»
        var digits = Digits(Text);
        if (digits.Length == 1) digits = "0" + digits;
        if (digits.Length is > 0 and < 4) digits = digits.PadRight(4, '0');
        Show(Format(digits), true);
    }
}

// ---------------------------------------------------------------------- колонки таблиц

/// <summary>Базовая колонка, содержимое которой всегда «живое»: без отдельного режима правки ячейки.</summary>
public abstract class LiveColumn : DataGridColumn
{
    protected LiveColumn() => IsReadOnly = true;

    public string Path { get; set; } = "";
    public string? EnabledPath { get; set; }

    public static readonly DependencyProperty TipProperty = DependencyProperty.Register(nameof(Tip), typeof(string), typeof(LiveColumn));
    public string? Tip { get => (string?)GetValue(TipProperty); set => SetValue(TipProperty, value); }

    protected Binding TwoWay(string path) => new(path) { Mode = BindingMode.TwoWay, UpdateSourceTrigger = UpdateSourceTrigger.PropertyChanged };

    protected override FrameworkElement GenerateElement(DataGridCell cell, object dataItem)
    {
        var e = Create();
        e.VerticalAlignment = VerticalAlignment.Center;
        if (EnabledPath != null) e.SetBinding(UIElement.IsEnabledProperty, new Binding(EnabledPath));
        if (Tip != null) e.ToolTip = Tip;
        return e;
    }

    protected override FrameworkElement GenerateEditingElement(DataGridCell cell, object dataItem) => GenerateElement(cell, dataItem);
    protected abstract FrameworkElement Create();
}

public sealed class TextCol : LiveColumn
{
    public static readonly DependencyProperty PlaceholderProperty = DependencyProperty.Register(nameof(Placeholder), typeof(string), typeof(TextCol));
    public string? Placeholder { get => (string?)GetValue(PlaceholderProperty); set => SetValue(PlaceholderProperty, value); }

    protected override FrameworkElement Create()
    {
        var tb = new Ui.TextBox { PlaceholderText = Placeholder ?? "", ClearButtonEnabled = false };
        tb.SetResourceReference(FrameworkElement.StyleProperty, "CellText");
        tb.SetBinding(TextBox.TextProperty, TwoWay(Path));
        tb.PreviewKeyDown += (_, e) =>
        {
            if (e.Key == Key.Enter && Views.RowFocus.Next(tb, this)) e.Handled = true;
        };
        return tb;
    }
}

public sealed class TimeCol : LiveColumn
{
    protected override FrameworkElement Create()
    {
        var tb = new TimeBox { Width = 92, HorizontalAlignment = HorizontalAlignment.Left };
        tb.SetResourceReference(FrameworkElement.StyleProperty, "CellText");
        tb.SetBinding(TimeBox.TimeProperty, TwoWay(Path));
        return tb;
    }
}

/// <summary>Короткий список значений (часы, сложность и т.п.).</summary>
public sealed class ListCol : LiveColumn
{
    public System.Collections.IEnumerable? Items { get; set; }
    /// <summary>Пункты — <see cref="Choice"/>: в данных хранится число, показывается текст.</summary>
    public bool Choices { get; set; }

    protected override FrameworkElement Create()
    {
        var c = new ComboBox { ItemsSource = Items };
        c.SetResourceReference(FrameworkElement.StyleProperty, "CellCombo");
        if (Choices)
        {
            c.SelectedValuePath = nameof(Choice.Value);
            c.SetBinding(Selector.SelectedValueProperty, TwoWay(Path));
        }
        else c.SetBinding(Selector.SelectedItemProperty, TwoWay(Path));
        return c;
    }
}

public sealed class CheckCol : LiveColumn
{
    protected override FrameworkElement Create()
    {
        var c = new CheckBox { HorizontalAlignment = HorizontalAlignment.Center, MinWidth = 0, Padding = new Thickness(0) };
        c.SetBinding(ToggleButton.IsCheckedProperty, TwoWay(Path));
        return c;
    }
}

/// <summary>Выбор учителя, предмета или аудитории.</summary>
public sealed class PickCol : LiveColumn
{
    public PickKind Kind { get; set; }
    /// <summary>Поле с предметом строки: учителя, которые его ведут, будут первыми.</summary>
    public string? SubjectPath { get; set; }

    /// <summary>То же поле для второй группы: показывается второй строчкой, когда класс делится.</summary>
    public string? Path2 { get; set; }
    public string? SubjectPath2 { get; set; }
    public PickKind? Kind2 { get; set; }

    protected override FrameworkElement Create()
    {
        var p = new Picker { Kind = Kind, AllowChoice = Kind == PickKind.Room && Path == nameof(CurriculumItem.RoomId) };
        p.SetBinding(Picker.ValueProperty, TwoWay(Path));
        if (SubjectPath != null) p.SetBinding(Picker.SubjectIdProperty, new Binding(SubjectPath));
        if (Path2 is null) return p;
        var q = new Picker { Kind = Kind2 ?? Kind, ToolTip = L.T("Друга група") };
        q.SetBinding(Picker.ValueProperty, TwoWay(Path2));
        if (SubjectPath2 != null) q.SetBinding(Picker.SubjectIdProperty, new Binding(SubjectPath2));
        q.SetBinding(UIElement.VisibilityProperty, new Binding(nameof(CurriculumItem.IsSplit)) { Converter = new BooleanToVisibilityConverter() });
        return new StackPanel { Children = { p, q } };
    }
}

public sealed record Choice(int Value, string Text)
{
    public override string ToString() => Text;
}

/// <summary>Две колонки на широком окне и одна под другой — на узком.</summary>
public sealed class TwoColumns : Panel
{
    public double Threshold { get; set; } = 820;
    public double Gap { get; set; } = 14;

    protected override Size MeasureOverride(Size size)
    {
        var wide = IsWide(size.Width);
        var w = double.IsInfinity(size.Width) ? Threshold : size.Width;
        var cw = wide ? (w - Gap) / 2 : w;
        double h = 0;
        foreach (UIElement c in InternalChildren)
        {
            c.Measure(new Size(cw, double.PositiveInfinity));
            h = wide ? Math.Max(h, c.DesiredSize.Height) : h + (h > 0 ? Gap : 0) + c.DesiredSize.Height;
        }
        return new Size(w, h);
    }

    protected override Size ArrangeOverride(Size size)
    {
        var wide = IsWide(size.Width);
        var cw = wide ? (size.Width - Gap) / 2 : size.Width;
        double x = 0, y = 0;
        foreach (UIElement c in InternalChildren)
        {
            c.Arrange(new Rect(x, y, Math.Max(0, cw), c.DesiredSize.Height));
            if (wide) x += cw + Gap;
            else y += c.DesiredSize.Height + Gap;
        }
        return size;
    }

    private bool IsWide(double w) => InternalChildren.Count > 1 && w >= Threshold;
}
