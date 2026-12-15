using System.Windows.Input;
using ScheduleCreator.App.Controls;
using ScheduleCreator.Core.Engine;
using Ui = Wpf.Ui.Controls;

namespace ScheduleCreator.App.Views;

/// <summary>Одинаковые неразмещённые уроки одной карточкой: «Українська мова ×4».</summary>
public sealed record UnplacedRow(int Unit, string Title, string Sub, string Color, string Count);

public sealed record EntityRow(Guid Id, string Name)
{
    public override string ToString() => Name;
}

public partial class ScheduleView : UserControl, IActivatable, IDisposable
{
    /// <summary>Сразу после открытия страницы подстроить расписание (после замены учителя).</summary>
    public static bool AdjustOnOpen { get; set; }

    private static readonly HashSet<IssueKind> Hidden = [];
    private static readonly HashSet<IssueKind> Expanded = [];
    /// <summary>Столько однотипных подсказок уже сворачиваются в одну строку.</summary>
    private const int FoldFrom = 4;

    private CancellationTokenSource? _cts;
    private bool _running;
    private bool _loading = true;
    private bool _disposed;
    private List<Issue> _previewList = [];
    private int _pressedUnplaced = -1;
    private Point _dragStart;

    public ScheduleView()
    {
        InitializeComponent();
        Table.Editor = E;
        Overview.Editor = E;
        Overview.FreezeIn(OverviewScroll);
        E.Changed += OnEditorChanged;
        foreach (var t in new[] { Table, Overview })
        {
            t.Message += text => S.Toast(text);
            t.OpenEntity += (mode, id, unit) => Open(mode == TimetableMode.Class ? "class" : "teacher", id, unit);
            t.SelectionChanged += () => { if (t.Group.Count == 0 || E.Analysis!.Pos[t.Group[0]] >= 0) UnplacedList.SelectedItem = null; };
        }
        UnplacedOnlyCurrent.IsChecked = false;
        PreviewKeyDown += OnKey;
        SizeChanged += (_, _) => SideCol.Width = new GridLength(ActualWidth < 900 ? 220 : 290);
        UiKit.RowMenu<UnplacedRow>(UnplacedList, r =>
        [
            UiKit.Item(L.T("Поставити на найкраще місце"), Ui.SymbolRegular.Wand24, () =>
            {
                if (!E.PlaceBest(r.Unit)) S.Toast(L.T("Вільного місця без накладок немає. Спробуйте «Підлаштувати»."));
            }),
            UiKit.Item(L.T("Показати в плані"), Ui.SymbolRegular.ClipboardTask24, () => S.OpenPlan(M.Classes[M.Units[r.Unit].Class].Id)),
        ]);
        UiKit.RowMenu<Issue>(IssuesList, i =>
        [
            UiKit.Item(L.T("Показати в сітці"), Ui.SymbolRegular.Search24, () => ShowIssue(i), i.GroupCount == 0),
            UiKit.Item(L.T("Виправити автоматично"), Ui.SymbolRegular.Wand24, () => FixIssue(i), i.GroupCount == 0),
            UiKit.Item(L.T("Не показувати такі"), Ui.SymbolRegular.EyeOff24, () => { Hidden.Add(i.Kind); RenderAll(); }, i.Severity != IssueSeverity.Error),
        ]);
    }

    private static AppState S => AppState.Instance;
    private static ScheduleEditor E => S.Editor;
    private static Project P => S.Project;
    private static CompiledModel M => E.Analysis!.Model;
    private Guid? CurrentId => (EntityPicker.SelectedItem as EntityRow)?.Id;
    private string Mode => UiState.ScheduleMode;

    public void Dispose()
    {
        _disposed = true;
        _cts?.Cancel();
        E.Changed -= OnEditorChanged;
        Dates.Dispose();
    }

    private void OnEditorChanged()
    {
        if (IsVisible && !_disposed) RenderAll();
    }

    public void OnActivated()
    {
        _loading = true;
        (Mode switch { "teacher" => ModeTeacher, "overview" => ModeOverview, "duty" => ModeDuty, "dates" => ModeDates, _ => ModeClass }).IsChecked = true;
        DayPicker.ItemsSource = new[] { L.T("Весь тиждень") }.Concat(Week.DayNames.Take(P.Settings.DaysPerWeek)).ToList();
        DayPicker.SelectedIndex = Math.Min(Overview.OverviewDay + 1, P.Settings.DaysPerWeek);
        _loading = false;
        E.Refresh();
        FillPicker();
        RenderAll();
        Focus();
        var unit = UiState.FocusUnit;
        UiState.FocusUnit = -1;
        if (unit >= 0 && unit < M.Units.Length) (Mode == "overview" ? Overview : Table).Select(unit);
        if (!AdjustOnOpen) return;
        AdjustOnOpen = false;
        _ = Adjust(null, null);
    }

    public void OnDeactivated() => E.CancelPreview();

    // ------------------------------------------------------------------ выбор вида

