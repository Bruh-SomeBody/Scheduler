using ScheduleCreator.Core.Models;

namespace ScheduleCreator.Core.Export;

public sealed class CellPart
{
    public string Title { get; set; } = "";
    public string ShortTitle { get; set; } = "";
    public string? Group { get; set; }
    public string? Teacher { get; set; }
    public string? Room { get; set; }
    public string? ClassName { get; set; }
}

public sealed class SheetCell
{
    public List<CellPart> Parts { get; } = [];
    public string? Color { get; set; }
    public int RowSpan { get; set; } = 1;
    /// <summary>Ячейка поглощена объединением сверху.</summary>
    public bool Hidden { get; set; }
    /// <summary>Отличается от обычного расписания (лист на дату).</summary>
    public bool Changed { get; set; }
    public bool IsEmpty => Parts.Count == 0;
}

public sealed class TimetableSheet
{
    /// <summary>Класс, для которого лист (у листов учителей — null).</summary>
    public Guid? ClassId { get; set; }
    public string Badge { get; set; } = "";
    public string Title { get; set; } = "";
    public string Subtitle { get; set; } = "";
    public string Info { get; set; } = "";
    public string SheetName { get; set; } = "";
    public int Days { get; set; }
    public int Periods { get; set; }
    public required SheetCell[,] Cells { get; init; } // [day, period]
    public required List<BellPeriod> Bells { get; init; }
    public int LessonCount { get; set; }
    /// <summary>Строки дежурств под сеткой и над ней, по дням; null — такой строки нет.</summary>
    public string[]? Morning { get; set; }
    public string[]? Evening { get; set; }
    /// <summary>«Виконання ДЗ» в пустых клетках [день, урок].</summary>
    public string?[,]? Study { get; set; }
    public string MorningTime { get; set; } = "";
    public string EveningTime { get; set; } = "";

    public string? StudyAt(int d, int per) => Study is null || !Cells[d, per].IsEmpty || Cells[d, per].Hidden ? null : Study[d, per];
}

public sealed class OverviewDay
{
    public int Day { get; init; }
    /// <summary>Задана для листа на конкретную дату.</summary>
    public DateOnly? Date { get; init; }
    public string Title => Date is { } d
        ? L.F("{0}, {1:dd.MM.yyyy}", Day >= 0 ? Week.DayNames[Day] : L.T("Неділя"), d)
        : Week.DayNames[Day];
    public required List<SchoolClass> Classes { get; init; }
    public required SheetCell[,] Cells { get; init; } // [classIndex, period]
}

public sealed class ExportOptions
{
    public ExportOptions Copy() => (ExportOptions)MemberwiseClone();

    public bool ShowTeacher { get; set; } = true;
    public bool ShowRoom { get; set; } = true;
    public bool ShowTimes { get; set; } = true;
    public bool Colored { get; set; } = true;
    /// <summary>Утренние дежурства.</summary>
    public bool ShowDuties { get; set; } = true;
    /// <summary>«Виконання ДЗ» и проверка ДЗ.</summary>
    public bool ShowHomework { get; set; } = true;
    /// <summary>Когда сформирован лист.</summary>
    public bool ShowGenerated { get; set; }
    /// <summary>Сколько уроков в неделю у класса или учителя.</summary>
    public bool ShowHours { get; set; }
    public bool Landscape { get; set; } = true;
    public bool IncludeClasses { get; set; } = true;
    public bool IncludeTeachers { get; set; }
    public bool IncludeOverview { get; set; }
    public HashSet<Guid>? ClassFilter { get; set; }
    public HashSet<Guid>? TeacherFilter { get; set; }
    public string AccentColor { get; set; } = "#2563EB";
}

/// <summary>Готовит нейтральные «листы» расписания для всех форматов экспорта.</summary>
public static class TimetableBuilder
{
    public static int UsedPeriods(Project p)
    {
        var max = 0;
        foreach (var pl in p.Placements) max = Math.Max(max, pl.Period + pl.Length);
        return Math.Clamp(Math.Max(max, Math.Min(5, p.Settings.PeriodsPerDay)), 1, p.Settings.PeriodsPerDay);
    }

