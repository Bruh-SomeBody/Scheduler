using System.Numerics;
using ScheduleCreator.Core.Models;

namespace ScheduleCreator.Core.Engine;

/// <summary>Подходит ли дежурство человеку: причина словами и «неудобство» для сравнения.</summary>
public sealed record DutyFit(bool Ok, int Cost, string Reason);

/// <summary>Распределение дежурств: утренних, на проверке домашних заданий и на ДЗ в пустых уроках.</summary>
public static class DutyPlanner
{
    private sealed class Ctx
    {
        public required CompiledModel M;
        public required ScheduleAnalysis A;
        public required Project P;
        public List<int> People = [];
        /// <summary>[учитель, день]: первый и последний урок (-1 — уроков нет).</summary>
        public required int[,] First, Last;
    }

    private static Ctx Prepare(Project p, ScheduleAnalysis a)
    {
        var m = a.Model;
        var c = new Ctx { M = m, A = a, P = p, First = new int[m.Teachers.Count, m.Days], Last = new int[m.Teachers.Count, m.Days] };
        for (var t = 0; t < m.Teachers.Count; t++)
        {
            if (m.Teachers[t].CanDuty) c.People.Add(t);
            for (var d = 0; d < m.Days; d++)
            {
                c.First[t, d] = c.Last[t, d] = -1;
                for (var per = 0; per < m.Periods; per++)
                    if (a.State.TeacherCount(t, d * m.Periods + per) > 0)
                    {
                        if (c.First[t, d] < 0) c.First[t, d] = per;
                        c.Last[t, d] = per;
                    }
            }
        }
        return c;
    }

    private static int Start(Project p, int per) =>
        per < p.Settings.Bells.Count && BellTime.Minutes(p.Settings.Bells[per].Start) is { } x ? x : 9 * 60 + per * 55;

    private static int End(Project p, int per) =>
        per < p.Settings.Bells.Count && BellTime.Minutes(p.Settings.Bells[per].End) is { } x ? x : Start(p, per) + 45;

    private static string Clock(int minutes) => $"{minutes / 60:00}:{minutes % 60:00}";

    private static string Span(int minutes) => minutes < 60 ? L.F("{0} хв", minutes)
        : minutes % 60 == 0 ? L.F("{0} год", minutes / 60) : L.F("{0} год {1} хв", minutes / 60, minutes % 60);

