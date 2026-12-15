using System.Windows.Data;
using System.Windows.Media.Animation;
using System.Windows.Threading;
using ScheduleCreator.Core.Data;
using Ui = Wpf.Ui.Controls;

namespace ScheduleCreator.App.Views;

public partial class CurriculumView : UserControl, IActivatable, IDisposable
{
    private ListCollectionView? _items;
    private bool _loadingList;
    private bool _queued;

    public CurriculumView()
    {
        InitializeComponent();
        S.DataChanged += OnData;
        Grid.AddHandler(Picker.PickedByUserEvent, new RoutedEventHandler(OnPicked));
        UiKit.RowMenu<CurriculumItem>(Grid, it =>
        [
            UiKit.Item(L.T("Дублювати"), Ui.SymbolRegular.Copy24, () => Duplicate(it)),
            UiKit.Item(L.T("Скопіювати в інші класи…"), Ui.SymbolRegular.CopyArrowRight24, () => CopyRow(it), S.Project.Classes.Count > 1 && S.Project.FindSubject(it.SubjectId) != null),
            UiKit.Item(L.T("Така сама аудиторія в інших класах…"), Ui.SymbolRegular.ConferenceRoom24, () => OfferRoom(RoomPlan.Slots(S.Project, it).FirstOrDefault()), it.RoomId != null && RoomPlan.Slots(S.Project, it).Any(x => RoomPlan.SameSubject(S.Project, x).Count + RoomPlan.SameTeacher(S.Project, x).Count > 0)),
            UiKit.Item(L.T("Провести разом з іншим класом…"), Ui.SymbolRegular.PeopleTeam24, () => Joint(it), S.Project.Classes.Count > 1 && S.Project.FindSubject(it.SubjectId) != null),
            UiKit.Item(L.T("Групи міняються предметами…"), Ui.SymbolRegular.ArrowSwap24, () => Swap(it), CanSwap(it)),
            UiKit.Item(L.T("Розклад цього вчителя"), Ui.SymbolRegular.PersonBoard24, () => S.OpenSchedule("teacher", it.TeacherId), it.TeacherId != null && S.Project.Placements.Count > 0),
            new Separator(),
            UiKit.Item(L.T("Удалить"), Ui.SymbolRegular.Delete24, () => Delete(it)),
        ]);
        UiKit.RowMenu<ClassRow>(ClassList, r =>
        [
            UiKit.Item(L.T("Показати розклад"), Ui.SymbolRegular.CalendarLtr24, () => S.OpenSchedule("class", r.Class.Id), S.Project.Placements.Count > 0),
            UiKit.Item(L.T("Взяти план з іншого класу…"), Ui.SymbolRegular.Copy24, () => PlanCopy.Into(r.Class), S.Project.Classes.Count > 1),
            UiKit.Item(L.T("Очистити план"), Ui.SymbolRegular.Eraser24, () => ClearPlan(r.Class), r.Hours > 0),
        ]);
    }

    private static AppState S => AppState.Instance;
    private SchoolClass? Current => (ClassList.SelectedItem as ClassRow)?.Class;

    public void Dispose() => S.DataChanged -= OnData;

    public void OnActivated()
    {
        _items = new ListCollectionView(S.Project.Curriculum) { Filter = o => o is CurriculumItem { SwapId: null } it && it.ClassId == Current?.Id };
        FillClasses();
        Grid.ItemsSource = _items;
        UpdateSummary();
    }

    private void FillClasses()
    {
        _loadingList = true;
        var id = UiState.PlanClass;
        var rows = S.Project.SortedClasses().Select(c => new ClassRow(c)).ToList();
        ClassList.ItemsSource = rows;
        ClassList.SelectedItem = rows.FirstOrDefault(r => r.Class.Id == id) ?? rows.FirstOrDefault();
        UiState.PlanClass = Current?.Id;
        _loadingList = false;
        _items?.Refresh();
    }

    private void OnData(object? sender, string? prop)
    {
        if (!IsVisible || sender is not CurriculumItem || _queued) return;
        _queued = true;
        Dispatcher.BeginInvoke(DispatcherPriority.Background, () =>
        {
            _queued = false;
            if (!IsVisible) return;
            RefreshRows();
            UpdateSummary();
        });
    }

