using System.Numerics;
using ScheduleCreator.Core.Models;

namespace ScheduleCreator.Core.Engine;

public enum SlotFit
{
    /// <summary>Сюда поставить нельзя совсем (раньше начала занятий, за концом дня).</summary>
    Invalid,
    /// <summary>На этом месте закреплённый урок.</summary>
    Locked,
    /// <summary>Будет накладка.</summary>
    Conflict,
    /// <summary>Можно, но что-то станет хуже.</summary>
    Warning,
    Good,
}

/// <summary>Что будет, если поставить урок в клетку.</summary>
public sealed record SlotChoice(SlotFit Fit, bool IsSwap, string Reason, long Delta)
{
    /// <summary>Один из лучших вариантов для этого урока.</summary>
    public bool Best { get; init; }
}

/// <summary>Куда переедет каждый затронутый урок; -1 — снимается с сетки.</summary>
public sealed record MoveSet(int[] Units, int[] Targets, bool IsSwap);

/// <summary>Расчёт переносов и обменов: проверяются обе стороны обмена.</summary>
public static class MovePlanner
{
    /// <summary>Собирает ход: группа уроков (одиночный или пара подряд) переезжает на место slot.</summary>
    public static (MoveSet? set, SlotFit fit, string reason) Build(ScheduleAnalysis a, IReadOnlyList<int> group, int slot)
    {
        var m = a.Model;
        var st = a.State;
        var P = m.Periods;
        var first = m.Units[group[0]];
        var length = group.Sum(u => m.Units[u].Length);
        var per = slot % P;
        var late = first.Classes.MaxBy(c => m.ClassStart[c]);
        if (per < m.ClassStart[late])
            return (null, SlotFit.Invalid, L.F("Класс {0} начинает занятия с {1}-го урока", m.Classes[late].Name, m.ClassStart[late] + 1));
        if (per + length > P)
            return (null, SlotFit.Invalid, length > 1 ? L.T("Сдвоенный урок не помещается в конец дня") : L.T("Нет такого урока в сетке"));

        var cur = st.Pos[group[0]];
        if (cur == slot) return (null, SlotFit.Invalid, "");
        var source = new List<int>();
        if (cur >= 0) for (var k = 0; k < length; k++) source.Add(cur + k);
        var target = Enumerable.Range(slot, length).ToList();

        var occupants = new List<int>();
        foreach (var c in first.Classes)
        foreach (var s in target)
            foreach (var w in st.ClassCell(c, s))
                if (!group.Contains(w) && !occupants.Contains(w)) occupants.Add(w);
        if (occupants.Any(a.IsLocked)) return (null, SlotFit.Locked, L.T("На этом месте закреплённый урок"));

        var units = new List<int>();
        var targets = new List<int>();
        var offset = 0;
        foreach (var u in group)
        {
            units.Add(u);
            targets.Add(slot + offset);
            offset += m.Units[u].Length;
        }
        var swap = false;
        if (occupants.Count > 0 && cur < 0)
        {
            // ставим новый урок на занятое место — прежний уходит в неразмещённые
            foreach (var w in occupants) { units.Add(w); targets.Add(-1); }
        }
        else if (occupants.Count > 0)
        {
            // освобождаются места источника, которые не входят в цель; туда и едут вытесненные
            var freed = source.Except(target).Order().ToList();
            var needed = target.Except(source).Order().ToList();
            foreach (var w in occupants)
            {
                if (m.Units[w].Classes.Except(first.Classes).Any())
                    return (null, SlotFit.Conflict, L.F("Тут спільний урок {0}: обмін зачепить інший клас", m.ClassNames(m.Units[w])));
                var len = m.Units[w].Length;
                var i = needed.IndexOf(st.Pos[w]);
                if (i < 0 || i + len > freed.Count || freed[i + len - 1] - freed[i] != len - 1)
                    return (null, SlotFit.Conflict, L.T("Тут пара: вона не вміститься на звільнене місце"));
                units.Add(w);
                targets.Add(freed[i]);
            }
            swap = true;
        }
        return (new MoveSet(units.ToArray(), targets.ToArray(), swap), SlotFit.Good, "");
    }