    /// <summary>Аудитория урока. Указывают её только в учебном плане.</summary>
    public static Guid? ResolveRoom(Project p, CurriculumItem it, int group) => group == 1 ? (Data.RoomPlan.Choice(p, it) is null ? it.RoomId : null) : IsSplit(p, it) ? it.Group2RoomId : null;

    /// <summary>Аудитория стоящего в расписании урока: указанная или подобранная программой.</summary>
    public static Guid? RoomAt(Project p, CurriculumItem it, int group, Placement pl) => ResolveRoom(p, it, group) ?? (group == 1 ? pl.RoomId : pl.Room2Id);

    /// <summary>Имя учителя для печати: у предметов «по дням» — «відповідальна особа».</summary>
    public static string? TeacherName(Project p, CurriculumItem it, int day, int group = 1)
    {
        var name = p.TeacherFor(it, day, group)?.Display;
        return name != null && p.IsByDay(it) ? L.F("відп. {0}", StripRole(name)) : name;
    }

    /// <summary>«Відповідальна: Ю. Яковенко» → «Ю. Яковенко»: роль уже указана отдельно.</summary>
    private static string StripRole(string name) =>
        System.Text.RegularExpressions.Regex.Replace(name, @"^\s*(відповідальн\w*|відп\.?)\s*[:\-–—]?\s*", "", System.Text.RegularExpressions.RegexOptions.IgnoreCase) is { Length: > 0 } x ? x : name;

    /// <summary>То же для узких клеток на экране: без слова «Відповідальна», которое съедало бы место имени.</summary>
    public static string? TeacherNameShort(Project p, CurriculumItem it, int day, int group = 1) =>
        p.IsByDay(it) ? TeacherName(p, it, day, group) : p.TeacherFor(it, day, group)?.Display is { } n ? StripRole(n) : null;

    public static string? ShortName(Teacher? t) => t is null ? null : StripRole(t.Display);

    /// <summary>Делится ли урок на группы (предметы «по дням» не делятся).</summary>
    public static bool IsSplit(Project p, CurriculumItem it) => it.IsSplit && !p.IsByDay(it);

    private static string RoomName(Project p, Guid? id) => p.FindRoom(id)?.Name is { } n ? n : "";

    private static string BellsText(BellPeriod? b) => b is null || string.IsNullOrWhiteSpace(b.Start) ? "" : $"{b.Start}–{b.End}";

    public static TimetableSheet ForClass(Project p, SchoolClass c)
    {
        var sheet = NewSheet(p);
        sheet.ClassId = c.Id;
        sheet.Badge = c.Name;
        sheet.Title = L.T("Расписание уроков");
        sheet.SheetName = c.Name;
        sheet.Subtitle = $"{p.Settings.SchoolName} · {p.Settings.AcademicYear}";
        var ct = p.FindTeacher(c.ClassTeacherId);
        var info = new List<string>();
        if (ct != null) info.Add(L.F("Классный руководитель: {0}", ct.FullName));
        sheet.Info = string.Join("   ·   ", info);

        foreach (var pl in p.Placements)
        {
            var it = p.FindItem(pl.ItemId);
            if (it is null || it.ClassId != c.Id) continue;
            var subj = p.FindSubject(it.SubjectId);
            if (subj is null) continue;
            var parts = new List<CellPart>
            {
                new()
                {
                    Title = subj.Name, ShortTitle = subj.Display,
                    Group = IsSplit(p, it) ? GroupText(p, it, 1) : JointText(p, it),
                    Teacher = TeacherName(p, it, pl.Day),
                    Room = RoomName(p, RoomAt(p, it, 1, pl)),
                },
            };
            if (IsSplit(p, it))
            {
                var s2 = p.FindSubject(it.Group2SubjectId) ?? subj;
                parts.Add(new CellPart
                {
                    Title = s2.Name, ShortTitle = s2.Display, Group = GroupText(p, it, 2),
                    Teacher = p.FindTeacher(it.Group2TeacherId)?.Display,
                    Room = RoomName(p, RoomAt(p, it, 2, pl)),
                });
            }
            Put(sheet, pl, parts, subj.Color);
        }
        return sheet;
    }

