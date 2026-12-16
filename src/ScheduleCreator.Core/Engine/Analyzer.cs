using System.Numerics;
using ScheduleCreator.Core.Models;

namespace ScheduleCreator.Core.Engine;

public enum IssueSeverity { Error, Warning, Info }

public enum IssueKind { Other, Clash, TeacherTime, Room, TooMany, Gap, SameDay, Kin, LateHard, TeacherGaps, ShortDay, Duty }

public sealed class Issue
{
    public IssueSeverity Severity { get; init; }
    public IssueKind Kind { get; init; }
    public required string Text { get; init; }
    /// <summary>Что с этим делать — простыми словами.</summary>
    public string Hint { get; init; } = "";
    /// <summary>Подсказка для списка: у соседних одинаковых замечаний пишется один раз.</summary>
    public string ShownHint { get; set; } = "";
    /// <summary>Строка-заголовок, за которой свёрнуто столько однотипных замечаний.</summary>
    public int GroupCount { get; init; }
    public Guid? ClassId { get; init; }
    public Guid? TeacherId { get; init; }
    public List<int> Units { get; init; } = [];

    public string Icon => Severity switch
    {
        IssueSeverity.Error => "⛔",
        IssueSeverity.Warning => "⚠",
        _ => "ℹ",
    };
}

/// <summary>Оценка расписания словами.</summary>
public enum Quality { Broken, CanImprove, Good, Excellent }

/// <summary>Результат анализа расписания: ошибки, предупреждения, подсказки для редактора.</summary>
public sealed class ScheduleAnalysis
{
    public required CompiledModel Model { get; init; }
    public required SolverState State { get; init; }
    public List<Issue> Issues { get; } = [];
    public Dictionary<int, List<string>> UnitMessages { get; } = [];
    public HashSet<int> ErrorUnits { get; } = [];
    public HashSet<int> WarningUnits { get; } = [];
    public HashSet<int> LockedUnits { get; } = [];
    /// <summary>Уроков, стоящих в сетке.</summary>
    public int PlacedCount { get; set; }
    public int ErrorCount => Issues.Count(i => i.Severity == IssueSeverity.Error);
    public int WarningCount => Issues.Count(i => i.Severity == IssueSeverity.Warning);
    public int TeacherGaps { get; set; }
    /// <summary>Сколько раз учитель приезжает ради одного урока.</summary>
    public int ShortDays { get; set; }
    public int UnplacedCount { get; set; }
    public long Score => State.Total;

    public int[] Pos => State.Pos;
    public bool IsLocked(int u) => LockedUnits.Contains(u);

    private int[] _dayCount = [], _dayGaps = [];

    /// <summary>Уроков и окон у класса в день — до пробных ходов.</summary>
    internal int DayCount(int c, int d) => _dayCount[c * Model.Days + d];
    internal int ClassGaps(int c, int d) => _dayGaps[c * Model.Days + d];

    internal void CountDays()
    {
        var m = Model;
        _dayCount = new int[m.Classes.Count * m.Days];
        _dayGaps = new int[m.Classes.Count * m.Days];
        for (var c = 0; c < m.Classes.Count; c++)
            for (var d = 0; d < m.Days; d++)
            {
                int n = 0, first = -1, last = -1;
                for (var p = 0; p < m.Periods; p++) if (State.ClassCell(c, d * m.Periods + p).Count > 0) { n++; last = p; if (first < 0) first = p; }
                _dayCount[c * m.Days + d] = n;
                // окна — только посреди дня; поздний старт окном не считается
                _dayGaps[c * m.Days + d] = n == 0 ? 0 : Math.Max(0, last - first + 1 - n);
            }
    }

    public Quality Quality
    {
        get
        {
            if (ErrorCount > 0 || UnplacedCount > 0 || PlacedCount == 0) return Quality.Broken;
            // неудобств на 100 уроков
            var late = Issues.Count(i => i.Kind == IssueKind.LateHard);
            var rate = (WarningCount * 3 + TeacherGaps + late + ShortDays) * 100.0 / Math.Max(40, PlacedCount);
            return rate <= 10 ? Quality.Excellent : rate <= 22 ? Quality.Good : Quality.CanImprove;
        }
    }

