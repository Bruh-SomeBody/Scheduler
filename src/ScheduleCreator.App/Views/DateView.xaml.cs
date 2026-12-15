using ScheduleCreator.Core.Data;
using System.Windows.Input;
using Microsoft.Win32;
using ScheduleCreator.Core.Engine;
using ScheduleCreator.Core.Export;
using Ui = Wpf.Ui.Controls;

namespace ScheduleCreator.App.Views;

public sealed record DateRow(DateOnly Date, int Count)
{
    public override string ToString() => L.F("{0}, {1:dd.MM.yyyy} — змін: {2}", DatePlanner.DayIndex(Date) is var d and >= 0 ? Week.DayShort[d] : L.T("Нд"), Date, Count);
}

/// <summary>Изменения на конкретную дату: отмены, замены, другие занятия и отработки.</summary>
public partial class DateView : UserControl, IDisposable
{
    private const string DebtFormat = "ScheduleCreator.Debt";
    private bool _loading;
    private Point _dragStart;
    private MakeupDebt? _pressed;

    public DateView()
    {
        InitializeComponent();
        UiKit.RowMenu<MakeupDebt>(Debts, d =>
        [
            UiKit.Item(L.T("Перейти до дня скасування"), Ui.SymbolRegular.CalendarLtr24, () => { UiState.Date = d.Cancel.Date; Render(); }),
            UiKit.Item(L.T("Не відпрацьовувати"), Ui.SymbolRegular.Dismiss24, () => { d.Cancel.NeedsMakeup = false; Changed(L.T("Урок прибрано зі списку відпрацювань.")); }),
            UiKit.Item(L.T("Повернути урок як було"), Ui.SymbolRegular.ArrowUndo24, () => { DatePlanner.Remove(P, d.Cancel); Changed(L.T("Урок повернуто.")); }),
        ]);
    }

    private static AppState S => AppState.Instance;
    private static Project P => S.Project;
    private static DateOnly Date => UiState.Date;
    private MakeupDebt? Selected => Debts.SelectedItem as MakeupDebt;

    public void Dispose() { }

    public void Render()
    {
        _loading = true;
        Picker.SelectedDate = Date.ToDateTime(TimeOnly.MinValue);
        var keep = Selected?.Cancel.Id;
        var debts = DatePlanner.Debts(P);
        Debts.ItemsSource = debts;
        Debts.SelectedItem = debts.FirstOrDefault(d => d.Cancel.Id == keep);
        DebtTitle.Text = debts.Count == 0 ? L.T("До відпрацювання") : L.F("До відпрацювання ({0})", debts.Count);
        DebtEmpty.Visibility = debts.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        var dates = P.DateChanges.GroupBy(c => c.Date).OrderBy(g => g.Key).Select(g => new DateRow(g.Key, g.Count())).ToList();
        DateList.ItemsSource = dates;
        DateList.SelectedItem = dates.FirstOrDefault(d => d.Date == Date);
        _loading = false;
        RenderBoard();
    }

    private void Scroll_SizeChanged(object sender, SizeChangedEventArgs e)
    {
        SideCol.Width = new GridLength(ActualWidth < 900 ? 210 : 270);
        FitBoard();
    }

    private void FitBoard() => Board.Width = Math.Max(72 + 94 * P.Classes.Count, Math.Max(0, Scroll.ActualWidth - 18));

