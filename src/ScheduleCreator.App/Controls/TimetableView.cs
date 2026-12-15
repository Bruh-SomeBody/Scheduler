using ScheduleCreator.Core.Data;
using System.Windows.Input;
using System.Windows.Media;
using ScheduleCreator.App.Views;
using ScheduleCreator.Core.Engine;
using ScheduleCreator.Core.Export;
using Ui = Wpf.Ui.Controls;

namespace ScheduleCreator.App.Controls;

public enum TimetableMode { Class, Teacher, Overview }

/// <summary>
/// Интерактивная сетка расписания. Уроки можно перетаскивать (на занятое место — обмен), либо выделить урок
/// и щёлкнуть по клетке. У выделенного урока подсвечиваются все клетки, и пустые, и занятые:
/// зелёный — можно, жёлтый — можно, но хуже, красный — накладка; ⇄ — обмен, ★ — лучшие места.
/// Автоматическая пара переносится целиком.
/// </summary>
public sealed class TimetableView : Grid
{
    public const string DragFormat = "ScheduleCreator.Unit";
    private static readonly Brush Ink = ColorUtil.FromHex("#1E293B");
    private static readonly Brush InkMuted = ColorUtil.FromHex("#475569");
    private static readonly Brush ErrorBrush = ColorUtil.FromHex("#DC2626");
    private static readonly Brush WarnBrush = ColorUtil.FromHex("#D97706");
    private static readonly Brush GoodBrush = ColorUtil.FromHex("#16A34A");
    private static readonly Brush SelectBrush = ColorUtil.FromHex("#2563EB");
    private static readonly Brush PreviewBrush = ColorUtil.FromHex("#7C3AED");

    /// <summary>Клетка сетки: класс, день и урок (в виде учителя класс не задан).</summary>
    private sealed record Cell(int Class, int Day, int Period);

    private sealed class Card
    {
        public required Border Box;
        public required Grid Root;
        public required int Unit;
        /// <summary>В чьей колонке стоит (общий урок показан у каждого своего класса).</summary>
        public required int Class;
        public object? Tip;
        public UIElement? Overlay;
    }

    private readonly Dictionary<Cell, Border> _slots = [];
    private readonly List<Card> _cards = [];
    private readonly List<UIElement> _topHead = [], _leftHead = [];
    private readonly TranslateTransform _topShift = new(), _leftShift = new(), _cornerShift = new();
    private Point _dragStart;
    private int _pressed = -1;
    private int _grab;
    private bool _swapMode;
    private List<int> _cut = [];
    private SlotChoice[]? _choices;
    private ScrollViewer? _scroll;
    private bool _compact;

    public ScheduleEditor? Editor { get; set; }
    public TimetableMode Mode { get; set; } = TimetableMode.Class;
    public Guid EntityId { get; set; }
    /// <summary>Сводная: номер дня или -1 — вся неделя.</summary>
    public int OverviewDay { get; set; } = -1;
    /// <summary>Выделенный урок или пара (по порядку).</summary>
    public List<int> Group { get; private set; } = [];
    public int SelectedUnit => Group.Count > 0 ? Group[0] : -1;

    public event Action? SelectionChanged;
    public event Action<string>? Message;
    public event Action<TimetableMode, Guid, int>? OpenEntity;

    public TimetableView()
    {
        Background = System.Windows.Media.Brushes.Transparent;
        Focusable = true;
        FocusVisualStyle = null;
        // на низком экране карточки мельче, чтобы помещались обе строки
        SizeChanged += (_, _) => { if (Mode != TimetableMode.Overview && IsVisible && _compact != IsCompact) Render(); };
    }

    private bool IsCompact => A is { } a && ActualHeight > 0 && (ActualHeight - 30 - DutySpace) / a.Model.Periods < 60;
    /// <summary>Меньшая высота, при которой сетка ещё читается.</summary>
    public double NeededHeight => 30 + (A?.Model.Periods ?? 7) * 46 + DutySpace;

    private const double DutyHeight = 30;
    private const double EveningHeight = 42;
    private double DutySpace => (ShowsMorning ? DutyHeight : 0) + (ShowsEvening ? EveningHeight : 0);
    private bool ShowsMorning => Shows(DutyKind.Morning);
    private bool ShowsEvening => Shows(DutyKind.Evening);
    private bool Shows(DutyKind kind) => A is { } a && a.Model.Project.Duties.Any(x => x.Kind == kind && (x.TeacherId != null) && (Mode != TimetableMode.Teacher || x.TeacherId == EntityId));
    /// <summary>Строк над первым уроком.</summary>
    internal int TopRows { get; private set; } = 1;

    /// <summary>Шапка сводной остаётся на месте при прокрутке этого контейнера.</summary>
    public void FreezeIn(ScrollViewer scroll)
    {
        _scroll = scroll;
        scroll.ScrollChanged += (_, _) => ShiftHeads();
        scroll.SizeChanged += (_, _) => { if (Mode == TimetableMode.Overview && OverviewDay >= 0 && IsVisible) Render(); };
    }

    private void ShiftHeads()
    {
        if (_scroll is null) return;
        _topShift.Y = _cornerShift.Y = _scroll.VerticalOffset;
        _leftShift.X = _cornerShift.X = _scroll.HorizontalOffset;
        // название дня едет вместе с прокруткой, пока день виден
        foreach (var (box, label) in _sticky)
        {
            var x = _scroll.HorizontalOffset + ColumnDefinitions[0].ActualWidth - VisualTreeHelper.GetOffset(box).X;
            ((TranslateTransform)label.RenderTransform).X = Math.Clamp(x, 0, Math.Max(0, box.ActualWidth - label.ActualWidth - 24));
        }
    }

    private readonly List<(FrameworkElement box, TextBlock label)> _sticky = [];

    private void Stick(FrameworkElement box, TextBlock label)
    {
        label.HorizontalAlignment = HorizontalAlignment.Left;
        label.RenderTransform = new TranslateTransform();
        _sticky.Add((box, label));
    }

    private ScheduleAnalysis? A => Editor?.Analysis;