    /// <summary>
    /// Подходит ли человеку дежурство. Никого не вызываем специально: дежурит тот, кто в этот день и так в школе,
    /// свободен в это время и не ждёт дольше, чем разрешено.
    /// </summary>
    /// <param name="index">Номер урока — только для ДЗ в пустых уроках.</param>
    /// <param name="stayed">До какого урока человек уже остался на таком же дежурстве (-1 — не оставался).</param>
    private static DutyFit Fit(Ctx c, DutyKind kind, int t, int d, int index = 0, int stayed = -1)
    {
        var (m, p, ds) = (c.M, c.P, c.P.Settings.Duty);
        static DutyFit No(string why) => new(false, 0, why);
        bool Off(int per) => m.TeacherAvail[t][d * m.Periods + per] == (int)SlotState.Unavailable;
        int first = c.First[t, d], last = c.Last[t, d];
        if (first < 0) return No(L.T("цього дня немає уроків, довелося б приїжджати спеціально"));
        var max = ds.MaxWait;
        int wait;
        if (kind == DutyKind.Morning)
        {
            if (m.Teachers[t].DutyBlocked(true, d)) return No(L.T("не може приходити до уроків цього дня"));
            if (Enumerable.Range(0, first).Any(Off)) return No(L.F("цього дня приходить пізніше, перший урок о {0}", Clock(Start(p, first))));
            if (BellTime.Minutes(ds.MorningEnd) is not { } end) return new(true, first * 18, L.F("перший урок о {0}", Clock(Start(p, first))));
            wait = Start(p, first) - end;
            if (wait < 0) return No(L.F("урок уже о {0}", Clock(Start(p, first))));
            if (max > 0 && wait > max) return No(L.F("перший урок аж о {0}, довелося б чекати {1}", Clock(Start(p, first)), Span(wait)));
            return new(true, wait / 3, wait <= 15 ? L.F("перший урок о {0}", Clock(Start(p, first))) : L.F("перший урок о {0}, чекати {1}", Clock(Start(p, first)), Span(wait)));
        }
        if (kind == DutyKind.Evening)
        {
            if (m.Teachers[t].DutyBlocked(false, d)) return No(L.T("не може залишатися після уроків цього дня"));
            if (BellTime.Minutes(ds.EveningStart) is not { } start) return new(true, (m.Periods - 1 - last) * 18, L.F("останній урок до {0}", Clock(End(p, last))));
            var finish = BellTime.Minutes(ds.EveningEnd) ?? start;
            if (Enumerable.Range(last + 1, m.Periods - last - 1).Any(per => Off(per) && Start(p, per) < finish)) return No(L.F("після {0} не може бути в школі", Clock(End(p, last))));
            wait = start - End(p, last);
            if (wait < 0) return No(L.F("ще має урок до {0}", Clock(End(p, last))));
            if (max > 0 && wait > max) return No(L.F("уроки закінчуються о {0}, довелося б чекати {1}", Clock(End(p, last)), Span(wait)));
            return new(true, wait / 3, wait <= 15 ? L.F("останній урок до {0}", Clock(End(p, last))) : L.F("останній урок до {0}, чекати {1}", Clock(End(p, last)), Span(wait)));
        }

        if (index >= m.Periods) return No("");
        if (c.A.State.TeacherCount(t, d * m.Periods + index) > 0) return No(L.T("у цей час веде урок"));
        if (Off(index)) return No(L.T("у цей час не може бути в школі"));
        if (index < first) return No(L.F("перший урок лише о {0}, довелося б приходити раніше", Clock(Start(p, first))));
        if (index < last) return new(true, 0, L.T("має вікно між уроками"));
        if (m.Teachers[t].DutyBlocked(false, d)) return No(L.T("не може залишатися після уроків цього дня"));
        if (Enumerable.Range(last + 1, index - last).Any(Off)) return No(L.F("після {0} не може бути в школі", Clock(End(p, last))));
        wait = Math.Max(0, Start(p, index) - End(p, Math.Max(last, stayed)));
        if (max > 0 && wait > max) return No(L.F("уроки закінчуються о {0}, довелося б чекати {1}", Clock(End(p, last)), Span(wait)));
        return new(true, wait / 3, wait <= 25 ? L.T("одразу після своїх уроків") : L.F("останній урок до {0}, чекати {1}", Clock(End(p, last)), Span(wait)));
    }

    /// <summary>Подходит ли дежурство выбранному человеку и почему.</summary>
    public static DutyFit Explain(Project p, ScheduleAnalysis a, DutyAssignment du, Guid teacherId) =>
        a.Model.TeacherIndex.TryGetValue(teacherId, out var t) ? FitNow(Prepare(p, a), du, t) : new DutyFit(false, 0, "");

    /// <summary>То же с учётом уже розданного: на двух местах одновременно человек быть не может.</summary>
    private static DutyFit FitNow(Ctx c, DutyAssignment du, int t)
    {
        var id = c.M.Teachers[t].Id;
        return c.P.Duties.Any(x => x != du && x.Kind == du.Kind && x.Day == du.Day && x.TeacherId == id && (du.Kind == DutyKind.Study ? x.Index == du.Index && x.Place != du.Place : x.Index != du.Index))
            ? new DutyFit(false, 0, L.T("у цей час уже чергує"))
            : Fit(c, du.Kind, t, du.Day, du.Index, Stayed(c.P, du, id));
    }

    /// <summary>До какого урока человек уже остаётся на ДЗ в этот день.</summary>
    private static int Stayed(Project p, DutyAssignment du, Guid id) =>
        p.Duties.Where(x => x.Kind == DutyKind.Study && x.Day == du.Day && x.Index < du.Index && x.TeacherId == id).Select(x => x.Index).DefaultIfEmpty(-1).Max();

