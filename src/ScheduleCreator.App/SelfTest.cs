using ScheduleCreator.Core.Data;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using ScheduleCreator.App.Controls;
using ScheduleCreator.App.Views;
using ScheduleCreator.Core.Engine;

namespace ScheduleCreator.App;

/// <summary>
/// Скрытый режим самопроверки: Scheduler.exe --selftest &lt;папка&gt; [dark|light] [size=ШxВ] [файл проекта] [--lang=uk|en]
/// Открывает демо-школу или копию указанного файла, проходит по всем страницам, проверяет поведение и сохраняет снимки.
/// Настройки и автокопии пользователя не трогает.
/// </summary>
internal static class SelfTest
{
    private static readonly List<string> Log = [];
    private static string _dir = "";
    private static MainWindow _w = null!;
    private static int _errors;
    private static AppState S => AppState.Instance;

    private static void Check(bool ok, string what) => Log.Add((ok ? "ok   " : "FAIL ") + what);

    public static async Task Run(MainWindow w, string dir, string[] options)
    {
        (_w, _dir) = (w, dir);
        Directory.CreateDirectory(dir);
        if (Directory.Exists(UserSettings.AutosaveDir)) Directory.Delete(UserSettings.AutosaveDir, true);
        DispatcherUnhandledExceptionEventHandler h = (_, e) => { _errors++; Log.Add("FAIL исключение: " + e.Exception); e.Handled = true; };
        Application.Current.DispatcherUnhandledException += h;
        try
        {
            foreach (var theme in new[] { "light", "dark", "system", "dark", "light", S.Settings.Theme })
            {
                w.SetTheme(theme);
                await Settle();
            }
            Check(_errors == 0, $"запуск с темой «{S.Settings.Theme}» и переключение тем");
            if (options.Contains("dark")) Wpf.Ui.Appearance.ApplicationThemeManager.Apply(Wpf.Ui.Appearance.ApplicationTheme.Dark, Wpf.Ui.Controls.WindowBackdropType.None);
            if (options.Contains("light")) Wpf.Ui.Appearance.ApplicationThemeManager.Apply(Wpf.Ui.Appearance.ApplicationTheme.Light, Wpf.Ui.Controls.WindowBackdropType.None);
            if (options.FirstOrDefault(o => o.StartsWith("size=", StringComparison.Ordinal))?[5..].Split('x') is [var ww, var hh]) (w.Width, w.Height) = (int.Parse(ww), int.Parse(hh));
            var file = options.FirstOrDefault(File.Exists);
            var project = file != null ? ProjectStore.Load(file) : Core.Data.DemoData.Create();

            await EmptyProject();
            S.Load(project, null);
            await Go("schedule");
            if (file is null || options.Contains("solve"))
            {
                project.Placements.Clear();
                S.Editor.Refresh();
                await Settle();
                Snap("schedule_empty");
                var res = await Task.Run(() => Solver.Solve(CompiledModel.Build(project), new SolveOptions { Seed = 1 }));
                S.Editor.ApplyGenerated(res.Placements);
            }
            Check(S.Editor.Analysis!.ErrorCount == 0, $"расписание: ошибок {S.Editor.Analysis.ErrorCount}, предупреждений {S.Editor.Analysis.WarningCount}, оценка {S.Editor.Analysis.Quality}");

            foreach (var key in new[] { "home", "school", "rooms", "subjects", "teachers", "classes", "curriculum", "schedule", "export" })
            {
                await Go(key);
                Snap(key);
            }
            await School();
            await Lists();
            await Plan();
            await Schedule();
            await Duty();
            await Groups();
            await Dates();
            await UndoDelete();
            await Adjust();
            await Menus();
            await Autosave();

            var original = L.Language;
            L.Language = original == "en" ? "uk" : "en";
            await Go("schedule");
            Snap("switched_" + L.Language);
            Check(w.Title.Length > 0, $"смена языка: {original} → {L.Language}");
            L.Language = original;
            await Closing();
        }
        catch (Exception ex)
        {
            Log.Add("FAIL " + ex);
        }
        Check(_errors == 0, $"необработанных ошибок: {_errors}");
        Log.Add(Log.Any(x => x.StartsWith("FAIL", StringComparison.Ordinal)) ? "ЕСТЬ ОШИБКИ" : "ВСЕ ПРОВЕРКИ ПРОЙДЕНЫ");
        File.WriteAllLines(Path.Combine(dir, "log.txt"), Log);
        Application.Current.DispatcherUnhandledException -= h;
        Application.Current.Shutdown();
    }

    // ------------------------------------------------------------------ проверки

    private static async Task EmptyProject()
    {
        S.Load(new Project(), null);
        foreach (var key in new[] { "home", "rooms", "curriculum", "schedule" })
        {
            await Go(key);
            Snap("empty_" + key);
        }
        Check(S.Editor.Analysis!.Issues.Count == 0, "в пустом проекте нет замечаний");
    }

    private static async Task School()
    {
        Check(Digits("900") == "09:00" && Digits("1425") == "14:25" && Digits("2570") == "20:" && Digits("0961") == "09:1", "ввод времени по шаблону: 900 → 09:00, 1425 → 14:25");
        await Go("school");
        var view = View<SchoolView>();
        var box = All<TimeBox>(view).First();
        box.Focus();
        await Settle();
        Check(box.IsKeyboardFocused ? box.SelectionLength == box.Text.Length : true, "вход в поле выделяет текст");
        foreach (var c in "815") Type(box, c.ToString());
        await Settle();
        Check(S.Project.Settings.Bells[0].Start == "08:15", $"время записано: {S.Project.Settings.Bells[0].Start}");

        // накладка звонков: уход со страницы спрашивает, ввод — нет
        var keep = S.Project.Settings.Bells[4].Start;
        S.Project.Settings.Bells[4].Start = "08:00";
        _ = _w.Dispatcher.BeginInvoke(() => _w.Navigate("rooms"));
        var box1 = await WaitDialog();
        Check(box1 != null && View<SchoolView>() != null, "накладка звонков: предупреждение при уходе со вкладки");
        if (box1 != null) { SnapWindow(box1, "dialog_bells"); Press(box1, "PrimaryButton"); }
        await Settle();
        Check(_w.Nav.SelectedItem is NavItem { Key: "school" }, "«Виправити» оставляет на вкладке");
        S.Project.Settings.Bells[4].Start = keep;
        await Go("rooms");
        Check(_w.Nav.SelectedItem is NavItem { Key: "rooms" }, "с правильными звонками уход без вопросов");
    }