    // ------------------------------------------------------------------ отрисовка

    public void Render()
    {
        Children.Clear();
        RowDefinitions.Clear();
        ColumnDefinitions.Clear();
        _cards.Clear();
        _sticky.Clear();
        _slots.Clear();
        _topHead.Clear();
        _leftHead.Clear();
        _choices = null;
        if (A is not { } a) return;
        _compact = IsCompact;
        Group.RemoveAll(u => u >= a.Model.Units.Length);
        if (Mode == TimetableMode.Overview) RenderOverview(a);
        else RenderEntity(a);
        if (Group.Count > 0) ShowChoices();
    }

    private static TextBlock Text(string text, double size, FontWeight weight, string brush, HorizontalAlignment align = HorizontalAlignment.Center)
    {
        var t = new TextBlock { Text = text, FontSize = size, FontWeight = weight, HorizontalAlignment = align, VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis };
        t.SetResourceReference(TextBlock.ForegroundProperty, brush);
        return t;
    }

    private static StackPanel PeriodHead(CompiledModel m, int p)
    {
        var sp = new StackPanel { VerticalAlignment = VerticalAlignment.Center, HorizontalAlignment = HorizontalAlignment.Center };
        sp.Children.Add(Text((p + 1).ToString(), 17, FontWeights.Bold, "AccentTextFillColorPrimaryBrush"));
        var bells = m.Project.Settings.Bells;
        if (p < bells.Count && bells[p].Display.Length > 0) sp.Children.Add(Text(bells[p].Display, 10, FontWeights.Normal, "TextFillColorSecondaryBrush"));
        return sp;
    }

    private void Add(UIElement e, int row, int col, int rowSpan = 1, int colSpan = 1)
    {
        SetRow(e, row);
        SetColumn(e, col);
        if (rowSpan > 1) SetRowSpan(e, rowSpan);
        if (colSpan > 1) SetColumnSpan(e, colSpan);
        Children.Add(e);
    }

    private Border AddSlot(Cell cell, int row, int col, double radius, Thickness margin)
    {
        var slot = new Border { CornerRadius = new CornerRadius(radius), Margin = margin, AllowDrop = true, Tag = cell };
        ResetSlot(slot);
        slot.DragOver += Cell_DragOver;
        slot.Drop += Cell_Drop;
        slot.MouseLeftButtonDown += (_, _) => { if (Group.Count > 0) _ = MoveTo(cell, 0); };
        slot.MouseRightButtonUp += (_, e) => { e.Handled = true; OpenSlotMenu(slot, cell); };
        Add(slot, row, col);
        _slots[cell] = slot;
        return slot;
    }

