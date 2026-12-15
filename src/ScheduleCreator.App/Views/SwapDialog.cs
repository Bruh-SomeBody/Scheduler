using System.Windows.Media;
using ScheduleCreator.Core.Data;
using Ui = Wpf.Ui.Controls;

namespace ScheduleCreator.App.Views;

/// <summary>
/// Окно «Групи міняються предметами»: предметы, часы, учителя и аудитории обеих групп, с какими классами
/// смешаны группы, и картинка недели — кто где сидит в одно и то же время.
/// </summary>
public static class SwapDialog
{
    private static AppState S => AppState.Instance;

    /// <summary>true — план изменён.</summary>
    public static async Task<bool> Edit(SwapSpec spec, CurriculumItem? near = null)
    {
        var p = S.Project;
        var s = spec.Copy();
        var cls = p.FindClass(s.Classes.FirstOrDefault())!;
        var panel = new StackPanel { MaxWidth = 640 };
        panel.Children.Add(Note(L.T("Клас ділиться на дві групи: поки одна на першому предметі, друга на другому, потім навпаки. Вкажіть, скільки годин кожного предмета має кожен учень."), 0.85, new Thickness(0, 0, 0, 14)));

        // таблица: строки — часы и группы, столбцы — два предмета
        var grid = new Grid();
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        grid.ColumnDefinitions.Add(new ColumnDefinition());
        grid.ColumnDefinitions.Add(new ColumnDefinition());
        for (var i = 0; i < 4; i++) grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        void Put(UIElement e, int r, int c) { Grid.SetRow(e, r); Grid.SetColumn(e, c); grid.Children.Add(e); }

        var subjA = new Picker { Kind = PickKind.Subject, Value = s.A, Margin = new Thickness(0, 0, 10, 6) };
        var subjB = new Picker { Kind = PickKind.Subject, Value = s.B, Margin = new Thickness(0, 0, 0, 6) };
        ComboBox Num(int v) => new() { ItemsSource = Lists.Hours, SelectedItem = Math.Clamp(v, 1, 10), MinWidth = 76, HorizontalAlignment = HorizontalAlignment.Left, Margin = new Thickness(0, 0, 0, 6) };
        var hA = Num(s.HoursA);
        var hB = Num(s.HoursB);
        Picker Teacher(Guid? v, Guid? subject) => new() { Kind = PickKind.Teacher, SubjectId = subject, Value = v, MinWidth = 150 };
        Picker Room(Guid? v) => new() { Kind = PickKind.Room, Value = v, MinWidth = 90, Margin = new Thickness(6, 0, 0, 0) };
        var tA1 = Teacher(s.TeacherA1, s.A);
        var rA1 = Room(s.RoomA1);
        var tA2 = Teacher(s.TeacherA2, s.A);
        var rA2 = Room(s.RoomA2);
        var tB = Teacher(s.TeacherB, s.B);
        var rB = Room(s.RoomB);
        var tB2 = Teacher(s.TeacherB2 ?? s.TeacherB, s.B);
        var rB2 = Room(s.TeacherB2 is null ? s.RoomB : s.RoomB2);
        // пока у 2 группы не выбрали другого — следует за 1 группой
        var b2Own = s.TeacherB2 != null && (s.TeacherB2 != s.TeacherB || s.RoomB2 != s.RoomB);
        tB2.Picked += _ => b2Own = true;
        rB2.Picked += _ => b2Own = true;
        UIElement Pair(Picker t, Picker r, double right) => new DockPanel { Margin = new Thickness(0, 0, right, 6), Children = { Dock(r), t } };
        static Picker Dock(Picker r) { DockPanel.SetDock(r, System.Windows.Controls.Dock.Right); return r; }

        Put(Label(L.T("Предмет")), 0, 0);
        Put(subjA, 0, 1);
        Put(subjB, 0, 2);
        Put(Label(L.T("год на тиждень")), 1, 0);
        Put(hA, 1, 1);
        Put(hB, 1, 2);
        Put(Label(L.T("1 група")), 2, 0);
        Put(Pair(tA1, rA1, 10), 2, 1);
        Put(Pair(tB, rB, 0), 2, 2);
        Put(Label(L.T("2 група")), 3, 0);
        Put(Pair(tA2, rA2, 10), 3, 1);
        Put(Pair(tB2, rB2, 0), 3, 2);
        panel.Children.Add(grid);

        var others = p.SortedClasses().Where(c => c.Id != cls.Id).OrderBy(c => Math.Abs(c.Grade - cls.Grade)).ToList();
        var mates = new ClassPick(others, L.F("Змішати групи {0} з іншими класами (наприклад, слабкі 9А і 9Б — одна група, сильні — друга):", cls.Name),
            on: s.Classes.Skip(1).ToHashSet()) { Margin = new Thickness(0, 10, 0, 0) };
        panel.Children.Add(mates);

        panel.Children.Add(Note(L.T("Як це виглядає за тиждень (кожна клітинка — урок):"), 0.85, new Thickness(0, 14, 0, 6)));
        var week = new Grid();
        panel.Children.Add(week);
        var summary = Note("", 0.85, new Thickness(0, 10, 0, 0));
        panel.Children.Add(summary);
        var warn = Note("", 1, new Thickness(0, 6, 0, 0));
        warn.SetResourceReference(TextBlock.ForegroundProperty, "SystemFillColorCriticalBrush");
        panel.Children.Add(warn);

        void Update()
        {
            (s.A, s.B) = (subjA.Value, subjB.Value);
            tA1.SubjectId = tA2.SubjectId = s.A;
            tB.SubjectId = tB2.SubjectId = s.B;
            if (!b2Own) (tB2.Value, rB2.Value) = (tB.Value, rB.Value);
            s.HoursA = hA.SelectedItem as int? ?? 1;
            s.HoursB = hB.SelectedItem as int? ?? 1;
            (s.TeacherA1, s.RoomA1, s.TeacherA2, s.RoomA2, s.TeacherB, s.RoomB, s.TeacherB2, s.RoomB2) = (tA1.Value, rA1.Value, tA2.Value, rA2.Value, tB.Value, rB.Value, tB2.Value, rB2.Value);
            s.Classes = [cls.Id, .. others.Where(c => mates.Selected.Contains(c.Id)).Select(c => c.Id)];
            DrawWeek(week, s);
            summary.Text = Summary(s);
            warn.Text = Problems(s);
        }
        // выбрали предмет — часы, учитель и аудитория из плана класса (у обеих групп тот же учитель)
        void Prefill(Guid? subj, ComboBox h, Picker t1, Picker r1, Picker t2, Picker r2)
        {
            var own = p.Curriculum.Where(x => x.ClassId == cls.Id && x.SubjectId == subj && x.SwapId == null).ToList();
            if (own.Count == 0) return;
            h.SelectedItem = Math.Clamp(own.Sum(x => x.HoursPerWeek), 1, 10);
            (t1.Value, r1.Value, t2.Value, r2.Value) = (own[0].TeacherId, own[0].RoomId, own[0].TeacherId, own[0].RoomId);
        }
        subjA.Picked += _ => Prefill(subjA.Value, hA, tA1, rA1, tA2, rA2);
        subjB.Picked += _ => Prefill(subjB.Value, hB, tB, rB, tB2, rB2);
        foreach (var pk in new[] { subjA, subjB, tA1, rA1, tA2, rA2, tB, rB, tB2, rB2 }) pk.Picked += _ => Update();
        hA.SelectionChanged += (_, _) => Update();
        hB.SelectionChanged += (_, _) => Update();
        mates.Changed += Update;
        Update();

        while (true)
        {
            if (!await Dialogs.Confirm(L.T("Групи міняються предметами"), panel, L.T("Зберегти"))) return false;
            Update();
            if (s.A != null && s.B != null && s.A != s.B) break;
            S.Toast(L.T("Оберіть два різні предмети."));
            // окно закрылось — откроем снова с тем же содержимым
            if (panel.Parent is ContentControl host) host.Content = null;
        }
        GroupSwap.Apply(p, s, S.DeleteItem, near);
        S.Editor.Refresh();
        S.Toast(L.F("Групи міняються: {0} і {1}.", p.FindSubject(s.A)!.Display, p.FindSubject(s.B)!.Display), undo: true);
        return true;
    }

