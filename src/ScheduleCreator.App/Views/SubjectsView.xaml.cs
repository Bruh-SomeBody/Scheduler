using ScheduleCreator.Core.Data;
using Ui = Wpf.Ui.Controls;

namespace ScheduleCreator.App.Views;

public partial class SubjectsView : UserControl, IActivatable, IDisposable
{
    private readonly HashSet<Guid> _fresh = [];

    public SubjectsView()
    {
        InitializeComponent();
        RowFocus.OnLastRow(Grid, () => Add_Click(Grid, new RoutedEventArgs()));
        S.DataChanged += OnData;
        UiKit.RowMenu<Subject>(Grid, s =>
        [
            UiKit.Item(L.T("Де використовується"), Ui.SymbolRegular.Search24, () => ShowUsage(s)),
            UiKit.Item(L.T("Дублювати"), Ui.SymbolRegular.Copy24, () => Duplicate(s)),
            UiKit.Sub(L.T("Група схожих предметів"), Ui.SymbolRegular.Group24, GroupMenu(s)),
            new Separator(),
            UiKit.Item(L.T("Удалить"), Ui.SymbolRegular.Delete24, () => Delete(s)),
        ]);
    }

    private static AppState S => AppState.Instance;

    public void Dispose() => S.DataChanged -= OnData;

    public void OnActivated()
    {
        var keep = Grid.SelectedItem;
        Grid.ItemsSource = S.Project.Subjects;
        Grid.Items.Refresh();
        Grid.SelectedItem = keep ?? S.Project.Subjects.FirstOrDefault(s => s.ByDay);
        ShowDays();
        ShowGroups();
    }

    // ------------------------------------------------------------------ группы

    private IEnumerable<object> GroupMenu(Subject s)
    {
        yield return UiKit.Plain(L.T("без групи"), () => SetGroup(s, null), s.GroupId is null);
        foreach (var g in S.Project.SubjectGroups) yield return UiKit.Plain(g.Name, () => SetGroup(s, g), s.GroupId == g.Id);
        yield return UiKit.Plain(L.T("+ Нова група"), () => AddGroup(s.Name, [s]));
    }

    private void SetGroup(Subject s, SubjectGroup? g)
    {
        s.GroupId = g?.Id;
        ShowGroups();
    }

    private void AddGroup(string name, List<Subject> subjects)
    {
        var g = new SubjectGroup { Name = name };
        S.Project.SubjectGroups.Add(g);
        foreach (var s in subjects) s.GroupId = g.Id;
        ShowGroups();
    }

    private void NewGroup_Click(object sender, RoutedEventArgs e) => AddGroup(L.F("Група {0}", S.Project.SubjectGroups.Count + 1), []);

    private void ShowGroups()
    {
        var p = S.Project;
        Hints.Children.Clear();
        foreach (var h in KinFinder.Suggest(p))
        {
            var text = new TextBlock { Text = L.F("Схожі предмети: {0}. Об'єднати, щоб не збиралися по три за день?", string.Join(", ", h.Subjects.Select(s => s.Name))), TextWrapping = TextWrapping.Wrap, VerticalAlignment = VerticalAlignment.Center };
            var yes = new Ui.Button { Content = L.T("Об'єднати"), Appearance = Ui.ControlAppearance.Primary, Padding = new Thickness(10, 3, 10, 3), Margin = new Thickness(10, 0, 0, 0) };
            yes.Click += (_, _) => AddGroup(h.Name, h.Subjects);
            var no = new Ui.Button { Content = L.T("Не пропонувати"), Padding = new Thickness(10, 3, 10, 3), Margin = new Thickness(6, 0, 0, 0) };
            no.Click += (_, _) => { p.Settings.HideKinHint = true; ShowGroups(); };
            var row = new DockPanel { Margin = new Thickness(0, 8, 0, 0) };
            DockPanel.SetDock(no, Dock.Right);
            DockPanel.SetDock(yes, Dock.Right);
            row.Children.Add(no);
            row.Children.Add(yes);
            row.Children.Add(text);
            Hints.Children.Add(row);
        }
        Groups.Children.Clear();
        foreach (var g in p.SubjectGroups) Groups.Children.Add(GroupCard(g));
    }