    private void RenderEntity(ScheduleAnalysis a)
    {
        var m = a.Model;
        int D = m.Days, P = m.Periods;
        int classIdx = -1, teacherIdx = -1;
        if (Mode == TimetableMode.Class) { if (!m.ClassIndex.TryGetValue(EntityId, out classIdx)) classIdx = -1; }
        else if (!m.TeacherIndex.TryGetValue(EntityId, out teacherIdx)) teacherIdx = -1;
        if (classIdx < 0 && teacherIdx < 0)
        {
            Children.Add(Text(L.T("Нечего показать"), 14, FontWeights.Normal, "TextFillColorSecondaryBrush"));
            return;
        }

        ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(72) });
        for (var d = 0; d < D; d++) ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star), MinWidth = 84 });
        RowDefinitions.Add(new RowDefinition { Height = new GridLength(30) });
        var pr = m.Project;
        TopRows = ShowsMorning ? 2 : 1;
        if (ShowsMorning) RowDefinitions.Add(new RowDefinition { Height = new GridLength(DutyHeight) });
        for (var p = 0; p < P; p++) RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star), MinHeight = 46 });
        if (ShowsEvening) RowDefinitions.Add(new RowDefinition { Height = new GridLength(EveningHeight) });
        var duties = classIdx >= 0 ? pr.Duties : pr.Duties.Where(x => x.TeacherId == EntityId).ToList();
        string Names(DutyAssignment x) => string.Join(", ", x.ClassIds.Select(id => pr.FindClass(id)?.Name).Where(n => n != null));
        if (ShowsMorning)
        {
            Add(DutyTime(pr.Settings.Duty.MorningStart), 1, 0);
            for (var d = 0; d < D; d++)
                Add(DutyStrip(classIdx >= 0 ? TimetableBuilder.MorningNames(pr, d) is { Length: > 0 } n ? L.F("Черговий: {0}", n) : "" : duties.Any(x => x.Kind == DutyKind.Morning && x.Day == d) ? L.T("Чергування") : ""), 1, d + 1);
        }
        if (ShowsEvening)
        {
            Add(DutyTime(pr.Settings.Duty.EveningStart), TopRows + P, 0);
            for (var d = 0; d < D; d++)
                Add(DutyStrip(classIdx >= 0 ? Lines(TimetableBuilder.EveningText(pr, d, EntityId, Full))
                    : duties.FirstOrDefault(x => x.Kind == DutyKind.Evening && x.Day == d) is { } e ? L.T("Перевірка ДЗ") + "\n" + Names(e) : ""), TopRows + P, d + 1);
        }

        for (var d = 0; d < D; d++)
        {
            var day = d;
            var h = new Border { Background = System.Windows.Media.Brushes.Transparent, Child = Text(Week.DayNames[d], 14, FontWeights.SemiBold, "TextFillColorPrimaryBrush") };
            h.MouseRightButtonUp += (_, e) =>
            {
                e.Handled = true;
                bool Filter(UnitInfo u, int x) => x == day && (classIdx >= 0 ? u.Classes.Contains(classIdx) : m.Teaches(u, teacherIdx, x));
                UiKit.Open(h, RangeMenu(Week.DayNames[day], Filter));
            };
            Add(h, 0, d + 1);
        }

        var start = classIdx >= 0 ? m.ClassStart[classIdx] : 0;
        for (var p = 0; p < P; p++)
        {
            Add(PeriodHead(m, p), p + TopRows, 0);
            for (var d = 0; d < D; d++)
            {
                var slot = AddSlot(new Cell(classIdx, d, p), p + TopRows, d + 1, 7, new Thickness(2.5));
                if (p >= start) continue;
                slot.Opacity = 0.35;
                slot.ToolTip = L.T("Класс начинает занятия позже");
            }
        }

        var st = a.State;
        foreach (var x in duties.Where(x => x.Kind == DutyKind.Study && x.Day < D && x.Index < P))
        {
            var at = x.Day * P + x.Index;
            if (classIdx >= 0 ? !x.ClassIds.Contains(EntityId) || st.ClassCell(classIdx, at).Count > 0 : st.TeacherCount(teacherIdx, at) > 0) continue;
            Add(StudyNote(classIdx >= 0 ? Lines(TimetableBuilder.StudyText(pr.FindTeacher(x.TeacherId)?.Display, Full)) : L.T("Виконання ДЗ") + "\n" + Names(x), 11.5), x.Index + TopRows, x.Day + 1);
        }
        var units = classIdx >= 0
            ? m.ClassUnits[classIdx].Where(u => st.Pos[u] >= 0)
            : m.Units.Where(u => st.Pos[u.Index] >= 0 && m.Teaches(u, teacherIdx, st.Pos[u.Index] / P)).Select(u => u.Index);
        var stack = new Dictionary<int, int>();
        foreach (var u in units.OrderBy(u => st.Pos[u]))
        {
            var pos = st.Pos[u];
            var ui = m.Units[u];
            int d = pos / P, p = pos % P;
            // накладки в одной клетке рисуем «лесенкой», чтобы видеть оба урока
            var offset = 0;
            for (var k = 0; k < ui.Length; k++) offset = Math.Max(offset, stack.GetValueOrDefault(pos + k));
            for (var k = 0; k < ui.Length; k++) stack[pos + k] = offset + 1;
            var card = BuildCard(a, u, classIdx >= 0 ? classIdx : m.Units[u].Class, teacherIdx, false);
            card.Box.Margin = new Thickness(3 + offset * 14, 3 + offset * 10, 3, 3);
            Add(card.Box, p + TopRows, d + 1, Math.Min(ui.Length, P - p));
        }
    }

    private static readonly ExportOptions Full = new();

    /// <summary>«Перевірка ДЗ · Іваненко» — в две строки, чтобы фамилия не обрезалась.</summary>
    private static string Lines(string text) => text.Replace(" · ", "\n");

    private static TextBlock DutyTime(string time) => Text(time, 10, FontWeights.Normal, "TextFillColorSecondaryBrush");

    /// <summary>Строка дежурства; нажатие открывает вкладку «Чергування».</summary>
    private static Border DutyStrip(string text)
    {
        var b = new Border { CornerRadius = new CornerRadius(6), Margin = new Thickness(2.5, 2, 2.5, 2), Padding = new Thickness(8, 0, 6, 0), Background = System.Windows.Media.Brushes.Transparent };
        if (text.Length == 0) return b;
        b.Background = ColorUtil.FromHex("#F59E0B", 0x2E);
        b.Child = Text(text, 11.5, FontWeights.SemiBold, "TextFillColorPrimaryBrush", HorizontalAlignment.Left);
        b.ToolTip = text + "\n" + L.T("Змінити можна на вкладці «Чергування».");
        b.Cursor = Cursors.Hand;
        b.MouseLeftButtonUp += (_, _) => AppState.Instance.OpenSchedule("duty");
        return b;
    }

    private static TextBlock StudyNote(string text, double size)
    {
        var t = Text(text, size, FontWeights.Normal, "TextFillColorSecondaryBrush");
        t.FontStyle = FontStyles.Italic;
        t.TextWrapping = TextWrapping.Wrap;
        t.TextAlignment = TextAlignment.Center;
        t.VerticalAlignment = VerticalAlignment.Bottom;
        t.Margin = new Thickness(8, 4, 8, 8);
        t.IsHitTestVisible = false;
        return t;
    }

    private void RenderOverview(ScheduleAnalysis a)
    {
        var m = a.Model;
        var st = a.State;
        int P = m.Periods, C = m.Classes.Count;
        var days = OverviewDay >= 0 && OverviewDay < m.Days ? [OverviewDay] : Enumerable.Range(0, m.Days).ToList();
        var width = days.Count == 1 ? Math.Max(104, ((_scroll?.ViewportWidth ?? 900) - 92) / Math.Max(1, C)) : 96;

        ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(70) });
        for (var i = 0; i < days.Count * C; i++) ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(width) });
        RowDefinitions.Add(new RowDefinition { Height = new GridLength(28) });
        RowDefinitions.Add(new RowDefinition { Height = new GridLength(26) });
        var pr = m.Project;
        TopRows = ShowsMorning ? 3 : 2;
        if (ShowsMorning) RowDefinitions.Add(new RowDefinition { Height = new GridLength(DutyHeight) });
        for (var p = 0; p < P; p++) RowDefinitions.Add(new RowDefinition { Height = new GridLength(58) });
        if (ShowsEvening) RowDefinitions.Add(new RowDefinition { Height = new GridLength(EveningHeight) });

        Border Head(UIElement child, Transform shift, int z)
        {
            var b = new Border { Child = child, RenderTransform = shift };
            b.SetResourceReference(Border.BackgroundProperty, "SolidBackgroundFillColorQuarternaryBrush");
            SetZIndex(b, z);
            return b;
        }

        var studies = new List<(TextBlock note, int row, int col)>();
        for (var i = 0; i < days.Count; i++)
        {
            var d = days[i];
            var gap = i == 0 ? 0 : 5;
            var name = new Border { Child = Text(Week.DayNames[d], 14, FontWeights.SemiBold, "TextFillColorPrimaryBrush"), CornerRadius = new CornerRadius(5), Margin = new Thickness(gap, 0, 0, 2) };
            name.SetResourceReference(Border.BackgroundProperty, "ControlFillColorSecondaryBrush");
            var dh = Head(name, _topShift, 20);
            var dayText = (TextBlock)name.Child;
            dayText.Margin = new Thickness(10, 0, 10, 0);
            if (days.Count > 1) Stick(dh, dayText);
            dh.MouseRightButtonUp += (_, e) => { e.Handled = true; UiKit.Open(dh, RangeMenu(Week.DayNames[d], (_, x) => x == d)); };
            Add(dh, 0, 1 + i * C, 1, C);

            if (ShowsMorning)
            {
                var strip = DutyStrip(TimetableBuilder.MorningDuty(pr, d));
                strip.Margin = new Thickness(gap + 1, 1, 1, 2);
                if (strip.Child is TextBlock mt) Stick(strip, mt);
                Add(strip, 2, 1 + i * C, 1, C);
            }
            foreach (var x in pr.Duties.Where(x => x.Kind == DutyKind.Study && x.Day == d && x.Index < P))
                foreach (var id in x.ClassIds)
                    if (m.ClassIndex.TryGetValue(id, out var sc) && st.ClassCell(sc, d * P + x.Index).Count == 0)
                    {
                        var note = StudyNote(Lines(TimetableBuilder.StudyText(pr.FindTeacher(x.TeacherId)?.Display, Full)), 10);
                        (note.VerticalAlignment, note.Margin) = (VerticalAlignment.Center, new Thickness(sc == 0 ? gap + 3 : 4, 2, 3, 2));
                        studies.Add((note, x.Index + TopRows, 1 + i * C + sc));
                    }

            for (var c = 0; c < C; c++)
            {
                var cls = m.Classes[c];
                var ci = c;
                if (ShowsEvening)
                {
                    var strip = DutyStrip(Lines(TimetableBuilder.EveningText(pr, d, cls.Id, Full)));
                    (strip.Margin, strip.Padding) = (new Thickness(c == 0 ? gap + 1 : 1, 1, 1, 1), new Thickness(5, 0, 3, 0));
                    if (strip.Child is TextBlock st1) (st1.FontSize, st1.FontWeight) = (10, FontWeights.Normal);
                    Add(strip, TopRows + P, 1 + i * C + c);
                }
                var ch = Head(Text(cls.Name, 13, FontWeights.Bold, "TextFillColorPrimaryBrush"), _topShift, 20);
                ch.Cursor = Cursors.Hand;
                ch.ToolTip = L.T("Открыть расписание класса");
                ch.MouseLeftButtonDown += (_, _) => OpenEntity?.Invoke(TimetableMode.Class, cls.Id, -1);
                ch.MouseRightButtonUp += (_, e) =>
                {
                    e.Handled = true;
                    UiKit.Open(ch, RangeMenu(cls.Name, (u, _) => u.Classes.Contains(ci)).Append(new Separator())
                        .Append(UiKit.Item(L.F("Розклад класу {0}", cls.Name), Ui.SymbolRegular.PeopleTeam24, () => OpenEntity?.Invoke(TimetableMode.Class, cls.Id, -1)))
                        .Append(UiKit.Item(L.F("Зберегти {0} у PDF…", cls.Name), Ui.SymbolRegular.DocumentPdf24, () => ExportView.SaveClassPdf(cls))));
                };
                Add(ch, 1, 1 + i * C + c);

                for (var p = 0; p < P; p++)
                {
                    var margin = new Thickness(c == 0 ? gap + 1 : 1, 1, 1, 1);
                    AddSlot(new Cell(c, d, p), p + TopRows, 1 + i * C + c, 4, margin);
                }
                foreach (var u in m.ClassUnits[c].Where(u => st.Pos[u] >= 0 && st.Pos[u] / P == d).OrderBy(u => st.Pos[u]))
                {
                    var card = BuildCard(a, u, c, -1, true);
                    card.Box.Margin = new Thickness(c == 0 ? gap + 1 : 1, 1, 1, 1);
                    var p = st.Pos[u] % P;
                    Add(card.Box, p + TopRows, 1 + i * C + c, Math.Min(m.Units[u].Length, P - p));
                }
            }
        }
        foreach (var (note, row, col) in studies) Add(note, row, col);
        for (var p = 0; p < P; p++) Add(Head(PeriodHead(m, p), _leftShift, 10), p + TopRows, 0);
        if (ShowsMorning) Add(Head(DutyTime(pr.Settings.Duty.MorningStart), _leftShift, 10), 2, 0);
        if (ShowsEvening) Add(Head(DutyTime(pr.Settings.Duty.EveningStart), _leftShift, 10), TopRows + P, 0);
        Add(Head(new Border(), _cornerShift, 30), 0, 0, 2);
        ShiftHeads();
    }

    // ------------------------------------------------------------------ карточка урока

    private Card BuildCard(ScheduleAnalysis a, int u, int classIdx, int teacherIdx, bool small)
    {
        var m = a.Model;
        var ui = m.Units[u];
        // у уроков «в один час» каждому классу и учителю — своё
        // в расписании учителя classIdx — просто первый класс урока, поэтому смотрим, что ведёт сам учитель
        if (ui.IsSync)
        {
            ui = Mode == TimetableMode.Teacher && teacherIdx >= 0 ? ui.ForTeacher(teacherIdx) : ui.For(classIdx);
            classIdx = ui.Class;
        }
        var it = ui.Item;
        var p = m.Project;
        var subj = m.Subjects[ui.Subject];
        var day = a.Pos[u] / m.Periods;
        var locked = a.IsLocked(u);
        var split = TimetableBuilder.IsSplit(p, it);
        var className = Mode == TimetableMode.Teacher ? m.ClassNames(ui) : m.Classes[classIdx].Name;
        var joint = ui.IsJoint ? TimetableBuilder.JointText(p, ui.Items.FirstOrDefault(x => x.ClassId == m.Classes[classIdx].Id) ?? it) : null;

        var panel = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
        void Line(string? text, double size, FontWeight weight, Brush brush)
        {
            if (!string.IsNullOrEmpty(text))
                panel.Children.Add(new TextBlock { Text = text, FontSize = size, FontWeight = weight, Foreground = brush, TextTrimming = TextTrimming.CharacterEllipsis });
        }
        string Join(params string?[] parts) => string.Join(small ? " " : "  ·  ", parts.Where(x => !string.IsNullOrEmpty(x)));

        var t1 = TimetableBuilder.TeacherNameShort(p, it, day);
        var place = p.Placements.FirstOrDefault(x => x.ItemId == it.Id && x.Unit == ui.UnitNo);
        Guid? Room(int g) => place is null ? TimetableBuilder.ResolveRoom(p, it, g) : TimetableBuilder.RoomAt(p, it, g, place);
        var room1 = p.FindRoom(Room(1))?.Name;
        var subj2 = split ? p.FindSubject(it.Group2SubjectId) ?? subj : subj;
        var t2 = split ? TimetableBuilder.TeacherNameShort(p, it, day, 2) : null;
        var room2 = split ? p.FindRoom(Room(2))?.Name : null;

        var tip = new List<string>();
        if (Mode == TimetableMode.Teacher)
        {
            var g2 = split && teacherIdx >= 0 && it.Group2TeacherId == m.Teachers[teacherIdx].Id && it.TeacherId != it.Group2TeacherId;
            var s = g2 ? subj2 : subj;
            var name = className + (split ? g2 ? L.T(" · 2 гр.") : L.T(" · 1 гр.") : "");
            if (_compact)
            {
                Line(Join(name, g2 ? room2 : room1), 12.5, FontWeights.Bold, Ink);
                Line(s.Name, 10.5, FontWeights.Normal, InkMuted);
            }
            else
            {
                Line(name, 15, FontWeights.Bold, Ink);
                Line(s.Name, 12, FontWeights.SemiBold, Ink);
                Line(g2 ? room2 : room1, 11, FontWeights.Normal, InkMuted);
            }
            tip.Add($"{className}: {s.Name}");
        }
        else if (split)
        {
            var tight = small || _compact;
            var sz = tight ? 10.5 : 12.5;
            Line(L.F("{0} · 1 гр.", subj.Display), sz, FontWeights.SemiBold, Ink);
            if (!tight) Line(Join(t1, room1), 11, FontWeights.Normal, InkMuted);
            Line(L.F("{0} · 2 гр.", subj2.Display), sz, FontWeights.SemiBold, Ink);
            if (!_compact || small) Line(small ? Join(t1, t2) : Join(t2, room2), small ? 10 : 11, FontWeights.Normal, InkMuted);
            tip.Add(L.F("{0} (1 гр.) — {1}{2}", subj.Name, t1 ?? L.T("без учителя"), room1 != null ? ", " + room1 : ""));
            tip.Add(L.F("{0} (2 гр.) — {1}{2}", subj2.Name, t2 ?? L.T("без учителя"), room2 != null ? ", " + room2 : ""));
        }
        else
        {
            Line(small ? subj.Display : subj.Name, small ? 12 : _compact ? 12.5 : 14, FontWeights.SemiBold, Ink);
            if (small)
            {
                Line(t1 ?? L.T("без учителя"), 10.5, FontWeights.Normal, InkMuted);
                Line(room1, 10.5, FontWeights.Normal, InkMuted);
            }
            else Line(Join(t1 ?? L.T("без учителя"), _compact && joint != null ? "+ " + string.Join(" + ", ui.Classes.Where(x => x != classIdx).Select(x => m.Classes[x].Name)) : null, room1), _compact ? 10.5 : 11.5, FontWeights.Normal, InkMuted);
            if (!_compact || small) Line(joint, small ? 10 : 11, FontWeights.SemiBold, InkMuted);
            tip.Add($"{subj.Name} — {t1 ?? L.T("без учителя")}{(room1 != null ? ", " + room1 : "")}");
        }
        if (Mode == TimetableMode.Overview) tip.Insert(0, $"{className}, {Week.SlotText(day, a.Pos[u] % m.Periods)}");
        if (ui.IsJoint) tip.Add(L.F("Спільний урок: {0}", m.ClassNames(ui)));
        if (locked) tip.Add(L.T("🔒 Закреплён: генератор его не двигает"));
        if (a.UnitMessages.TryGetValue(u, out var msgs)) tip.AddRange(msgs.Select(x => "• " + x));

        var badges = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Top };
        if (locked) badges.Children.Add(new Ui.SymbolIcon { Symbol = Ui.SymbolRegular.LockClosed24, FontSize = small ? 10 : 13, Foreground = InkMuted });
        if (a.ErrorUnits.Contains(u)) badges.Children.Add(new Ui.SymbolIcon { Symbol = Ui.SymbolRegular.ErrorCircle24, FontSize = small ? 11 : 14, Foreground = ErrorBrush, Margin = new Thickness(3, 0, 0, 0) });
        else if (a.WarningUnits.Contains(u)) badges.Children.Add(new Ui.SymbolIcon { Symbol = Ui.SymbolRegular.Warning24, FontSize = small ? 11 : 14, Foreground = WarnBrush, Margin = new Thickness(3, 0, 0, 0) });

        // «⋯» при наведении — то же меню, что и по правой кнопке
        var more = new Border
        {
            Width = 22, Height = 18, CornerRadius = new CornerRadius(4), HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Bottom,
            Background = ColorUtil.FromHex("#FFFFFF", 0xB0), Visibility = Visibility.Collapsed, ToolTip = L.T("Дії з уроком"),
            Child = new Ui.SymbolIcon { Symbol = Ui.SymbolRegular.MoreHorizontal24, FontSize = 14, Foreground = Ink },
        };

        var grid = new Grid();
        grid.Children.Add(panel);
        grid.Children.Add(badges);
        grid.Children.Add(more);
        var box = new Border
        {
            CornerRadius = new CornerRadius(small ? 4 : 7),
            Background = ColorUtil.FromHex(subj.Color),
            Padding = small ? new Thickness(5, 2, 3, 2) : _compact ? new Thickness(7, 0, 4, 0) : new Thickness(9, 4, 6, 4),
            Child = grid, Cursor = Cursors.Hand, AllowDrop = true, ClipToBounds = true,
            ToolTip = string.Join("\n", tip),
            Tag = new Cell(classIdx, day, a.Pos[u] % m.Periods),
        };
        var card = new Card { Box = box, Root = grid, Unit = u, Class = classIdx, Tip = box.ToolTip };
        _cards.Add(card);
        ToolTipService.SetInitialShowDelay(box, 450);
        FrameCard(card);

        box.MouseEnter += (_, _) => { if (card.Overlay is null) more.Visibility = Visibility.Visible; };
        box.MouseLeave += (_, _) => more.Visibility = Visibility.Collapsed;
        more.MouseLeftButtonDown += (_, e) => { e.Handled = true; OpenCardMenu(box, u); };
        box.MouseLeftButtonDown += (_, e) =>
        {
            Focus();
            if (_swapMode && !Group.Contains(u)) { _swapMode = false; _ = MoveTo((Cell)box.Tag, 0); return; }
            if (e.ClickCount == 2 && Mode == TimetableMode.Overview) { OpenEntity?.Invoke(TimetableMode.Class, m.Classes[classIdx].Id, u); return; }
            _pressed = u;
            _dragStart = e.GetPosition(this);
            if (!Group.Contains(u)) Select(u);
            else if (Group.Count > 0 && !_dragging) _reselect = u;
        };
        box.MouseMove += (_, e) =>
        {
            if (_pressed != u || e.LeftButton != MouseButtonState.Pressed) return;
            var pt = e.GetPosition(this);
            if (Math.Abs(pt.X - _dragStart.X) < 5 && Math.Abs(pt.Y - _dragStart.Y) < 5) return;
            _pressed = _reselect = -1;
            StartDrag(box, u);
        };
        box.MouseLeftButtonUp += (_, _) =>
        {
            // повторный щелчок по выделенному уроку снимает выделение
            if (_pressed == u && _reselect == u) Select(-1);
            _pressed = _reselect = -1;
        };
        box.MouseRightButtonUp += (_, e) => { e.Handled = true; OpenCardMenu(box, u); };
        box.DragOver += Cell_DragOver;
        box.Drop += Cell_Drop;
        return card;
    }

    private bool _dragging;
    private int _reselect = -1;

    private void FrameCard(Card card)
    {
        var a = A!;
        var (brush, width) = Group.Contains(card.Unit) ? (SelectBrush, 3.0)
            : Editor!.PreviewUnits.Contains(card.Unit) ? (PreviewBrush, 3.0)
            : a.ErrorUnits.Contains(card.Unit) ? (ErrorBrush, 2.5)
            : a.WarningUnits.Contains(card.Unit) ? (WarnBrush, 2.0)
            : (ColorUtil.Darker(a.Model.Subjects[a.Model.Units[card.Unit].Subject].Color, 0.25), 1.0);
        card.Box.BorderBrush = brush;
        card.Box.BorderThickness = new Thickness(width);
    }

    // ------------------------------------------------------------------ меню

    private void OpenCardMenu(UIElement at, int u)
    {
        if (A is not { } a || Editor!.IsPreview) return;
        if (!Group.Contains(u)) Select(u);
        var m = a.Model;
        var ui = m.Units[u];
        var group = Group.ToList();
        var locked = a.IsLocked(u);
        var cls = m.Classes[ui.Class];
        var day = a.Pos[u] < 0 ? -1 : a.Pos[u] / m.Periods;
        var subject = m.Subjects[ui.Subject];
        var items = new List<object>
        {
            UiKit.Item(group.Count > 1 ? L.T("Видалити пару з розкладу") : L.T("Видалити з розкладу"), Ui.SymbolRegular.Delete24, () => Remove(group), !locked, "Del",
                L.T("Урок повернеться в «Не розміщено», з навчального плану не зникне.")),
            UiKit.Item(locked ? L.T("Открепить") : L.T("Закріпити"), locked ? Ui.SymbolRegular.LockOpen24 : Ui.SymbolRegular.LockClosed24, () => Editor!.ToggleLock(group),
                tip: L.T("Закріплений урок програма не рухає.")),
            UiKit.Item(L.T("Поміняти місцями з…"), Ui.SymbolRegular.ArrowSwap24, () =>
            {
                SelectGroup(group);
                _swapMode = true;
                Message?.Invoke(L.T("Клацніть урок, з яким поміняти. Кольором показано, що вийде."));
            }, !locked),
            UiKit.Item(L.T("Вирізати"), Ui.SymbolRegular.Cut24, () => _cut = group, !locked),
        };
        if (group.Count > 1) items.Add(UiKit.Item(L.T("Перенести лише цей урок"), Ui.SymbolRegular.ArrowMove24, () => SelectGroup([u]), !locked));
        items.Add(new Separator());
        if (!subject.ByDay)
            items.Add(UiKit.Item(L.T("Замінити вчителя…"), Ui.SymbolRegular.PersonSwap24, () => ReplaceFlow.Run(ui.Item.TeacherId, cls.Id), ui.Item.TeacherId != null));
        items.Add(UiKit.Item(L.T("Провести разом з іншим класом…"), Ui.SymbolRegular.PeopleTeam24, () => _ = JointFlow.Run(ui.Item)));
        foreach (var slot in RoomPlan.Slots(AppState.Instance.Project, ui.Item))
            items.Add(UiKit.Sub(L.F("Аудиторія для «{0}» у {1}", AppState.Instance.Project.FindSubject(slot.SubjectId)?.Display, cls.Name) + (slot.Group == 2 ? " " + L.T("(2 гр.)") : ""), Ui.SymbolRegular.ConferenceRoom24, RoomItems(slot)));
        items.Add(new Separator());
        if (Mode != TimetableMode.Class)
            items.Add(UiKit.Item(L.F("Расписание класса {0}", cls.Name), Ui.SymbolRegular.PeopleTeam24, () => OpenEntity?.Invoke(TimetableMode.Class, cls.Id, u)));
        foreach (var t in ui.DayTeachers is { } dt ? day >= 0 && dt[day] >= 0 ? [dt[day]] : [] : ui.Teachers)
        {
            var tch = m.Teachers[t];
            if (Mode == TimetableMode.Teacher && tch.Id == EntityId) continue;
            items.Add(UiKit.Item(L.F("Расписание учителя {0}", tch.Display), Ui.SymbolRegular.PersonBoard24, () => OpenEntity?.Invoke(TimetableMode.Teacher, tch.Id, u)));
        }
        items.Add(UiKit.Item(L.T("Показати в плані"), Ui.SymbolRegular.ClipboardTask24, () => AppState.Instance.OpenPlan(cls.Id)));
        UiKit.Open(at, items);
    }

    private IEnumerable<object> RoomItems(RoomSlot slot)
    {
        var p = AppState.Instance.Project;
        void Set(Guid? id) { var x = slot; x.Room = id; Editor!.Refresh(); }
        yield return UiKit.Plain(L.T("не вказано"), () => Set(null), slot.Room is null);
        foreach (var r in p.Rooms.OrderBy(r => r.Name, new NaturalComparer())) yield return UiKit.Plain(r.Name, () => Set(r.Id), slot.Room == r.Id);
    }

    private void OpenSlotMenu(UIElement at, Cell cell)
    {
        if (A is not { } a || Editor!.IsPreview) return;
        var m = a.Model;
        var slot = cell.Day * m.Periods + cell.Period;
        var items = new List<object>();
        // что из неразмещённого подходит сюда
        var teacher = Mode == TimetableMode.Teacher && m.TeacherIndex.TryGetValue(EntityId, out var ti) ? ti : -1;
        var fits = m.Units.Where(u => a.Pos[u.Index] < 0 && (cell.Class >= 0 ? u.Classes.Contains(cell.Class) : m.Teaches(u, teacher, cell.Day)))
            .GroupBy(u => (u.Item.Id, u.Length)).Select(g => g.First().Index)
            .Select(u => (u, c: MovePlanner.Evaluate(a, [u])[slot])).Where(x => x.c.Fit is SlotFit.Good or SlotFit.Warning && m.Units[x.u].Classes.All(c => a.State.ClassCell(c, slot).Count == 0))
            .OrderByDescending(x => x.c.Fit).ThenBy(x => x.c.Delta).ToList();
        items.Add(UiKit.Sub(L.T("Поставити урок сюди"), Ui.SymbolRegular.Add24, fits.Select(x =>
        {
            var item = UiKit.Plain((cell.Class >= 0 ? "" : m.ClassNames(m.Units[x.u]) + " ") + m.UnitTitle(m.Units[x.u]), () => Editor!.Move([x.u], cell.Day, cell.Period));
            item.ToolTip = x.c.Reason;
            return (object)item;
        })));
        var cut = _cut.Where(u => u < m.Units.Length).ToList();
        var canPaste = cut.Count > 0 && (cell.Class < 0 || m.Units[cut[0]].Classes.Contains(cell.Class));
        items.Add(UiKit.Item(L.T("Вставити"), Ui.SymbolRegular.ClipboardPaste24, () => { SelectGroup(cut); _cut = []; _ = MoveTo(cell, 0); }, canPaste));
        UiKit.Open(at, items);
    }

    /// <summary>Действия со всеми уроками дня или класса.</summary>
    private IEnumerable<object> RangeMenu(string name, Func<UnitInfo, int, bool> filter) =>
    [
        UiKit.Item(L.F("Закріпити: {0}", name), Ui.SymbolRegular.LockClosed24, () => Editor!.SetLocked(true, filter)),
        UiKit.Item(L.F("Відкріпити: {0}", name), Ui.SymbolRegular.LockOpen24, () => Editor!.SetLocked(false, filter)),
        UiKit.Item(L.F("Прибрати уроки: {0}", name), Ui.SymbolRegular.Eraser24, () =>
        {
            Editor!.Clear(keepLocked: true, filter);
            AppState.Instance.Toast(L.F("Уроки прибрано ({0}). Закріплені залишилися.", name), undo: true);
        }),
    ];

    /// <summary>Убирает выделенные уроки из сетки.</summary>
    public void Remove(IReadOnlyList<int> units)
    {
        if (units.Count == 0 || Editor is null) return;
        var list = units.ToList();
        Select(-1);
        if (Editor.Unplace(list) > 0) AppState.Instance.Toast(L.T("Урок прибрано в «Не розміщено»."), undo: true);
        else Message?.Invoke(L.T("Урок закріплено — спочатку відкріпіть його (права кнопка → «Відкріпити»)."));
    }

    // ------------------------------------------------------------------ выделение и подсветка

    /// <summary>Выделяет урок; если он стоит в автоматической паре — всю пару.</summary>
    public void Select(int u)
    {
        if (u < 0) { SelectGroup([]); return; }
        var mate = A?.PairMate(u) ?? -1;
        SelectGroup(mate < 0 ? [u] : A!.Pos[mate] > A.Pos[u] ? [u, mate] : [mate, u]);
    }

    private void SelectGroup(List<int> group)
    {
        _swapMode = false;
        Group = group;
        ClearChoices();
        foreach (var c in _cards) FrameCard(c);
        if (group.Count > 0) ShowChoices();
        SelectionChanged?.Invoke();
    }

    private void ShowChoices()
    {
        if (A is not { } a || Group.Count == 0 || Editor!.IsPreview) return;
        var m = a.Model;
        var mine = m.Units[Group[0]].Classes;
        if (a.IsLocked(Group[0])) return;
        _choices = MovePlanner.Evaluate(a, Group);
        foreach (var (cell, slot) in _slots)
        {
            if (cell.Class >= 0 && !mine.Contains(cell.Class)) continue;
            var ch = _choices[cell.Day * m.Periods + cell.Period];
            if (ch.Fit == SlotFit.Invalid) continue;
            slot.Background = Tint(ch.Fit, 0x50);
            slot.ToolTip = ch.Reason;
            // в расписании учителя клетка может быть занята другим уроком этого же класса
            var taken = mine.SelectMany(c => a.State.ClassCell(c, cell.Day * m.Periods + cell.Period)).Where(w => !Group.Contains(w)).ToList();
            var text = Mode == TimetableMode.Teacher && taken.Count > 0 ? "⇄ " + m.Subjects[m.Units[taken[0]].Subject].Display : ch.Best ? "★" : "";
            if (text.Length > 0) slot.Child = Text(text, ch.Best ? 14 : 11, FontWeights.SemiBold, "TextFillColorPrimaryBrush");
        }
        if (Mode == TimetableMode.Teacher) return;
        foreach (var card in _cards)
        {
            if (!mine.Contains(card.Class) || Group.Contains(card.Unit)) continue;
            var ch = _choices[a.Pos[card.Unit]];
            if (ch.Fit == SlotFit.Invalid) continue;
            card.Box.BorderBrush = Line(ch.Fit);
            card.Box.BorderThickness = new Thickness(Mode == TimetableMode.Overview ? 2.5 : 3);
            card.Box.ToolTip = ch.Reason;
            var cell = (Cell)card.Box.Tag;
            var badge = new Border
            {
                Background = Line(ch.Fit), CornerRadius = new CornerRadius(9), Padding = new Thickness(6, 0, 6, 1), Cursor = Cursors.Hand,
                HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Bottom,
                Child = new TextBlock { Text = ch.Fit == SlotFit.Locked ? "🔒" : ch.Best ? "★ ⇄" : "⇄", FontSize = 12, FontWeight = FontWeights.Bold, Foreground = System.Windows.Media.Brushes.White },
            };
            badge.MouseLeftButtonDown += (_, e) => { e.Handled = true; _ = MoveTo(cell, 0); };
            card.Overlay = badge;
            card.Root.Children.Add(badge);
        }
    }

    private static Brush Tint(SlotFit f, byte alpha) => f switch
    {
        SlotFit.Good => ColorUtil.FromHex("#22C55E", alpha),
        SlotFit.Warning => ColorUtil.FromHex("#F59E0B", alpha),
        SlotFit.Conflict => ColorUtil.FromHex("#EF4444", alpha),
        _ => ColorUtil.FromHex("#94A3B8", alpha),
    };

    private static Brush Line(SlotFit f) => f switch
    {
        SlotFit.Good => GoodBrush, SlotFit.Warning => WarnBrush, SlotFit.Conflict => ErrorBrush, _ => ColorUtil.FromHex("#64748B"),
    };

    private void ClearChoices()
    {
        _choices = null;
        foreach (var s in _slots.Values)
        {
            ResetSlot(s);
            s.Child = null;
            if (s.Opacity == 1) s.ToolTip = null;
        }
        foreach (var c in _cards)
        {
            if (c.Overlay != null) c.Root.Children.Remove(c.Overlay);
            c.Overlay = null;
            c.Box.ToolTip = c.Tip;
        }
    }

    private static void ResetSlot(Border slot) => slot.SetResourceReference(Border.BackgroundProperty, "SubtleFillColorSecondaryBrush");

    // ------------------------------------------------------------------ перетаскивание и перенос

    public void StartDrag(DependencyObject source, int u)
    {
        if (A is not { } a || Editor!.IsPreview) return;
        if (a.IsLocked(u))
        {
            Message?.Invoke(L.T("Урок закріплено — спочатку відкріпіть його (права кнопка → «Відкріпити»)."));
            return;
        }
        if (!Group.Contains(u)) Select(u);
        // за какой урок пары взялись — тот и окажется под курсором
        _grab = Group.TakeWhile(x => x != u).Sum(x => a.Model.Units[x].Length);
        _dragging = true;
        try { DragDrop.DoDragDrop(source, new DataObject(DragFormat, u), DragDropEffects.Move); }
        finally { _dragging = false; _grab = 0; }
    }

    private bool Accepts(Cell cell) => A is { } a && Group.Count > 0 && (cell.Class < 0 || a.Model.Units[Group[0]].Classes.Contains(cell.Class));

    private void Cell_DragOver(object sender, DragEventArgs e)
    {
        e.Effects = e.Data.GetDataPresent(DragFormat) && sender is Border { Tag: Cell c } && Accepts(c) ? DragDropEffects.Move : DragDropEffects.None;
        e.Handled = true;
    }

    private void Cell_Drop(object sender, DragEventArgs e)
    {
        if (!e.Data.GetDataPresent(DragFormat) || sender is not Border { Tag: Cell cell } box || A is not { } a) return;
        e.Handled = true;
        // у пары, занимающей две клетки, важно, в какую половину бросили
        var len = _cards.FirstOrDefault(c => ReferenceEquals(c.Box, box)) is { } card ? a.Model.Units[card.Unit].Length : 1;
        var part = Math.Clamp((int)(e.GetPosition(box).Y / Math.Max(1, box.ActualHeight / len)), 0, len - 1);
        var grab = _grab;
        Dispatcher.BeginInvoke(() => MoveTo(cell with { Period = cell.Period + part }, grab));
    }

    /// <summary>Переносит выделенное в клетку; при накладке сначала переспрашивает.</summary>
    private async Task MoveTo(Cell cell, int grab)
    {
        if (A is not { } a || Group.Count == 0 || Editor is null || !Accepts(cell)) return;
        var m = a.Model;
        var period = Math.Max(0, cell.Period - grab);
        var choices = _choices ?? MovePlanner.Evaluate(a, Group);
        var ch = choices[cell.Day * m.Periods + period];
        if (ch.Fit == SlotFit.Invalid && grab > 0) ch = choices[cell.Day * m.Periods + (period = cell.Period)];
        if (ch.Fit is SlotFit.Invalid or SlotFit.Locked)
        {
            if (ch.Reason.Length > 0) Message?.Invoke(ch.Reason);
            return;
        }
        var group = Group.ToList();
        if (ch.Fit == SlotFit.Conflict &&
            !await Dialogs.Confirm(L.T("Вийде накладка"), ch.Reason + "\n\n" + L.T("Усе одно перемістити? Накладку можна буде виправити пізніше."), L.T("Перемістити"))) return;
        // снимаем выделение до правки: Move перерисует сетку
        Group = [];
        _swapMode = false;
        if (Editor.Move(group, cell.Day, period) is { } err) Message?.Invoke(err);
        SelectionChanged?.Invoke();
    }
}