    /// <summary>«разом з 9Б» у общего урока.</summary>
    public static string? JointText(Project p, CurriculumItem it)
    {
        if (it.JointId is null) return null;
        var others = p.JointItems(it).Where(x => x != it).Select(x => p.FindClass(x.ClassId)?.Name).ToList();
        return others.Count == 0 ? null : L.F("разом з {0}", string.Join(", ", others));
    }

    /// <summary>«1 гр.», а если группа собрана из нескольких классов — «1 гр. · 5 + 6».</summary>
    private static string GroupText(Project p, CurriculumItem it, int group) =>
        (group == 1 ? L.T("1 гр.") : L.T("2 гр.")) + (it.JointId is null ? "" : " · " + p.ClassNames(it));

    /// <summary>Дежурства на листе класса: что с домашними заданиями и кто с классом.</summary>
    private static TimetableSheet AddClassDuties(Project p, TimetableSheet s, SchoolClass c, ExportOptions o)
    {
        var study = new string?[s.Days, s.Periods];
        for (var d = 0; d < s.Days; d++)
            for (var per = 0; per < s.Periods; per++)
                if (StudyDuty(p, d, per, c.Id) is (true, var who)) study[d, per] = StudyText(who, o);
        s.Study = study;
        var evening = Enumerable.Range(0, s.Days).Select(d => EveningText(p, d, c.Id, o)).ToArray();
        if (evening.Any(x => x.Length > 0)) (s.Evening, s.EveningTime) = (evening, EveningTime(p));
        return s;
    }

    /// <summary>Дежурства самого учителя на его листе.</summary>
    public static TimetableSheet AddTeacherDuties(Project p, TimetableSheet s, Teacher t, ExportOptions o)
    {
        var mine = p.Duties.Where(x => x.TeacherId == t.Id && x.Day < s.Days && (x.Kind == DutyKind.Morning ? o.ShowDuties : o.ShowHomework)).ToList();
        string Names(DutyAssignment x) => string.Join(", ", x.ClassIds.Select(id => p.FindClass(id)?.Name).Where(n => n != null));
        var study = new string?[s.Days, s.Periods];
        foreach (var x in mine.Where(x => x.Kind == DutyKind.Study && x.Index < s.Periods)) study[x.Day, x.Index] = L.T("Виконання ДЗ") + ": " + Names(x);
        s.Study = study;
        if (mine.Any(x => x.Kind == DutyKind.Morning))
            (s.Morning, s.MorningTime) = (Enumerable.Range(0, s.Days).Select(d => mine.Any(x => x.Kind == DutyKind.Morning && x.Day == d) ? L.T("Чергування") : "").ToArray(), MorningTime(p));
        if (mine.Any(x => x.Kind == DutyKind.Evening))
            (s.Evening, s.EveningTime) = (Enumerable.Range(0, s.Days).Select(d => mine.FirstOrDefault(x => x.Kind == DutyKind.Evening && x.Day == d) is { } e ? L.T("Перевірка ДЗ") + ": " + Names(e) : "").ToArray(), EveningTime(p));
        return s;
    }

    public static string MorningTime(Project p) => $"{p.Settings.Duty.MorningStart}–{p.Settings.Duty.MorningEnd}";
    public static string EveningTime(Project p) => $"{p.Settings.Duty.EveningStart}–{p.Settings.Duty.EveningEnd}";

    public static string StudyText(string? teacher, ExportOptions o) =>
        o.ShowTeacher && !string.IsNullOrEmpty(teacher) ? L.F("Виконання ДЗ · {0}", teacher) : L.T("Виконання ДЗ");

    /// <summary>Проверка ДЗ у класса в этот день; пусто — её нет.</summary>
    public static string EveningText(Project p, int day, Guid classId, ExportOptions o) =>
        EveningDuty(p, day, classId) is not { } who ? "" : o.ShowTeacher ? L.F("Перевірка ДЗ · {0}", who) : L.T("Перевірка ДЗ");