    private Border GroupCard(SubjectGroup g)
    {
        var p = S.Project;
        var name = new Ui.TextBox { Text = g.Name, PlaceholderText = L.T("Назва групи"), ClearButtonEnabled = false, MinWidth = 150, MaxWidth = 220, Padding = new Thickness(8, 3, 8, 3) };
        name.TextChanged += (_, _) => g.Name = name.Text;
        var max = new ComboBox { ItemsSource = Lists.Range(1, 5), SelectedItem = g.MaxPerDay, MinWidth = 62, Padding = new Thickness(8, 3, 8, 3), Margin = new Thickness(6, 0, 6, 0) };
        max.SelectionChanged += (_, _) => { if (max.SelectedItem is int n) g.MaxPerDay = n; };
        var delete = new Ui.Button { Appearance = Ui.ControlAppearance.Transparent, BorderThickness = new Thickness(0), Padding = new Thickness(5), Icon = new Ui.SymbolIcon { Symbol = Ui.SymbolRegular.Delete24 }, ToolTip = L.T("Розформувати групу"), Margin = new Thickness(6, 0, 0, 0) };
        delete.Click += (_, _) =>
        {
            foreach (var s in p.Subjects.Where(s => s.GroupId == g.Id)) s.GroupId = null;
            p.SubjectGroups.Remove(g);
            ShowGroups();
            S.Toast(L.F("Групу «{0}» розформовано, предмети залишилися.", g.Name), undo: true);
        };
        TextBlock T(string t) => new() { Text = t, VerticalAlignment = VerticalAlignment.Center };
        var head = new StackPanel { Orientation = Orientation.Horizontal, Children = { name, new FrameworkElement { Width = 10 }, T(L.T("не більше")), max, T(L.T("уроків на день")), delete } };

        var chips = new WrapPanel { Margin = new Thickness(0, 7, 0, 0) };
        foreach (var s in p.Subjects.Where(s => s.GroupId == g.Id)) chips.Children.Add(Chip(s));
        var add = new Ui.Button { Content = L.T("+ предмет"), Padding = new Thickness(10, 2, 10, 2) };
        add.Click += (_, _) => UiKit.Open(add, p.Subjects.OrderBy(s => s.Name, StringComparer.CurrentCulture).Select(s =>
        {
            // предмет состоит только в одной группе
            var other = s.GroupId is { } id && id != g.Id ? p.SubjectGroups.FirstOrDefault(x => x.Id == id)?.Name : null;
            var m = new MenuItem { Header = (other is null ? s.Name : $"{s.Name} ({other})").Replace("_", "__"), IsCheckable = true, IsChecked = s.GroupId == g.Id, StaysOpenOnClick = true };
            m.Click += (_, _) => { s.GroupId = m.IsChecked ? g.Id : null; ShowGroupsLater(); };
            return (object)m;
        }));
        chips.Children.Add(add);
        var box = new Border { Padding = new Thickness(10, 8, 8, 6), Margin = new Thickness(0, 6, 10, 2), CornerRadius = new CornerRadius(7), BorderThickness = new Thickness(1), MaxWidth = 560, Child = new StackPanel { Children = { head, chips } } };
        box.SetResourceReference(Border.BackgroundProperty, "ControlFillColorDefaultBrush");
        box.SetResourceReference(Border.BorderBrushProperty, "ControlStrokeColorDefaultBrush");
        return box;
    }

    private Border Chip(Subject s)
    {
        var x = new Ui.Button { Content = "✕", Padding = new Thickness(4, 0, 4, 1), Margin = new Thickness(6, 0, -4, 0), FontSize = 11, Appearance = Ui.ControlAppearance.Transparent, BorderThickness = new Thickness(0), Foreground = ColorUtil.FromHex("#475569"), ToolTip = L.T("Прибрати з групи") };
        x.Click += (_, _) => SetGroup(s, null);
        return new Border
        {
            CornerRadius = new CornerRadius(12), Padding = new Thickness(10, 2, 8, 2), Margin = new Thickness(0, 0, 6, 4), Background = ColorUtil.FromHex(s.Color),
            Child = new StackPanel { Orientation = Orientation.Horizontal, Children = { new TextBlock { Text = s.Name, Foreground = ColorUtil.FromHex("#1E293B"), VerticalAlignment = VerticalAlignment.Center }, x } },
        };
    }

    /// <summary>Пока меню открыто, карточку не пересоздаём: закрылось — обновляем.</summary>
    private void ShowGroupsLater()
    {
        if (UiKit.LastMenu is not { IsOpen: true } m) { ShowGroups(); return; }
        if (m.Tag is true) return;
        m.Tag = true;
        m.Closed += (_, _) => ShowGroups();
    }