    private void FillPicker()
    {
        _loading = true;
        List<EntityRow> items = Mode switch
        {
            "class" => P.SortedClasses().Select(c => new EntityRow(c.Id, c.Name)).ToList(),
            "teacher" => P.SortedTeachers().Where(t => Core.Export.TimetableBuilder.TeacherPlaced(P, t.Id) > 0).Select(t => new EntityRow(t.Id, t.Display)).ToList(),
            _ => [],
        };
        EntityPicker.ItemsSource = items;
        EntityPicker.SelectedItem = items.FirstOrDefault(o => o.Id == UiState.ScheduleEntity) ?? items.FirstOrDefault();
        UiState.ScheduleEntity = CurrentId ?? UiState.ScheduleEntity;
        _loading = false;
    }

    private void Mode_Checked(object sender, RoutedEventArgs e)
    {
        if (_loading) return;
        E.CancelPreview();
        UiState.ScheduleMode = sender == ModeTeacher ? "teacher" : sender == ModeOverview ? "overview" : sender == ModeDuty ? "duty" : sender == ModeDates ? "dates" : "class";
        Table.Select(-1);
        Overview.Select(-1);
        FillPicker();
        RenderAll();
    }

    private void Entity_Changed(object sender, SelectionChangedEventArgs e)
    {
        if (_loading) return;
        UiState.ScheduleEntity = CurrentId;
        Table.Select(-1);
        RenderAll();
    }

    private void Day_Changed(object sender, SelectionChangedEventArgs e)
    {
        if (_loading || DayPicker.SelectedIndex < 0) return;
        Overview.OverviewDay = DayPicker.SelectedIndex - 1;
        OverviewScroll.ScrollToHorizontalOffset(0);
        RenderAll();
    }

    private void Prev_Click(object sender, RoutedEventArgs e) => Step(-1);
    private void Next_Click(object sender, RoutedEventArgs e) => Step(1);

    private void Step(int dir)
    {
        var n = EntityPicker.Items.Count;
        if (n > 0) EntityPicker.SelectedIndex = ((EntityPicker.SelectedIndex + dir) % n + n) % n;
    }

    private void Open(string mode, Guid id, int unit)
    {
        (UiState.ScheduleMode, UiState.ScheduleEntity) = (mode, id);
        _loading = true;
        (mode == "teacher" ? ModeTeacher : ModeClass).IsChecked = true;
        _loading = false;
        FillPicker();
        RenderAll();
        if (unit >= 0) Table.Select(unit);
    }

    // ------------------------------------------------------------------ отрисовка

    private void RenderAll()
    {
        if (E.Analysis is not { } a) return;
        var has = a.PlacedCount > 0 || UiState.Manual && a.Model.Units.Length > 0;
        var grid = Mode is "class" or "teacher" or "overview";
        EmptyState.Visibility = !has && Mode != "duty" && Mode != "dates" || !has ? Visibility.Visible : Visibility.Collapsed;
        Main.Visibility = has && grid ? Visibility.Visible : Visibility.Collapsed;
        Duty.Visibility = has && Mode == "duty" ? Visibility.Visible : Visibility.Collapsed;
        Dates.Visibility = has && Mode == "dates" ? Visibility.Visible : Visibility.Collapsed;
        Tools.Visibility = has && grid ? Visibility.Visible : Visibility.Collapsed;
        GenerateButton.Content = a.PlacedCount > 0 ? L.T("Скласти заново") : L.T("Составить расписание");
        GenerateButton.Appearance = a.PlacedCount > 0 ? Ui.ControlAppearance.Secondary : Ui.ControlAppearance.Primary;
        AdjustButton.Appearance = a.PlacedCount > 0 && (a.ErrorCount > 0 || a.UnplacedCount > 0) ? Ui.ControlAppearance.Primary : Ui.ControlAppearance.Secondary;
        var free = !_running && !E.IsPreview;
        AdjustButton.IsEnabled = ImproveButton.IsEnabled = a.PlacedCount > 0 && free;
        GenerateButton.IsEnabled = free;
        UndoButton.IsEnabled = S.CanUndo && !_running;
        RedoButton.IsEnabled = S.CanRedo && !_running;
        PreviewBar.Visibility = E.IsPreview ? Visibility.Visible : Visibility.Collapsed;

        if (!has) { RenderEmpty(a); return; }
        if (Mode == "duty") { Duty.Render(); return; }
        if (Mode == "dates") { Dates.Render(); return; }

        var overview = Mode == "overview";
        TableScroll.Visibility = overview ? Visibility.Collapsed : Visibility.Visible;
        OverviewScroll.Visibility = overview ? Visibility.Visible : Visibility.Collapsed;
        EntityRow.Visibility = overview ? Visibility.Collapsed : Visibility.Visible;
        DayRow.Visibility = overview ? Visibility.Visible : Visibility.Collapsed;
        if (overview) Overview.Render();
        else
        {
            Table.Mode = Mode == "teacher" ? TimetableMode.Teacher : TimetableMode.Class;
            Table.EntityId = CurrentId ?? Guid.Empty;
            FitTable();
            Table.Render();
        }
        RenderVerdict(a);
        RenderSide(a);
    }

    private void TableScroll_SizeChanged(object sender, SizeChangedEventArgs e) => FitTable();