    internal void Mark(int u, IssueSeverity sev, string msg)
    {
        if (!UnitMessages.TryGetValue(u, out var list)) UnitMessages[u] = list = [];
        if (!list.Contains(msg)) list.Add(msg);
        if (sev == IssueSeverity.Error) ErrorUnits.Add(u);
        else if (sev == IssueSeverity.Warning) WarningUnits.Add(u);
    }

    /// <summary>Соседний урок той же строки плана, стоящий сразу до или после (автоматическая пара); -1 — нет.</summary>
    public int PairMate(int u)
    {
        var m = Model;
        var ui = m.Units[u];
        var pos = Pos[u];
        if (pos < 0 || ui.Length > 1 || IsLocked(u)) return -1;
        foreach (var s in new[] { pos + 1, pos - 1 })
        {
            if (s < 0 || s >= m.Slots || s / m.Periods != pos / m.Periods) continue;
            var cell = State.ClassCell(ui.Class, s);
            if (cell.Count == 1 && m.Units[cell[0]].Item == ui.Item && m.Units[cell[0]].Length == 1 && !IsLocked(cell[0])) return cell[0];
        }
        return -1;
    }
}

public static class Analyzer
{
    public static ScheduleAnalysis Analyze(Project p)
    {
        var m = CompiledModel.Build(p, p.Placements);
        var st = new SolverState(m);
        foreach (var ui in m.Units)
            if (ui.InitialSlot >= 0) st.Place(ui.Index, ui.InitialSlot);
        st.RecomputeAll();

        var a = new ScheduleAnalysis { Model = m, State = st };
        foreach (var ui in m.Units) if (ui.Locked) a.LockedUnits.Add(ui.Index);
        a.CountDays();
        a.UnplacedCount = m.Units.Where(u => st.Pos[u.Index] < 0).Sum(u => u.Length);
        a.PlacedCount = m.Units.Where(u => st.Pos[u.Index] >= 0).Sum(u => u.Length);
        if (a.PlacedCount == 0) return a; // пока расписания нет, замечаний тоже нет

        for (var c = 0; c < m.Classes.Count; c++) CheckClass(a, c);
        for (var t = 0; t < m.Teachers.Count; t++) CheckTeacher(a, t);
        CheckRooms(a);
        a.Issues.AddRange(DutyPlanner.Check(p, a));

        var ordered = a.Issues.OrderBy(x => x.Severity).ThenBy(x => x.Kind).ToList();
        a.Issues.Clear();
        a.Issues.AddRange(ordered);
        return a;
    }

    private static void CheckRooms(ScheduleAnalysis a)
    {
        var m = a.Model;
        var st = a.State;
        Dictionary<Guid, string>? full = null;
        for (var r = 0; r < m.Rooms.Count; r++)
            for (var s = 0; s < m.Slots; s++)
            {
                if (st.RoomCount(r, s) <= m.RoomCap[r]) continue;
                var units = m.Units.Where(u => u.Rooms.Contains(r) && Covers(st, u, s)).Select(u => u.Index).ToList();
                a.Issues.Add(new Issue
                {
                    Severity = IssueSeverity.Error, Kind = IssueKind.Room, Units = units,
                    Text = L.F("Аудиторія {0} ({1}) зайнята одночасно: {2}", m.Rooms[r].Name, Week.SlotText(s / m.Periods, s % m.Periods),
                        string.Join(", ", units.Select(u => m.UnitLabel(m.Units[u])))),
                    Hint = (full ??= RoomFinder.Overfull(m.Project).ToDictionary(x => x.Load.Room.Id, x => x.Text)).TryGetValue(m.Rooms[r].Id, out var why)
                        ? L.F("Перестановкою не виправити. {0}", why) : L.T("Перенесіть один з уроків або змініть йому аудиторію."),
                });
                foreach (var u in units) a.Mark(u, IssueSeverity.Error, L.F("Аудиторія {0} зайнята іншим уроком", m.Rooms[r].Name));
            }
    }