    private static string Digits(string s)
    {
        var d = "";
        foreach (var c in s) d = TimeBox.Append(d, c);
        return TimeBox.Format(d);
    }

    private static async Task Lists()
    {
        await Go("curriculum");
        var view = View<CurriculumView>();
        Check(All<ComboBox>(view).Any(c => c.IsVisible && c.SelectedIndex >= 0), "в плане есть списки");
        var combo = All<ComboBox>(view).First(c => c.IsVisible && c.SelectedIndex >= 0);
        var before = combo.SelectedIndex;
        combo.RaiseEvent(new MouseWheelEventArgs(Mouse.PrimaryDevice, Environment.TickCount, -120) { RoutedEvent = UIElement.PreviewMouseWheelEvent });
        combo.RaiseEvent(new MouseWheelEventArgs(Mouse.PrimaryDevice, Environment.TickCount, -120) { RoutedEvent = UIElement.MouseWheelEvent });
        Check(combo.SelectedIndex == before, "колесо мыши не меняет значение в списке");

        combo.IsDropDownOpen = true;
        await Settle();
        if (combo.ItemContainerGenerator.ContainerFromIndex((before + 1) % combo.Items.Count) is ComboBoxItem item)
        {
            // отпускание кнопки без нажатия на пункте: раньше это выбирало случайное значение
            var up = new MouseButtonEventArgs(Mouse.PrimaryDevice, Environment.TickCount, MouseButton.Left) { RoutedEvent = UIElement.PreviewMouseLeftButtonUpEvent };
            item.RaiseEvent(up);
            Check(up.Handled && combo.SelectedIndex == before, "отпускание кнопки над списком ничего не выбирает");
        }
        combo.IsDropDownOpen = false;

        var picker = All<Picker>(view).First(p => p.Kind == PickKind.Teacher && p.IsVisible && p.IsEnabled && p.IsHitTestVisible && p.Value != null);
        var value = picker.Value;
        picker.Open();
        await Settle();
        var popup = picker.OpenedPopup!;
        var list = UiKit.FindChild<ListBox>(popup.Child)!;
        SnapElement((FrameworkElement)popup.Child, "picker");
        var field = new Rect(picker.PointToScreen(new Point(0, 0)), picker.PointToScreen(new Point(picker.ActualWidth, picker.ActualHeight)));
        var pop = new Rect(popup.Child.PointToScreen(new Point(0, 0)), popup.Child.PointToScreen(new Point(((FrameworkElement)popup.Child).ActualWidth, ((FrameworkElement)popup.Child).ActualHeight)));
        field.Inflate(-2, -2);
        Check(!field.IntersectsWith(pop), $"список не закрывает поле (поле {field}, список {pop}, окно {_w.Left},{_w.Top} {_w.ActualWidth}x{_w.ActualHeight})");
        var first = list.Items.OfType<PickItem>().First(i => i.IsHeader);
        Check(first.Text == L.T("Ведуть цей предмет"), "сначала те, кто ведёт этот предмет");
        var search = UiKit.FindChild<TextBox>(popup.Child)!;
        search.Text = list.Items.OfType<PickItem>().Last(i => i.Id != null).Text[..3];
        await Settle();
        Check(list.Items.OfType<PickItem>().Where(i => !i.IsAdd).All(i => i.Text.Contains(search.Text, StringComparison.CurrentCultureIgnoreCase)), "поиск в списке работает");
        popup.IsOpen = false;
        Check(picker.Value == value, "закрытие списка не меняет выбор");
    }

    private static async Task Plan()
    {
        await Go("curriculum");
        var view = View<CurriculumView>();
        var rows = S.Project.Curriculum.Count;
        Click(All<Wpf.Ui.Controls.Button>(view).First(b => (b.Content as string) == L.T("Добавить предмет")));
        await Settle();
        var it = S.Project.Curriculum[^1];
        Check(S.Project.Curriculum.Count == rows + 1 && S.Project.FindSubject(it.SubjectId) is null, "новая строка плана — без случайного предмета");
        Snap("plan_new_row");
        S.Undo();
        await Settle();
        Check(S.Project.Curriculum.Count == rows && View<CurriculumView>() != null, "Ctrl+Z убирает строку, страница остаётся");

        // автоназначение только для открытого класса
        var c = S.Project.FindClass(UiState.PlanClass)!;
        var other = S.Project.Curriculum.First(i => i.ClassId != c.Id && i.TeacherId != null && i.JointId is null && !S.Project.IsByDay(i));
        var bare = S.Project.Curriculum.Count(i => i.TeacherId is null && !S.Project.IsByDay(i));
        other.TeacherId = null;
        foreach (var i in S.Project.Curriculum.Where(i => i.ClassId == c.Id)) i.TeacherId = null;
        await Settle();
        Click((Wpf.Ui.Controls.Button)View<CurriculumView>()!.FindName("AssignButton"));
        await Settle();
        Snap("plan_assigned");
        Check(other.TeacherId is null && S.Project.Curriculum.Count(i => i.ClassId == c.Id && i.TeacherId != null) > 0, "автоназначение — только для открытого класса");
        S.CommitHistory();
        S.Undo();
        S.Undo();
        await Settle();
        Check(S.Project.Curriculum.Count(i => i.TeacherId is null && !S.Project.IsByDay(i)) <= bare + 1, "назначение отменяется");
    }

