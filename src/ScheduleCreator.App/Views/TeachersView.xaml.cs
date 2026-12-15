using System.Windows.Data;
using ScheduleCreator.Core.Engine;
using ScheduleCreator.Core.Export;
using Ui = Wpf.Ui.Controls;

namespace ScheduleCreator.App.Views;

public partial class TeachersView : UserControl, IActivatable, IDisposable
{
    private ListCollectionView? _view;
    private bool _loading;

    public TeachersView()
    {
        InitializeComponent();
        LimitBox.ItemsSource = Lists.TeacherLimit;
        RowFocus.OnLastRow(Grid, () => Add(new Teacher()));
        S.DataChanged += OnData;
        UiKit.RowMenu<Teacher>(Grid, t =>
        [
            UiKit.Item(L.T("Показати розклад"), Ui.SymbolRegular.CalendarLtr24, () => S.OpenSchedule("teacher", t.Id), TimetableBuilder.TeacherPlaced(S.Project, t.Id) > 0),
            UiKit.Item(L.T("Замінити на іншого…"), Ui.SymbolRegular.ArrowSwap24, () => ReplaceFlow.Run(t.Id), S.Project.TeacherHours(t.Id) > 0),
            UiKit.Item(L.T("Дублювати"), Ui.SymbolRegular.Copy24, () => Duplicate(t)),
            new Separator(),
            UiKit.Item(L.T("Удалить"), Ui.SymbolRegular.Delete24, () => Delete(t)),
        ]);
    }

    private static AppState S => AppState.Instance;
    private Teacher? Current => Grid.SelectedItem as Teacher;

    public void Dispose() => S.DataChanged -= OnData;

    public void OnActivated()
    {
        // порядок — по имени на момент открытия: пока имя вводится, строка не прыгает
        var order = S.Project.Teachers.OrderBy(t => t.FullName, StringComparer.CurrentCulture).Select((t, i) => (t.Id, i)).ToDictionary(x => x.Id, x => x.i);
        _view = new ListCollectionView(S.Project.Teachers)
        {
            CustomSort = Comparer<object>.Create((a, b) =>
                order.GetValueOrDefault(((Teacher)a).Id, int.MaxValue).CompareTo(order.GetValueOrDefault(((Teacher)b).Id, int.MaxValue))),
        };
        ApplyFilter();
        Grid.ItemsSource = _view;
        Grid.SelectedItem = S.Project.FindTeacher(UiState.Teacher) ?? _view.Cast<Teacher>().FirstOrDefault();
        ShowDetails();
    }

    private void OnData(object? sender, string? prop)
    {
        if (!IsVisible || sender != Current || Current is null) return;
        if (prop == nameof(Teacher.FullName)) TeacherName.Text = Current.Display.Length > 0 ? Current.FullName : L.T("(без імені)");
        if (prop == nameof(Teacher.SubjectIds)) BuildChips(Current);
    }

    private void Layout_SizeChanged(object sender, SizeChangedEventArgs e)
    {
        // на узком окне подробности переезжают под список
        var wide = Layout.ActualWidth >= 700;
        ShortCol.Visibility = wide && Layout.ActualWidth < 960 ? Visibility.Collapsed : Visibility.Visible;
        LeftCol.Width = new GridLength(5, GridUnitType.Star);
        GapCol.Width = new GridLength(wide ? 12 : 0);
        RightCol.Width = wide ? new GridLength(4, GridUnitType.Star) : new GridLength(0);
        GapRow.Height = new GridLength(wide ? 0 : 10);
        BottomRow.Height = wide ? new GridLength(0) : new GridLength(1.3, GridUnitType.Star);
        System.Windows.Controls.Grid.SetColumn(DetailsBox, wide ? 2 : 0);
        System.Windows.Controls.Grid.SetRow(DetailsBox, wide ? 0 : 2);
    }

    private void ApplyFilter()
    {
        if (_view is null) return;
        var q = Search.Text?.Trim() ?? "";
        _view.Filter = q.Length == 0 ? null : o => o is Teacher t && (t.FullName + " " + t.ShortName).Contains(q, StringComparison.CurrentCultureIgnoreCase);
    }