    /// <summary>Сетка занимает всю высоту, а на совсем низком экране прокручивается.</summary>
    private void FitTable()
    {
        var need = Table.NeededHeight;
        Table.Height = Math.Max(need, TableScroll.ActualHeight);
        Table.Margin = new Thickness(0, 0, need > TableScroll.ActualHeight ? 14 : 0, 0);
    }

    private void RenderEmpty(ScheduleAnalysis a)
    {
        var hours = a.Model.Units.Sum(u => u.Length);
        var bad = Validator.Check(P);
        var errors = bad.Where(i => i.Severity == IssueSeverity.Error).ToList();
        var noTeacher = P.Curriculum.Count(i => P.FindSubject(i.SubjectId) != null && !P.IsComplete(i));
        EmptyGenerate.IsEnabled = EmptyManual.IsEnabled = hours > 0 && !_running;
        // пока плана нет, единственное полезное действие — перейти к нему
        EmptyGenerate.Visibility = EmptyManual.Visibility = hours > 0 ? Visibility.Visible : Visibility.Collapsed;
        EmptyPlan.Appearance = hours > 0 ? Ui.ControlAppearance.Secondary : Ui.ControlAppearance.Primary;
        if (hours == 0)
        {
            EmptyTitle.Text = L.T("Ще немає що розставляти");
            EmptyText.Text = L.T("Спочатку заповніть навчальний план: які предмети й скільки годин у кожного класу.");
            EmptyPlan.Visibility = Visibility.Visible;
            return;
        }
        EmptyTitle.Text = L.T("Расписание ещё не составлено");
        var text = L.F("Класів: {0}, уроків на тиждень: {1}.", P.Classes.Count(c => P.ClassHours(c.Id) > 0), hours);
        if (errors.Count > 0) text += "\n\n" + L.T("Завадить скласти без накладок:") + "\n" + string.Join("\n", errors.Take(4).Select(x => "• " + x.Text));
        else if (noTeacher > 0) text += "\n" + L.F("Рядків без учителя: {0}. Скласти можна, але накладки для них не перевірятимуться.", noTeacher);
        else text += "\n" + L.T("Усе готово — натисніть кнопку.");
        EmptyText.Text = text;
        EmptyPlan.Visibility = noTeacher > 0 || errors.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    /// <summary>Оценка словами и причины: по нажатию на причину видно, где это в сетке.</summary>
    private void RenderVerdict(ScheduleAnalysis a)
    {
        Verdict.Children.Clear();
        void Chip(string text, string? color = null, Action? click = null)
        {
            var t = new TextBlock { Text = text, FontSize = 12.5 };
            if (color is null) t.SetResourceReference(TextBlock.ForegroundProperty, "TextFillColorPrimaryBrush");
            else { t.Foreground = ColorUtil.FromHex(color); t.FontWeight = FontWeights.SemiBold; }
            var b = new Border { Child = t };
            b.SetResourceReference(StyleProperty, "Chip");
            if (click != null)
            {
                b.Cursor = Cursors.Hand;
                b.ToolTip = L.T("Показати, де саме");
                b.MouseLeftButtonUp += (_, _) => click();
            }
            Verdict.Children.Add(b);
        }
        void ShowFirst(params IssueKind[] kinds)
        {
            foreach (var k in kinds) { Hidden.Remove(k); Expanded.Add(k); }
            IssuesOnlyCurrent.IsChecked = false;
            RenderSide(a);
            if (a.Issues.FirstOrDefault(i => kinds.Contains(i.Kind)) is { } first) { IssuesList.SelectedItem = first; IssuesList.ScrollIntoView(first); }
        }

        if (a.PlacedCount == 0) { Chip(L.T("Розставте уроки: перетягуйте їх справа")); return; }
        switch (a.Quality)
        {
            case Quality.Excellent: Chip(L.T("✓ Відмінно, накладок немає"), "#22C55E"); break;
            case Quality.Good: Chip(L.T("✓ Добре, накладок немає"), "#22C55E"); break;
            case Quality.CanImprove: Chip(L.T("Накладок немає, є що покращити"), "#D97706"); break;
            default:
                if (a.ErrorCount > 0) Chip(L.F("Накладок: {0}", a.ErrorCount), "#EF4444", () => ShowFirst(IssueKind.Clash, IssueKind.TeacherTime, IssueKind.Room, IssueKind.TooMany));
                if (a.UnplacedCount > 0) Chip(L.F("Не розміщено: {0} год", a.UnplacedCount), "#D97706");
                break;
        }
        var late = a.Issues.Count(i => i.Kind == IssueKind.LateHard);
        var same = a.Issues.Count(i => i.Kind == IssueKind.SameDay);
        var gaps = a.Issues.Count(i => i.Kind == IssueKind.Gap);
        if (gaps > 0) Chip(L.F("вікон у класів: {0}", gaps), click: () => ShowFirst(IssueKind.Gap));
        if (same > 0) Chip(L.F("повторів предмета за день: {0}", same), click: () => ShowFirst(IssueKind.SameDay));
        var kin = a.Issues.Count(i => i.Kind == IssueKind.Kin);
        if (kin > 0) Chip(L.F("забагато схожих предметів за день: {0}", kin), click: () => ShowFirst(IssueKind.Kin));
        if (a.ShortDays > 0) Chip(L.F("приїзд заради одного уроку: {0}", a.ShortDays), click: () => ShowFirst(IssueKind.ShortDay));
        if (a.TeacherGaps > 0) Chip(L.F("вікон у вчителів: {0}", a.TeacherGaps), click: a.Issues.Any(i => i.Kind == IssueKind.TeacherGaps) ? () => ShowFirst(IssueKind.TeacherGaps) : null);
        if (late > 0) Chip(L.F("складних наприкінці дня: {0}", late), click: () => ShowFirst(IssueKind.LateHard));
    }

    private void RenderSide(ScheduleAnalysis a)
    {
        var m = a.Model;
        var classIdx = Mode == "class" && CurrentId is { } cid && m.ClassIndex.TryGetValue(cid, out var ci) ? ci : -1;
        var teacherIdx = Mode == "teacher" && CurrentId is { } tid && m.TeacherIndex.TryGetValue(tid, out var ti) ? ti : -1;
        bool Mine(UnitInfo u) => classIdx >= 0 ? u.Classes.Contains(classIdx) : teacherIdx < 0 || u.AffectedTeachers.Contains(teacherIdx);

        var waiting = m.Units.Where(u => a.Pos[u.Index] < 0).ToList();
        var rows = waiting.Where(u => UnplacedOnlyCurrent.IsChecked != true || Mine(u))
            .GroupBy(u => (u.Item.Id, u.Length)).Select(g => (u: g.First(), n: g.Count()))
            .Select(x => new UnplacedRow(x.u.Index, $"{m.ClassNames(x.u)} · {m.UnitTitle(x.u)}", m.TeacherNames(x.u) + (x.u.Length > 1 ? " · " + L.T("пара") : ""),
                m.Subjects[x.u.Subject].Color, x.n > 1 ? "×" + x.n : ""))
            .ToList();
        UnplacedList.ItemsSource = rows;
        UnplacedTitle.Text = L.F("Не размещено ({0})", waiting.Sum(u => u.Length));
        var show = waiting.Count > 0;
        UnplacedHead.Visibility = UnplacedBox.Visibility = show ? Visibility.Visible : Visibility.Collapsed;
        UnplacedRowDef.Height = show ? new GridLength(2, GridUnitType.Star) : new GridLength(0);

        if (E.IsPreview)
        {
            IssuesTitle.Text = L.T("Що зміниться");
            IssuesList.ItemsSource = _previewList;
            IssuesEmpty.Visibility = Visibility.Collapsed;
            return;
        }
        var issues = a.Issues.Where(i => !Hidden.Contains(i.Kind));
        if (IssuesOnlyCurrent.IsChecked == true && CurrentId is { } id && Mode != "overview")
            issues = issues.Where(i => i.ClassId == id || i.TeacherId == id || i.Units.Any(u => Mine(m.Units[u])));
        var list = issues.Take(300).ToList();
        IssuesList.ItemsSource = Fold(list);
        IssuesTitle.Text = list.Count == 0 ? L.T("Замечания") : L.F("Зауваження ({0})", list.Count);
        IssuesEmpty.Visibility = list.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        IssuesEmpty.Text = a.PlacedCount == 0 ? L.T("З'являться, коли в розкладі будуть уроки.") : L.T("Замечаний нет ✓");
    }

    /// <summary>Много одинаковых подсказок — одной строкой, чтобы за ними не терялось важное.</summary>
    private static List<Issue> Fold(List<Issue> list)
    {
        var rows = new List<Issue>();
        foreach (var g in list.GroupBy(i => (i.Severity, i.Kind)))
        {
            var all = g.ToList();
            if (g.Key.Severity == IssueSeverity.Info && g.Key.Kind != IssueKind.Other && all.Count >= FoldFrom)
            {
                var open = Expanded.Contains(g.Key.Kind);
                var title = g.Key.Kind switch
                {
                    IssueKind.LateHard => L.F("Складні предмети наприкінці дня: {0}", all.Count),
                    IssueKind.TeacherGaps => L.F("Вікна у вчителів: {0}", all.Count),
                    IssueKind.Duty => L.F("Чергувань без людини: {0}", all.Count),
                    _ => L.F("Схожі підказки: {0}", all.Count),
                };
                rows.Add(new Issue { Severity = IssueSeverity.Info, Kind = g.Key.Kind, GroupCount = all.Count, Text = (open ? "▾ " : "▸ ") + title, ShownHint = open ? "" : L.T("Натисніть, щоб побачити всі.") });
                if (!open) continue;
            }
            string? last = null;
            foreach (var i in all)
            {
                i.ShownHint = i.Hint == last ? "" : i.Hint;
                last = i.Hint;
                rows.Add(i);
            }
        }
        return rows;
    }

    private void Filter_Changed(object sender, RoutedEventArgs e)
    {
        if (E.Analysis is { } a) RenderSide(a);
    }

    private void Issue_Selected(object sender, SelectionChangedEventArgs e)
    {
        if (IssuesList.SelectedItem is not Issue issue || e.AddedItems.Count == 0 || !IssuesList.IsMouseOver) return;
        if (issue.GroupCount == 0) ShowIssue(issue);
        else Dispatcher.BeginInvoke(() =>
        {
            if (!Expanded.Remove(issue.Kind)) Expanded.Add(issue.Kind);
            if (E.Analysis is { } a) RenderSide(a);
        });
    }

    private void ShowIssue(Issue issue)
    {
        if (issue.Kind == IssueKind.Duty) { ModeDuty.IsChecked = true; return; }
        var unit = issue.Units.Count > 0 ? issue.Units[0] : -1;
        if (issue.TeacherId is { } t) Open("teacher", t, unit);
        else if (issue.ClassId is { } c) Open("class", c, unit);
        else if (unit >= 0) Open("class", M.Classes[M.Units[unit].Class].Id, unit);
    }

    /// <summary>Ошибки исправляются минимальными сдвигами, неудобства — поиском лучшего варианта для этого класса или учителя.</summary>
    private void FixIssue(Issue issue)
    {
        if (issue.Kind == IssueKind.Duty)
        {
            E.RepairDuties();
            S.Toast(E.DutiesChanged > 0 ? L.F("Чергових замінено: {0}.", E.DutiesChanged) : L.T("Замінити ніким: ніхто інший не підходить або чергового закріплено."), undo: E.DutiesChanged > 0);
            return;
        }
        if (issue.Severity == IssueSeverity.Error) { _ = Adjust(null, null); return; }
        var classes = issue.Units.SelectMany(u => M.Units[u].Classes).ToHashSet();
        if (issue.ClassId is { } c && M.ClassIndex.TryGetValue(c, out var ci)) classes.Add(ci);
        if (issue.TeacherId is { } t && M.TeacherIndex.TryGetValue(t, out var ti))
            foreach (var u in M.Units.Where(u => u.AffectedTeachers.Contains(ti))) classes.UnionWith(u.Classes);
        _ = Run(SolveMode.Improve, u => u.Classes.Any(classes.Contains), null, preview: true);
    }

    // ------------------------------------------------------------------ неразмещённые

    private void Unplaced_MouseDown(object sender, MouseButtonEventArgs e)
    {
        _pressedUnplaced = (e.OriginalSource as FrameworkElement)?.DataContext is UnplacedRow r ? r.Unit : -1;
        _dragStart = e.GetPosition(this);
    }

    private void Unplaced_MouseMove(object sender, MouseEventArgs e)
    {
        if (_pressedUnplaced < 0 || e.LeftButton != MouseButtonState.Pressed) return;
        var pt = e.GetPosition(this);
        if (Math.Abs(pt.X - _dragStart.X) < 5 && Math.Abs(pt.Y - _dragStart.Y) < 5) return;
        var u = _pressedUnplaced;
        _pressedUnplaced = -1;
        ShowClassOf(u);
        (Mode == "overview" ? Overview : Table).StartDrag(UnplacedList, u);
    }

    private void Unplaced_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (UnplacedList.SelectedItem is not UnplacedRow r) return;
        ShowClassOf(r.Unit);
        (Mode == "overview" ? Overview : Table).Select(r.Unit);
    }