    public static TimetableSheet ForTeacher(Project p, Teacher t, bool hours = false)
    {
        var sheet = NewSheet(p);
        sheet.Badge = "";
        sheet.Title = t.FullName;
        sheet.SheetName = t.Display;
        sheet.Subtitle = L.F("Расписание учителя · {0} · {1}", p.Settings.SchoolName, p.Settings.AcademicYear);
        // у кого все уроки в одном месте — аудитория в заголовке
        var rooms = Data.RoomPlan.Slots(p).Where(x => x.TeacherId == t.Id).Select(x => x.Room).Distinct().ToList();
        var room = rooms.Count == 1 ? p.FindRoom(rooms[0]) : null;
        sheet.Info = string.Join("   ·   ", new[] { hours ? L.F("Нагрузка: {0} ч. в неделю", TeacherPlaced(p, t.Id)) : null, room != null ? L.F("Аудиторія: {0}", room.Name) : null }.Where(x => x != null));

        foreach (var pl in p.Placements)
        {
            var it = p.FindItem(pl.ItemId);
            if (it is null || !p.IsMainOfJoint(it)) continue;
            var cls = p.FindClass(it.ClassId);
            if (cls is null) continue;
            var className = p.ClassNames(it);
            var parts = new List<CellPart>();
            string? color = null;
            var split = IsSplit(p, it);
            if (p.TeacherFor(it, pl.Day)?.Id == t.Id)
            {
                var s = p.FindSubject(it.SubjectId);
                if (s is null) continue;
                color = s.Color;
                parts.Add(new CellPart
                {
                    Title = s.Name, ShortTitle = s.Display, ClassName = className + (split ? L.T(" (1 гр.)") : ""),
                    Room = RoomName(p, RoomAt(p, it, 1, pl)),
                });
            }
            if (split && it.Group2TeacherId == t.Id)
            {
                var s = p.FindSubject(it.Group2SubjectId) ?? p.FindSubject(it.SubjectId);
                if (s is null) continue;
                color ??= s.Color;
                parts.Add(new CellPart
                {
                    Title = s.Name, ShortTitle = s.Display, ClassName = className + L.T(" (2 гр.)"),
                    Room = RoomName(p, RoomAt(p, it, 2, pl)),
                });
            }
            if (parts.Count > 0) Put(sheet, pl, parts, color);
        }
        return sheet;
    }

    public static List<OverviewDay> Overview(Project p)
    {
        var classes = p.SortedClasses().ToList();
        var idx = classes.Select((c, i) => (c.Id, i)).ToDictionary(x => x.Id, x => x.i);
        var periods = UsedPeriods(p);
        var days = new List<OverviewDay>();
        for (var d = 0; d < p.Settings.DaysPerWeek; d++)
        {
            var cells = new SheetCell[classes.Count, periods];
            for (var i = 0; i < classes.Count; i++)
                for (var k = 0; k < periods; k++) cells[i, k] = new SheetCell();
            days.Add(new OverviewDay { Day = d, Classes = classes, Cells = cells });
        }
        foreach (var pl in p.Placements)
        {
            var it = p.FindItem(pl.ItemId);
            if (it is null || !idx.TryGetValue(it.ClassId, out var ci) || pl.Day >= days.Count) continue;
            var s = p.FindSubject(it.SubjectId);
            if (s is null) continue;
            for (var k = 0; k < pl.Length; k++)
            {
                var per = pl.Period + k;
                if (per >= periods) continue;
                var cell = days[pl.Day].Cells[ci, per];
                cell.Color ??= s.Color;
                cell.Parts.Add(new CellPart
                {
                    Title = s.Name, ShortTitle = s.Display,
                    Group = IsSplit(p, it) ? GroupText(p, it, 1) : JointText(p, it),
                    Teacher = TeacherName(p, it, pl.Day),
                    Room = RoomName(p, RoomAt(p, it, 1, pl)),
                });
                if (IsSplit(p, it))
                {
                    var s2 = p.FindSubject(it.Group2SubjectId) ?? s;
                    cell.Parts.Add(new CellPart
                    {
                        Title = s2.Name, ShortTitle = s2.Display, Group = GroupText(p, it, 2),
                        Teacher = p.FindTeacher(it.Group2TeacherId)?.Display,
                        Room = RoomName(p, RoomAt(p, it, 2, pl)),
                    });
                }
            }
        }
        return days;
    }