    private static void CheckClass(ScheduleAnalysis a, int c)
    {
        var m = a.Model;
        var st = a.State;
        int P = m.Periods, D = m.Days;
        var cls = m.Classes[c];
        for (var d = 0; d < D; d++)
        {
            int n = 0, last = -1;
            var bySubject = new Dictionary<int, List<int>>();
            var masks = new Dictionary<int, int>();
            for (var per = 0; per < P; per++)
            {
                var slot = d * P + per;
                var cell = st.ClassCell(c, slot);
                if (cell.Count == 0) continue;
                n++;
                last = per;
                if (cell.Count > 1)
                {
                    a.Issues.Add(new Issue
                    {
                        Severity = IssueSeverity.Error, Kind = IssueKind.Clash, ClassId = cls.Id, Units = cell.ToList(),
                        Text = L.F("{0}: накладка уроков ({1}): ", cls.Name, Week.SlotText(d, per)) + string.Join(L.T(" и "), cell.Select(u => m.UnitTitle(m.Units[u]))),
                        Hint = L.T("Перенесіть один з уроків на вільне місце."),
                    });
                    foreach (var u in cell) a.Mark(u, IssueSeverity.Error, L.T("Накладка с другим уроком класса"));
                }
                foreach (var u in cell)
                {
                    var ui = m.Units[u].For(c);
                    var same = m.Same[c][ui.Subject]; // обмен групп — одно занятие
                    masks[same] = masks.GetValueOrDefault(same) | 1 << per;
                    if (st.Pos[u] != slot) continue;
                    if (!bySubject.TryGetValue(same, out var list)) bySubject[same] = list = [];
                    list.Add(u);
                    if (ui.DayTeachers != null && ui.DayTeachers[d] < 0)
                    {
                        a.Issues.Add(new Issue
                        {
                            Severity = IssueSeverity.Error, Kind = IssueKind.TeacherTime, ClassId = cls.Id, Units = [u],
                            Text = L.F("{0}: «{1}» — {2} немає відповідального", cls.Name, m.Subjects[ui.Subject].Name, Week.DayIn(d)),
                            Hint = L.T("Вкажіть відповідального на вкладці «Предмети» або перенесіть урок на інший день."),
                        });
                        a.Mark(u, IssueSeverity.Error, L.T("У цей день немає відповідального"));
                    }
                    var lastSlot = per + ui.Length - 1;
                    // замечание имеет смысл, только если раньше в этот день есть урок полегче
                    if (ui.Difficulty >= m.HardThreshold && lastSlot >= 5 && m.W.Position > 0 && Enumerable.Range(0, 5).Any(q =>
                            st.ClassCell(c, d * P + q) is { Count: > 0 } early && early.All(x => m.Units[x].Difficulty < m.HardThreshold)))
                        a.Issues.Add(new Issue
                        {
                            Severity = IssueSeverity.Info, Kind = IssueKind.LateHard, ClassId = cls.Id, Units = [u],
                            Text = L.F("{0}: складний предмет «{1}» наприкінці дня ({2})", cls.Name, m.Subjects[ui.Subject].Name, Week.SlotText(d, lastSlot)),
                            Hint = L.T("Можна поміняти місцями з легшим уроком того ж дня."),
                        });
                }
            }
            foreach (var (s, mask) in masks)
            {
                var count = BitOperations.PopCount((uint)mask);
                if (count < 2) continue;
                var units = bySubject.GetValueOrDefault(s) ?? [];
                var name = m.Swaps[c][s] ? string.Join(" / ", units.Select(u => m.Subjects[m.Units[u].For(c).Subject].Display).Distinct()) : m.Subjects[s].Name;
                // когда часов больше, чем дней, в которые учитель бывает в школе, повтор неизбежен
                var unavoidable = m.SameHours[c][s] > m.ClassUnits[c].Where(u => m.Same[c][m.Units[u].For(c).Subject] == s).SelectMany(u => m.Units[u].Domain).Select(x => x / P).Distinct().Count();
                string? text = null;
                if (count > m.SameMax[c][s]) text = L.F("{0}: «{1}» {2} — {3} уроки за день", cls.Name, name, Week.DayIn(d), count);
                else if (count == 2 && (mask & (mask >> 1)) == 0) text = L.F("{0}: «{1}» {2} двічі, але не підряд", cls.Name, name, Week.DayIn(d));
                else if (m.SamePairs[c][s] == PairRule.Never && units.Count > 1 && m.W.SameSubject > 0 && !unavoidable)
                    text = L.F("{0}: «{1}» дважды {2}", cls.Name, name, Week.DayIn(d));
                if (text is null) continue;
                a.Issues.Add(new Issue
                {
                    Severity = IssueSeverity.Warning, Kind = IssueKind.SameDay, ClassId = cls.Id, Units = units, Text = text,
                    Hint = L.T("Перенесіть один урок на інший день або поставте уроки поруч."),
                });
                foreach (var u in units) a.Mark(u, IssueSeverity.Warning, L.T("Предмет повторюється в цей день"));
            }
            CheckKin(a, c, d);
            if (n == 0) continue;
            var lastUnits = st.ClassCell(c, d * P + last).ToList();
            var firstPer = Enumerable.Range(0, P).First(per => st.ClassCell(c, d * P + per).Count > 0);
            if (firstPer > m.ClassStart[c])
                a.Issues.Add(new Issue
                {
                    Severity = firstPer - m.ClassStart[c] >= 2 ? IssueSeverity.Warning : IssueSeverity.Info,
                    Kind = IssueKind.Gap, ClassId = cls.Id, Units = st.ClassCell(c, d * P + firstPer).ToList(),
                    Text = L.F("{0}: {1} уроки з {2}-го", cls.Name, Week.DayIn(d), firstPer + 1),
                    Hint = L.T("Це не вікно: діти просто приходять пізніше."),
                });
            for (var per = firstPer; per < last; per++)
                if (st.ClassCell(c, d * P + per).Count == 0)
                    a.Issues.Add(new Issue
                    {
                        Severity = IssueSeverity.Warning, Kind = IssueKind.Gap, ClassId = cls.Id, Units = lastUnits,
                        Text = L.F("{0}: окно в расписании ({1})", cls.Name, Week.SlotText(d, per)),
                        Hint = L.T("Перетягніть сюди останній урок цього дня."),
                    });
            if (n > m.ClassMax[c])
                a.Issues.Add(new Issue
                {
                    Severity = IssueSeverity.Error, Kind = IssueKind.TooMany, ClassId = cls.Id, Units = lastUnits,
                    Text = L.F("{0}: {1} — {2} уроків, а можна не більше {3}", cls.Name, Week.DayShort[d], n, m.ClassMax[c]),
                    Hint = L.T("Перенесіть зайвий урок на інший день."),
                });
            else if (last >= m.ClassStart[c] + m.ClassMax[c])
                a.Issues.Add(new Issue
                {
                    Severity = IssueSeverity.Warning, Kind = IssueKind.TooMany, ClassId = cls.Id, Units = lastUnits,
                    Text = L.F("{0}: {1}-й урок {2}, а в класу їх не більше {3}", cls.Name, last + 1, Week.DayIn(d), m.ClassMax[c]),
                    Hint = L.T("Перенесіть урок ближче до початку дня."),
                });
        }
    }