    /// <summary>Все дежурящие с ответом «подходит / не подходит и почему»: подходящие — первыми.</summary>
    public static List<(Teacher Teacher, DutyFit Fit)> Candidates(Project p, ScheduleAnalysis a, DutyAssignment du)
    {
        var c = Prepare(p, a);
        var load = Load(p);
        return c.People.Select(t => (c.M.Teachers[t], FitNow(c, du, t)))
            .OrderByDescending(x => x.Item2.Ok).ThenBy(x => x.Item2.Cost + 30 * load.GetValueOrDefault(x.Item1.Id)).ThenBy(x => x.Item1.Display, StringComparer.CurrentCulture).ToList();
    }

    /// <summary>
    /// Приводит дежурства в соответствие с изменившимся расписанием: подходящие остаются, остальные раздаются заново.
    /// Закреплённых не трогает. Места, которые человек оставил пустыми, заполняет только по просьбе.
    /// Возвращает, сколько дежурств сменило человека.
    /// </summary>
    public static int Repair(Project p, ScheduleAnalysis a, bool fillEmpty = false)
    {
        if (p.Duties.Count == 0) return 0;
        var before = p.Duties.GroupBy(Key).ToDictionary(g => g.Key, g => g.First().TeacherId);
        var none = before.Values.All(x => x is null);
        var c = Prepare(p, a);
        var fits = p.Duties.Where(x => x.Kind != DutyKind.Study && x.TeacherId is { } id && c.M.TeacherIndex.TryGetValue(id, out var t) && x.Day < c.M.Days && FitNow(c, x, t).Ok).ToHashSet();
        var next = Distribute(p, a, 1, keepStudy: true, keep: x => x.Locked || fits.Contains(x),
            fill: x => fillEmpty || !none && (!before.TryGetValue(Key(x), out var old) || old != null));
        p.Duties = next;
        return next.Count(x => x.TeacherId != before.GetValueOrDefault(Key(x)));
    }

    private static (DutyKind, int, int, int) Key(DutyAssignment x) => (x.Kind, x.Day, x.Index, x.Place);

    /// <summary>Все места для дежурных под текущее расписание: назначенные остаются, новые — пустые. Если менять нечего, вернёт тот же список.</summary>
    public static List<DutyAssignment> Arrange(Project p, ScheduleAnalysis a)
    {
        var next = Distribute(p, a, 1, keep: _ => true, fill: _ => false);
        static string Print(IEnumerable<DutyAssignment> list) => string.Join("|", list.OrderBy(Key).Select(x => $"{Key(x)}{x.TeacherId}{x.Locked}{string.Join(",", x.ClassIds.Order())}"));
        return Print(next) == Print(p.Duties) ? p.Duties : next;
    }

    /// <summary>Ставит людей только на пустые места.</summary>
    public static List<DutyAssignment> FillEmpty(Project p, ScheduleAnalysis a, int seed) => Distribute(p, a, seed, keep: _ => true);