    /// <summary>Обновляет часы в списке классов, не сбивая выбор.</summary>
    private void RefreshRows()
    {
        _loadingList = true;
        var id = Current?.Id;
        var rows = S.Project.SortedClasses().Select(c => new ClassRow(c)).ToList();
        ClassList.ItemsSource = rows;
        ClassList.SelectedItem = rows.FirstOrDefault(r => r.Class.Id == id);
        _loadingList = false;
    }

    private void ClassList_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_loadingList) return;
        UiState.PlanClass = Current?.Id;
        _items?.Refresh();
        UpdateSummary();
        RoomBar.Visibility = Visibility.Collapsed;
    }

    // ------------------------------------------------------------------ аудитории

    /// <summary>Аудитория выбрана — предлагаем одним нажатием поставить её и в других классах.</summary>
    private void OnPicked(object sender, RoutedEventArgs e)
    {
        if (e.OriginalSource is not Picker { DataContext: CurriculumItem it } pick) return;
        RoomBar.Visibility = Visibility.Collapsed;
        if (pick.Kind != PickKind.Room) return;
        var group = BindingOperations.GetBinding(pick, Picker.ValueProperty)?.Path.Path == nameof(CurriculumItem.Group2RoomId) ? 2 : 1;
        OfferRoom(RoomPlan.Slots(S.Project, it).FirstOrDefault(x => x.Group == group));
    }

    private void OfferRoom(RoomSlot slot)
    {
        var p = S.Project;
        if (slot.Item is null || p.FindRoom(slot.Room) is not { } room || p.FindSubject(slot.SubjectId) is not { } subject) return;
        var same = RoomPlan.SameSubject(p, slot);
        var his = RoomPlan.SameTeacher(p, slot);
        if (his.Count == same.Count && his.All(x => same.Any(y => y.Item == x.Item && y.Group == x.Group))) his = []; // то же самое второй раз не предлагаем
        if (same.Count + his.Count == 0) return;
        RoomBarItems.Children.Clear();
        RoomBarItems.Children.Add(new TextBlock { Text = L.F("{0} поставити ще:", room.Name), VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 10, 0) });
        void Add(string text, List<RoomSlot> list)
        {
            if (list.Count == 0) return;
            var names = list.Select(x => $"{p.FindClass(x.Item.ClassId)?.Name} — {p.FindSubject(x.SubjectId)?.Name}" + (p.FindRoom(x.Room) is { } old ? $" ({old.Name})" : ""));
            var b = new Ui.Button { Content = text, Margin = new Thickness(0, 2, 8, 2), ToolTip = string.Join("\n", names) };
            b.Click += (_, _) =>
            {
                RoomBar.Visibility = Visibility.Collapsed;
                foreach (var x in list) { var y = x; y.Room = room.Id; }
                S.Editor.Refresh();
                S.Toast(L.F("{0} поставлено в рядках плану: {1}.", room.Name, list.Count), undo: true);
            };
            RoomBarItems.Children.Add(b);
        }
        Add(L.F("«{0}» в інших класах ({1})", subject.Display, string.Join(", ", same.Select(x => p.FindClass(x.Item.ClassId)?.Name))), same);
        Add(L.F("усі уроки: {0} ({1})", p.FindTeacher(slot.TeacherId)?.Display, his.Count), his);
        RoomBar.Visibility = Visibility.Visible;
    }

    private void RoomBarClose_Click(object sender, RoutedEventArgs e) => RoomBar.Visibility = Visibility.Collapsed;

    private void FillRooms()
    {
        var (filled, left) = RoomPlan.FillEmpty(S.Project);
        S.Editor.Refresh();
        S.Toast(filled == 0 && left == 0 ? L.T("Порожніх аудиторій у плані немає.")
            : L.F("Заповнено аудиторій: {0}.", filled) + (left > 0 ? " " + L.F("Залишилося порожніх: {0}. Додайте аудиторії або вкажіть їх самі.", left) : ""), undo: filled > 0);
    }

    private void UpdateSummary()
    {
        var c = Current;
        Actions.Visibility = c is null ? Visibility.Collapsed : Visibility.Visible;
        var items = c is null ? [] : S.Project.Curriculum.Where(i => i.ClassId == c.Id).ToList();
        Empty.Visibility = items.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        Grid.Visibility = items.All(i => i.SwapId != null) ? Visibility.Collapsed : Visibility.Visible;
        FillSwaps(c);
        if (c is null)
        {
            Header.Text = "";
            Summary.Text = "";
            EmptyText.Text = L.T("Спочатку створіть класи на вкладці «Класи».");
            return;
        }
        EmptyText.Text = L.F("План класу {0} ще порожній. Додайте предмети або візьміть план з іншого класу.", c.Name);

        var p = S.Project;
        var row = new ClassRow(c);
        var set = p.Settings;
        var cap = Math.Min(c.MaxLessonsPerDay <= 0 ? set.PeriodsPerDay : c.MaxLessonsPerDay, set.PeriodsPerDay - c.StartPeriod + 1) * set.DaysPerWeek;
        var noSubject = items.Count(i => p.FindSubject(i.SubjectId) is null);
        var noTeacher = items.Count(i => p.FindSubject(i.SubjectId) != null && !p.IsComplete(i));
        Header.Text = L.F("Класс {0}", c.Name);
        AssignButton.Content = L.F("Призначити вчителів для {0}", c.Name);
        AssignButton.IsEnabled = noTeacher > 0;
        var parts = new List<string> { L.F("{0} ч. в неделю", row.All) + (row.All > row.Hours ? L.F(" (у нормі — {0})", row.Hours) : "") };
        if (row.All > cap) parts.Add(L.F("у сітку вміститься лише {0}", cap));
        else if (row.Over) parts.Add(row.Note);
        if (noSubject > 0) parts.Add(L.F("не вибрано предмет: {0}", noSubject));
        if (noTeacher > 0) parts.Add(L.F("без учителя: {0}", noTeacher));
        Summary.Text = string.Join("  ·  ", parts);
        Summary.SetResourceReference(TextBlock.ForegroundProperty,
            row.All > cap ? "SystemFillColorCriticalBrush" : row.Over || noTeacher + noSubject > 0 ? "SystemFillColorCautionBrush" : "TextFillColorSecondaryBrush");
    }

    // ------------------------------------------------------------------ строки

    private void Add_Click(object sender, RoutedEventArgs e)
    {
        if (Current is not { } c) return;
        Append(new CurriculumItem { ClassId = c.Id, HoursPerWeek = 1 });
    }

    private void Append(CurriculumItem it)
    {
        S.Project.Curriculum.Add(it);
        RefreshRows();
        UpdateSummary();
        Pages.FocusRow(Grid, it);
    }

    private void Duplicate(CurriculumItem it)
    {
        var copy = it.Clone();
        copy.JointId = null;
        Append(copy);
    }

    private void Joint_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not FrameworkElement { DataContext: CurriculumItem it } b) return;
        if (it.JointId != null) { Joint(it); return; }
        if (it.SyncId != null) { Joint(it, sync: true); return; }
        // два разных случая: общий урок или разные уроки в одно время
        var menu = new ContextMenu { PlacementTarget = b, Placement = System.Windows.Controls.Primitives.PlacementMode.Bottom };
        menu.Items.Add(UiKit.Item(L.T("Спільний урок з іншим класом…"), Ui.SymbolRegular.PeopleTeam24, () => Joint(it)));
        menu.Items.Add(UiKit.Item(L.T("В один час з уроком іншого класу…"), Ui.SymbolRegular.ArrowSync24, () => Joint(it, sync: true)));
        if (CanSwap(it)) menu.Items.Add(UiKit.Item(L.T("Групи міняються предметами…"), Ui.SymbolRegular.ArrowSwap24, () => Swap(it)));
        menu.IsOpen = true;
    }

    private static bool CanSwap(CurriculumItem it) => it.IsSplit && it.Group2SubjectId is { } g2 && g2 != it.SubjectId && S.Project.FindSubject(g2) != null;

    private async void Swap(CurriculumItem it) => AfterSwap(await SwapDialog.Edit(GroupSwap.FromRow(S.Project, it), it));

    private void AfterSwap(bool changed)
    {
        if (!changed) return;
        _items?.Refresh();
        RefreshRows();
        UpdateSummary();
    }

    /// <summary>Блоки «групи міняються предметами» над таблицей: строки набора в таблице не показываются.</summary>
    private void FillSwaps(SchoolClass? c)
    {
        Swaps.Children.Clear();
        if (c is null) return;
        var p = S.Project;
        string Name(Guid? id) => p.FindSubject(id)?.Display ?? "?";
        string Who(Guid? id) => p.FindTeacher(id)?.Display ?? L.T("без учителя");
        foreach (var s in GroupSwap.Of(p, c.Id))
        {
            var text = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
            text.Children.Add(new TextBlock { Text = $"{Name(s.A)}  ⇄  {Name(s.B)}", FontSize = 15, FontWeight = FontWeights.SemiBold });
            var line = (s.OneA ? $"{Name(s.A)}: {Who(s.TeacherA1)}" : L.F("{0}: {1} (1 гр.), {2} (2 гр.)", Name(s.A), Who(s.TeacherA1), Who(s.TeacherA2))) + " · " + (s.TeacherB2 != null && s.TeacherB2 != s.TeacherB
                           ? L.F("{0}: {1} (1 гр.), {2} (2 гр.)", Name(s.B), Who(s.TeacherB), Who(s.TeacherB2)) : $"{Name(s.B)}: {Who(s.TeacherB)}")
                       + " · " + L.F("{0} + {1} год", s.HoursA, s.HoursB)
                       + (s.Classes.Count > 1 ? " · " + L.F("разом із {0}", string.Join(", ", s.Classes.Skip(1).Select(x => p.FindClass(x)?.Name))) : "");
            var sub = new TextBlock { Text = line, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 2, 0, 0) };
            sub.SetResourceReference(TextBlock.ForegroundProperty, "TextFillColorSecondaryBrush");
            text.Children.Add(sub);
            var edit = new Ui.Button { Content = L.T("Налаштувати"), Icon = new Ui.SymbolIcon { Symbol = Ui.SymbolRegular.Settings24 }, Margin = new Thickness(8, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center };
            var spec = s;
            edit.Click += async (_, _) => AfterSwap(await SwapDialog.Edit(spec));
            var del = new Ui.Button { Icon = new Ui.SymbolIcon { Symbol = Ui.SymbolRegular.Delete24 }, Appearance = Ui.ControlAppearance.Transparent, BorderThickness = new Thickness(0), Margin = new Thickness(4, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center, ToolTip = L.T("Удалить") };
            del.Click += async (_, _) =>
            {
                var names = string.Join(", ", spec.Classes.Select(x => p.FindClass(x)?.Name));
                if (!await Dialogs.Confirm(L.T("Прибрати?"), L.F("Прибрати «{0} ⇄ {1}» з плану ({2})? Уроки зникнуть і з розкладу.", Name(spec.A), Name(spec.B), names), L.T("Удалить"))) return;
                GroupSwap.Remove(p, spec.Id!.Value, S.DeleteItem);
                S.Editor.Refresh();
                S.Toast(L.T("Прибрано."), undo: true);
                AfterSwap(true);
            };
            var icon = new Ui.SymbolIcon { Symbol = Ui.SymbolRegular.ArrowSwap24, FontSize = 22, Margin = new Thickness(0, 0, 12, 0), VerticalAlignment = VerticalAlignment.Center };
            icon.SetResourceReference(ForegroundProperty, "AccentTextFillColorPrimaryBrush");
            var dock = new DockPanel();
            DockPanel.SetDock(del, System.Windows.Controls.Dock.Right);
            DockPanel.SetDock(edit, System.Windows.Controls.Dock.Right);
            DockPanel.SetDock(icon, System.Windows.Controls.Dock.Left);
            dock.Children.Add(del);
            dock.Children.Add(edit);
            dock.Children.Add(icon);
            dock.Children.Add(text);
            var card = new Border { Padding = new Thickness(14, 10, 10, 10), Margin = new Thickness(0, 0, 0, 8), CornerRadius = new CornerRadius(6), BorderThickness = new Thickness(1), Child = dock };
            card.SetResourceReference(Border.BackgroundProperty, "CardBackgroundFillColorDefaultBrush");
            card.SetResourceReference(Border.BorderBrushProperty, "CardStrokeColorDefaultBrush");
            Swaps.Children.Add(card);
        }
    }

    private async void NewSwap()
    {
        if (Current is not { } c) return;
        AfterSwap(await SwapDialog.Edit(new SwapSpec { Classes = [c.Id, .. S.Project.SortedClasses().Where(x => x.Id != c.Id && x.Grade == c.Grade).Select(x => x.Id)] }));
    }

    private async void Joint(CurriculumItem it, bool sync = false)
    {
        if (!await (sync ? JointFlow.Sync(it) : JointFlow.Run(it))) return;
        _items?.Refresh();
        RefreshRows();
        UpdateSummary();
    }

    private void Delete_Click(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { DataContext: CurriculumItem it }) Delete(it);
    }

    private void Delete(CurriculumItem it)
    {
        var name = S.Project.FindSubject(it.SubjectId)?.Name;
        S.DeleteItem(it);
        S.Editor.Refresh();
        RefreshRows();
        UpdateSummary();
        if (name != null) S.Toast(L.F("«{0}» прибрано з плану.", name), undo: true);
    }

    private void ClearPlan(SchoolClass c)
    {
        foreach (var it in S.Project.Curriculum.Where(i => i.ClassId == c.Id).ToList()) S.DeleteItem(it);
        S.Editor.Refresh();
        RefreshRows();
        UpdateSummary();
        S.Toast(L.F("План класу {0} очищено.", c.Name), undo: true);
    }

    private static async void CopyRow(CurriculumItem it)
    {
        var p = S.Project;
        var subject = p.FindSubject(it.SubjectId)!;
        var ask = new ClassPick(p.SortedClasses().Where(c => c.Id != it.ClassId), L.F("Куди скопіювати «{0}»? Якщо такий предмет у класі вже є, він не дублюється.", subject.Name), L.T("Разом з учителем"));
        if (!await Dialogs.Confirm(L.T("Скопіювати в інші класи"), ask, L.T("Скопировать"))) return;
        var n = 0;
        foreach (var id in ask.Selected)
        {
            if (p.Curriculum.Any(x => x.ClassId == id && x.SubjectId == it.SubjectId)) continue;
            var copy = it.Clone();
            copy.ClassId = id;
            copy.JointId = null;
            if (!ask.Extra) copy.TeacherId = copy.Group2TeacherId = copy.RoomId = copy.Group2RoomId = null;
            p.Curriculum.Add(copy);
            n++;
        }
        S.Toast(L.F("Додано в класів: {0}.", n), undo: n > 0);
    }

    // ------------------------------------------------------------------ действия с классом

    private void Copy_Click(object sender, RoutedEventArgs e)
    {
        if (Current is { } c) PlanCopy.Into(c);
    }

    private void More_Click(object sender, RoutedEventArgs e)
    {
        var all = S.Project.Curriculum.Count(i => S.Project.FindSubject(i.SubjectId) != null && !S.Project.IsComplete(i));
        UiKit.Open((UIElement)sender,
        [
            UiKit.Item(L.T("Призначити вчителів у всіх класах"), Ui.SymbolRegular.Wand24, () => Assign(S.Project.Classes.Select(c => c.Id)), all > 0),
            UiKit.Item(L.T("Заповнити порожні аудиторії у всіх класах"), Ui.SymbolRegular.ConferenceRoom24, FillRooms, S.Project.Rooms.Count > 0 && RoomPlan.Slots(S.Project).Any(x => x.Room is null)),
            UiKit.Item(L.T("Групи міняються предметами…"), Ui.SymbolRegular.ArrowSwap24, NewSwap, Current != null),
            UiKit.Item(L.T("Замінити вчителя на іншого…"), Ui.SymbolRegular.PersonSwap24, () => ReplaceFlow.Run(null), S.Project.Teachers.Count > 1),
            UiKit.Item(L.T("Очистити план класу"), Ui.SymbolRegular.Eraser24, () => { if (Current is { } c) ClearPlan(c); }, Current != null && S.Project.ClassHours(Current.Id) > 0),
        ]);
    }

    private void Assign_Click(object sender, RoutedEventArgs e)
    {
        if (Current is { } c) Assign([c.Id]);
    }

    private void Assign(IEnumerable<Guid> classes)
    {
        var r = TeacherAssigner.AssignClasses(S.Project, classes);
        var text = L.F("Призначено рядків: {0}.", r.Filled.Count);
        if (r.Missing.Count > 0)
            text += " " + L.F("Без учителя залишилися: {0}. Позначте ці предмети комусь на вкладці «Учителі».", string.Join(", ", r.Missing));
        S.Toast(text, undo: r.Filled.Count > 0);
        Highlight(r.Filled);
    }

    /// <summary>Ненадолго подсвечивает заполненные строки, чтобы их было легко проверить.</summary>
    private void Highlight(List<CurriculumItem> items)
    {
        Dispatcher.BeginInvoke(DispatcherPriority.ContextIdle, () =>
        {
            foreach (var it in items)
            {
                if (Grid.ItemContainerGenerator.ContainerFromItem(it) is not DataGridRow row) continue;
                var brush = new System.Windows.Media.SolidColorBrush(ColorUtil.FromHex("#22C55E", 0x66).Color);
                row.Background = brush;
                var fade = new DoubleAnimation(1, 0, TimeSpan.FromSeconds(4)) { BeginTime = TimeSpan.FromSeconds(1) };
                fade.Completed += (_, _) => row.ClearValue(BackgroundProperty);
                brush.BeginAnimation(System.Windows.Media.Brush.OpacityProperty, fade);
            }
        });
    }
}