    /// <summary>Родственных предметов за день не больше, чем указано в их группе.</summary>
    private static void CheckKin(ScheduleAnalysis a, int c, int d)
    {
        var m = a.Model;
        for (var g = 0; g < m.Kins.Count; g++)
        {
            if (m.KinHours[c][g] <= m.KinMax[g]) continue;
            var units = a.State.KinUnits(c, d, g);
            if (units.Count <= m.KinMax[g]) continue;
            var list = units.Distinct().ToList();
            var names = list.Select(u => m.Units[u].For(c)).Select(x => m.Subjects[x.Kin == g ? x.Subject : x.Subject2]).Distinct().ToList();
            if (names.Count < 2 && units.Count > 2) continue; // об этом уже сказано как о повторе предмета
            a.Issues.Add(new Issue
            {
                Severity = IssueSeverity.Warning, Kind = IssueKind.Kin, ClassId = m.Classes[c].Id, Units = list,
                Text = L.F("{0}: {1} — {2} уроки з групи «{3}» за день ({4})", m.Classes[c].Name, Week.DayShort[d], units.Count, m.Kins[g].Name, string.Join(", ", names.Select(x => x.Display))),
                Hint = L.F("Для цієї групи вказано не більше {0} на день. Перенесіть один урок або натисніть «Покращити».", m.KinMax[g]),
            });
            foreach (var u in list) a.Mark(u, IssueSeverity.Warning, L.F("Забагато уроків групи «{0}» за день", m.Kins[g].Name));
        }
    }