    private static async Task Schedule()
    {
        await Go("schedule");
        var view = View<ScheduleView>()!;
        var table = (TimetableView)view.FindName("Table");
        var a = S.Editor.Analysis!;
        var ci = a.Model.ClassIndex[UiState.ScheduleEntity!.Value];
        var pair = a.Model.ClassUnits[ci].FirstOrDefault(u => a.PairMate(u) >= 0, -1);
        table.Select(pair >= 0 ? pair : a.Model.ClassUnits[ci].First(u => a.Pos[u] >= 0));
        await Settle();
        Snap("schedule_select");
        Check(pair < 0 || table.Group.Count == 2, "пара выделяется целиком");

        var group = table.Group.ToList();
        var choices = MovePlanner.Evaluate(a, group);
        var slot = Array.FindIndex(choices, c => c is { Fit: SlotFit.Good or SlotFit.Warning, IsSwap: true });
        if (slot >= 0)
        {
            var err = S.Editor.Move(group, slot / a.Model.Periods, slot % a.Model.Periods);
            await Settle();
            Check(err is null && S.Editor.Analysis!.ErrorCount == 0, "обмен уроков без накладок");
            S.Undo();
            await Settle();
            Check(S.Editor.Analysis!.Pos[group[0]] == a.Pos[group[0]], "обмен отменяется");
        }

        S.OpenSchedule("teacher", S.Project.Teachers.OrderByDescending(t => S.Project.TeacherHours(t.Id)).First().Id);
        await Settle();
        Snap("schedule_teacher");
        S.OpenSchedule("overview");
        await Settle();
        var v2 = View<ScheduleView>()!;
        var over = (TimetableView)v2.FindName("Overview");
        Snap("schedule_overview");
        over.Select(S.Editor.Analysis!.Model.ClassUnits[0].First(u => S.Editor.Analysis.Pos[u] >= 0));
        ((ScrollViewer)v2.FindName("OverviewScroll")).ScrollToHorizontalOffset(300);
        await Settle();
        Snap("schedule_overview_scrolled");
        ((ComboBox)v2.FindName("DayPicker")).SelectedIndex = 1;
        await Settle();
        Snap("schedule_day");
        ((ComboBox)v2.FindName("DayPicker")).SelectedIndex = 0;
        // ручная расстановка: урок без места показывается карточкой
        S.OpenSchedule("class", S.Project.SortedClasses().First().Id);
        await Settle();
        S.Editor.Unplace(S.Editor.Analysis!.Model.ClassUnits[0].Take(5));
        await Settle();
        Snap("schedule_unplaced");
        var miss = S.Editor.Analysis!.UnplacedCount;
        Check(miss > 0 && S.Editor.PlaceBest(S.Editor.Analysis.Model.Units.First(u => S.Editor.Analysis.Pos[u.Index] < 0).Index), "«Поставити на найкраще місце» находит место");
        S.CommitHistory();
        S.Undo();
        S.Undo();
        await Settle();
    }