/// <summary>Общий урок: выбор классов, которые сидят вместе.</summary>
public static class JointFlow
{
    private static AppState S => AppState.Instance;

    /// <summary>Разные уроки разных классов в один час (в 9А IT — в 9Б английский). true — связь изменена.</summary>
    public static async Task<bool> Sync(CurriculumItem it)
    {
        var p = S.Project;
        if (p.FindSubject(it.SubjectId) is not { } subject || it.HoursPerWeek <= 0)
        {
            S.Toast(L.T("Спочатку оберіть предмет і години."));
            return false;
        }
        var now = p.SyncItems(it).Skip(1).ToHashSet();
        var grade = p.FindClass(it.ClassId)?.Grade ?? 0;
        var rows = p.SortedClasses().Where(c => c.Id != it.ClassId).OrderBy(c => Math.Abs(c.Grade - grade))
            .SelectMany(c => p.Curriculum.Where(x => x.ClassId == c.Id && x.JointId is null && x.HoursPerWeek >= it.HoursPerWeek && p.FindSubject(x.SubjectId) != null
                                                     && (x.SyncId is null || now.Contains(x)))).ToList();
        if (rows.Count == 0)
        {
            S.Toast(L.F("В інших класах немає уроків на {0} год і більше.", it.HoursPerWeek));
            return false;
        }
        var panel = new StackPanel { MaxWidth = 500 };
        panel.Children.Add(new TextBlock
        {
            Text = L.F("Які уроки інших класів мають іти в той самий час, що й «{0}» у {1} ({2} год)? Кожен клас на своєму уроці, зі своїм учителем і в своїй аудиторії.", subject.Name, p.FindClass(it.ClassId)?.Name, it.HoursPerWeek),
            TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 0, 0, 10),
        });
        var boxes = new List<(CurriculumItem row, CheckBox box)>();
        var list = new StackPanel();
        foreach (var x in rows)
        {
            var hours = x.HoursPerWeek > it.HoursPerWeek ? L.F("{0} з {1} год", it.HoursPerWeek, x.HoursPerWeek) : L.F("{0} год", x.HoursPerWeek);
            var b = new CheckBox { Content = $"{p.FindClass(x.ClassId)?.Name} · {p.FindSubject(x.SubjectId)?.Name} · {p.FindTeacher(x.TeacherId)?.Display ?? "—"} · {hours}", IsChecked = now.Contains(x), Margin = new Thickness(0, 2, 0, 2) };
            // у класса в этот час может быть только один урок
            b.Checked += (_, _) => { foreach (var o in boxes) if (o.box != b && o.row.ClassId == x.ClassId) o.box.IsChecked = false; };
            boxes.Add((x, b));
            list.Children.Add(b);
        }
        panel.Children.Add(new ScrollViewer { Content = list, MaxHeight = 320, VerticalScrollBarVisibility = ScrollBarVisibility.Auto });
        panel.Children.Add(new TextBlock { Text = L.T("Якщо в позначеному рядку годин більше, потрібні години стануть окремим рядком, решта залишиться як була. Щоб повернути окремі уроки, зніміть усі позначки."), TextWrapping = TextWrapping.Wrap, Opacity = 0.7, Margin = new Thickness(0, 10, 0, 0) });
        if (!await Dialogs.Confirm(L.T("Уроки в один час"), panel, L.T("Зберегти"))) return false;
        var chosen = boxes.Where(x => x.box.IsChecked == true).Select(x => x.row).ToList();
        if (chosen.ToHashSet().SetEquals(now)) return false;
        var n = S.SetSync(it, chosen);
        S.Toast(n > 1 ? L.F("В один час: {0}.", string.Join(", ", p.SyncItems(it).Select(x => p.FindClass(x.ClassId)?.Name + " " + p.FindSubject(x.SubjectId)?.Display))) : L.T("Уроки знову окремі."), undo: true);
        return true;
    }

    /// <summary>true — связь изменена.</summary>
    public static async Task<bool> Run(CurriculumItem it)
    {
        var p = S.Project;
        if (p.FindSubject(it.SubjectId) is not { } subject)
        {
            S.Toast(L.T("Спочатку оберіть предмет."));
            return false;
        }
        var now = p.JointItems(it).Where(x => x != it).Select(x => x.ClassId).ToHashSet();
        var near = p.SortedClasses().Where(c => c.Id != it.ClassId).OrderBy(c => Math.Abs(c.Grade - (p.FindClass(it.ClassId)?.Grade ?? 0)));
        var split = ScheduleCreator.Core.Export.TimetableBuilder.IsSplit(p, it);
        string Who(Guid? id) => p.FindTeacher(id)?.Display ?? "—";
        var text = split
            ? L.F("З ким змішати групи «{0}» у {1}? Учні всіх позначених класів діляться на дві спільні групи (1 гр. — {2}, 2 гр. — {3}). Обидві займаються в один час.", subject.Name, p.FindClass(it.ClassId)?.Name, Who(it.TeacherId), Who(it.Group2TeacherId))
            : L.F("З ким разом проходить «{0}» у {1}? Один учитель, одна аудиторія й один час. У вчителя такий урок рахується один раз.", subject.Name, p.FindClass(it.ClassId)?.Name);
        var ask = new ClassPick(near, text, on: now);
        if (!split && !subject.ByDay)
            ask.Children.Add(new TextBlock { Text = L.T("Потрібні дві групи з учнів різних класів, наприклад сильна й слабка? Спершу позначте в цьому рядку «Групи» і вкажіть другого вчителя."), TextWrapping = TextWrapping.Wrap, Opacity = 0.7, Margin = new Thickness(0, 10, 0, 0) });
        ask.Children.Add(new TextBlock { Text = L.T("Щоб повернути окремі уроки, зніміть усі позначки."), TextWrapping = TextWrapping.Wrap, Opacity = 0.7, Margin = new Thickness(0, 10, 0, 0) });
        if (!await Dialogs.Confirm(L.T("Спільний урок"), ask, L.T("Зберегти"))) return false;
        if (ask.Selected.SetEquals(now)) return false;
        var n = S.SetJoint(it, ask.Selected);
        S.Toast(n > 1 ? L.F("Спільний урок: {0}.", p.ClassNames(it)) : L.T("Уроки знову окремі."), undo: true);
        return true;
    }
}