    private void RenderBoard()
    {
        FitBoard();
        Board.Children.Clear();
        Board.RowDefinitions.Clear();
        Board.ColumnDefinitions.Clear();
        var day = DatePlanner.DayIndex(Date);
        DayName.Text = day < 0 ? L.T("Неділя") : Week.DayNames[day];
        Empty.Visibility = day < 0 ? Visibility.Visible : Visibility.Collapsed;
        ConflictBox.Visibility = Visibility.Collapsed;
        if (day < 0) return;

        var lessons = DatePlanner.Build(P, Date);
        var conflicts = DatePlanner.Conflicts(P, lessons);
        ConflictBox.Visibility = conflicts.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        ConflictText.Text = string.Join("\n", conflicts.Select(x => "⛔ " + x));

        // после обычных уроков оставляем место для отработок
        var periods = Math.Clamp(Math.Max(DatePlanner.Periods(P, lessons), P.Settings.PeriodsPerDay + 2), 1, Week.MaxPeriods);
        var classes = P.SortedClasses().ToList();
        Board.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(72) });
        foreach (var _ in classes) Board.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star), MinWidth = 94 });
        Board.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        for (var i = 0; i < classes.Count; i++)
        {
            var c = classes[i];
            var h = new TextBlock { Text = c.Name, FontWeight = FontWeights.Bold, HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(0, 0, 0, 6), Background = System.Windows.Media.Brushes.Transparent };
            h.MouseRightButtonUp += (_, e) =>
            {
                e.Handled = true;
                UiKit.Open(h,
                [
                    UiKit.Item(L.F("Скасувати всі уроки {0} цього дня", c.Name), Ui.SymbolRegular.CalendarCancel24, () => CancelAll(c), lessons.Any(x => x.ClassId == c.Id && x.State == DayLessonState.Normal)),
                    UiKit.Item(L.F("Повернути {0} звичайний розклад", c.Name), Ui.SymbolRegular.ArrowUndo24, () => Reset(c), P.DateChanges.Any(x => x.Date == Date && x.ClassId == c.Id)),
                ]);
            };
            Put(h, 0, i + 1);
        }
        for (var p = 0; p < periods; p++)
        {
            Board.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto, MinHeight = 50 });
            var bell = p < P.Settings.Bells.Count ? P.Settings.Bells[p].Display : "";
            var t = new TextBlock { Text = bell, FontSize = 10, HorizontalAlignment = HorizontalAlignment.Center };
            t.SetResourceReference(TextBlock.ForegroundProperty, "TextFillColorSecondaryBrush");
            Put(new StackPanel { VerticalAlignment = VerticalAlignment.Center, Children = { new TextBlock { Text = (p + 1).ToString(), FontSize = 16, FontWeight = FontWeights.Bold, HorizontalAlignment = HorizontalAlignment.Center }, t } }, p + 1, 0);
            for (var i = 0; i < classes.Count; i++) Put(BuildCell(lessons, classes[i], p), p + 1, i + 1);
        }
    }

    private void Put(UIElement e, int row, int col)
    {
        Grid.SetRow(e, row);
        Grid.SetColumn(e, col);
        Board.Children.Add(e);
    }

    private static string Who(DayLesson x) => string.Join(", ", x.TeacherIds.Select(t => TimetableBuilder.ShortName(P.FindTeacher(t))).Concat(x.RoomIds.Select(r => P.FindRoom(r)?.Name)).Where(s => !string.IsNullOrEmpty(s)));

    private Border BuildCell(List<DayLesson> lessons, SchoolClass c, int period)
    {
        var here = lessons.Where(x => x.ClassId == c.Id && x.Period == period).OrderBy(x => x.Active).ToList();
        var main = here.LastOrDefault();
        var panel = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
        foreach (var x in here)
        {
            var color = x.Active ? ColorUtil.FromHex("#1E293B") : ColorUtil.FromHex("#94A3B8");
            panel.Children.Add(new TextBlock { Text = x.Title, FontWeight = FontWeights.SemiBold, FontSize = 12, TextTrimming = TextTrimming.CharacterEllipsis, Foreground = color, TextDecorations = x.Active ? null : TextDecorations.Strikethrough });
            var mark = x.State switch
            {
                DayLessonState.Cancelled => L.T("скасовано"), DayLessonState.Substituted => L.T("заміна"),
                DayLessonState.Makeup => L.T("відпрацювання"), DayLessonState.Extra => L.T("додатково"), DayLessonState.Activity => L.T("інше заняття"), _ => "",
            };
            var sub = string.Join(" · ", new[] { x.Active ? Who(x) : "", mark }.Where(s => s.Length > 0));
            if (sub.Length > 0) panel.Children.Add(new TextBlock { Text = sub, FontSize = 10.5, TextTrimming = TextTrimming.CharacterEllipsis, Foreground = x.Active ? ColorUtil.FromHex("#475569") : color });
        }
        var box = new Border { CornerRadius = new CornerRadius(5), Margin = new Thickness(1.5), Padding = new Thickness(6, 3, 4, 3), Child = panel, AllowDrop = true, Cursor = Cursors.Hand };
        if (main is { Active: true }) box.Background = ColorUtil.FromHex(main.Subject?.Color ?? "#E6E9EC");
        else box.SetResourceReference(Border.BackgroundProperty, "SubtleFillColorSecondaryBrush");
        if (here.Any(x => x.State != DayLessonState.Normal))
        {
            box.BorderBrush = ColorUtil.FromHex(here.Any(x => x.Active && x.State != DayLessonState.Normal) ? "#7C3AED" : "#EF4444");
            box.BorderThickness = new Thickness(2);
        }
        if (here.Count > 0) box.ToolTip = string.Join("\n", here.Select(x => $"{x.Title} — {Who(x)}"));

        // выбранная отработка: куда её можно поставить
        if (Selected is { } debt && debt.Cancel.ClassId == c.Id)
        {
            var why = DatePlanner.Blocker(P, lessons, Date, c.Id, period, debt.Cancel.TeacherId, debt.Cancel.RoomId);
            box.ToolTip = why ?? L.T("Можна поставити");
            if (main is not { Active: true }) box.Background = ColorUtil.FromHex(why is null ? "#22C55E" : "#EF4444", 0x55);
        }

        box.MouseLeftButtonUp += (_, _) =>
        {
            if (Selected is { } d && d.Cancel.ClassId == c.Id && main is not { Active: true }) PlaceDebt(d, c.Id, period);
            else OpenMenu(box, lessons, c, period, main);
        };
        box.MouseRightButtonUp += (_, e) => { e.Handled = true; OpenMenu(box, lessons, c, period, main); };
        box.DragOver += (_, e) =>
        {
            e.Effects = e.Data.GetData(DebtFormat) is MakeupDebt d && d.Cancel.ClassId == c.Id ? DragDropEffects.Move : DragDropEffects.None;
            e.Handled = true;
        };
        box.Drop += (_, e) => { if (e.Data.GetData(DebtFormat) is MakeupDebt d) Dispatcher.BeginInvoke(() => PlaceDebt(d, c.Id, period)); };
        return box;
    }

    // ------------------------------------------------------------------ меню клетки

    private void OpenMenu(UIElement at, List<DayLesson> lessons, SchoolClass c, int period, DayLesson? les)
    {
        var items = new List<object>();
        if (les is { State: DayLessonState.Normal or DayLessonState.Substituted })
        {
            items.Add(UiKit.Item(L.T("Скасувати й відпрацювати потім"), Ui.SymbolRegular.CalendarCancel24, () => Cancel(les, true)));
            items.Add(UiKit.Item(L.T("Скасувати без відпрацювання"), Ui.SymbolRegular.Dismiss24, () => Cancel(les, false)));
            items.Add(UiKit.Sub(L.T("Замінити вчителя"), Ui.SymbolRegular.PersonSwap24, FreeTeachers(lessons, c, period, les.Subject?.Id, les.Change)
                .Select(x => TeacherItem(x, () => Substitute(les, x.t)))));
            items.Add(UiKit.Item(L.T("Поставити інше заняття…"), Ui.SymbolRegular.Star24, () => Activity(c, period, les)));
        }
        else if (les is null or { Active: false })
        {
            var debts = DatePlanner.Debts(P).Where(d => d.Cancel.ClassId == c.Id).ToList();
            items.Add(UiKit.Sub(L.T("Поставити відпрацювання"), Ui.SymbolRegular.ArrowRepeatAll24, debts.Select(d =>
            {
                var why = DatePlanner.Blocker(P, lessons, Date, c.Id, period, d.Cancel.TeacherId, d.Cancel.RoomId);
                var m = UiKit.Plain(d.Title + " · " + d.Sub, () => PlaceDebt(d, c.Id, period));
                m.ToolTip = why;
                m.IsEnabled = why is null;
                return (object)m;
            })));
            items.Add(UiKit.Item(L.T("Додатковий урок…"), Ui.SymbolRegular.Add24, () => Extra(lessons, c, period)));
            items.Add(UiKit.Item(L.T("Інше заняття (тренінг, екскурсія)…"), Ui.SymbolRegular.Star24, () => Activity(c, period, null)));
        }
        if (les?.Change is { } change)
        {
            if (items.Count > 0) items.Add(new Separator());
            items.Add(UiKit.Item(les.State is DayLessonState.Cancelled or DayLessonState.Substituted ? L.T("Повернути як було") : L.T("Прибрати це заняття"), Ui.SymbolRegular.ArrowUndo24, () =>
            {
                DatePlanner.Remove(P, change);
                Changed(L.T("Зміну прибрано."));
            }));
        }
        UiKit.Open(at, items);
    }

    /// <summary>Кто свободен на этом уроке: сначала те, кто ведёт предмет, затем работающие в этот день.</summary>
    private static IEnumerable<(Teacher t, bool teaches)> FreeTeachers(List<DayLesson> lessons, SchoolClass c, int period, Guid? subject, DateChange? ignore) =>
        P.SortedTeachers()
            .Where(t => DatePlanner.Blocker(P, lessons.Where(x => x.ClassId != c.Id || x.Period != period).ToList(), Date, c.Id, period, t.Id, null, ignore) is null)
            .Select(t => (t, teaches: subject is { } s && t.Teaches(s), works: lessons.Any(x => x.Active && x.TeacherIds.Contains(t.Id))))
            .OrderByDescending(x => x.teaches).ThenByDescending(x => x.works).Select(x => (x.t, x.teaches));

    private static object TeacherItem((Teacher t, bool teaches) x, Action click)
    {
        var m = UiKit.Plain(x.t.Display, click);
        if (x.teaches) { m.FontWeight = FontWeights.SemiBold; m.InputGestureText = L.T("веде цей предмет"); }
        return m;
    }

    private void Cancel(DayLesson les, bool makeup)
    {
        DatePlanner.Cancel(P, Date, les, makeup);
        Changed(makeup ? L.T("Урок скасовано, він чекає на відпрацювання.") : L.T("Урок скасовано."));
    }

    private void Substitute(DayLesson les, Teacher t)
    {
        // общий урок ведёт один человек — замена сразу у всех его классов
        var all = les.Item?.JointId is { } j
            ? DatePlanner.Build(P, Date).Where(x => x.Item?.JointId == j && x.Unit == les.Unit && x.Period == les.Period && x.State is DayLessonState.Normal or DayLessonState.Substituted && x.Item?.JointId == j && x.Period == les.Period).ToList()
            : [les];
        foreach (var one in all)
        {
        DatePlanner.Remove(P, one.Change);
        P.DateChanges.Add(new DateChange
        {
            Date = Date, Kind = DateChangeKind.Substitute, ClassId = one.ClassId, Period = one.Period, ItemId = one.Item?.Id, Unit = one.Unit,
            SubjectId = les.Subject?.Id, TeacherId = t.Id, RoomId = les.RoomIds.Count > 0 ? les.RoomIds[0] : RoomPlan.Usual(P, new RoomSlot(new CurriculumItem(), 1, les.Subject?.Id ?? Guid.Empty, t.Id)),
        });
        }
        Changed(L.F("{0} замінює на цьому уроці.", t.Display));
    }

    private async void Activity(SchoolClass c, int period, DayLesson? les)
    {
        var name = new Ui.TextBox { PlaceholderText = L.T("Наприклад, психологічний тренінг"), ClearButtonEnabled = false, MinWidth = 340 };
        name.Loaded += (_, _) => name.Focus();
        var pick = new ClassPick(P.SortedClasses(), L.T("Для яких класів:")) { Margin = new Thickness(0, 10, 0, 0) };
        foreach (var b in pick.Children.OfType<WrapPanel>().Single().Children.OfType<CheckBox>()) b.IsChecked = (string)b.Content == c.Name;
        var makeup = new CheckBox { Content = L.T("Уроки, які через це випадуть, відпрацювати потім"), IsChecked = true, Margin = new Thickness(0, 8, 0, 0) };
        if (!await Dialogs.Confirm(L.F("Інше заняття: {0} урок", period + 1), new StackPanel { Children = { name, pick, makeup } }, L.T("Поставити"))) return;
        if (name.Text.Trim().Length == 0 || pick.Selected.Count == 0) return;
        var lessons = DatePlanner.Build(P, Date);
        foreach (var id in pick.Selected)
        {
            foreach (var x in lessons.Where(x => x.ClassId == id && x.Period == period && x.Active).ToList())
                if (x.Item != null) DatePlanner.Cancel(P, Date, x, makeup.IsChecked == true);
                else DatePlanner.Remove(P, x.Change);
            P.DateChanges.Add(new DateChange { Date = Date, Kind = DateChangeKind.Activity, ClassId = id, Period = period, Text = name.Text.Trim() });
        }
        Changed(L.T("Заняття поставлено."));
    }

    private async void Extra(List<DayLesson> lessons, SchoolClass c, int period)
    {
        var subject = new Picker { Kind = PickKind.Subject, MinWidth = 300 };
        var teacher = new Picker { Kind = PickKind.Teacher, MinWidth = 300 };
        var room = new Picker { Kind = PickKind.Room, MinWidth = 300 };
        subject.Picked += id =>
        {
            teacher.SubjectId = id;
            // обычный учитель этого предмета у класса
            if (P.Curriculum.FirstOrDefault(i => i.ClassId == c.Id && i.SubjectId == id) is { } it) teacher.Value = it.TeacherId;
            room.Value = P.Curriculum.FirstOrDefault(i => i.ClassId == c.Id && i.SubjectId == id)?.RoomId ?? RoomPlan.Usual(P, new RoomSlot(new CurriculumItem(), 1, id ?? Guid.Empty, teacher.Value));
        };
        var body = new StackPanel
        {
            Children =
            {
                new TextBlock { Text = L.T("Предмет") }, subject, new TextBlock { Text = L.T("Учитель"), Margin = new Thickness(0, 6, 0, 0) }, teacher,
                new TextBlock { Text = L.T("Аудиторія"), Margin = new Thickness(0, 6, 0, 0) }, room,
            },
        };
        if (!await Dialogs.Confirm(L.F("Додатковий урок: {0}, {1} урок", c.Name, period + 1), body, L.T("Поставити")) || subject.Value is null) return;
        if (DatePlanner.Blocker(P, lessons, Date, c.Id, period, teacher.Value, room.Value) is { } why && !await Dialogs.Confirm(L.T("Вийде накладка"), why + "\n\n" + L.T("Усе одно поставити?"), L.T("Поставити"))) return;
        P.DateChanges.Add(new DateChange { Date = Date, Kind = DateChangeKind.Extra, ClassId = c.Id, Period = period, SubjectId = subject.Value, TeacherId = teacher.Value, RoomId = room.Value });
        Changed(L.T("Додатковий урок поставлено. У тижневі години він не входить."));
    }

    private async void PlaceDebt(MakeupDebt d, Guid classId, int period)
    {
        if (d.Cancel.ClassId != classId) return;
        var why = DatePlanner.Blocker(P, DatePlanner.Build(P, Date), Date, classId, period, d.Cancel.TeacherId, d.Cancel.RoomId);
        if (why != null && !await Dialogs.Confirm(L.T("Вийде накладка"), why + "\n\n" + L.T("Усе одно поставити?"), L.T("Поставити"))) return;
        P.DateChanges.Add(new DateChange
        {
            Date = Date, Kind = DateChangeKind.Extra, ClassId = classId, Period = period, SubjectId = d.Cancel.SubjectId, TeacherId = d.Cancel.TeacherId,
            RoomId = d.Cancel.RoomId, Text = d.Cancel.Text, MakeupOf = d.Cancel.Id,
        });
        Changed(L.F("Відпрацювання поставлено: {0}.", d.Title));
    }

    private void CancelAll(SchoolClass c)
    {
        foreach (var x in DatePlanner.Build(P, Date).Where(x => x.ClassId == c.Id && x.State is DayLessonState.Normal or DayLessonState.Substituted).Where(x => x.ClassId == c.Id).ToList()) DatePlanner.Cancel(P, Date, x, true);
        Changed(L.T("Уроки скасовано, вони чекають на відпрацювання."));
    }

    private void Reset(SchoolClass c)
    {
        foreach (var x in P.DateChanges.Where(x => x.Date == Date && x.ClassId == c.Id).ToList()) DatePlanner.Remove(P, x);
        Changed(L.T("Звичайний розклад повернуто."));
    }

    private void Changed(string text)
    {
        S.MarkDirty();
        S.Toast(text, undo: true);
        Render();
    }

    // ------------------------------------------------------------------ дата и отработки

    private void Date_Changed(object? sender, SelectionChangedEventArgs e)
    {
        if (_loading || Picker.SelectedDate is not { } d) return;
        UiState.Date = DateOnly.FromDateTime(d);
        Render();
    }

    private void Prev_Click(object sender, RoutedEventArgs e) => Step(-1);
    private void Next_Click(object sender, RoutedEventArgs e) => Step(1);

    private void Step(int dir)
    {
        do UiState.Date = UiState.Date.AddDays(dir); while (UiState.Date.DayOfWeek == DayOfWeek.Sunday);
        Render();
    }

    private void DateList_Changed(object sender, SelectionChangedEventArgs e)
    {
        if (_loading || DateList.SelectedItem is not DateRow r) return;
        UiState.Date = r.Date;
        Dispatcher.BeginInvoke(Render);
    }

    private void Debt_Selected(object sender, SelectionChangedEventArgs e) { if (!_loading) RenderBoard(); }

    private void Debt_Down(object sender, MouseButtonEventArgs e)
    {
        _pressed = (e.OriginalSource as FrameworkElement)?.DataContext as MakeupDebt;
        _dragStart = e.GetPosition(this);
    }

    private void Debt_Move(object sender, MouseEventArgs e)
    {
        if (_pressed is not { } d || e.LeftButton != MouseButtonState.Pressed) return;
        var pt = e.GetPosition(this);
        if (Math.Abs(pt.X - _dragStart.X) < 5 && Math.Abs(pt.Y - _dragStart.Y) < 5) return;
        _pressed = null;
        Debts.SelectedItem = d;
        DragDrop.DoDragDrop(Debts, new DataObject(DebtFormat, d), DragDropEffects.Move);
    }

    // ------------------------------------------------------------------ печать

    private async void Pdf_Click(object sender, RoutedEventArgs e) => await Export("PDF (*.pdf)|*.pdf", ".pdf", DateExporter.Pdf);
    private async void Excel_Click(object sender, RoutedEventArgs e) => await Export(L.T("Книга Excel (*.xlsx)|*.xlsx"), ".xlsx", DateExporter.Excel);

    private static async Task Export(string filter, string ext, Action<Project, IEnumerable<DateOnly>, string> write)
    {
        var dlg = new SaveFileDialog { Filter = filter, DefaultExt = ext, FileName = L.F("Розклад {0:dd.MM.yyyy}", Date) + ext };
        if (dlg.ShowDialog(Application.Current.MainWindow) != true) return;
        await ExportView.TryWrite(() => write(P, [Date], dlg.FileName), dlg.FileName);
    }
}