    private static async Task Duty()
    {
        S.OpenSchedule("duty");
        await Settle();
        var duty = (DutyView)View<ScheduleView>()!.FindName("Duty");
        if (S.Project.Duties.Any(d => d.TeacherId != null)) { Snap("duty_file"); Click((Wpf.Ui.Controls.Button)duty.FindName("ClearButton")); await Settle(); }
        foreach (var name in new[] { "Morning", "Evening", "Study" })
        {
            var c = (CheckBox)duty.FindName(name);
            c.IsChecked = true;
            c.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
            await Settle();
        }
        Check(S.Project.Duties.All(d => d.TeacherId is null), "включение дежурств само никого не ставит");
        Click((Wpf.Ui.Controls.Button)duty.FindName("OptionsButton"));
        await Settle();
        // ставим вручную: выбрали человека — нажали место
        var hand = S.Project.Teachers.First(x => x.CanDuty && S.Project.Placements.Any(q => S.Project.FindItem(q.ItemId)!.TeacherId == x.Id));
        void Mouse1(Border b)
        {
            foreach (var ev in new[] { UIElement.MouseLeftButtonDownEvent, UIElement.MouseLeftButtonUpEvent })
                b.RaiseEvent(new MouseButtonEventArgs(Mouse.PrimaryDevice, Environment.TickCount, MouseButton.Left) { RoutedEvent = ev });
        }
        Mouse1(((StackPanel)duty.FindName("People")).Children.OfType<Border>().First(b => All<TextBlock>(b).Any(t => t.Text == hand.Display)));
        await Settle();
        Snap("duty_manual");
        Mouse1(All<Border>((Grid)duty.FindName("Board")).First(b => b.Focusable && b.Opacity == 1));
        await Settle();
        Check(S.Project.Duties.Count(d => d.TeacherId == hand.Id && d.Locked) == 1, "нажатие на человека и на место ставит его");
        Mouse1(All<Border>((Grid)duty.FindName("Board")).First(b => b.Focusable && All<TextBlock>(b).Any(t => t.Text == hand.Display)));
        await Settle();
        Check(S.Project.Duties.All(d => d.TeacherId is null), "повторное нажатие убирает");
        duty.Activate(null);
        DutyAssignment At(DutyKind k, int day, int i) => S.Project.Duties.First(d => d.Kind == k && d.Day == day && d.Index == i);
        duty.Assign(DutyPlanner.Arrange(S.Project, S.Editor.Analysis!).First(d => d.Kind == DutyKind.Evening && d.Day == 0 && d.Index == 0), null);
        duty.Assign(At(DutyKind.Evening, 0, 0), hand.Id);
        duty.MoveTo(hand.Id, At(DutyKind.Evening, 0, 0), At(DutyKind.Evening, 1, 1));
        Check(At(DutyKind.Evening, 0, 0).TeacherId is null && At(DutyKind.Evening, 1, 1) is { Locked: true } moved && moved.TeacherId == hand.Id, "дежурный переносится на другое место");
        var (from, to) = (At(DutyKind.Evening, 1, 0), At(DutyKind.Evening, 1, 1));
        var cls = from.ClassIds[0];
        duty.MoveClass(cls, from, to);
        Click((Wpf.Ui.Controls.Button)duty.FindName("FillButton"));
        await Settle();
        Check(At(DutyKind.Evening, 1, 1) is var keptDuty && keptDuty.TeacherId == hand.Id && keptDuty.ClassIds.Contains(cls) && !At(DutyKind.Evening, 1, 0).ClassIds.Contains(cls), "заполнение пустых не меняет поставленного вручную и его классы");
        Snap("duty");
        Check(S.Project.Duties.Count > 0 && S.Project.Duties.Count(d => d.Kind != DutyKind.Study && d.TeacherId != null) > 0, $"дежурства розданы: {S.Project.Duties.Count}");
        var one = S.Project.Duties.First(d => d.TeacherId != null);
        one.Locked = true;
        var who = one.TeacherId;
        Click((Wpf.Ui.Controls.Button)duty.FindName("ShuffleButton"));
        await Settle();
        var free = All<Picker>(duty).First(x => x.Kind == PickKind.Teacher);
        free.Open();
        await Settle();
        SnapElement((FrameworkElement)free.OpenedPopup!.Child, "duty_picker");
        free.OpenedPopup!.IsOpen = false;
        foreach (var (mode, id) in new (string, Guid?)[] { ("class", S.Project.SortedClasses().First().Id), ("teacher", S.Project.Duties.First(d => d.Kind == DutyKind.Evening && d.TeacherId != null).TeacherId), ("overview", null) })
        {
            S.OpenSchedule(mode, id);
            await Settle();
            Snap("duty_in_" + mode);
        }
        var grid = (TimetableView)View<ScheduleView>()!.FindName("Overview");
        Check(All<TextBlock>(grid).Any(t => t.Text.StartsWith(L.T("Перевірка ДЗ"), StringComparison.Ordinal)), "дежурства видны в сводной");
        Check(S.Project.Duties.First(d => d.Kind == one.Kind && d.Day == one.Day && d.Index == one.Index).TeacherId == who, "«Перемішати» не трогает закреплённых");
        // по одному классу на человека — людей на ДЗ становится больше
        S.OpenSchedule("duty");
        await Settle();
        duty = (DutyView)View<ScheduleView>()!.FindName("Duty");
        var max = (ComboBox)duty.FindName("StudyMax");
        max.SelectedValue = 1;
        await Settle();
        Check(S.Project.Settings.Duty.StudyMax == 1 && S.Project.Duties.Where(d => d.Kind == DutyKind.Study).All(d => d.TeacherId is null || d.ClassIds.Count >= 1), $"лимит классов на ДЗ: строк {S.Project.Duties.Count(d => d.Kind == DutyKind.Study)}");
        Snap("duty_many");
        max.SelectedValue = 4;
        await Settle();
        // аудитории подбираются там, где их нет
        // Enter: следующая строка, в последней — новая
        await Go("rooms");
        if (S.Project.Rooms.Count > 1)
        {
            var table = (DataGrid)View<RoomsView>()!.FindName("Grid");
            TextBox? Cell(int i) => table.ItemContainerGenerator.ContainerFromIndex(i) is DependencyObject r ? UiKit.FindChild<TextBox>(r) : null;
            void Enter(TextBox t) => t.RaiseEvent(new KeyEventArgs(Keyboard.PrimaryDevice, PresentationSource.FromVisual(t)!, Environment.TickCount, Key.Enter) { RoutedEvent = UIElement.PreviewKeyDownEvent });
            var n = S.Project.Rooms.Count;
            table.ScrollIntoView(S.Project.Rooms[0]);
            await Settle();
            Enter(Cell(0)!);
            await Settle();
            Check(table.SelectedIndex == 1 && S.Project.Rooms.Count == n, "Enter переходит на следующую строку");
            table.ScrollIntoView(S.Project.Rooms[n - 1]);
            await Settle();
            Enter(Cell(n - 1)!);
            await Settle();
            Check(S.Project.Rooms.Count == n + 1 && table.SelectedIndex == n, "Enter в последней строке добавляет новую");
            Enter(Cell(n)!);
            await Settle();
            Check(S.Project.Rooms.Count == n + 1, "пустая строка второй раз не добавляется");
            S.Project.Rooms.RemoveAt(n);
            await Settle();
        }
        if (S.Project.Curriculum.All(i => i.RoomId is null)) return;
        // аудитория в плане: выбор одной строки → предложение поставить так же в других классах
        var math = RoomPlan.Slots(S.Project).First(x => x.Room != null && x.Group == 1 && x.Item.JointId is null && !S.Project.IsByDay(x.Item) && RoomPlan.Slots(S.Project).Count(y => y.SubjectId == x.SubjectId && y.Item != x.Item) > 0 && S.Project.TeacherHours(x.TeacherId ?? Guid.Empty) > 0);
        S.OpenPlan(math.Item.ClassId);
        await Settle();
        var plan = View<CurriculumView>()!;
        var planGrid = (DataGrid)plan.FindName("Grid");
        planGrid.ScrollIntoView(math.Item);
        await Settle();
        var pick = All<Picker>(planGrid).First(x => x.Kind == PickKind.Room && x.DataContext == math.Item && System.Windows.Data.BindingOperations.GetBinding(x, Picker.ValueProperty).Path.Path == "RoomId");
        var other = S.Project.Rooms.First(r => r.Id != math.Room);
        pick.Value = other.Id;
        pick.RaiseEvent(new RoutedEventArgs(Picker.PickedByUserEvent, pick));
        await Settle();
        Snap("plan_room_offer");
        var offer = (WrapPanel)plan.FindName("RoomBarItems");
        var want = RoomPlan.SameSubject(S.Project, math);
        Check(offer.IsVisible && want.Count > 0, "после выбора аудитории программа предлагает то же для других классов");
        Click(All<Wpf.Ui.Controls.Button>(offer).First());
        await Settle();
        Check(want.All(x => x.Room == other.Id) && !offer.IsVisible, $"одно нажатие — аудитория у предмета во всех классах ({want.Count + 1})");
        S.Undo();
        await Settle();
        var homeless = S.Project.Teachers.First(t => S.Project.Curriculum.Any(i => i.TeacherId == t.Id && i.RoomId != null && !S.Project.IsByDay(i)));
        foreach (var x in RoomPlan.Slots(S.Project).Where(x => x.TeacherId == homeless.Id).ToList()) { var y = x; y.Room = null; }
        await Go("rooms");
        var toggle = (Wpf.Ui.Controls.ToggleSwitch)View<RoomsView>()!.FindName("AutoRooms");
        toggle.IsChecked = true;
        toggle.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
        await Settle();
        Snap("rooms_auto");
        Check(S.Project.Settings.AutoRooms, "подбор аудиторий включается");
        S.OpenSchedule("teacher", homeless.Id);
        await Settle();
        Snap("rooms_auto_teacher");
    }