/// <summary>Выбор классов флажками для диалогов.</summary>
public sealed class ClassPick : StackPanel
{
    private readonly List<(Guid id, CheckBox box)> _boxes = [];
    private readonly CheckBox? _extra;

    public ClassPick(IEnumerable<SchoolClass> classes, string text, string? extra = null, bool all = false, HashSet<Guid>? on = null)
    {
        MaxWidth = 470;
        Children.Add(new TextBlock { Text = text, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 0, 0, 10) });
        var wrap = new WrapPanel();
        foreach (var c in classes)
        {
            var b = new CheckBox { Content = c.Name, MinWidth = 78, IsChecked = all || on?.Contains(c.Id) == true };
            b.Checked += (_, _) => Changed?.Invoke();
            b.Unchecked += (_, _) => Changed?.Invoke();
            _boxes.Add((c.Id, b));
            wrap.Children.Add(b);
        }
        Children.Add(wrap);
        if (extra is null) return;
        _extra = new CheckBox { Content = extra, IsChecked = true, Margin = new Thickness(0, 10, 0, 0) };
        Children.Add(_extra);
    }

    public event Action? Changed;
    public HashSet<Guid> Selected => _boxes.Where(x => x.box.IsChecked == true).Select(x => x.id).ToHashSet();
    public bool Extra => _extra?.IsChecked == true;
}