    /// <summary>Оценка всех клеток для урока или пары: цвет, причина и лучшие варианты.</summary>
    public static SlotChoice[] Evaluate(ScheduleAnalysis a, IReadOnlyList<int> group)
    {
        var m = a.Model;
        var st = a.State;
        var result = new SlotChoice[m.Slots];
        var gapsBefore = Enumerable.Range(0, m.Teachers.Count).Select(t => Gaps(m, st, t)).ToArray();
        var loneBefore = Enumerable.Range(0, m.Teachers.Count).Select(t => LoneDays(m, st, t)).ToArray();
        for (var slot = 0; slot < m.Slots; slot++)
        {
            var (set, fit, reason) = Build(a, group, slot);
            if (set is null) { result[slot] = new SlotChoice(fit, false, reason, 0); continue; }
            var delta = st.TryMoveMany(set.Units, set.Targets, set.Units.Length);
            (fit, reason) = Explain(a, set, delta, gapsBefore, loneBefore);
            st.RejectMany();
            result[slot] = new SlotChoice(fit, set.IsSwap, reason, delta);
        }
        // звёздочка — до трёх лучших мест, где расписание станет лучше
        foreach (var slot in Enumerable.Range(0, m.Slots).Where(x => result[x].Fit == SlotFit.Good && result[x].Delta < -15)
                     .OrderBy(x => result[x].Delta).Take(3).ToList())
            result[slot] = result[slot] with { Best = true };
        return result;
    }