    private void ShowClassOf(int unit)
    {
        var id = M.Classes[M.Units[unit].Class].Id;
        if (Mode == "overview" || Mode == "class" && M.Units[unit].Classes.Any(c => M.Classes[c].Id == CurrentId)) return;
        var keep = UnplacedList.SelectedItem as UnplacedRow;
        Open("class", id, -1);
        if (keep != null) UnplacedList.SelectedItem = UnplacedList.Items.OfType<UnplacedRow>().FirstOrDefault(x => x.Unit == keep.Unit);
    }

    // ------------------------------------------------------------------ команды

    private void OnKey(object sender, KeyEventArgs e)
    {
        if (_running || Mode is "duty" or "dates") return;
        var view = Mode == "overview" ? Overview : Table;
        if (e.Key == Key.Delete && view.Group.Count > 0 && Keyboard.FocusedElement is not TextBox)
        {
            view.Remove(view.Group);
            e.Handled = true;
        }
        else if (e.Key == Key.Escape && view.Group.Count > 0) { view.Select(-1); e.Handled = true; }
    }

    private void Undo_Click(object sender, RoutedEventArgs e) => S.Undo();
    private void Redo_Click(object sender, RoutedEventArgs e) => S.Redo();
    private void GoPlan_Click(object sender, RoutedEventArgs e) => S.Navigate("curriculum");