/// <summary>«Взяти план з іншого класу»: источник и нужно ли брать учителей.</summary>
public static class PlanCopy
{
    private static AppState S => AppState.Instance;

    public static async void Into(SchoolClass c)
    {
        var p = S.Project;
        // ближайшие классы с заполненным планом — первыми
        var sources = p.SortedClasses().Where(x => x.Id != c.Id && p.ClassHours(x.Id) > 0).OrderBy(x => Math.Abs(x.Grade - c.Grade)).ToList();
        if (sources.Count == 0)
        {
            await Dialogs.Info(L.T("Взяти план з іншого класу"), L.T("Поки що немає іншого класу із заповненим планом."));
            return;
        }
        var list = new ComboBox { ItemsSource = sources, SelectedIndex = 0, MinWidth = 140, HorizontalAlignment = HorizontalAlignment.Left };
        var teachers = new CheckBox { Content = L.T("Разом з учителями"), IsChecked = true, Margin = new Thickness(0, 8, 0, 0) };
        var body = new StackPanel { MaxWidth = 460, Children = { new TextBlock { Text = L.F("З якого класу взяти план для {0}?", c.Name), Margin = new Thickness(0, 0, 0, 8) }, list, teachers } };
        if (p.ClassHours(c.Id) > 0)
            body.Children.Add(new TextBlock { Text = L.F("Теперішній план {0} ({1} год) буде замінено.", c.Name, p.ClassHours(c.Id)), TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 10, 0, 0) });
        if (!await Dialogs.Confirm(L.T("Взяти план з іншого класу"), body, L.T("Скопировать")) || list.SelectedItem is not SchoolClass from) return;
        S.CopyPlan(from.Id, c.Id, teachers.IsChecked == true);
        S.OpenPlan(c.Id);
        S.Toast(L.F("План {0} скопійовано в {1}.", from.Name, c.Name), undo: true);
    }
}