    /// <summary>Две строки клеток: 1 и 2 группа по урокам недели, под ними — что это за уроки.</summary>
    private static void DrawWeek(Grid week, SwapSpec s)
    {
        week.Children.Clear();
        week.ColumnDefinitions.Clear();
        week.RowDefinitions.Clear();
        if (s.A is not { } a || s.B is not { } b || a == b) return;
        var p = S.Project;
        var rows = GroupSwap.Rows(s);
        var total = rows.Sum(r => r.hours);
        week.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        for (var i = 0; i < total; i++) week.ColumnDefinitions.Add(new ColumnDefinition());
        for (var i = 0; i < 3; i++) week.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        void Put(UIElement e, int r, int c, int span = 1) { Grid.SetRow(e, r); Grid.SetColumn(e, c); Grid.SetColumnSpan(e, span); week.Children.Add(e); }
        Put(Label(L.T("1 гр.")), 0, 0);
        Put(Label(L.T("2 гр.")), 1, 0);
        var col = 1;
        foreach (var (s1, s2, h) in rows)
        {
            for (var k = 0; k < h; k++)
            {
                Put(Cell(p.FindSubject(s1)), 0, col + k);
                Put(Cell(p.FindSubject(s2 ?? s1)), 1, col + k);
            }
            var caption = s2 is null ? (s.Classes.Count > 1 ? L.T("кожен клас окремо") : L.T("весь клас разом")) : s2 == s1 ? L.T("обидві групи") : L.T("міняються");
            var line = new Border { BorderThickness = new Thickness(0, 1, 0, 0), Margin = new Thickness(3, 2, 3, 0), Child = Note(caption, 0.7, new Thickness(0, 2, 0, 0)) };
            ((TextBlock)line.Child).HorizontalAlignment = HorizontalAlignment.Center;
            line.SetResourceReference(Border.BorderBrushProperty, "TextFillColorTertiaryBrush");
            Put(line, 2, col, h);
            col += h;
        }
    }