    public static IEnumerable<TimetableSheet> Sheets(Project p, ExportOptions o)
    {
        if (o.IncludeClasses)
            foreach (var c in p.SortedClasses())
                if (o.ClassFilter is null || o.ClassFilter.Contains(c.Id))
                    yield return o.ShowHomework ? AddClassDuties(p, ForClass(p, c), c, o) : ForClass(p, c);
        if (o.IncludeTeachers)
            foreach (var t in p.SortedTeachers())
                if ((o.TeacherFilter is null || o.TeacherFilter.Contains(t.Id)) && TeacherPlaced(p, t.Id) > 0)
                    yield return AddTeacherDuties(p, ForTeacher(p, t, o.ShowHours), t, o);
    }

    /// <summary>Часов у учителя: по плану плюс уроки, где он ответственный дня.</summary>
    public static int TeacherPlaced(Project p, Guid id) => p.TeacherHours(id) +
        p.Placements.Where(pl => p.FindItem(pl.ItemId) is { } it && p.IsByDay(it) && p.TeacherFor(it, pl.Day)?.Id == id).Sum(pl => pl.Length);

    /// <summary>Подпись дежурных дня: «Черговий 08:30–09:00: Юлія».</summary>
    public static string MorningDuty(Project p, int day)
    {
        var names = p.Duties.Where(x => x.Kind == DutyKind.Morning && x.Day == day).OrderBy(x => x.Index)
            .Select(x => Person(p, x.TeacherId)).Where(x => x != null).ToList();
        return names.Count == 0 ? "" : L.F("Черговий {0}–{1}: {2}", p.Settings.Duty.MorningStart, p.Settings.Duty.MorningEnd, string.Join(", ", names));
    }

    /// <summary>Только имена утренних дежурных.</summary>
    public static string MorningNames(Project p, int day) => string.Join(", ", p.Duties.Where(x => x.Kind == DutyKind.Morning && x.Day == day).OrderBy(x => x.Index)
        .Select(x => Person(p, x.TeacherId)).Where(x => x != null));

    /// <summary>Кто у класса на проверке ДЗ в этот день.</summary>
    public static string? EveningDuty(Project p, int day, Guid classId) =>
        Person(p, p.Duties.FirstOrDefault(x => x.Kind == DutyKind.Evening && x.Day == day && x.ClassIds.Contains(classId))?.TeacherId);

    private static string? Person(Project p, Guid? id) => p.FindTeacher(id)?.Display is { } n ? StripRole(n) : null;

    /// <summary>Кто у класса на «Виконанні ДЗ» в пустом уроке; null — такого занятия нет.</summary>
    public static (bool any, string? teacher) StudyDuty(Project p, int day, int period, Guid classId)
    {
        var x = p.Duties.FirstOrDefault(d => d.Kind == DutyKind.Study && d.Day == day && d.Index == period && d.ClassIds.Contains(classId));
        return (x != null, Person(p, x?.TeacherId));
    }

    public static bool HasEvening(Project p) => p.Duties.Any(x => x.Kind == DutyKind.Evening && x.TeacherId != null);