    /// <summary>
    /// Раздаёт дежурства. Разные seed — разные, но одинаково честные варианты.
    /// </summary>
    /// <param name="keep">Что оставить как есть (обычно — закреплённые).</param>
    /// <param name="fill">На какие места без человека ставить кого-то (обычно — на все).</param>
    public static List<DutyAssignment> Distribute(Project p, ScheduleAnalysis a, int seed, bool keepStudy = false,
        Func<DutyAssignment, bool>? keep = null, Func<DutyAssignment, bool>? fill = null)
    {
        keep ??= x => x.Locked;
        fill ??= _ => true;
        var ds = p.Settings.Duty;
        var c = Prepare(p, a);
        var m = c.M;
        var rng = new Random(seed);
        var slots = new List<DutyAssignment>();
        var held = new HashSet<DutyAssignment>(); // у этих и классы остаются свои
        void Slot(DutyKind kind, int d, int i)
        {
            var old = p.Duties.FirstOrDefault(x => x.Kind == kind && x.Day == d && x.Index == i && keep(x));
            var who = p.FindTeacher(old?.TeacherId)?.Id;
            var s = new DutyAssignment { Kind = kind, Day = d, Index = i, TeacherId = who, Locked = who != null && old!.Locked, ClassIds = old?.ClassIds.ToList() ?? [] };
            slots.Add(s);
            if (old != null) held.Add(s);
        }
        for (var d = 0; d < m.Days; d++)
        {
            if (ds.Morning) for (var i = 0; i < ds.MorningCount; i++) Slot(DutyKind.Morning, d, i);
            if (ds.Evening) for (var i = 0; i < ds.EveningCount; i++) Slot(DutyKind.Evening, d, i);
        }

        var who = slots.Select(s => s.TeacherId is { } id && m.TeacherIndex.TryGetValue(id, out var t) ? t : -1).ToArray();
        var free = Enumerable.Range(0, slots.Count).Where(i => slots[i].TeacherId is null && fill(slots[i])).ToArray();
        var costs = slots.Select(s => Enumerable.Range(0, m.Teachers.Count).Select(t => Fit(c, s.Kind, t, s.Day) is { Ok: true } f ? f.Cost : -1).ToArray()).ToArray();
        var fits = costs.Select(row => c.People.Where(t => row[t] >= 0).ToList()).ToArray();
        if (c.People.Count > 0 && free.Length > 0)
        {
            // небольшая задача: много случайных стартов с локальным улучшением
            int[]? best = null;
            var bestCost = int.MaxValue;
            for (var run = 0; run < 30; run++)
            {
                foreach (var i in free)
                {
                    var can = fits[i];
                    who[i] = can.Count == 0 ? -1 : can[rng.Next(can.Count)];
                }
                var cost = Cost(c, slots, who, costs);
                for (var improved = true; improved;)
                {
                    improved = false;
                    foreach (var i in free.OrderBy(_ => rng.Next()).ToList())
                        foreach (var t in fits[i].OrderBy(_ => rng.Next()).ToList())
                        {
                            if (who[i] == t) continue;
                            var old = who[i];
                            who[i] = t;
                            var n = Cost(c, slots, who, costs);
                            if (n < cost) { cost = n; improved = true; }
                            else who[i] = old;
                        }
                }
                if (cost >= bestCost) continue;
                bestCost = cost;
                best = (int[])who.Clone();
            }
            who = best!;
            // двух мест сразу человек не займёт: лучше показать, что кого-то не хватает
            foreach (var i in free)
                if (who[i] >= 0 && Enumerable.Range(0, slots.Count).Any(k => k != i && who[k] == who[i] && slots[k].Day == slots[i].Day && slots[k].Kind == slots[i].Kind)) who[i] = -1;
        }
        foreach (var i in free) slots[i].TeacherId = who[i] < 0 ? null : m.Teachers[who[i]].Id;

        // классы на проверке ДЗ делим между дежурными поровну
        var stay = m.Classes.Where(x => !ds.SkipClassIds.Contains(x.Id)).Select(x => x.Id).ToList();
        foreach (var day in slots.Where(s => s.Kind == DutyKind.Evening).GroupBy(s => s.Day)) Share(day.OrderBy(s => s.Index).ToList(), stay, held);

        if (ds.Study) slots.AddRange(StudySlots(c, who, slots.ToList(), stay, rng, keepStudy, keep, fill));
        return slots;
    }

    /// <summary>Делит классы между людьми на одном дежурстве: у оставленных (held) классы прежние, остальные — поровну.</summary>
    private static void Share(List<DutyAssignment> list, List<Guid> classes, HashSet<DutyAssignment> held)
    {
        if (list.Count == 0) return;
        var taken = new HashSet<Guid>();
        foreach (var s in list) s.ClassIds = held.Contains(s) ? s.ClassIds.Where(x => classes.Contains(x) && taken.Add(x)).ToList() : [];
        var open = list.Where(s => !held.Contains(s)).ToList();
        var rest = classes.Where(x => !taken.Contains(x)).ToList();
        for (var i = 0; i < rest.Count; i++) (open.Count > 0 ? open[i * open.Count / rest.Count] : list.MinBy(s => s.ClassIds.Count)!).ClassIds.Add(rest[i]);
        // кому-то не досталось ни одного класса — делим всё заново
        if (list.Count <= classes.Count && list.Any(s => s.ClassIds.Count == 0))
        {
            foreach (var s in list) s.ClassIds = [];
            for (var i = 0; i < classes.Count; i++) list[i * list.Count / classes.Count].ClassIds.Add(classes[i]);
        }
        foreach (var s in list) s.ClassIds = s.ClassIds.OrderBy(classes.IndexOf).ToList();
    }