    /// <summary>Объясняет, что не так после пробного хода (ход уже применён к состоянию).</summary>
    private static (SlotFit, string) Explain(ScheduleAnalysis a, MoveSet set, long delta, int[] gapsBefore, int[] loneBefore)
    {
        var m = a.Model;
        var st = a.State;
        var P = m.Periods;
        string? warning = null;
        foreach (var u in set.Units)
        {
            var slot = st.Pos[u];
            if (slot < 0) continue;
            var ui = m.Units[u];
            var d = slot / P;
            var dt = ui.DayTeachers is null ? -1 : ui.DayTeachers[d];
            if (ui.DayTeachers != null && dt < 0)
                return (SlotFit.Conflict, L.F("Не можна: {0} немає відповідального за «{1}»", Week.DayIn(d), m.Subjects[ui.Subject].Display));
            var teachers = ui.DayTeachers is null ? ui.Teachers : [dt];
            for (var k = 0; k < ui.Length; k++)
            {
                var s = slot + k;
                var when = Week.SlotText(d, s % P);
                foreach (var t in teachers)
                {
                    var name = m.Teachers[t].Display;
                    if (m.TeacherAvail[t][s] == (int)SlotState.Unavailable)
                        return (SlotFit.Conflict, L.F("Не можна: {0} не може працювати ({1})", name, when));
                    if (st.TeacherCount(t, s) > 1)
                    {
                        var other = m.Units.FirstOrDefault(x => x.Index != u && Analyzer.Covers(st, x, s) && m.Teaches(x, t, d));
                        return (SlotFit.Conflict, other is null
                            ? L.F("Не можна: {0} вже має урок ({1})", name, when)
                            : L.F("Не можна: {0} веде урок у {1} ({2})", name, m.ClassNames(other), when));
                    }
                    if (m.TeacherAvail[t][s] == (int)SlotState.Undesired) warning ??= L.F("Можна, але для {0} це небажаний час", name);
                }
                foreach (var r in ui.Rooms)
                    if (st.RoomCount(r, s) > m.RoomCap[r])
                        return (SlotFit.Conflict, L.F("Не можна: аудиторія {0} зайнята ({1})", m.Rooms[r].Name, when));
            }
        }

        foreach (var ci in m.Units[set.Units[0]].Classes)
        {
        var cls = m.Classes[ci];
        for (var d = 0; d < m.Days; d++)
        {
            int n = 0, first = -1, last = -1;
            for (var p = 0; p < P; p++) if (st.ClassCell(ci, d * P + p).Count > 0) { n++; last = p; if (first < 0) first = p; }
            if (n > m.ClassMax[ci] && a.DayCount(ci, d) < n)
                return (SlotFit.Conflict, L.F("Не можна: у {0} буде {1} уроків за день, а можна не більше {2}", cls.Name, n, m.ClassMax[ci]));
            if (n > 0 && a.ClassGaps(ci, d) < last - first + 1 - n)
                warning ??= L.F("Можна, але у {0} з'явиться вікно ({1})", cls.Name, Week.DayShort[d]);
            if (last >= m.ClassStart[ci] + m.ClassMax[ci] && set.Units.Any(u => st.Pos[u] >= 0 && st.Pos[u] / P == d && st.Pos[u] % P + m.Units[u].Length - 1 == last))
                warning ??= L.F("Можна, але в класу {0} не більше {1} уроків на день, а це {2}-й", cls.Name, m.ClassMax[ci], last + 1);
        }
        }

        foreach (var u in set.Units)
        {
            var slot = st.Pos[u];
            if (slot < 0) { warning ??= L.T("Можна, але урок звідси піде в «Не розміщено»"); continue; }
            var ui = m.Units[u].For(m.Units[u].Class);
            var d = slot / P;
            var mask = 0;
            for (var p = 0; p < P; p++)
                if (st.ClassCell(ui.Class, d * P + p).Any(w => m.Same[ui.Class][m.Units[w].For(ui.Class).Subject] == m.Same[ui.Class][ui.Subject])) mask |= 1 << p;
            var name = m.Subjects[ui.Subject].Display;
            if (Solver.IsApart(mask)) warning ??= L.F("Можна, але «{0}» буде за день не підряд або тричі", name);
            else if (Enumerable.Range(d * P, P).Count(s => st.ClassCell(ui.Class, s).Any(w => m.Units[w].For(ui.Class).Subject == ui.Subject)) == 2 && ui.Length == 1 && m.Pairs[ui.Class][ui.Subject] == PairRule.Never && m.W.SameSubject > 0)
                warning ??= L.F("Можна, але «{0}» буде двічі за день", name);
            foreach (var g in new[] { ui.Kin, ui.Kin2 }.Distinct())
                if (g >= 0 && warning is null && m.Units[u].Classes.Any(c => KinCount(st, c, d, g) > m.KinMax[g]))
                    warning = L.F("Можна, але уроків групи «{0}» за день буде більше {1}", m.Kins[g].Name, m.KinMax[g]);
            foreach (var t in m.Units[u].AffectedTeachers)
                if (m.W.ShortDay > 0 && LoneDays(m, st, t) > loneBefore[t]) warning ??= L.F("Можна, але {0} приїжджатиме заради одного уроку", m.Teachers[t].Display);
            foreach (var t in m.Units[u].AffectedTeachers)
                if (Gaps(m, st, t) > gapsBefore[t]) warning ??= L.F("Можна, але у {0} з'явиться вікно", m.Teachers[t].Display);
            if (ui.Difficulty >= m.HardThreshold && slot % P >= 5 && m.W.Position > 0)
                warning ??= L.F("Можна, але складний предмет «{0}» буде наприкінці дня", name);
        }
        if (warning != null) return (SlotFit.Warning, warning);
        return (SlotFit.Good, delta < -15 ? L.T("Можна — стане навіть краще") : set.IsSwap ? L.T("Можна поміняти місцями") : L.T("Можна поставити"));
    }

    private static int KinCount(SolverState st, int c, int d, int g) => st.KinUnits(c, d, g).Count;

    private static int LoneDays(CompiledModel m, SolverState st, int t) =>
        Enumerable.Range(0, m.Days).Count(d => Enumerable.Range(d * m.Periods, m.Periods).Count(s => st.TeacherCount(t, s) > 0) == 1);

    private static int Gaps(CompiledModel m, SolverState st, int t)
    {
        var total = 0;
        for (var d = 0; d < m.Days; d++)
        {
            int n = 0, first = -1, last = -1;
            for (var p = 0; p < m.Periods; p++)
                if (st.TeacherCount(t, d * m.Periods + p) > 0) { n++; if (first < 0) first = p; last = p; }
            if (n > 0) total += last - first + 1 - n;
        }
        return total;
    }
}