    private void OnData(object? sender, string? prop)
    {
        if (sender is not Subject s) return;
        if (prop == nameof(Subject.Name) && _fresh.Contains(s.Id))
        {
            // у нового предмета сложность и пары подбираются по названию, пока человек его вводит
            s.Difficulty = Norms.GuessDifficulty(s.Name) ?? 5;
            s.AllowTwicePerDay = !Norms.UsuallySingle(s.Name);
        }
        if (prop == nameof(Subject.Difficulty) && Grid.IsKeyboardFocusWithin && System.Windows.Input.Keyboard.FocusedElement is ComboBox or ComboBoxItem) _fresh.Remove(s.Id);
        if (prop == nameof(Subject.Name) && IsVisible) Dispatcher.BeginInvoke(System.Windows.Threading.DispatcherPriority.Background, ShowGroups);
        if (prop == nameof(Subject.ByDay))
        {
            Grid.SelectedItem = s;
            ShowDays();
        }
    }

    private void Grid_SelectionChanged(object sender, SelectionChangedEventArgs e) => ShowDays();

    /// <summary>Выбор ответственных по дням для выделенного предмета.</summary>
    private void ShowDays()
    {
        DayPickers.Children.Clear();
        if (Grid.SelectedItem is not Subject { ByDay: true } s)
        {
            DayPanel.Visibility = Visibility.Collapsed;
            return;
        }
        DayPanel.Visibility = Visibility.Visible;
        DayTitle.Text = L.F("{0}: відповідальні за днями", s.Name);
        for (var d = 0; d < S.Project.Settings.DaysPerWeek; d++)
        {
            var day = d;
            var pick = new Picker { Kind = PickKind.Teacher, Value = s.DayTeacherIds[d], Width = 190 };
            pick.Picked += id => s.SetDayTeacher(day, id);
            DayPickers.Children.Add(new StackPanel
            {
                Margin = new Thickness(0, 0, 10, 4),
                Children = { new TextBlock { Text = Week.DayNames[d], FontSize = 12, Margin = new Thickness(3, 0, 0, 2) }, pick },
            });
        }
    }

    private void Add_Click(object sender, RoutedEventArgs e)
    {
        var s = S.NewSubject("");
        _fresh.Add(s.Id);
        S.Project.Subjects.Add(s);
        Pages.FocusRow(Grid, s);
    }

    private void Duplicate(Subject s)
    {
        var copy = new Subject
        {
            Name = L.F("{0} (копія)", s.Name), ShortName = s.ShortName, Difficulty = s.Difficulty, Color = s.Color,
            AllowTwicePerDay = s.AllowTwicePerDay, ByDay = s.ByDay, DayTeacherIds = [.. s.DayTeacherIds], GroupId = s.GroupId,
        };
        S.Project.Subjects.Add(copy);
        Pages.FocusRow(Grid, copy);
    }

    private void Difficulty_Click(object sender, RoutedEventArgs e)
    {
        var n = 0;
        foreach (var s in S.Project.Subjects)
            if (Norms.GuessDifficulty(s.Name) is { } d && d != s.Difficulty)
            {
                s.Difficulty = d;
                n++;
            }
        S.Toast(n == 0 ? L.T("Изменений нет.") : L.F("Обновлена сложность у {0} предм.", n), undo: n > 0);
    }

    private static async void ShowUsage(Subject s)
    {
        var p = S.Project;
        var list = p.SortedClasses().Select(c => (c, h: p.Curriculum.Where(i => i.ClassId == c.Id && (i.SubjectId == s.Id || i.Group2SubjectId == s.Id)).Sum(i => i.HoursPerWeek)))
            .Where(x => x.h > 0).Select(x => L.F("{0} — {1} год", x.c.Name, x.h)).ToList();
        await Dialogs.Info(s.Name, list.Count == 0 ? L.T("Поки що ніде не використовується.") : string.Join("\n", list.Select(x => "• " + x)));
    }

    private void Delete_Click(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { DataContext: Subject s }) Delete(s);
    }

    private static async void Delete(Subject s)
    {
        var rows = S.Project.Curriculum.Count(i => i.SubjectId == s.Id);
        if (rows > 0 && !await Dialogs.Confirm(L.T("Удалить предмет?"),
                L.F("Предмет «{0}» и {1} строк учебного плана будут удалены.", s.Name, rows), L.T("Удалить"))) return;
        S.DeleteSubject(s);
        S.Editor.Refresh();
        if (App.Current.MainWindow is MainWindow { Host.Content: SubjectsView v }) v.ShowGroups();
        S.Toast(L.F("Предмет «{0}» видалено.", s.Name), undo: true);
    }
}