    private static async Task Groups()
    {
        await Go("subjects");
        var view = View<SubjectsView>()!;
        var hints = (StackPanel)view.FindName("Hints");
        var offers = hints.Children.Count;
        Check(offers >= 1, "похожие предметы: программа предлагает объединить");
        Click(All<Wpf.Ui.Controls.Button>(hints).First(b => b.Content as string == L.T("Об'єднати")));
        await Settle();
        Snap("subjects_groups");
        Check(S.Project.SubjectGroups.Count == 1 && hints.Children.Count == offers - 1 && S.Project.Subjects.Count(s => s.GroupId != null) > 1, "группа создана");

        // общий урок: выбираем второй класс в диалоге
        var hour = S.Project.Subjects.First(s => Core.Data.TeacherAssigner.IsHomeroom(s));
        var two = S.Project.SortedClasses().Reverse().Take(2).Reverse().ToList();
        S.OpenPlan(two[0].Id);
        await Settle();
        var it = S.Project.Curriculum.First(i => i.ClassId == two[0].Id && i.SubjectId == hour.Id);
        var old = it.TeacherId;
        _ = _w.Dispatcher.BeginInvoke(async () => await JointFlow.Run(it));
        var box = await WaitDialog();
        if (box is null) { Check(false, "окно общего урока"); return; }
        All<CheckBox>(box).First(c => c.Content as string == two[1].Name).IsChecked = true;
        await Settle();
        SnapWindow(box, "dialog_joint");
        Press(box, "PrimaryButton");
        await Settle();
        await Settle();
        var rows = S.Project.JointItems(it);
        Check(rows.Count == 2 && rows[1].TeacherId == old && S.Editor.Analysis!.Issues.All(i => i.Kind != IssueKind.Clash || !i.Units.Any(u => S.Editor.Analysis.Model.Units[u].IsJoint && i.TeacherId == old)), "общий урок: два класса, один учитель, без накладки у учителя");
        rows[1].RoomId = S.Project.Rooms.FirstOrDefault()?.Id;
        Check(rows[0].RoomId == rows[1].RoomId, "правка общего урока меняет обе строки");
        await Go("curriculum");
        Snap("plan_joint");
        S.OpenSchedule("class", two[0].Id);
        await Settle();
        Snap("schedule_joint_class");
        S.OpenSchedule("teacher", old);
        await Settle();
        Snap("schedule_joint_teacher");
        S.SetJoint(it, []);
        Check(it.JointId is null && rows[1].JointId is null, "общий урок разделяется обратно");
        await MixedGroups();
        var t = S.Project.Teachers.First(x => x.CanDuty);
        t.SetDutyBlocked(false, 0, true);
        S.CommitHistory();
        var json = ProjectStore.ToJson(S.Project);
        Check(ProjectStore.FromJson(json).FindTeacher(t.Id)!.DutyBlocked(false, 0), "отметка «после уроков не может» сохраняется");
        t.SetDutyBlocked(false, 0, false);
    }

    private static async Task Dates()
    {
        UiState.Date = new DateOnly(2026, 12, 14);
        S.OpenSchedule("dates");
        await Settle();
        var les = DatePlanner.Build(S.Project, UiState.Date).Where(x => x.TeacherIds.Count > 0).ToList();
        DatePlanner.Cancel(S.Project, UiState.Date, les[0], true);
        S.Project.DateChanges.Add(new DateChange { Date = UiState.Date, Kind = DateChangeKind.Activity, ClassId = les[0].ClassId, Period = les[0].Period, Text = "Психологічний тренінг" });
        S.MarkDirty();
        var dates = (DateView)View<ScheduleView>()!.FindName("Dates");
        dates.Render();
        await Settle();
        ((ListBox)dates.FindName("Debts")).SelectedIndex = 0;
        await Settle();
        Snap("dates");
        Check(DatePlanner.Debts(S.Project).Count == 1, "отменённый урок ждёт отработки");
        S.CommitHistory();
        S.Undo();
        await Settle();
        Check(S.Project.DateChanges.Count == 0, "изменения на дату отменяются");
        S.OpenSchedule("class");
    }

    private static async Task UndoDelete()
    {
        S.CommitHistory();
        var t = S.Project.Teachers.First(x => S.Project.TeacherHours(x.Id) > 0);
        var hours = S.Project.TeacherHours(t.Id);
        S.DeleteTeacher(t);
        S.Editor.Refresh();
        S.CommitHistory();
        Check(S.Project.FindTeacher(t.Id) is null, "учитель удалён");
        S.Undo();
        await Settle();
        Check(S.Project.TeacherHours(t.Id) == hours, "удаление учителя отменяется вместе с его уроками");
        S.Redo();
        Check(S.Project.FindTeacher(t.Id) is null, "повтор действия работает");
        S.Undo();
        await Settle();
    }

    private static async Task Adjust()
    {
        // учитель перестал работать в один из дней — подстраиваем расписание с просмотром изменений
        var p = S.Project;
        var m = S.Editor.Analysis!.Model;
        var (days, per) = (p.Settings.DaysPerWeek, p.Settings.PeriodsPerDay);
        var t = p.Teachers.Where(x => p.TeacherHours(x.Id) is > 4 and var h && h <= Validator.FreeSlots(x, days, per, 0) - per - 3).OrderByDescending(x => p.TeacherHours(x.Id)).First();
        for (var i = 0; i < per; i++) t.SetSlot(2, i, SlotState.Unavailable);
        S.Editor.Refresh();
        var broken = S.Editor.Analysis!.ErrorCount;
        var before = ProjectStore.ToJson(p);
        ScheduleView.AdjustOnOpen = true;
        S.OpenSchedule("class");
        await Settle();
        Snap("adjust_progress");
        for (var i = 0; i < 400 && !S.Editor.IsPreview; i++) await Task.Delay(200);
        await Settle();
        Snap("adjust_preview");
        Check(S.Editor.IsPreview, $"«Підлаштувати»: было накладок {broken}, изменений {S.Editor.PreviewUnits.Count}, осталось накладок {S.Editor.Analysis!.ErrorCount}");
        S.Editor.CancelPreview();
        S.CommitHistory();
        Check(ProjectStore.ToJson(S.Project) == before, "отказ от изменений возвращает прежнее расписание");
        Check(m.Units.Length > 0, "модель цела");
    }

