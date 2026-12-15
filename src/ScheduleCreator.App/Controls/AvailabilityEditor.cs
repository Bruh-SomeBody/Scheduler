using System.Windows.Input;
using System.Windows.Media;

namespace ScheduleCreator.App.Controls;

/// <summary>
/// Сетка доступности учителя: щелчок — «не может» → «нежелательно» → «свободен».
/// Можно «закрашивать» протягиванием мыши; щелчок по дню или номеру урока меняет всю строку/столбец.
/// </summary>
public sealed class AvailabilityEditor : Grid
{
    private Teacher? _teacher;
    private int _days, _periods;
    private Border[,] _cells = new Border[0, 0];
    /// <summary>Строки «до уроков» и «после уроков» — только у тех, кто дежурит.</summary>
    private readonly Dictionary<(bool morning, int day), Border> _duty = [];
    private SlotState? _paint;

    public event Action? Changed;

    public AvailabilityEditor()
    {
        MouseLeftButtonUp += (_, _) => _paint = null;
        MouseLeave += (_, _) => _paint = null;
    }

    public void Bind(Teacher? teacher, int days, int periods, IList<BellPeriod> bells)
    {
        _teacher = teacher;
        _days = days;
        _periods = periods;
        Children.Clear();
        RowDefinitions.Clear();
        ColumnDefinitions.Clear();
        if (teacher is null) return;
        teacher.NormalizeGrid();

        ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(78) });
        for (var d = 0; d < days; d++) ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star), MinWidth = 40 });
        RowDefinitions.Add(new RowDefinition { Height = new GridLength(26) });
        for (var p = 0; p < periods; p++) RowDefinitions.Add(new RowDefinition { Height = new GridLength(32) });

        for (var d = 0; d < days; d++)
        {
            var day = d;
            var h = Header(Week.DayShort[d], L.T("Весь день: доступен / не может"));
            h.MouseLeftButtonDown += (_, e) => { ToggleDay(day); e.Handled = true; };
            SetColumn(h, d + 1);
            Children.Add(h);
        }
        _cells = new Border[days, periods];
        _duty.Clear();
        var top = teacher.CanDuty ? 2 : 1;
        if (teacher.CanDuty)
        {
            RowDefinitions.Insert(1, new RowDefinition { Height = new GridLength(30) });
            RowDefinitions.Add(new RowDefinition { Height = new GridLength(30) });
            AddDutyRow(true, 1);
            AddDutyRow(false, periods + 2);
        }
        for (var p = 0; p < periods; p++)
        {
            var per = p;
            var time = p < bells.Count ? bells[p].Display : "";
            var h = Header(L.F("{0} урок", p + 1), L.T("Этот урок всю неделю: доступен / не может"), time);
            h.MouseLeftButtonDown += (_, e) => { TogglePeriod(per); e.Handled = true; };
            SetRow(h, p + top);
            Children.Add(h);

            for (var d = 0; d < days; d++)
            {
                var (dd, pp) = (d, p);
                var cell = new Border
                {
                    CornerRadius = new CornerRadius(5),
                    Margin = new Thickness(2),
                    BorderThickness = new Thickness(1),
                    Cursor = Cursors.Hand,
                    Child = new TextBlock { FontSize = 11, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center },
                };
                cell.MouseLeftButtonDown += (_, e) =>
                {
                    _paint = Next(_teacher!.GetSlot(dd, pp));
                    Set(dd, pp, _paint.Value);
                    e.Handled = true;
                };
                cell.MouseEnter += (_, e) =>
                {
                    if (_paint is { } s && e.LeftButton == MouseButtonState.Pressed) Set(dd, pp, s);
                };
                cell.MouseRightButtonUp += (_, e) =>
                {
                    e.Handled = true;
                    OpenMenu(cell, dd, pp);
                };
                SetRow(cell, p + top);
                SetColumn(cell, d + 1);
                Children.Add(cell);
                _cells[d, p] = cell;
                Paint(d, p);
            }
        }
    }

    private void AddDutyRow(bool morning, int row)
    {
        var h = Header(morning ? L.T("до уроків") : L.T("після уроків"), morning
            ? L.T("Чи можна ставити вранішнє чергування. Клік змінює всі дні.") : L.T("Чи може залишатися на перевірку ДЗ. Клік змінює всі дні."));
        h.MouseLeftButtonDown += (_, e) =>
        {
            e.Handled = true;
            var off = Enumerable.Range(0, _days).All(d => _teacher!.DutyBlocked(morning, d));
            for (var d = 0; d < _days; d++) SetDuty(morning, d, !off);
        };
        SetRow(h, row);
        Children.Add(h);
        for (var d = 0; d < _days; d++)
        {
            var day = d;
            var cell = new Border
            {
                CornerRadius = new CornerRadius(5), Margin = new Thickness(2), BorderThickness = new Thickness(1), Cursor = Cursors.Hand,
                ToolTip = morning ? L.T("Вранішнє чергування") : L.T("Перевірка ДЗ після уроків"),
                Child = new TextBlock { FontSize = 11, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center },
            };
            cell.MouseLeftButtonDown += (_, e) => { e.Handled = true; SetDuty(morning, day, !_teacher!.DutyBlocked(morning, day)); };
            SetRow(cell, row);
            SetColumn(cell, d + 1);
            Children.Add(cell);
            _duty[(morning, d)] = cell;
            PaintDuty(morning, d);
        }
    }

    private void SetDuty(bool morning, int d, bool blocked)
    {
        if (_teacher is null || _teacher.DutyBlocked(morning, d) == blocked) return;
        _teacher.SetDutyBlocked(morning, d, blocked);
        if (_duty.ContainsKey((morning, d))) PaintDuty(morning, d);
        Changed?.Invoke();
    }

    private void PaintDuty(bool morning, int d)
    {
        var cell = _duty[(morning, d)];
        var tb = (TextBlock)cell.Child;
        if (_teacher!.DutyBlocked(morning, d))
        {
            cell.Background = ColorUtil.FromHex("#EF4444", 0xD0);
            cell.BorderBrush = ColorUtil.FromHex("#DC2626");
            tb.Text = L.T("не может");
            tb.Foreground = System.Windows.Media.Brushes.White;
            return;
        }
        cell.SetResourceReference(Border.BackgroundProperty, "SubtleFillColorTertiaryBrush");
        cell.SetResourceReference(Border.BorderBrushProperty, "ControlStrokeColorDefaultBrush");
        tb.Text = L.T("чергування");
        tb.SetResourceReference(TextBlock.ForegroundProperty, "TextFillColorTertiaryBrush");
    }

    private void OpenMenu(UIElement cell, int d, int p)
    {
        MenuItem State(string text, SlotState s) => UiKit.Plain(text, () => Set(d, p, s), _teacher!.GetSlot(d, p) == s);
        MenuItem Fill(string text, bool day) => UiKit.Plain(text, () =>
        {
            var s = _teacher!.GetSlot(d, p);
            if (day) for (var k = 0; k < _periods; k++) Set(d, k, s);
            else for (var k = 0; k < _days; k++) Set(k, p, s);
        });
        UiKit.Open(cell,
        [
            State(L.T("Не може"), SlotState.Unavailable), State(L.T("Небажано"), SlotState.Undesired), State(L.T("Вільний"), SlotState.Available),
            new Separator(),
            Fill(L.T("Те саме для всього дня"), true), Fill(L.T("Те саме для цього уроку щодня"), false),
        ]);
    }

    private static SlotState Next(SlotState s) => s switch
    {
        SlotState.Available => SlotState.Unavailable,
        SlotState.Unavailable => SlotState.Undesired,
        _ => SlotState.Available,
    };

    private Border Header(string text, string tip, string? sub = null)
    {
        var sp = new StackPanel { VerticalAlignment = VerticalAlignment.Center, HorizontalAlignment = HorizontalAlignment.Center };
        sp.Children.Add(new TextBlock { Text = text, FontWeight = FontWeights.SemiBold, FontSize = 12, HorizontalAlignment = HorizontalAlignment.Center });
        if (!string.IsNullOrEmpty(sub))
        {
            var t = new TextBlock { Text = sub, FontSize = 10, HorizontalAlignment = HorizontalAlignment.Center };
            t.SetResourceReference(TextBlock.ForegroundProperty, "TextFillColorTertiaryBrush");
            sp.Children.Add(t);
        }
        var b = new Border { Child = sp, Cursor = Cursors.Hand, ToolTip = tip, Background = System.Windows.Media.Brushes.Transparent, CornerRadius = new CornerRadius(4), Margin = new Thickness(2) };
        b.MouseEnter += (_, _) => b.SetResourceReference(Border.BackgroundProperty, "SubtleFillColorSecondaryBrush");
        b.MouseLeave += (_, _) => b.Background = System.Windows.Media.Brushes.Transparent;
        return b;
    }

    private void Set(int d, int p, SlotState s)
    {
        if (_teacher is null || _teacher.GetSlot(d, p) == s) return;
        _teacher.SetSlot(d, p, s);
        Paint(d, p);
        Changed?.Invoke();
    }

    private void ToggleDay(int d)
    {
        if (_teacher is null) return;
        var allOff = Enumerable.Range(0, _periods).All(p => _teacher.GetSlot(d, p) == SlotState.Unavailable);
        for (var p = 0; p < _periods; p++) Set(d, p, allOff ? SlotState.Available : SlotState.Unavailable);
    }

    private void TogglePeriod(int p)
    {
        if (_teacher is null) return;
        var allOff = Enumerable.Range(0, _days).All(d => _teacher.GetSlot(d, p) == SlotState.Unavailable);
        for (var d = 0; d < _days; d++) Set(d, p, allOff ? SlotState.Available : SlotState.Unavailable);
    }

    public void SetAll(SlotState s)
    {
        for (var d = 0; d < _days; d++)
            for (var p = 0; p < _periods; p++) Set(d, p, s);
        for (var d = 0; d < _days; d++)
        {
            SetDuty(true, d, s == SlotState.Unavailable);
            SetDuty(false, d, s == SlotState.Unavailable);
        }
    }

    private void Paint(int d, int p)
    {
        var cell = _cells[d, p];
        var tb = (TextBlock)cell.Child;
        switch (_teacher!.GetSlot(d, p))
        {
            case SlotState.Unavailable:
                cell.Background = ColorUtil.FromHex("#EF4444", 0xD0);
                cell.BorderBrush = ColorUtil.FromHex("#DC2626");
                tb.Text = L.T("не может");
                tb.Foreground = System.Windows.Media.Brushes.White;
                break;
            case SlotState.Undesired:
                cell.Background = ColorUtil.FromHex("#F59E0B", 0x90);
                cell.BorderBrush = ColorUtil.FromHex("#D97706");
                tb.Text = L.T("нежелательно");
                tb.Foreground = ColorUtil.FromHex("#422006");
                break;
            default:
                cell.SetResourceReference(Border.BackgroundProperty, "ControlFillColorDefaultBrush");
                cell.SetResourceReference(Border.BorderBrushProperty, "ControlStrokeColorDefaultBrush");
                tb.Text = "";
                break;
        }
    }
}