    private void Manual_Click(object sender, RoutedEventArgs e)
    {
        UiState.Manual = true;
        RenderAll();
    }

    private Func<UnitInfo, int, bool>? CurrentFilter()
    {
        if (CurrentId is not { } id || Mode == "overview") return null;
        if (Mode == "class" && M.ClassIndex.TryGetValue(id, out var c)) return (u, _) => u.Classes.Contains(c);
        if (Mode == "teacher" && M.TeacherIndex.TryGetValue(id, out var t)) return (u, d) => M.Teaches(u, t, d);
        return null;
    }

    private void More_Click(object sender, RoutedEventArgs e)
    {
        var what = Mode == "overview" || CurrentId is null ? L.T("весь розклад") : ((EntityRow)EntityPicker.SelectedItem).Name;
        var placed = P.Placements.Count > 0 && !_running;
        var items = new List<object>
        {
            UiKit.Item(L.F("Закріпити: {0}", what), Ui.SymbolRegular.LockClosed24, () => E.SetLocked(true, CurrentFilter()), placed),
            UiKit.Item(L.F("Відкріпити: {0}", what), Ui.SymbolRegular.LockOpen24, () => E.SetLocked(false, CurrentFilter()), placed),
            new Separator(),
            UiKit.Item(L.T("Замінити вчителя на іншого…"), Ui.SymbolRegular.PersonSwap24, () => ReplaceFlow.Run(Mode == "teacher" ? CurrentId : null), !_running),
            UiKit.Item(L.T("Зберегти поточний варіант…"), Ui.SymbolRegular.SaveCopy24, SaveVariant, placed),
            UiKit.Sub(L.T("Збережені варіанти"), Ui.SymbolRegular.History24, P.Variants.OrderByDescending(v => v.SavedAt).Select(VariantMenu)),
            new Separator(),
            UiKit.Item(L.T("Очистить расписание?").TrimEnd('?') + "…", Ui.SymbolRegular.Eraser24, Clear, placed),
        };
        if (Hidden.Count > 0) items.Insert(3, UiKit.Item(L.T("Показати приховані зауваження"), Ui.SymbolRegular.Eye24, () => { Hidden.Clear(); RenderAll(); }));
        UiKit.Open((UIElement)sender, items);
    }