    private static void CheckTeacher(ScheduleAnalysis a, int t)
    {
        var m = a.Model;
        var st = a.State;
        int P = m.Periods, D = m.Days;
        var tch = m.Teachers[t];
        var gapsTotal = 0;
        var workDays = 0;
        var lone = new List<(int slot, int day)>();
        List<int> UnitsAt(int d, int slot) => m.Units.Where(u => Covers(st, u, slot) && m.Teaches(u, t, d)).Select(u => u.Index).ToList();
        for (var d = 0; d < D; d++)
        {
            int n = 0, first = -1, last = -1;
            for (var per = 0; per < P; per++)
            {
                var slot = d * P + per;
                var k = st.TeacherCount(t, slot);
                if (k == 0) continue;
                n++;
                if (first < 0) first = per;
                last = per;
                var av = m.TeacherAvail[t][slot];
                if (k == 1 && av == 0) continue;
                var units = UnitsAt(d, slot);
                var when = Week.SlotText(d, per);
                if (k > 1)
                {
                    a.Issues.Add(new Issue
                    {
                        Severity = IssueSeverity.Error, Kind = IssueKind.Clash, TeacherId = tch.Id, Units = units,
                        Text = L.F("{0}: два урока одновременно ({1}): ", tch.Display, when) +
                               string.Join(", ", units.Select(u => m.UnitLabel(m.Units[u]))),
                        Hint = L.T("Перенесіть один з уроків або призначте іншого вчителя."),
                    });
                    foreach (var u in units) a.Mark(u, IssueSeverity.Error, L.F("У учителя {0} в это время другой урок", tch.Display));
                }
                if (av == (int)SlotState.Unavailable)
                {
                    a.Issues.Add(new Issue
                    {
                        Severity = IssueSeverity.Error, Kind = IssueKind.TeacherTime, TeacherId = tch.Id, Units = units,
                        Text = L.F("{0}: урок в недоступное время ({1})", tch.Display, when),
                        Hint = L.T("Перенесіть урок або змініть доступність учителя."),
                    });
                    foreach (var u in units) a.Mark(u, IssueSeverity.Error, L.F("{0} не может работать в это время", tch.Display));
                }
                else if (av == (int)SlotState.Undesired)
                {
                    a.Issues.Add(new Issue
                    {
                        Severity = IssueSeverity.Warning, Kind = IssueKind.TeacherTime, TeacherId = tch.Id, Units = units,
                        Text = L.F("{0}: урок в нежелательное время ({1})", tch.Display, when),
                        Hint = L.T("Це лише побажання — можна залишити."),
                    });
                    foreach (var u in units) a.Mark(u, IssueSeverity.Warning, L.F("Нежелательное время для {0}", tch.Display));
                }
            }
            if (n == 0) continue;
            gapsTotal += last - first + 1 - n;
            workDays++;
            if (n == 1) lone.Add((d * P + first, d));
            if (n > m.TeacherMax[t])
                a.Issues.Add(new Issue
                {
                    Severity = IssueSeverity.Error, Kind = IssueKind.TooMany, TeacherId = tch.Id, Units = UnitsAt(d, d * P + last),
                    Text = L.F("{0}: {1} — {2} уроків, а можна не більше {3}", tch.Display, Week.DayShort[d], n, m.TeacherMax[t]),
                    Hint = L.T("Перенесіть урок на інший день або збільште ліміт учителя."),
                });
        }
        a.TeacherGaps += gapsTotal;
        // единственный урок в неделю не с чем объединить
        if (workDays > 1 && m.W.ShortDay > 0)
            foreach (var (slot, d) in lone)
            {
                a.ShortDays++;
                a.Issues.Add(new Issue
                {
                    Severity = IssueSeverity.Info, Kind = IssueKind.ShortDay, TeacherId = tch.Id, Units = UnitsAt(d, slot),
                    Text = L.F("{0}: {1} лише один урок ({2})", tch.Display, Week.DayIn(d), L.F("{0}-й", slot % P + 1)),
                    Hint = L.T("Доводиться приїжджати заради одного уроку. Перенесіть його на день, коли є інші уроки, або натисніть «Покращити»."),
                });
            }
        if (gapsTotal >= 3)
            a.Issues.Add(new Issue
            {
                Severity = IssueSeverity.Info, Kind = IssueKind.TeacherGaps, TeacherId = tch.Id,
                Text = L.F("{0}: {1} «окон» за неделю", tch.Display, gapsTotal),
                Hint = L.T("Натисніть «Покращити» — програма спробує зменшити вікна."),
            });
    }