    private static int Cost(Ctx c, List<DutyAssignment> slots, int[] who, int[][] costs)
    {
        var cost = 0;
        var n = new int[c.M.Teachers.Count];
        var days = new int[c.M.Teachers.Count];
        for (var i = 0; i < slots.Count; i++)
        {
            var t = who[i];
            if (t < 0) { cost += 1000; continue; }
            cost += costs[i][t] < 0 ? 300 : costs[i][t];
            n[t]++;
            if ((days[t] & 1 << slots[i].Day) != 0) cost += 250; // дважды в один день: утром и вечером
            for (var k = 0; k < i; k++)
                if (who[k] == t && slots[k].Day == slots[i].Day && slots[k].Kind == slots[i].Kind) cost += 800; // на двух местах сразу
            days[t] |= 1 << slots[i].Day;
        }
        foreach (var t in c.People)
        {
            cost += n[t] * n[t] * 40; // поровну
            cost += BitOperations.PopCount((uint)(days[t] & days[t] >> 1)) * 18; // два дня подряд
        }
        return cost;
    }

    /// <summary>«Виконання ДЗ» в пустых последних уроках: один свободный учитель на все свободные классы.</summary>
    private static List<DutyAssignment> StudySlots(Ctx c, int[] who, List<DutyAssignment> duty, List<Guid> stay, Random rng, bool keepStudy,
        Func<DutyAssignment, bool> keep, Func<DutyAssignment, bool> fill)
    {
        var m = c.M;
        var st = c.A.State;
        var list = new List<DutyAssignment>();
        var load = new int[m.Teachers.Count];
        foreach (var t in who) if (t >= 0) load[t]++;
        for (var d = 0; d < m.Days; d++)
        {
            var evening = duty.Where(x => x.Kind == DutyKind.Evening && x.Day == d).Select(x => x.TeacherId).ToHashSet();
            var lastLesson = Enumerable.Range(0, m.Classes.Count)
                .Select(k => Enumerable.Range(0, m.Periods).LastOrDefault(q => st.ClassCell(k, d * m.Periods + q).Count > 0, -1)).ToArray();
            HashSet<Guid?> prev = [];
            for (var per = 0; per < Math.Min(m.Periods, c.P.Settings.Duty.StudyUntil); per++)
            {
                var classes = Enumerable.Range(0, m.Classes.Count)
                    .Where(k => lastLesson[k] >= 0 && per > lastLesson[k] && stay.Contains(m.Classes[k].Id)).Select(k => m.Classes[k].Id).ToList();
                if (classes.Count == 0) continue;
                // много классов — несколько человек; если второго нет, первый остаётся со всеми
                var max = c.P.Settings.Duty.StudyMax;
                var places = max <= 0 ? 1 : (classes.Count + max - 1) / max;
                var here = new List<DutyAssignment>();
                var held = new HashSet<DutyAssignment>();
                var olds = c.P.Duties.Where(x => x.Kind == DutyKind.Study && x.Day == d && x.Index == per).ToList();
                for (var place = 0; place < places; place++)
                {
                    var old = olds.FirstOrDefault(x => x.Place == place && keep(x));
                    var who1 = c.P.FindTeacher(old?.TeacherId)?.Id;
                    var locked = who1 != null && old!.Locked;
                    var s = new DutyAssignment { Kind = DutyKind.Study, Day = d, Index = per, Place = place, Locked = locked, ClassIds = old?.ClassIds.ToList() ?? [] };
                    var may = fill(s);
                    if (who1 is null && may)
                    {
                        var slot = d * m.Periods + per;
                        var was = keepStudy ? olds.FirstOrDefault(x => x.Place == place)?.TeacherId : null;
                        var pick = c.People.Where(t => here.All(x => x.TeacherId != m.Teachers[t].Id) && !olds.Any(x => keep(x) && x.Place > place && x.Place < places && x.TeacherId == m.Teachers[t].Id))
                            .Select(t => (t, fit: Fit(c, DutyKind.Study, t, d, per, list.Where(x => x.Day == d && x.TeacherId == m.Teachers[t].Id).Select(x => x.Index).DefaultIfEmpty(-1).Max())))
                            .Where(x => x.fit.Ok).Select(x => (x.t, cost: x.fit.Cost + (m.TeacherAvail[x.t][slot] == (int)SlotState.Undesired ? 25 : 0)))
                            .OrderBy(x => was is null || m.Teachers[x.t].Id != was).ThenBy(x => x.cost / 8 + load[x.t] * 3 - (evening.Contains(m.Teachers[x.t].Id) ? 3 : 0) - (prev.Contains(m.Teachers[x.t].Id) ? 4 : 0))
                            .ThenBy(_ => rng.Next()).Select(x => (int?)x.t).FirstOrDefault();
                        if (pick is { } x) { load[x]++; who1 = m.Teachers[x].Id; }
                    }
                    // лишнее пустое место не показываем: если второго не нашлось, первый остаётся со всеми
                    if (who1 is null && place > 0 && (may || old is null && olds.Count > 0)) continue;
                    s.TeacherId = who1;
                    here.Add(s);
                    if (old != null) held.Add(s);
                }
                if (here.Count > 1 && here.Any(x => x.TeacherId != null)) here.RemoveAll(x => x.TeacherId is null && fill(x));
                for (var i = 0; i < here.Count; i++) here[i].Place = i;
                Share(here, classes, held);
                prev = here.Select(x => x.TeacherId).ToHashSet();
                list.AddRange(here);
            }
        }
        return list;
    }