    private static object VariantMenu(ScheduleVariant v) => UiKit.Sub($"{v.Name} ({v.SavedAt:dd.MM HH:mm})", Ui.SymbolRegular.CalendarLtr24,
    [
        UiKit.Plain(L.T("Повернутися до цього варіанта"), () =>
        {
            E.ApplyGenerated(v.Placements.Select(p => p.Clone()).ToList());
            S.Toast(L.F("Відкрито варіант «{0}».", v.Name), undo: true);
        }),
        UiKit.Plain(L.T("Удалить"), () => { P.Variants.Remove(v); S.MarkDirty(); }),
    ]);

    private async void SaveVariant()
    {
        if (await Dialogs.Prompt(L.T("Зберегти варіант"), L.T("Назва варіанта"), L.F("до {0:dd.MM}", DateTime.Today)) is { Length: > 0 } name) AddVariant(name);
    }

    private static void AddVariant(string name)
    {
        P.Variants.Add(new ScheduleVariant { Name = name, Placements = P.Placements.Select(p => p.Clone()).ToList() });
        // автоматически сохранённых копий держим немного
        while (P.Variants.Count > 15) P.Variants.RemoveAt(0);
        S.MarkDirty();
    }

    private async void Clear()
    {
        var r = await Dialogs.Ask(L.T("Очистить расписание?"),
            L.T("Убрать уроки из сетки? Закреплённые уроки можно оставить. Действие можно отменить (Ctrl+Z)."),
            L.T("Только незакреплённые"), L.T("Все уроки"), L.T("Отмена"));
        if (r == Ui.MessageBoxResult.None) return;
        E.Clear(keepLocked: r == Ui.MessageBoxResult.Primary);
        S.Toast(L.T("Розклад очищено."), undo: true);
    }

    // ------------------------------------------------------------------ составление

    private async void Generate_Click(object sender, RoutedEventArgs e)
    {
        if (_running) return;
        if (E.Analysis is { PlacedCount: > 0 } a)
        {
            // поверх готового расписания: сначала спросить
            var r = await Dialogs.Ask(L.T("Розклад уже є"),
                L.F("«Підлаштувати» виправить його, пересунувши якнайменше уроків.\n«Скласти заново» переставить усе, крім закріплених уроків (зараз їх {0}). Поточний варіант збережеться в меню «⋯ → Збережені варіанти».", a.LockedUnits.Count),
                L.T("Підлаштувати"), L.T("Скласти заново"), L.T("Отмена"));
            if (r == Ui.MessageBoxResult.None) return;
            if (r == Ui.MessageBoxResult.Primary) { await AskAdjust(); return; }
            AddVariant(L.T("перед перескладанням"));
        }
        if (await DataOkAsync()) await Run(SolveMode.Fresh, null, null, preview: false);
    }

    private async void Improve_Click(object sender, RoutedEventArgs e)
    {
        if (!_running && await DataOkAsync()) await Run(SolveMode.Improve, null, null, preview: false);
    }

    private async void Adjust_Click(object sender, RoutedEventArgs e)
    {
        if (!_running) await AskAdjust();
    }

    private void Stop_Click(object sender, RoutedEventArgs e) => _cts?.Cancel();