    /// <summary>Расписание на дату в том же виде, что и сводная за день.</summary>
    public static OverviewDay ForDate(Project p, DateOnly date)
    {
        var lessons = Engine.DatePlanner.Build(p, date);
        var classes = p.SortedClasses().ToList();
        var periods = Math.Max(UsedPeriods(p), lessons.Select(x => x.Period + 1).DefaultIfEmpty(1).Max());
        var cells = new SheetCell[classes.Count, periods];
        for (var i = 0; i < classes.Count; i++)
            for (var k = 0; k < periods; k++) cells[i, k] = new SheetCell();
        foreach (var x in lessons)
        {
            var ci = classes.FindIndex(c => c.Id == x.ClassId);
            if (ci < 0 || x.Period >= periods || !x.Active) continue;
            var cell = cells[ci, x.Period];
            var changed = x.State != Engine.DayLessonState.Normal;
            cell.Changed |= changed;
            cell.Color ??= x.Subject?.Color ?? "#E6E9EC";
            cell.Parts.Add(new CellPart
            {
                Title = x.Title, ShortTitle = x.Subject is { } s && x.Change?.Kind != DateChangeKind.Activity && x.Title == s.Name ? s.Display : x.Title,
                Teacher = string.Join(", ", x.TeacherIds.Select(t => p.FindTeacher(t)?.Display).Where(t => t != null)),
                Room = string.Join(", ", x.RoomIds.Select(t => p.FindRoom(t)?.Name).Where(t => t != null)),
            });
        }
        // отменённый урок, на месте которого ничего не поставили
        foreach (var x in lessons.Where(x => !x.Active))
        {
            var ci = classes.FindIndex(c => c.Id == x.ClassId);
            if (ci >= 0 && x.Period < periods && cells[ci, x.Period].IsEmpty) cells[ci, x.Period].Changed = true;
        }
        return new OverviewDay { Day = Engine.DatePlanner.DayIndex(date), Classes = classes, Cells = cells, Date = date };
    }

    public static string BellText(TimetableSheet s, int period) =>
        period < s.Bells.Count ? BellsText(s.Bells[period]) : "";

    private static TimetableSheet NewSheet(Project p)
    {
        var days = p.Settings.DaysPerWeek;
        var periods = UsedPeriods(p);
        var cells = new SheetCell[days, periods];
        for (var d = 0; d < days; d++)
            for (var k = 0; k < periods; k++) cells[d, k] = new SheetCell();
        return new TimetableSheet
        {
            Days = days, Periods = periods, Cells = cells,
            Bells = p.Settings.Bells.ToList(),
        };
    }

    private static void Put(TimetableSheet sheet, Placement pl, List<CellPart> parts, string? color)
    {
        if (pl.Day >= sheet.Days || pl.Period >= sheet.Periods) return;
        sheet.LessonCount += pl.Length;
        var first = sheet.Cells[pl.Day, pl.Period];
        var canMerge = pl.Length > 1 && first.IsEmpty && !first.Hidden;
        for (var k = 1; k < pl.Length && canMerge; k++)
        {
            var per = pl.Period + k;
            if (per >= sheet.Periods || !sheet.Cells[pl.Day, per].IsEmpty || sheet.Cells[pl.Day, per].Hidden) canMerge = false;
        }
        if (canMerge)
        {
            first.Parts.AddRange(parts);
            first.Color = color;
            first.RowSpan = Math.Min(pl.Length, sheet.Periods - pl.Period);
            for (var k = 1; k < first.RowSpan; k++) sheet.Cells[pl.Day, pl.Period + k].Hidden = true;
            return;
        }
        for (var k = 0; k < pl.Length; k++)
        {
            var per = pl.Period + k;
            if (per >= sheet.Periods) break;
            var cell = sheet.Cells[pl.Day, per];
            if (cell.Hidden)
            {
                // ячейка поглощена объединением — разъединяем, чтобы показать накладку
                for (var up = per - 1; up >= 0; up--)
                    if (sheet.Cells[pl.Day, up].RowSpan > 1)
                    {
                        var top = sheet.Cells[pl.Day, up];
                        for (var j = 1; j < top.RowSpan; j++)
                        {
                            var h = sheet.Cells[pl.Day, up + j];
                            h.Hidden = false;
                            h.Parts.AddRange(top.Parts);
                            h.Color ??= top.Color;
                        }
                        top.RowSpan = 1;
                        break;
                    }
            }
            cell.Parts.AddRange(parts);
            cell.Color ??= color;
        }
    }
}