/// <summary>Замена учителя: кого, на кого и в каких классах; затем предлагает подстроить расписание.</summary>
public static class ReplaceFlow
{
    private static AppState S => AppState.Instance;

    public static async void Run(Guid? teacher, Guid? onlyClass = null)
    {
        var p = S.Project;
        var from = new Picker { Kind = PickKind.Teacher, Value = teacher, Width = 220, HorizontalAlignment = HorizontalAlignment.Left };
        var to = new Picker { Kind = PickKind.Teacher, Width = 220, HorizontalAlignment = HorizontalAlignment.Left };
        var classes = new ClassPick(p.SortedClasses(), L.T("У яких класах замінити:"), all: onlyClass is null);
        if (onlyClass is { } oc)
            foreach (var b in classes.Children.OfType<WrapPanel>().Single().Children.OfType<CheckBox>()) b.IsChecked = (string)b.Content == p.FindClass(oc)?.Name;
        var grid = new StackPanel
        {
            Children =
            {
                new TextBlock { Text = L.T("Кого замінити") }, from,
                new TextBlock { Text = L.T("На кого"), Margin = new Thickness(0, 8, 0, 0) }, to,
                new FrameworkElement { Height = 12 }, classes,
            },
        };
        if (!await Dialogs.Confirm(L.T("Замінити вчителя"), grid, L.T("Замінити"))) return;
        if (from.Value is not { } a || to.Value is not { } b2 || a == b2 || classes.Selected.Count == 0)
        {
            S.Toast(L.T("Заміну не виконано: оберіть двох різних учителів і хоча б один клас."));
            return;
        }
        var all = classes.Selected.Count == p.Classes.Count;
        var before = S.Editor.Analysis?.ErrorCount ?? 0;
        var n = S.ReplaceTeacher(a, b2, all ? null : classes.Selected);
        var errors = (S.Editor.Analysis?.ErrorCount ?? 0) - before;
        if (n == 0) { S.Toast(L.F("{0} не веде уроків у вибраних класах.", p.FindTeacher(a)?.Display)); return; }
        if (errors <= 0 || p.Placements.Count == 0)
        {
            S.Toast(L.F("Замінено в рядках плану: {0}. Розклад не зсунувся.", n), undo: true);
            S.OpenPlan(UiState.PlanClass ?? p.SortedClasses().First().Id);
            return;
        }
        if (await Dialogs.Confirm(L.T("Учитель зайнятий"),
                L.F("{0} у деякі з цих годин уже має уроки: накладок — {1}. Підлаштувати розклад, пересунувши якнайменше уроків?", p.FindTeacher(b2)?.Display, errors),
                L.T("Підлаштувати"), L.T("Пізніше")))
        {
            ScheduleView.AdjustOnOpen = true;
            S.OpenSchedule("teacher", b2);
        }
    }
}