    internal static bool Covers(SolverState st, UnitInfo u, int slot)
    {
        var p = st.Pos[u.Index];
        return p >= 0 && slot >= p && slot < p + u.Length;
    }
}

/// <summary>Проверка исходных данных перед генерацией.</summary>
public static class Validator
{
    public static List<Issue> Check(Project p)
    {
        var list = new List<Issue>();
        var s = p.Settings;
        var days = s.DaysPerWeek;
        var periods = s.PeriodsPerDay;
        void Add(IssueSeverity sev, string text, Guid? cls = null, Guid? tch = null) =>
            list.Add(new Issue { Severity = sev, Text = text, ClassId = cls, TeacherId = tch });

        if (p.Classes.Count == 0) Add(IssueSeverity.Error, L.T("Не создано ни одного класса."));
        if (p.Subjects.Count == 0) Add(IssueSeverity.Error, L.T("Не создано ни одного предмета."));

        foreach (var c in p.SortedClasses())
        {
            var hours = p.ClassHours(c.Id);
            if (hours == 0) { Add(IssueSeverity.Warning, L.F("{0}: учебный план пуст.", c.Name), c.Id); continue; }
            var maxDay = Math.Min(c.MaxLessonsPerDay <= 0 ? periods : c.MaxLessonsPerDay, periods - (c.StartPeriod - 1));
            var cap = maxDay * days;
            if (hours > cap)
                Add(IssueSeverity.Error, L.F("{0}: {1} ч. в неделю не помещаются в {2} дн. × {3} уроков = {4}.", c.Name, hours, days, maxDay, cap), c.Id);
            var limit = s.WeeklyLimit(c.Grade);
            var load = p.ClassLoad(c.Id);
            if (load > limit) Add(IssueSeverity.Warning, L.F("{0}: {1} год на тиждень — на {2} більше норми ({3}).", c.Name, load, load - limit, limit), c.Id);
        }

        foreach (var g in p.Curriculum.Where(x => x.SyncId != null).GroupBy(x => x.SyncId))
            if (g.Select(x => x.HoursPerWeek).Distinct().Count() > 1 || g.Any(x => x.JointId != null))
                Add(IssueSeverity.Warning, L.F("Уроки «в один час» ({0}) мають різну кількість годин — програма ставить їх окремо. Зробіть години однаковими.",
                    string.Join(", ", g.Select(x => p.FindClass(x.ClassId)?.Name + " " + p.FindSubject(x.SubjectId)?.Display))));

        foreach (var it in p.Curriculum)
        {
            var c = p.FindClass(it.ClassId);
            if (c is null) continue;
            var subj = p.FindSubject(it.SubjectId);
            if (subj is null) { Add(IssueSeverity.Warning, L.F("{0}: не вибрано предмет — цей рядок не потрапить у розклад.", c.Name), c.Id); continue; }
            var name = $"{c.Name}, {subj.Name}";
            if (subj.ByDay)
            {
                var ready = Enumerable.Range(0, days).Count(d => p.FindTeacher(subj.DayTeacherIds[d]) != null);
                if (ready == 0) Add(IssueSeverity.Error, L.F("{0}: не вказано жодного відповідального за днями тижня.", name), c.Id);
                else if (!subj.AllowTwicePerDay && it.HoursPerWeek > ready)
                    Add(IssueSeverity.Warning, L.F("{0}: {1} год, а відповідальні є лише {2} дн. на тиждень.", name, it.HoursPerWeek, ready), c.Id);
                continue;
            }
            if (it.TeacherId is null) Add(IssueSeverity.Warning, L.F("{0}: не назначен учитель.", name), c.Id);
            if (it.IsSplit && it.Group2TeacherId is null) Add(IssueSeverity.Warning, L.F("{0}: деление на группы, но не назначен учитель 2-й группы.", name), c.Id);
            if (it.IsSplit && it.Group2TeacherId is not null && it.Group2TeacherId == it.TeacherId)
                Add(IssueSeverity.Error, L.F("{0}: один и тот же учитель у обеих групп.", name), c.Id);
            if (it.DoubleLessons * 2 > it.HoursPerWeek) Add(IssueSeverity.Warning, L.F("{0}: сдвоенных уроков больше, чем позволяет число часов.", name), c.Id);
        }

        foreach (var s2 in Data.KinFinder.Suggest(p))
            Add(IssueSeverity.Info, L.F("Схожі предмети: {0}. Щоб вони не збиралися по три за день, об'єднайте їх у групу на вкладці «Предмети».", string.Join(", ", s2.Subjects.Select(x => x.Name))));

        foreach (var t in p.Teachers)
        {
            var hours = p.TeacherHours(t.Id);
            if (hours == 0) continue;
            var free = FreeSlots(t, days, periods, t.MaxLessonsPerDay);
            if (hours > free)
                Add(IssueSeverity.Error, t.MaxLessonsPerDay > 0 && hours <= FreeSlots(t, days, periods, 0)
                    ? L.F("{0}: {1} год, а за ліміту {2} на день вміститься лише {3}.", t.Display, hours, t.MaxLessonsPerDay, free)
                    : L.F("{0}: нагрузка {1} ч., а доступно только {2} уроков в неделю.", t.Display, hours, free), tch: t.Id);
            else if (hours > free * 0.9)
                Add(IssueSeverity.Warning, L.F("{0}: нагрузка {1} ч. почти исчерпывает доступное время ({2}).", t.Display, hours, free), tch: t.Id);
        }

        foreach (var (_, text) in RoomFinder.Overfull(p)) Add(IssueSeverity.Error, text);

        list.Sort((x, y) => x.Severity.CompareTo(y.Severity));
        return list;
    }

    /// <summary>Сколько уроков в неделю может провести учитель с учётом доступности и лимита в день (0 — без лимита).</summary>
    public static int FreeSlots(Teacher t, int days, int periods, int maxPerDay)
    {
        t.NormalizeGrid();
        var free = 0;
        for (var d = 0; d < days; d++)
        {
            var dayFree = Enumerable.Range(0, periods).Count(per => t.Availability[d][per] != (int)SlotState.Unavailable);
            free += maxPerDay > 0 ? Math.Min(dayFree, maxPerDay) : dayFree;
        }
        return free;
    }
}