    private static Border Cell(Subject? subj)
    {
        var text = new TextBlock { Text = subj?.Display ?? "?", FontSize = 11, Foreground = Brushes.Black, TextTrimming = TextTrimming.CharacterEllipsis, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
        return new Border
        {
            Background = ColorUtil.FromHex(subj?.Color ?? "#E6E9EC"),
            CornerRadius = new CornerRadius(4),
            Margin = new Thickness(2),
            Height = 30,
            MinWidth = 28,
            Child = text,
            ToolTip = subj?.Name,
        };
    }

    /// <summary>«Кожен учень: Англ. — 5 год, IT — 4 год. Учителі: Іваненко — 5, Петренко — 5, Шевченко — 8.»</summary>
    private static string Summary(SwapSpec s)
    {
        var p = S.Project;
        if (s.A is not { } a || s.B is not { } b || a == b) return L.T("Оберіть два різні предмети.");
        var load = new Dictionary<Guid, int>();
        void Add(Guid? t, int h) { if (t is { } id && h > 0) load[id] = load.GetValueOrDefault(id) + h; }
        // смешанные группы — один урок на все классы, весь класс — урок в каждом классе
        foreach (var (s1, s2, h) in GroupSwap.Rows(s))
        {
            Add(s1 == a ? s.TeacherA1 : s.TeacherB, s2 is null ? h * s.Classes.Count : h);
            if (s2 != null) Add(s2 == b ? s.TeacherB2 ?? s.TeacherB : s.TeacherA2, h);
        }
        var text = L.F("Кожен учень: {0} — {1} год, {2} — {3} год.", p.FindSubject(a)!.Display, s.HoursA, p.FindSubject(b)!.Display, s.HoursB);
        if (load.Count > 0) text += " " + L.F("Учителі: {0}.", string.Join(", ", load.Select(x => $"{p.FindTeacher(x.Key)?.Display} — {x.Value}")));
        if (s.Classes.Count > 1) text += " " + L.F("Групи змішані: {0}.", string.Join(" + ", s.Classes.Select(c => p.FindClass(c)?.Name)));
        return text;
    }

    private static string Problems(SwapSpec s)
    {
        var p = S.Project;
        if (s.A is null || s.B is null || s.A == s.B) return "";
        var list = new List<string>();
        if (s.TeacherA1 is null) list.Add(L.F("1 група, «{0}»", p.FindSubject(s.A)!.Display));
        if (s.TeacherA2 is null) list.Add(L.F("2 група, «{0}»", p.FindSubject(s.A)!.Display));
        if (s.TeacherB is null) list.Add(L.F("1 група, «{0}»", p.FindSubject(s.B)!.Display));
        if (s.TeacherB2 is null) list.Add(L.F("2 група, «{0}»", p.FindSubject(s.B)!.Display));
        var text = list.Count > 0 ? L.F("Не вибрано вчителя: {0}.", string.Join("; ", list)) : "";
        if (s.TeacherA1 != null && s.TeacherA1 == (s.TeacherB2 ?? s.TeacherB) || s.TeacherB != null && s.TeacherB == s.TeacherA2) text += (text.Length > 0 ? " " : "") + L.T("У двох груп один учитель — так в один час не вийде.");
        return text;
    }

    private static TextBlock Label(string text) => new() { Text = text, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 14, 6), Opacity = 0.75 };

    private static TextBlock Note(string text, double opacity, Thickness margin) =>
        new() { Text = text, TextWrapping = TextWrapping.Wrap, Opacity = opacity, Margin = margin };
}
