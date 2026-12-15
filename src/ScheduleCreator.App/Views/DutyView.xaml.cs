using ScheduleCreator.Core.Engine;
using Ui = Wpf.Ui.Controls;

namespace ScheduleCreator.App.Views;

/// <summary>Дежурства: утром, на проверке ДЗ и «Виконання ДЗ» в пустых уроках.</summary>
public partial class DutyView : UserControl
{
    private bool _loading;
    private bool? _options;

    public DutyView()
    {
        InitializeComponent();
    }

    private static AppState S => AppState.Instance;
    private static Project P => S.Project;
    private static DutySettings D => P.Settings.Duty;

    public void Render()
    {
        _loading = true;
        Morning.IsChecked = D.Morning;
        Evening.IsChecked = D.Evening;
        Study.IsChecked = D.Study;
        (MorningStart.Time, MorningEnd.Time, EveningStart.Time, EveningEnd.Time) = (D.MorningStart, D.MorningEnd, D.EveningStart, D.EveningEnd);
        MorningCount.SelectedItem = D.MorningCount;
        EveningCount.SelectedItem = D.EveningCount;
        StudyUntil.ItemsSource = Lists.Range(4, Math.Max(4, P.Settings.PeriodsPerDay));
        StudyUntil.SelectedItem = Math.Clamp(D.StudyUntil, 4, Math.Max(4, P.Settings.PeriodsPerDay));
        StudyMax.SelectedValue = D.StudyMax;
        MaxWait.SelectedValue = Lists.Waits.Any(x => x.Value == D.MaxWait) ? D.MaxWait : 90;
        _loading = false;
        // настройки нужны один раз: когда дежурства включены, место занимает доска
        Options.Visibility = _options ?? !(D.Morning || D.Evening || D.Study) ? Visibility.Visible : Visibility.Collapsed;
        RenderBoard();
    }

    private void Scroll_SizeChanged(object sender, SizeChangedEventArgs e) => FitBoard();
    private void FitBoard() => Board.Width = Math.Max(92 + 112 * P.Settings.DaysPerWeek, Math.Max(0, Scroll.ActualWidth - 18));

    // ------------------------------------------------------------------ доска

    /// <summary>Места под текущее расписание. В проект попадают вместе с первой правкой, чтобы просмотр ничего не менял.</summary>
    private List<DutyAssignment> _duties = [];
    private readonly List<(DutyAssignment du, Border box)> _cells = [];
    private readonly Dictionary<Guid, Border> _people = [];
    /// <summary>Кого сейчас расставляем: подходящие места подсвечены.</summary>
    private Guid? _active;