    /// <summary>Что разрешено менять: дни и классы.</summary>
    private async Task AskAdjust()
    {
        if (E.Analysis is { ErrorCount: 0, UnplacedCount: 0 })
        {
            S.Toast(L.T("Виправляти нічого: накладок немає і всі уроки стоять. Щоб зробити зручніше, натисніть «Покращити»."));
            return;
        }
        var body = new StackPanel { MaxWidth = 480 };
        body.Children.Add(new TextBlock { Text = L.T("Програма виправить накладки й поставить нові уроки, пересунувши якнайменше. Решта залишиться на місці. Де можна змінювати?"), TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 0, 0, 10) });
        var days = new WrapPanel();
        for (var d = 0; d < P.Settings.DaysPerWeek; d++) days.Children.Add(new CheckBox { Content = Week.DayShort[d], IsChecked = true, MinWidth = 62 });
        body.Children.Add(days);
        var classes = new ClassPick(P.SortedClasses(), L.T("Класи:"), all: true) { Margin = new Thickness(0, 10, 0, 0) };
        body.Children.Add(classes);
        if (!await Dialogs.Confirm(L.T("Підлаштувати розклад"), body, L.T("Підлаштувати"))) return;
        var on = days.Children.Cast<CheckBox>().Select((c, i) => (c, i)).Where(x => x.c.IsChecked == true).Select(x => x.i).ToHashSet();
        if (on.Count == 0 || classes.Selected.Count == 0) return;
        var ids = classes.Selected;
        await Adjust(on.Count == P.Settings.DaysPerWeek ? null : on, ids.Count == P.Classes.Count ? null : ids);
    }

    private async Task Adjust(HashSet<int>? days, HashSet<Guid>? classes)
    {
        if (_running || !await DataOkAsync()) return;
        await Run(SolveMode.Adjust, classes is null ? null : u => u.Classes.All(c => classes.Contains(M.Classes[c].Id)), days, preview: true);
    }

    /// <summary>Проверяет данные; если без накладок не получится — объясняет почему и спрашивает.</summary>
    private static async Task<bool> DataOkAsync()
    {
        var errors = Validator.Check(P).Where(i => i.Severity == IssueSeverity.Error).ToList();
        if (errors.Count == 0) return true;
        return await Dialogs.Confirm(L.T("Без накладок не вийде"),
            L.T("Розклад не може бути без накладок, доки є такі проблеми:") + "\n\n" + string.Join("\n", errors.Take(8).Select(x => "• " + x.Text)) +
            (errors.Count > 8 ? L.F("\n… и ещё {0}", errors.Count - 8) : ""), L.T("Виправити"), L.T("Все одно скласти"), closeIsYes: true);
    }

    private async Task Run(SolveMode mode, Func<UnitInfo, bool>? canMove, HashSet<int>? days, bool preview)
    {
        if (_running) return;
        E.CancelPreview();
        var project = P;
        var cts = _cts = new CancellationTokenSource();
        SetRunning(true, mode);
        Info.IsOpen = false;
        var model = CompiledModel.Build(project, project.Placements, keepLocked: true);
        if (canMove != null || days != null) model.Restrict(canMove ?? (_ => true), days);
        var progress = new Progress<SolveProgress>(x => { if (_running && !_disposed) ShowProgress(x, mode); });
        SolveResult res;
        try
        {
            res = await Task.Run(() => Solver.Solve(model, new SolveOptions { Mode = mode }, cts.Token, progress));
        }
        catch (Exception ex)
        {
            if (_disposed) return;
            SetRunning(false, mode);
            ShowInfo(L.T("Ошибка генерации"), ex.Message, Ui.InfoBarSeverity.Error);
            return;
        }
        if (_disposed || P != project) return; // тем временем открыли другой проект или отменили правку
        SetRunning(false, mode);
        // закрепление, которое было только на время поиска, в расписание не попадает
        var locked = project.Placements.Where(p => p.Locked).Select(p => (p.ItemId, p.Unit)).ToHashSet();
        foreach (var p in res.Placements) p.Locked = locked.Contains((p.ItemId, p.Unit));

        if (preview) ShowPreview(res, mode, days != null || canMove != null);
        else
        {
            E.ApplyGenerated(res.Placements);
            ShowResult(res);
        }
    }

    private void ShowProgress(SolveProgress x, SolveMode mode)
    {
        Progress.Value = x.Fraction;
        var clean = x.HardViolations == 0 && x.Unplaced == 0;
        if (mode == SolveMode.Adjust) ProgressText.Text = clean ? L.T("Накладок немає ✓ Шукаємо, як зсунути ще менше…") : L.T("Прибираємо накладки, зсуваючи якнайменше…");
        else ProgressText.Text = clean ? L.T("Накладок немає ✓ Робимо зручніше…") : L.T("Розставляємо уроки без накладок…");
        StopButton.Content = clean ? L.T("Досить, залишити так") : L.T("Зупинити");
        StopButton.Appearance = clean ? Ui.ControlAppearance.Primary : Ui.ControlAppearance.Secondary;
        var notes = new List<string>();
        void Note(string name, int from, int to) { if (from > 0 || to > 0) notes.Add(from == to ? $"{name}: {to}" : $"{name}: {from} → {to}"); }
        if (clean && mode != SolveMode.Adjust)
        {
            Note(L.T("Вікон у вчителів"), x.Start.TeacherGaps, x.Best.TeacherGaps);
            Note(L.T("складних предметів наприкінці дня"), x.Start.HardLate, x.Best.HardLate);
            Note(L.T("повторів урозкид"), x.Start.ApartLessons, x.Best.ApartLessons);
        }
        else if (!clean) notes.Add(L.F("Залишилося прибрати накладок: {0}", Math.Max(1, x.HardViolations)));
        ProgressNote.Text = string.Join("   ·   ", notes);
    }

    private void ShowResult(SolveResult res)
    {
        var a = E.Analysis!;
        if (a.ErrorCount == 0 && a.UnplacedCount == 0)
        {
            ShowInfo(a.Quality switch { Quality.Excellent => L.T("Готово, відмінно"), Quality.Good => L.T("Готово, добре"), _ => L.T("Готово") },
                L.F("Накладок немає, усі {0} уроків розставлено, вікон у вчителів: {1}. Можна поправити вручну або натиснути «Покращити».", a.PlacedCount, a.TeacherGaps) + DutyNote(), Ui.InfoBarSeverity.Success);
            return;
        }
        ShowInfo(L.T("Без накладок не вийшло"), Explain(a), Ui.InfoBarSeverity.Warning);
    }

    private static string DutyNote() => E.DutiesChanged > 0 ? " " + L.F("Чергування оновлено під новий розклад, змінено: {0}.", E.DutiesChanged) : "";

    /// <summary>Почему не получилось без накладок и что изменить.</summary>
    private static string Explain(ScheduleAnalysis a)
    {
        var top = a.Issues.Where(i => i.Severity == IssueSeverity.Error).Take(2).Select(i => i.Text).ToList();
        var tight = P.Teachers
            .Select(t => (t, h: P.TeacherHours(t.Id), f: Validator.FreeSlots(t, P.Settings.DaysPerWeek, P.Settings.PeriodsPerDay, t.MaxLessonsPerDay)))
            .Where(x => x.h > 0 && x.h >= x.f * 0.85).OrderByDescending(x => x.h / (double)Math.Max(1, x.f)).Take(2)
            .Select(x => L.F("{0}: {1} уроків на {2} вільних місць", x.t.Display, x.h, x.f)).ToList();
        var text = top.Count > 0 ? string.Join("; ", top) + ". " : L.F("Не розміщено {0} год. ", a.UnplacedCount);
        return text + (tight.Count > 0
            ? L.F("Найтісніше: {0}. Дайте їм більше вільного часу або передайте частину уроків іншому.", string.Join("; ", tight))
            : L.T("Спробуйте послабити обмеження вчителів або додати ще один урок на день."));
    }

    // ------------------------------------------------------------------ просмотр изменений

    private void ShowPreview(SolveResult res, SolveMode mode, bool limited)
    {
        var diff = E.Diff(res.Placements);
        var total = M.Units.Sum(u => u.Length);
        if (diff.Count == 0)
        {
            S.Toast(mode == SolveMode.Adjust
                ? limited ? L.T("У цих межах виправити не вийшло. Дозвольте змінювати більше днів або класів.") : L.T("Кращого варіанта не знайдено.")
                : L.T("Кращого варіанта не знайдено."));
            return;
        }
        _previewList = diff.Select(d => new Issue { Severity = IssueSeverity.Info, Text = d.Text, ClassId = M.Classes[M.Units[d.Unit].Class].Id, Units = [d.Unit] }).ToList();
        E.ShowPreview(res.Placements, diff.Select(d => d.Unit));
        var a = E.Analysis!;
        var text = L.F("Зміниться уроків: {0} з {1}.", diff.Count, total);
        if (a.ErrorCount > 0 || a.UnplacedCount > 0)
            text += " " + (limited ? L.T("Але в цих межах прибрати всі накладки не вийшло: дозвольте змінювати більше днів або класів.") : L.T("Але всі накладки прибрати не вийшло.")) + " " + Explain(a);
        PreviewText.Text = text;
        // показываем класс, в котором что-то меняется
        if (Mode == "class" && !diff.Any(d => M.Units[d.Unit].Classes.Any(c => M.Classes[c].Id == CurrentId))) Open("class", M.Classes[M.Units[diff[0].Unit].Class].Id, -1);
    }

    private void Accept_Click(object sender, RoutedEventArgs e)
    {
        E.AcceptPreview();
        S.Toast(L.T("Зміни застосовано.") + DutyNote(), undo: true);
    }

    private void Reject_Click(object sender, RoutedEventArgs e) => E.CancelPreview();

    private void SetRunning(bool running, SolveMode mode)
    {
        _running = running;
        ProgressPanel.Visibility = running ? Visibility.Visible : Visibility.Collapsed;
        Main.IsEnabled = !running;
        ModeDuty.IsEnabled = ModeDates.IsEnabled = !running;
        if (running)
        {
            Progress.Value = 0;
            ProgressText.Text = mode == SolveMode.Adjust ? L.T("Прибираємо накладки, зсуваючи якнайменше…") : L.T("Розставляємо уроки без накладок…");
            ProgressNote.Text = "";
            StopButton.Content = L.T("Зупинити");
        }
        RenderAll();
    }

    private void ShowInfo(string title, string text, Ui.InfoBarSeverity severity)
    {
        Info.Title = title;
        Info.Message = text;
        Info.Severity = severity;
        Info.IsOpen = true;
    }
}