    /// <summary>Проверяет, подходят ли дежурства к текущему расписанию.</summary>
    public static List<Issue> Check(Project p, ScheduleAnalysis a)
    {
        var list = new List<Issue>();
        if (p.Duties.Count == 0) return list;
        var c = Prepare(p, a);
        var m = c.M;
        foreach (var du in p.Duties)
        {
            if (du.Day >= m.Days) continue;
            var what = du.Kind switch { DutyKind.Morning => L.T("чергування вранці"), DutyKind.Evening => L.T("перевірка ДЗ"), _ => L.F("виконання ДЗ, {0} урок", du.Index + 1) };
            if (du.TeacherId is not { } id || !m.TeacherIndex.TryGetValue(id, out var t))
            {
                list.Add(new Issue
                {
                    Severity = IssueSeverity.Info, Kind = IssueKind.Duty, Text = L.F("{0}: {1} — нікого не призначено", Week.DayShort[du.Day], what),
                    Hint = c.People.Any(x => FitNow(c, du, x).Ok) ? L.T("Є вільні вчителі: поставте когось вручну або натисніть «Заповнити порожні».")
                        : L.T("Ніхто не підходить без спеціального приїзду. Оберіть людину вручну або дозвольте довше чекати."),
                });
                continue;
            }
            var fit = FitNow(c, du, t);
            if (fit.Ok) continue;
            list.Add(new Issue
            {
                Severity = IssueSeverity.Warning, Kind = IssueKind.Duty, TeacherId = id,
                Text = L.F("{0}: {1} — {2}: {3}", Week.DayShort[du.Day], what, m.Teachers[t].Display, fit.Reason),
                Hint = L.T("Оберіть іншу людину або натисніть «Розподілити заново»."),
            });
        }
        return list;
    }

    /// <summary>Сколько дежурств у каждого (утро + проверка ДЗ).</summary>
    public static Dictionary<Guid, int> Load(Project p) =>
        p.Duties.Where(d => d.Kind != DutyKind.Study && d.TeacherId != null).GroupBy(d => d.TeacherId!.Value).ToDictionary(g => g.Key, g => g.Count());
}