    private void RenderBoard()
    {
        FitBoard();
        Board.Children.Clear();
        Board.RowDefinitions.Clear();
        Board.ColumnDefinitions.Clear();
        _cells.Clear();
        _duties = S.Editor.Analysis is { } a && !S.Editor.IsPreview ? DutyPlanner.Arrange(P, a) : P.Duties;
        var days = P.Settings.DaysPerWeek;
        var rows = new List<(string title, string sub, List<DutyAssignment> list)>();
        List<DutyAssignment> Of(DutyKind kind) => _duties.Where(x => x.Kind == kind && x.Day < days).ToList();
        if (D.Morning) rows.Add((L.T("Вранці"), $"{D.MorningStart}–{D.MorningEnd}", Of(DutyKind.Morning)));
        if (D.Study)
            foreach (var g in Of(DutyKind.Study).GroupBy(x => x.Index).OrderBy(g => g.Key))
                rows.Add((L.F("ДЗ, {0} урок", g.Key + 1), P.Settings.Bells[g.Key].Display, g.ToList()));
        if (D.Evening) rows.Add((L.T("Перевірка ДЗ"), $"{D.EveningStart}–{D.EveningEnd}", Of(DutyKind.Evening)));

        var any = rows.Any(x => x.list.Count > 0);
        Empty.Visibility = any ? Visibility.Collapsed : Visibility.Visible;
        PeoplePanel.Visibility = Help.Visibility = any ? Visibility.Visible : Visibility.Collapsed;
        var blank = _duties.Count(x => x.TeacherId is null);
        FillButton.IsEnabled = blank > 0;
        FillButton.Appearance = blank > 0 ? Ui.ControlAppearance.Primary : Ui.ControlAppearance.Secondary;
        ShuffleButton.IsEnabled = any;
        ClearButton.IsEnabled = blank < _duties.Count;
        RenderPeople();
        if (!any) return;

        Board.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(92) });
        for (var d = 0; d < days; d++) Board.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star), MinWidth = 112 });
        Board.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        for (var d = 0; d < days; d++) Put(new TextBlock { Text = Week.DayNames[d], FontWeight = FontWeights.SemiBold, HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(0, 0, 0, 6) }, 0, d + 1);
        for (var r = 0; r < rows.Count; r++)
        {
            Board.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            var sub = new TextBlock { Text = rows[r].sub, FontSize = 11, TextWrapping = TextWrapping.Wrap };
            sub.SetResourceReference(TextBlock.ForegroundProperty, "TextFillColorSecondaryBrush");
            Put(new StackPanel { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 4, 4, 4), Children = { new TextBlock { Text = rows[r].title, FontWeight = FontWeights.SemiBold, TextWrapping = TextWrapping.Wrap }, sub } }, r + 1, 0);
            for (var d = 0; d < days; d++)
            {
                var here = new StackPanel { Margin = new Thickness(0, 0, 0, 4) };
                foreach (var du in rows[r].list.Where(x => x.Day == d).OrderBy(x => x.Index).ThenBy(x => x.Place)) here.Children.Add(BuildCell(du));
                Put(here, r + 1, d + 1);
            }
        }
        Paint(_active);
    }

    private void Put(UIElement e, int row, int col)
    {
        Grid.SetRow(e, row);
        Grid.SetColumn(e, col);
        Board.Children.Add(e);
    }

    private static TextBlock Small(string text, string brush)
    {
        var t = new TextBlock { Text = text, FontSize = 11.5, TextWrapping = TextWrapping.Wrap };
        t.SetResourceReference(TextBlock.ForegroundProperty, brush);
        return t;
    }

    private static Border Chip(UIElement child) => new()
    {
        Child = child, Padding = new Thickness(8, 4, 6, 4), Margin = new Thickness(2), CornerRadius = new CornerRadius(6), BorderThickness = new Thickness(1),
        Cursor = System.Windows.Input.Cursors.Hand, MinHeight = 30,
    };

    private Border BuildCell(DutyAssignment du)
    {
        var name = P.FindTeacher(du.TeacherId)?.Display;
        var sp = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
        var top = new DockPanel();
        if (name != null && du.Locked)
        {
            var pin = new Ui.SymbolIcon { Symbol = Ui.SymbolRegular.Pin24, FontSize = 12, ToolTip = L.T("Поставлено вручну: програма не змінить") };
            pin.SetResourceReference(ForegroundProperty, "AccentTextFillColorPrimaryBrush");
            DockPanel.SetDock(pin, Dock.Right);
            top.Children.Add(pin);
        }
        var title = new TextBlock { Text = name ?? "+", FontWeight = name is null ? FontWeights.Normal : FontWeights.SemiBold, TextTrimming = TextTrimming.CharacterEllipsis };
        title.SetResourceReference(TextBlock.ForegroundProperty, name is null ? "TextFillColorTertiaryBrush" : "TextFillColorPrimaryBrush");
        top.Children.Add(title);
        sp.Children.Add(top);
        var mates = Mates(du);
        if (du.Kind != DutyKind.Morning)
        {
            var names = P.SortedClasses().Where(c => du.ClassIds.Contains(c.Id)).Select(c => c.Name).ToList();
            var t = Small(names.Count == P.Classes.Count ? L.T("усі класи") : string.Join(", ", names), "TextFillColorSecondaryBrush");
            if (mates.Count > 1)
            {
                // двое на одном дежурстве: классы можно передать друг другу
                t.TextDecorations = TextDecorations.Underline;
                t.ToolTip = L.T("Змінити класи");
                t.HorizontalAlignment = HorizontalAlignment.Left;
                t.MouseLeftButtonDown += (_, e) => e.Handled = true;
                t.MouseLeftButtonUp += (_, e) => { e.Handled = true; UiKit.Open(t, ClassItems(du)); };
            }
            sp.Children.Add(t);
        }
        // список людей открывается от самой ячейки
        var pick = new Picker { Kind = PickKind.Teacher, Value = du.TeacherId, Source = () => Suggest(du), Opacity = 0, IsHitTestVisible = false, Focusable = false, VerticalAlignment = VerticalAlignment.Stretch };
        pick.Picked += id => Assign(du, id);
        var box = Chip(new Grid { Children = { pick, sp } });
        System.Windows.Automation.AutomationProperties.SetName(box, name ?? L.T("нікого не призначено"));
        box.Focusable = true;
        box.KeyDown += (_, e) =>
        {
            if (e.Key is System.Windows.Input.Key.Enter or System.Windows.Input.Key.Space) { e.Handled = true; Press(du, pick); }
            else if (e.Key == System.Windows.Input.Key.Delete && du.TeacherId != null) { e.Handled = true; Assign(du, null); }
        };
        Draggable(box, () => du.TeacherId, du, () => Press(du, pick));
        box.AllowDrop = true;
        box.DragOver += (_, e) => { e.Effects = e.Data.GetDataPresent(DragFormat) ? DragDropEffects.Move : DragDropEffects.None; e.Handled = true; };
        box.Drop += (_, e) => { e.Handled = true; _dropped = du; };
        box.MouseRightButtonUp += (_, e) =>
        {
            e.Handled = true;
            UiKit.Open(box,
            [
                UiKit.Item(L.T("Вибрати зі списку…"), Ui.SymbolRegular.PersonAdd24, pick.Open),
                UiKit.Item(L.T("Прибрати чергового"), Ui.SymbolRegular.Dismiss24, () => Assign(du, null), du.TeacherId != null, "Delete"),
                UiKit.Item(du.Locked ? L.T("Открепить") : L.T("Закріпити"), du.Locked ? Ui.SymbolRegular.PinOff24 : Ui.SymbolRegular.Pin24, () => { Take(); du.Locked = !du.Locked; Changed(); }, du.TeacherId != null),
                UiKit.Sub(L.T("Змінити класи"), Ui.SymbolRegular.PeopleTeam24, mates.Count > 1 ? ClassItems(du) : []),
                UiKit.Item(L.T("Розклад цього вчителя"), Ui.SymbolRegular.PersonBoard24, () => S.OpenSchedule("teacher", du.TeacherId), du.TeacherId != null),
            ]);
        };
        _cells.Add((du, box));
        return box;
    }

    /// <summary>Раскрашивает места: без выбранного человека — что не так, с ним — куда он подходит.</summary>
    private void Paint(Guid? person)
    {
        if (S.Editor.Analysis is not { } a) return;
        foreach (var (du, box) in _cells)
        {
            var fit = (person ?? du.TeacherId) is { } id ? DutyPlanner.Explain(P, a, du, id) : null;
            var mine = person != null && du.TeacherId == person;
            box.Opacity = person != null && !mine && !fit!.Ok ? 0.45 : 1;
            box.ToolTip = fit is null ? L.T("нікого не призначено") : (fit.Ok ? "" : "⚠ ") + fit.Reason;
            box.SetResourceReference(Border.BackgroundProperty, du.TeacherId is null ? "ControlFillColorTransparentBrush" : "ControlFillColorDefaultBrush");
            box.SetResourceReference(Border.BorderBrushProperty, mine ? "AccentTextFillColorPrimaryBrush" : "ControlStrokeColorDefaultBrush");
            if (person is null && fit is { Ok: false }) box.BorderBrush = ColorUtil.FromHex("#D97706");
            if (person != null && !mine && fit!.Ok) (box.Background, box.BorderBrush) = (ColorUtil.FromHex("#22A55B", 60), ColorUtil.FromHex("#22A55B"));
        }
        foreach (var (id, box) in _people)
        {
            box.SetResourceReference(Border.BackgroundProperty, id == person ? "ControlFillColorSecondaryBrush" : "ControlFillColorTransparentBrush");
            if (id == person) box.SetResourceReference(Border.BorderBrushProperty, "AccentTextFillColorPrimaryBrush");
            else box.BorderBrush = System.Windows.Media.Brushes.Transparent;
        }
        var blank = _cells.Count(x => x.du.TeacherId is null);
        Help.Text = person is { } who
            ? L.F("{0}: натискайте зелені місця, щоб поставити; ще раз — прибрати. Esc — завершити.", P.FindTeacher(who)?.Display)
            : (blank > 0 ? L.F("Порожніх місць: {0}.", blank) + " " : "") + L.T("Натисніть місце, щоб вибрати людину, або перетягніть учителя зі списку праворуч. Кого поставили ви, того програма не змінює.");
    }

    // ------------------------------------------------------------------ люди справа

    private void RenderPeople()
    {
        People.Children.Clear();
        _people.Clear();
        if (P.FindTeacher(_active) is not { CanDuty: true }) _active = null;
        foreach (var t in P.SortedTeachers().Where(x => x.CanDuty))
        {
            var mine = _duties.Where(x => x.TeacherId == t.Id).OrderBy(x => x.Day).ThenBy(x => x.Kind).ToList();
            var n = Small(mine.Count.ToString(), mine.Count == 0 ? "TextFillColorTertiaryBrush" : "TextFillColorSecondaryBrush");
            n.VerticalAlignment = VerticalAlignment.Center;
            DockPanel.SetDock(n, Dock.Right);
            var box = Chip(new DockPanel { Children = { n, new TextBlock { Text = t.Display, TextTrimming = TextTrimming.CharacterEllipsis, Margin = new Thickness(0, 0, 6, 0) } } });
            box.Margin = new Thickness(0, 0, 0, 1);
            box.ToolTip = mine.Count == 0 ? L.T("Ще не чергує") : string.Join("\n", mine.Select(x => $"{Week.DayShort[x.Day]}: " + x.Kind switch
            {
                DutyKind.Morning => L.T("чергування вранці"), DutyKind.Evening => L.T("перевірка ДЗ"), _ => L.F("виконання ДЗ, {0} урок", x.Index + 1),
            }));
            var id = t.Id;
            Draggable(box, () => id, null, () => Activate(_active == id ? null : id));
            _people[id] = box;
            People.Children.Add(box);
        }
        if (_people.Count == 0) People.Children.Add(Small(L.T("Нікому не дозволено чергувати: позначте людей у «Хто чергує»."), "TextFillColorSecondaryBrush"));
    }

    internal void Activate(Guid? id)
    {
        _active = id;
        Focus();
        Paint(_active);
    }

    private void View_KeyDown(object sender, System.Windows.Input.KeyEventArgs e)
    {
        if (e.Key != System.Windows.Input.Key.Escape || _active is null) return;
        Activate(null);
        e.Handled = true;
    }

    // ------------------------------------------------------------------ перетаскивание

    private const string DragFormat = "ScheduleCreator.Duty";
    private static readonly object Trash = new();
    private object? _dropped;

    private void Draggable(FrameworkElement box, Func<Guid?> person, DutyAssignment? from, Action click)
    {
        Point? start = null;
        box.MouseLeftButtonDown += (_, e) => start = e.GetPosition(this);
        box.MouseLeave += (_, e) => { if (e.LeftButton != System.Windows.Input.MouseButtonState.Pressed) start = null; };
        box.MouseLeftButtonUp += (_, _) => { if (start != null) { start = null; click(); } };
        box.MouseMove += (_, e) =>
        {
            if (start is not { } s || e.LeftButton != System.Windows.Input.MouseButtonState.Pressed || person() is not { } id) return;
            var move = e.GetPosition(this) - s;
            if (Math.Abs(move.X) < SystemParameters.MinimumHorizontalDragDistance && Math.Abs(move.Y) < SystemParameters.MinimumVerticalDragDistance) return;
            start = null;
            _dropped = null;
            Paint(id);
            try { DragDrop.DoDragDrop(box, new DataObject(DragFormat, id.ToString()), DragDropEffects.Move); }
            finally { Paint(_active); }
            if (_dropped is DutyAssignment to) MoveTo(id, from, to);
            else if (_dropped == Trash && from != null) Assign(from, null);
        };
    }

    private void People_DragOver(object sender, DragEventArgs e)
    {
        e.Effects = e.Data.GetDataPresent(DragFormat) ? DragDropEffects.Move : DragDropEffects.None;
        e.Handled = true;
    }

    private void People_Drop(object sender, DragEventArgs e) => _dropped = Trash;

    // ------------------------------------------------------------------ правки

    /// <summary>Все на этом же дежурстве в это же время.</summary>
    private List<DutyAssignment> Mates(DutyAssignment du) => _duties.Where(x => x.Kind == du.Kind && x.Day == du.Day && (du.Kind != DutyKind.Study || x.Index == du.Index)).OrderBy(x => x.Index).ThenBy(x => x.Place).ToList();

    private void Take() => P.Duties = _duties;

    private void Press(DutyAssignment du, Picker pick)
    {
        if (_active is { } id) Assign(du, du.TeacherId == id ? null : id);
        else pick.Open();
    }

    /// <summary>Ставит человека (поставленный вручную остаётся при распределении). Неподходящего тоже ставит, но предупреждает.</summary>
    internal void Assign(DutyAssignment du, Guid? id)
    {
        Take();
        (du.TeacherId, du.Locked) = (id, id != null);
        Warn(du);
        Changed();
    }

    /// <summary>Перетащили: со списка — ставим, с другого места — меняем людей местами.</summary>
    internal void MoveTo(Guid id, DutyAssignment? from, DutyAssignment to)
    {
        if (from == to) return;
        if (from is null) { Assign(to, id); return; }
        Take();
        (from.TeacherId, to.TeacherId) = (to.TeacherId, id);
        (from.Locked, to.Locked) = (from.TeacherId != null, true);
        Warn(to);
        Changed();
    }

    private static void Warn(DutyAssignment du)
    {
        if (du.TeacherId is { } id && S.Editor.Analysis is { } a && DutyPlanner.Explain(P, a, du, id) is { Ok: false } no)
            S.Toast(L.F("{0} поставлено, але зверніть увагу: {1}.", P.FindTeacher(id)?.Display, no.Reason), undo: true);
    }

    /// <summary>Классы этого дежурного: отмеченный забираем у соседа, снятый — отдаём.</summary>
    private IEnumerable<object> ClassItems(DutyAssignment du)
    {
        var mates = Mates(du);
        return P.SortedClasses().Where(c => mates.Any(x => x.ClassIds.Contains(c.Id))).Select(c =>
        {
            var owner = mates.First(x => x.ClassIds.Contains(c.Id));
            var mine = owner == du;
            var m = UiKit.Plain(mine || P.FindTeacher(owner.TeacherId)?.Display is not { } who ? c.Name : $"{c.Name}  ·  {who}", () => MoveClass(c.Id, owner, mine ? mates.Where(x => x != du).MinBy(x => x.ClassIds.Count)! : du), mine);
            m.IsEnabled = owner.ClassIds.Count > 1; // без классов никого не оставляем
            return (object)m;
        }).ToList();
    }

    internal void MoveClass(Guid classId, DutyAssignment from, DutyAssignment to)
    {
        Take();
        from.ClassIds.Remove(classId);
        to.ClassIds.Add(classId);
        foreach (var x in Mates(from)) x.Locked = x.TeacherId != null; // деление классов тоже ручное
        Changed();
    }

    /// <summary>Список для выбора: сначала подходящие, у остальных — причина, почему нет.</summary>
    private List<PickItem> Suggest(DutyAssignment du)
    {
        var list = new List<PickItem> { new(null, L.T("— нікого —")) };
        if (S.Editor.Analysis is not { } a) return list;
        var all = DutyPlanner.Candidates(P, a, du);
        void Group(string title, bool ok)
        {
            var part = all.Where(x => x.Fit.Ok == ok).ToList();
            if (part.Count == 0) return;
            list.Add(new PickItem(null, title, IsHeader: true));
            list.AddRange(part.Select(x => new PickItem(x.Teacher.Id, x.Teacher.Display,
                _duties.Count(y => y.TeacherId == x.Teacher.Id) is > 0 and var n ? L.F("чергувань: {0}", n) : null, Dim: !ok, Details: x.Fit.Reason)));
        }
        Group(L.T("Підходять"), true);
        Group(L.T("Не підходять"), false);
        return list;
    }

    private static void Changed()
    {
        if (S.Editor.Analysis is { } a) P.Duties = DutyPlanner.Arrange(P, a); // места — по новым настройкам
        S.MarkDirty();
        S.Editor.Refresh(); // перерисует страницу
    }

    private void Option_Click(object sender, RoutedEventArgs e)
    {
        (D.Morning, D.Evening, D.Study) = (Morning.IsChecked == true, Evening.IsChecked == true, Study.IsChecked == true);
        P.Duties.RemoveAll(x => x.Kind == DutyKind.Morning && !D.Morning || x.Kind == DutyKind.Evening && !D.Evening || x.Kind == DutyKind.Study && !D.Study);
        _options = true; // не прячем настройки, пока человек в них работает
        Changed();
    }

    private void Options_Click(object sender, RoutedEventArgs e)
    {
        _options = Options.Visibility != Visibility.Visible;
        Render();
    }

    private void Count_Changed(object sender, SelectionChangedEventArgs e)
    {
        if (_loading) return;
        D.MorningCount = MorningCount.SelectedItem as int? ?? 1;
        D.EveningCount = EveningCount.SelectedItem as int? ?? 2;
        D.MaxWait = MaxWait.SelectedValue as int? ?? 90;
        D.StudyMax = StudyMax.SelectedValue as int? ?? D.StudyMax;
        D.StudyUntil = StudyUntil.SelectedItem as int? ?? D.StudyUntil;
        // другие границы для ДЗ — людей там раздаём заново, но только если они уже были
        if (sender == StudyMax && S.Editor.Analysis is { } a && P.Duties.Any(x => x.Kind == DutyKind.Study && x.TeacherId != null))
            P.Duties = DutyPlanner.Distribute(P, a, 1, keep: x => x.Locked || x.Kind != DutyKind.Study, fill: x => x.Kind == DutyKind.Study);
        Changed();
    }

    private void Time_Lost(object sender, System.Windows.Input.KeyboardFocusChangedEventArgs e)
    {
        if (_loading) return;
        (D.MorningStart, D.MorningEnd, D.EveningStart, D.EveningEnd) = (MorningStart.Time, MorningEnd.Time, EveningStart.Time, EveningEnd.Time);
        var bad = new[] { (D.MorningStart, D.MorningEnd), (D.EveningStart, D.EveningEnd) }.Any(x => BellTime.Minutes(x.Item1) is { } a && BellTime.Minutes(x.Item2) is { } b && b <= a);
        if (bad) S.Toast(L.T("Чергування закінчується раніше, ніж починається: перевірте час."));
    }

    private void Fill_Click(object sender, RoutedEventArgs e) => Distribute(a => DutyPlanner.FillEmpty(P, a, Environment.TickCount));
    private void Shuffle_Click(object sender, RoutedEventArgs e) => Distribute(a => DutyPlanner.Distribute(P, a, Environment.TickCount));

    private void Distribute(Func<ScheduleAnalysis, List<DutyAssignment>> plan)
    {
        if (S.Editor.Analysis is not { } a) return;
        Take();
        P.Duties = plan(a);
        _active = null;
        var blank = P.Duties.Count(x => x.TeacherId is null);
        S.Toast(blank > 0 ? L.F("Лишилося порожніх місць: {0}. Туди ніхто не підходить, але можна поставити вручну.", blank) : L.T("Усі місця заповнено."), undo: true);
        Changed();
    }

    private void Clear_Click(object sender, RoutedEventArgs e)
    {
        Take();
        foreach (var x in P.Duties) (x.TeacherId, x.Locked) = (null, false);
        S.Toast(L.T("Чергових прибрано."), undo: true);
        Changed();
    }

    private void People_Click(object sender, RoutedEventArgs e) =>
        UiKit.Open((UIElement)sender, P.SortedTeachers().Select(t =>
        {
            var m = new MenuItem { Header = t.Display, IsCheckable = true, IsChecked = t.CanDuty, StaysOpenOnClick = true };
            m.Click += (_, _) => { t.CanDuty = m.IsChecked; RenderBoard(); };
            return (object)m;
        }));

    private void Classes_Click(object sender, RoutedEventArgs e) =>
        UiKit.Open((UIElement)sender, P.SortedClasses().Select(c =>
        {
            var m = new MenuItem { Header = c.Name, IsCheckable = true, IsChecked = !D.SkipClassIds.Contains(c.Id), StaysOpenOnClick = true };
            m.Click += (_, _) =>
            {
                if (m.IsChecked) D.SkipClassIds.Remove(c.Id);
                else D.SkipClassIds.Add(c.Id);
                Changed();
            };
            return (object)m;
        }));
}