    private void Search_TextChanged(object sender, TextChangedEventArgs e) => ApplyFilter();

    private void Grid_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (Current != null) UiState.Teacher = Current.Id;
        ShowDetails();
    }

    private void ShowDetails()
    {
        var t = Current;
        NoSelection.Visibility = t is null ? Visibility.Visible : Visibility.Collapsed;
        Details.Visibility = t is null ? Visibility.Collapsed : Visibility.Visible;
        var set = S.Project.Settings;
        BindAvail(t);
        if (t is null) return;

        var p = S.Project;
        _loading = true;
        TeacherName.Text = t.FullName.Length > 0 ? t.FullName : L.T("(без імені)");
        TeacherLoad.Text = L.F("Нагрузка: {0} ч. в неделю", TimetableBuilder.TeacherPlaced(p, t.Id));
        Notes.Text = t.Notes;
        LimitBox.SelectedValue = t.MaxLessonsPerDay;
        CanDuty.IsChecked = t.CanDuty;
        _loading = false;
        ShowLimit(t);
        BuildChips(t);

        var lessons = new List<string>();
        foreach (var it in p.Curriculum)
        {
            if (p.FindClass(it.ClassId) is not { } cls || p.IsByDay(it) || !p.IsMainOfJoint(it)) continue;
            if (it.TeacherId == t.Id)
                lessons.Add(L.F("{0} — {1}{2}: {3} ч.", p.ClassNames(it), p.FindSubject(it.SubjectId)?.Name, it.IsSplit ? L.T(" (1 гр.)") : "", it.HoursPerWeek));
            if (it.IsSplit && it.Group2TeacherId == t.Id)
                lessons.Add(L.F("{0} — {1} (2 гр.): {2} ч.", cls.Name, (p.FindSubject(it.Group2SubjectId) ?? p.FindSubject(it.SubjectId))?.Name, it.HoursPerWeek));
        }
        lessons.Sort(new NaturalComparer());
        foreach (var s in p.Subjects.Where(s => s.ByDay && s.DayTeacherIds.Contains(t.Id)))
            lessons.Add(L.F("{0} — відповідальна особа: {1}", s.Name, string.Join(", ", Enumerable.Range(0, set.DaysPerWeek).Where(d => s.DayTeacherIds[d] == t.Id).Select(d => Week.DayShort[d]))));
        foreach (var c in p.SortedClasses().Where(c => c.ClassTeacherId == t.Id)) lessons.Insert(0, L.F("Классный руководитель {0}", c.Name));
        Lessons.ItemsSource = lessons.Count > 0 ? lessons : [L.T("Пока не назначен ни на один урок — назначьте на странице «Учебный план».")];
    }

    private void BindAvail(Teacher? t)
    {
        var set = S.Project.Settings;
        Avail.Bind(t, set.DaysPerWeek, set.PeriodsPerDay, set.Bells);
    }

    private void ShowLimit(Teacher t)
    {
        var set = S.Project.Settings;
        var hours = S.Project.TeacherHours(t.Id);
        var free = Validator.FreeSlots(t, set.DaysPerWeek, set.PeriodsPerDay, t.MaxLessonsPerDay);
        LimitWarning.Visibility = hours > free ? Visibility.Visible : Visibility.Collapsed;
        LimitWarning.Text = t.MaxLessonsPerDay > 0
            ? L.F("{0} год не вміститься: за такого ліміту й вільного часу є місце лише для {1}.", hours, free)
            : L.F("{0} год не вміститься: вільних уроків на тиждень лише {1}.", hours, free);
    }

    private void Limit_Changed(object sender, SelectionChangedEventArgs e)
    {
        if (_loading || Current is not { } t || LimitBox.SelectedValue is not int n) return;
        t.MaxLessonsPerDay = n;
        ShowLimit(t);
    }

    private void CanDuty_Click(object sender, RoutedEventArgs e)
    {
        if (Current is not { } t) return;
        t.CanDuty = CanDuty.IsChecked == true;
        BindAvail(t);
    }

    // ------------------------------------------------------------------ предметы учителя

    private void BuildChips(Teacher t)
    {
        SubjectChips.Children.Clear();
        foreach (var s in S.Project.Subjects.Where(s => t.Teaches(s.Id)).OrderBy(s => s.Name, StringComparer.CurrentCulture))
        {
            var x = new Ui.Button { Content = "✕", Padding = new Thickness(4, 0, 4, 1), Margin = new Thickness(6, 0, -4, 0), FontSize = 11, Appearance = Ui.ControlAppearance.Transparent, BorderThickness = new Thickness(0), ToolTip = L.T("Прибрати предмет") };
            x.Click += (_, _) => RemoveSubject(t, s);
            var chip = new Border
            {
                CornerRadius = new CornerRadius(12), Padding = new Thickness(10, 3, 8, 3), Margin = new Thickness(0, 0, 6, 6), Background = ColorUtil.FromHex(s.Color),
                Child = new StackPanel { Orientation = Orientation.Horizontal, Children = { new TextBlock { Text = s.Name, Foreground = ColorUtil.FromHex("#1E293B"), VerticalAlignment = VerticalAlignment.Center }, x } },
            };
            x.Foreground = ColorUtil.FromHex("#475569");
            SubjectChips.Children.Add(chip);
        }
        var add = new Ui.Button { Content = L.T("+ предмет"), Padding = new Thickness(10, 3, 10, 3), Margin = new Thickness(0, 0, 0, 6) };
        add.Click += (_, _) => UiKit.Open(add, S.Project.Subjects.OrderBy(s => s.Name, StringComparer.CurrentCulture).Select(s =>
        {
            var m = new MenuItem { Header = s.Name, IsCheckable = true, IsChecked = t.Teaches(s.Id), StaysOpenOnClick = true };
            m.Click += (_, _) => { if (m.IsChecked) t.SetTeaches(s.Id, true); else RemoveSubject(t, s); };
            return (object)m;
        }));
        add.IsEnabled = S.Project.Subjects.Count > 0;
        SubjectChips.Children.Add(add);
    }

    private static void RemoveSubject(Teacher t, Subject s)
    {
        t.SetTeaches(s.Id, false);
        var hours = S.Project.Curriculum.Where(i => i.SubjectId == s.Id && i.TeacherId == t.Id || i.IsSplit && (i.Group2SubjectId ?? i.SubjectId) == s.Id && i.Group2TeacherId == t.Id).Sum(i => i.HoursPerWeek);
        if (hours > 0) S.Toast(L.F("У плані {0} ще веде «{1}» ({2} год): ці уроки залишилися.", t.Display, s.Name, hours), undo: true);
    }

    private void Notes_TextChanged(object sender, TextChangedEventArgs e)
    {
        if (!_loading && Current is { } t) t.Notes = Notes.Text;
    }

    private void ClearAvail_Click(object sender, RoutedEventArgs e)
    {
        Avail.SetAll(SlotState.Available);
        S.Toast(L.T("Обмеження за часом очищено."), undo: true);
    }

    // ------------------------------------------------------------------ строки

    private void Add_Click(object sender, RoutedEventArgs e) => Add(new Teacher());

    private void Add(Teacher t)
    {
        Search.Text = "";
        S.Project.Teachers.Add(t);
        Pages.FocusRow(Grid, t);
    }

    private void Duplicate(Teacher t) => Add(new Teacher
    {
        FullName = L.F("{0} (копія)", t.FullName), MaxLessonsPerDay = t.MaxLessonsPerDay, CanDuty = t.CanDuty, NoMorningDuty = [.. t.NoMorningDuty], NoEveningDuty = [.. t.NoEveningDuty],
        SubjectIds = [.. t.SubjectIds], Availability = t.Availability.Select(x => (int[])x.Clone()).ToArray(),
    });

    private void Delete_Click(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { DataContext: Teacher t }) Delete(t);
    }

    private static async void Delete(Teacher t)
    {
        var h = S.Project.TeacherHours(t.Id);
        if (h > 0 && !await Dialogs.Confirm(L.T("Удалить учителя?"),
                L.F("{0} будет удалён(а). У {1} ч. учебного плана не останется учителя.", t.FullName, h), L.T("Удалить"))) return;
        S.DeleteTeacher(t);
        S.Editor.Refresh();
        S.Toast(L.F("Учителя «{0}» видалено.", t.Display), undo: true);
    }
}