    private static void Mouse1(UIElement e, RoutedEvent ev, MouseButton b = MouseButton.Left) =>
        e.RaiseEvent(new MouseButtonEventArgs(Mouse.PrimaryDevice, Environment.TickCount, b) { RoutedEvent = ev, Source = e });

    private static async Task Menus()
    {
        // щелчок по подсвеченной клетке и по значку ⇄
        S.OpenSchedule("class", S.Project.SortedClasses().Last().Id);
        await Settle();
        var table = (TimetableView)View<ScheduleView>()!.FindName("Table");
        var a = S.Editor.Analysis!;
        var ci = a.Model.ClassIndex[UiState.ScheduleEntity!.Value];
        foreach (var swap in new[] { false, true })
        {
            var done = false;
            foreach (var u in a.Model.ClassUnits[ci].Where(u => a.Pos[u] >= 0))
            {
                table.Select(u);
                var group = table.Group.ToList();
                await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
                var choices = MovePlanner.Evaluate(a, group);
                var slot = Array.FindIndex(choices, c => c.Fit is SlotFit.Good or SlotFit.Warning && c.IsSwap == swap);
                if (slot < 0) continue;
                if (swap)
                {
                    var badge = All<TextBlock>(table).Where(t => t.Text.EndsWith('⇄')).Select(t => (Border)t.Parent).ToList();
                    var before = S.Editor.Analysis!.Pos.ToArray();
                    foreach (var b in badge)
                    {
                        // красные спросили бы подтверждение — берём первый разрешённый
                        if (b.Background == ColorUtil.FromHex("#DC2626")) continue;
                        Mouse1(b, UIElement.MouseLeftButtonDownEvent);
                        break;
                    }
                    await Settle();
                    done = !S.Editor.Analysis!.Pos.SequenceEqual(before);
                }
                else
                {
                    var cell = All<Border>(table).First(b => Grid.GetRow(b) == slot % a.Model.Periods + table.TopRows && Grid.GetColumn(b) == slot / a.Model.Periods + 1 && b.Parent == table);
                    Mouse1(cell, UIElement.MouseLeftButtonDownEvent);
                    await Settle();
                    done = S.Editor.Analysis!.Pos[group[0]] == slot;
                }
                break;
            }
            Check(done, swap ? "щелчок по ⇄ меняет уроки местами" : "щелчок по подсвеченной клетке переносит урок");
            S.CommitHistory();
            S.Undo();
            await Settle();
            table = (TimetableView)View<ScheduleView>()!.FindName("Table");
            a = S.Editor.Analysis!;
        }

        var card = All<Border>(table).First(b => b.Parent == table && b.Child is Grid);
        Mouse1(card, UIElement.MouseRightButtonUpEvent, MouseButton.Right);
        await Settle();
        Check(UiKit.LastMenu is { Items.Count: >= 7 }, $"меню урока: пунктов {UiKit.LastMenu?.Items.Count}");
        if (UiKit.LastMenu is { } m) { SnapElement(m, "menu_lesson"); m.IsOpen = false; }
        var slot0 = All<Border>(table).First(b => b.Parent == table && b.Child is null && b.AllowDrop);
        Mouse1(slot0, UIElement.MouseRightButtonUpEvent, MouseButton.Right);
        Check(UiKit.LastMenu is { Items.Count: 2 }, "меню пустой клетки");
        UiKit.LastMenu!.IsOpen = false;

        foreach (var key in new[] { "rooms", "subjects", "teachers", "classes", "curriculum" })
        {
            await Go(key);
            var row = All<DataGridRow>(_w.Host).First();
            var target = All<DataGridCell>(row).First();
            var old = UiKit.LastMenu;
            Mouse1(target, Mouse.PreviewMouseUpEvent, MouseButton.Right);
            Check(UiKit.LastMenu != old && UiKit.LastMenu!.Items.Count >= 4, $"меню строки: {key}");
            UiKit.LastMenu!.IsOpen = false;
        }
    }

    private static async Task Autosave()
    {
        S.Project.Settings.SchoolName = "Автокопія";
        await Task.Delay(4500);
        var store = new AutosaveStore(UserSettings.AutosaveDir, 0);
        var copy = store.FindCrashed(_ => false);
        Check(copy is { SchoolName: "Автокопія" }, "автокопия появляется сама через несколько секунд");
        if (copy is null) return;
        var lessons = S.Project.Placements.Count;
        S.OpenAutosave(copy);
        await Settle();
        Check(S.Project.Settings.SchoolName == "Автокопія" && S.Project.Placements.Count == lessons && S.FilePath is null && S.IsDirty, "автокопия открывается как новый проект");
        S.FinishSession();
        Check(store.FindCrashed(_ => false) is null && S.AutosaveHistory().Count > 0, "после обычного выхода копия остаётся только в истории");
    }

    private static async Task Closing()
    {
        // закрытие с несохранёнными изменениями: должен появиться вопрос, без ошибки
        S.Project.Settings.SchoolName += "!";
        _w.Close();
        var box = await WaitDialog();
        Check(box != null && _w.IsVisible, "закрытие с несохранённым: вопрос, окно на месте");
        if (box is null) return;
        SnapWindow(box, "dialog_close");
        ((Window)box).Close();
        await Settle();
    }

    // ------------------------------------------------------------------ помощники

    private static T? View<T>() where T : class => _w.Host.Content as T;

    private static async Task Go(string key)
    {
        _w.Navigate(key, force: true);
        await Settle();
    }

    private static void Click(ButtonBase b) => b.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));

    private static void Type(UIElement e, string text) =>
        e.RaiseEvent(new TextCompositionEventArgs(Keyboard.PrimaryDevice, new TextComposition(InputManager.Current, e, text)) { RoutedEvent = UIElement.PreviewTextInputEvent });

    private static IEnumerable<T> All<T>(DependencyObject? root) where T : DependencyObject
    {
        if (root is null) yield break;
        for (var i = 0; i < VisualTreeHelper.GetChildrenCount(root); i++)
        {
            var c = VisualTreeHelper.GetChild(root, i);
            if (c is T t) yield return t;
            foreach (var x in All<T>(c)) yield return x;
        }
    }

    private static async Task<Wpf.Ui.Controls.MessageBox?> WaitDialog()
    {
        for (var i = 0; i < 20; i++)
        {
            await Task.Delay(150);
            if (Application.Current.Windows.OfType<Wpf.Ui.Controls.MessageBox>().FirstOrDefault(x => x.IsVisible) is not { } b) continue;
            await Settle();
            return b;
        }
        return null;
    }

    private static void Press(Wpf.Ui.Controls.MessageBox box, string button)
    {
        var text = button == "PrimaryButton" ? box.PrimaryButtonText : box.SecondaryButtonText;
        if (All<Wpf.Ui.Controls.Button>(box).FirstOrDefault(b => b.Content as string == text) is { } found)
        {
            Click(found);
            found.Command?.Execute(found.CommandParameter);
        }
        else Log.Add("FAIL нет кнопки " + text);
    }

    private static async Task Settle()
    {
        await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
        await Task.Delay(350);
        await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
    }

    /// <summary>Две группы из учеников двух классов; и список аудиторий, когда почти всё в одной.</summary>
    private static async Task MixedGroups()
    {
        var p = S.Project;
        var it = p.Curriculum.FirstOrDefault(i => i.JointId is null && ScheduleCreator.Core.Export.TimetableBuilder.IsSplit(p, i) && i.TeacherId != null && i.Group2TeacherId != null && i.TeacherId != i.Group2TeacherId);
        if (it is null) return;
        var mate = p.SortedClasses().Where(c => c.Id != it.ClassId).OrderBy(c => Math.Abs(c.Grade - p.FindClass(it.ClassId)!.Grade)).First();
        S.OpenPlan(it.ClassId);
        await Settle();
        _ = _w.Dispatcher.BeginInvoke(async () => await JointFlow.Run(it));
        if (await WaitDialog() is not { } box) { Check(false, "окно общих групп"); return; }
        All<CheckBox>(box).First(c => c.Content as string == mate.Name).IsChecked = true;
        await Settle();
        SnapWindow(box, "dialog_joint_groups");
        Press(box, "PrimaryButton");
        await Settle();
        await Settle();
        var rows = p.JointItems(it);
        Check(rows.Count == 2 && rows.All(x => x.IsSplit && x.TeacherId == it.TeacherId && x.Group2TeacherId == it.Group2TeacherId), "группы двух классов смешаны: те же два учителя");
        var model = CompiledModel.Build(p);
        var units = model.Units.Where(u => u.Items.Contains(it)).ToList();
        Check(units.Count == it.UnitCount && units.All(u => u.Classes.Length == 2 && u.Teachers.Length == 2), "смешанные группы — один урок с двумя учителями");
        Snap("plan_joint_groups");
        S.OpenSchedule("class", mate.Id);
        await Settle();
        Snap("schedule_joint_groups");

        var old = RoomPlan.Slots(p).Select(x => (x, x.Room)).ToList();
        foreach (var (x, _) in old.Take(old.Count * 2 / 3)) { var slot = x; slot.Room = p.Rooms[0].Id; }
        S.OpenPlan(it.ClassId);
        await Settle();
        var pick = All<Picker>(View<CurriculumView>()!).First(x => x.Kind == PickKind.Room && x.IsVisible);
        pick.Open();
        await Settle();
        SnapElement((FrameworkElement)pick.OpenedPopup!.Child, "room_picker");
        pick.OpenedPopup!.IsOpen = false;
        await Go("rooms");
        Snap("rooms_crowded");
        foreach (var (x, room) in old) { var slot = x; slot.Room = room; }
        S.SetJoint(it, []);
        await Settle();
        await SameTime();
        await SwapGroupsTest();
    }

    /// <summary>Группы двух параллельных классов меняются предметами: строки плана составляются сами.</summary>
    private static async Task SwapGroupsTest()
    {
        var p = S.Project;
        var pair = p.SortedClasses().GroupBy(c => c.Grade).Select(g => g.ToList()).FirstOrDefault(g => g.Count >= 2);
        if (pair is null) return;
        var (c1, c2) = (pair[0], pair[1]);
        var rows = p.Curriculum.Where(x => x.ClassId == c1.Id && x.TeacherId != null && x.JointId is null && !x.IsSplit && x.HoursPerWeek >= 2).Take(2).ToList();
        if (rows.Count < 2) return;
        var (a, b) = (rows[0], rows[1]);
        var before = ProjectStore.ToJson(p);
        a.IsSplit = true;
        a.Group2SubjectId = b.SubjectId;
        a.Group2TeacherId = b.TeacherId;
        S.OpenPlan(c1.Id);
        await Settle();
        _ = _w.Dispatcher.BeginInvoke(async () => await SwapDialog.Edit(GroupSwap.FromRow(p, a), a));
        if (await WaitDialog() is not { } box) { Check(false, "окно «групи міняються»"); return; }
        await Settle();
        SnapWindow(box, "dialog_swap");
        Press(box, "PrimaryButton");
        await Settle();
        await Settle();
        var made = p.Curriculum.Where(x => x.ClassId == c1.Id && x.SwapId != null).ToList();
        var mates = made.Select(x => p.JointItems(x).Count).ToList();
        Check(made.Count >= 2 && made.Any(x => x.IsSplit && x.SubjectId == a.SubjectId && x.Group2SubjectId == b.SubjectId)
              && made.Any(x => x.IsSplit && x.SubjectId == b.SubjectId && x.Group2SubjectId == a.SubjectId) && mates.All(n => n >= 2),
            $"групи міняються: рядки складено й змішано з {c2.Name} ({string.Join(", ", made.Select(x => x.HoursPerWeek))})");
        Check(GroupSwap.Of(p, c1.Id) is [var spec] && spec.Classes.Count >= 2, "в плане — один блок обмена вместо строк");
        Snap("plan_swap");
        S.Restore(before);
        await Settle();
    }

    /// <summary>Разные уроки двух классов в один час и аудитория на выбор.</summary>
    private static async Task SameTime()
    {
        var p = S.Project;
        var it = p.Curriculum.FirstOrDefault(i => i.JointId is null && i.SyncId is null && i.HoursPerWeek is >= 2 and <= 3 && i.TeacherId != null && !i.IsSplit);
        if (it is null) return;
        var cls = p.FindClass(it.ClassId)!;
        var mate = p.Curriculum.Where(x => x.ClassId != it.ClassId && x.JointId is null && x.SubjectId != it.SubjectId && x.TeacherId != it.TeacherId && x.HoursPerWeek > it.HoursPerWeek)
            .OrderBy(x => Math.Abs(p.FindClass(x.ClassId)!.Grade - cls.Grade)).FirstOrDefault();
        if (mate is null) return;
        var before = p.Curriculum.ToList();
        var (hours, pairs) = (mate.HoursPerWeek, mate.DoubleLessons);
        S.OpenPlan(it.ClassId);
        await Settle();
        _ = _w.Dispatcher.BeginInvoke(async () => await JointFlow.Sync(it));
        if (await WaitDialog() is not { } box) { Check(false, "окно «в один час»"); return; }
        var name = p.FindClass(mate.ClassId)!.Name + " · " + p.FindSubject(mate.SubjectId)!.Name;
        All<CheckBox>(box).First(c => (c.Content as string)?.StartsWith(name) == true).IsChecked = true;
        await Settle();
        SnapWindow(box, "dialog_sync");
        Press(box, "PrimaryButton");
        await Settle();
        await Settle();
        var rows = p.SyncItems(it);
        Check(rows.Count == 2 && rows[1].HoursPerWeek == it.HoursPerWeek && mate.HoursPerWeek == hours - it.HoursPerWeek, "в один час: лишние часы стали отдельной строкой");
        var model = CompiledModel.Build(p);
        var units = model.Units.Where(u => u.Items.Contains(it)).ToList();
        Check(units.Count == it.UnitCount && units.All(u => u.IsSync && u.Classes.Length == 2 && u.Teachers.Length == 2), "в один час — одно занятие двух классов, у каждого свой предмет");
        // у каждого учителя в расписании — его собственный урок
        var res = await Task.Run(() => Solver.Solve(CompiledModel.Build(p), new SolveOptions { Seed = 1, MaxTime = TimeSpan.FromSeconds(5) }));
        S.Editor.ApplyGenerated(res.Placements);
        foreach (var (row, tag) in new[] { (it, "a"), (mate.SyncId != null ? mate : p.SyncItems(it)[1], "b") })
        {
            S.OpenSchedule("teacher", row.TeacherId);
            await Settle();
            var mine = p.FindSubject(row.SubjectId)!.Name;
            var other = p.FindSubject(p.SyncItems(it).First(x => x != row).SubjectId)!.Name;
            var texts = All<TextBlock>(View<ScheduleView>()!).Select(x => x.Text).ToList();
            Check(texts.Contains(mine) && !texts.Contains(other), $"в один час: у учителя виден свой предмет ({mine})");
            Snap("schedule_sync_teacher_" + tag);
        }

        // аудитория на выбор
        var (r1, r2) = (p.Rooms[0].Id, p.Rooms[^1].Id);
        var oldRoom = it.RoomId;
        it.RoomChoiceIds = [r1, r2];
        it.RoomId = r1;
        S.OpenPlan(it.ClassId);
        await Settle();
        var pick = All<Picker>(View<CurriculumView>()!).FirstOrDefault(x => x.Kind == PickKind.Room && x.DataContext == it);
        Check(pick?.Text.Contains(" / ") == true, "в плане видно аудитории на выбор: " + pick?.Text);
        Snap("plan_sync");
        model = CompiledModel.Build(p);
        Check(model.Rooms.Count == p.Rooms.Count + 1 && model.Units.Where(u => u.Items.Contains(it)).All(u => u.Rooms.Contains(p.Rooms.Count)), "аудитории на выбор — общий запас мест");

        S.SetSync(it, []);
        it.RoomChoiceIds = null;
        it.RoomId = oldRoom;
        foreach (var x in p.Curriculum.Except(before).ToList()) p.Curriculum.Remove(x);
        (mate.HoursPerWeek, mate.DoubleLessons) = (hours, pairs);
        S.Editor.Refresh();
        await Settle();
    }

    private static void Snap(string name) => SnapElement((FrameworkElement)_w.Content, name);
    private static void SnapWindow(Window w, string name) => SnapElement((FrameworkElement)VisualTreeHelper.GetChild(w, 0), name);

    private static void SnapElement(FrameworkElement root, string name)
    {
        int width = Math.Max(1, (int)root.ActualWidth), height = Math.Max(1, (int)root.ActualHeight);
        var dv = new DrawingVisual();
        using (var dc = dv.RenderOpen())
        {
            var bg = Application.Current.TryFindResource("SolidBackgroundFillColorBaseBrush") as Brush ?? Brushes.White;
            dc.DrawRectangle(bg, null, new Rect(0, 0, width, height));
            dc.DrawRectangle(new VisualBrush(root) { Stretch = Stretch.None, AlignmentX = AlignmentX.Left, AlignmentY = AlignmentY.Top }, null, new Rect(0, 0, width, height));
        }
        var bmp = new RenderTargetBitmap(width, height, 96, 96, PixelFormats.Pbgra32);
        bmp.Render(dv);
        var enc = new PngBitmapEncoder();
        enc.Frames.Add(BitmapFrame.Create(bmp));
        using var fs = File.Create(Path.Combine(_dir, name + ".png"));
        enc.Save(fs);
    }
}
