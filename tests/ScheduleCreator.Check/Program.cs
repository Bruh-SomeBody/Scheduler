using QuestPDF.Fluent;
using ScheduleCreator.Core.Data;
using ScheduleCreator.Core.Engine;
using ScheduleCreator.Core.Export;
using ScheduleCreator.Core.Localization;
using ScheduleCreator.Core.Models;

// Сквозная проверка ядра.
// Аргументы: <папка для результатов> [uk|en] [файл проекта .scheduler]
Console.OutputEncoding = System.Text.Encoding.UTF8;
var outDir = args.Length > 0 ? args[0] : Path.Combine(Path.GetTempPath(), "schedule-check");
if (args.Length > 1) L.Language = args[1];
var file = args.Length > 2 ? args[2] : null;
Directory.CreateDirectory(outDir);
var failed = 0;

void Check(bool ok, string what)
{
    Console.WriteLine($"  {(ok ? "ok  " : "FAIL")} {what}");
    if (!ok) failed++;
}

Console.WriteLine("== Время и звонки");
Check(BellTime.Normalize("9:00") == "09:00" && BellTime.Normalize("25:70") is null, "разбор времени");
List<BellPeriod> Bells(params string[] t) => t.Select((x, i) => new BellPeriod { Number = i + 1, Start = x.Split('-')[0], End = x.Split('-')[1] }).ToList();
Check(BellTime.Check(Bells("09:00-09:45", "09:55-10:40"), 7).Count == 0, "правильные звонки — без замечаний");
Check(BellTime.Check(Bells("09:00-09:45", "09:40-10:40"), 7).Count == 1, "накладка найдена");
Check(BellTime.Check(Bells("10:00-10:45", "09:00-09:45"), 7).Count == 1, "неправильный порядок найден");
Check(BellTime.Check(Bells("09:45-09:00"), 7).Count == 1 && BellTime.Check(Bells("09:00-"), 7).Count == 1, "конец раньше начала и пустой конец найдены");

{
    var st = new SchoolSettings { PeriodsPerDay = 7 };
    st.Bells = new(Bells("9:00-9:45", "09:55-10:40", "10:50-11:35", "12:20-13:05", "13:15-14:00", "14:10-14:55", "15:05-15:50", "15:15-16:00"));
    st.EnsureBells();
    Check(st.Bells[7].Start == "16:00" && st.Bells[7].End == "16:45" && st.Bells[0].Start == "09:00" && BellTime.Check(st.Bells, 9).Count == 0, "запасные звонки не наезжают на основные");
    st.Bells[6].End = "16:20";
    st.PeriodsPerDay = 8;
    Check(st.Bells[7].Start == "16:30" && BellTime.Check(st.Bells, 8).Count == 0, "добавленный урок начинается после предыдущего");
}

void Report(string name, Project p, out ScheduleAnalysis a)
{
    var pre = Validator.Check(p);
    Console.WriteLine($"\n== {name}: классов {p.Classes.Count}, учителей {p.Teachers.Count}, часов {p.Curriculum.Sum(i => i.HoursPerWeek)}, " +
                      $"ошибок в данных {pre.Count(i => i.Severity == IssueSeverity.Error)}");
    foreach (var i in pre.Where(i => i.Severity == IssueSeverity.Error)) Console.WriteLine($"     {i.Text}");
    p.Placements = [];
    var res = Solver.Solve(CompiledModel.Build(p), new SolveOptions { Seed = 1 });
    p.Placements = res.Placements;
    a = Analyzer.Analyze(p);
    var stats = Solver.Stats(a.Model, a.Pos);
    Console.WriteLine($"     {res.Elapsed.TotalSeconds:F1} с, раундов {res.Rounds}, оценка {res.Score:N0}, {a.Quality}; ошибок {a.ErrorCount}, предупреждений {a.WarningCount}, " +
                      $"окон {stats.TeacherGaps}, сложных поздно {stats.HardLate}, вразброс {stats.ApartLessons}, дней ради одного урока {stats.ShortDays}, лишних в группе {stats.KinOver}");
    foreach (var g in a.Issues.Where(i => i.Severity != IssueSeverity.Info).Take(12)) Console.WriteLine($"     {g.Icon} {g.Text}");
    Check(a.ErrorCount == 0 && a.UnplacedCount == 0, "накладок нет, все уроки стоят");
    Check(stats.ApartLessons == 0, "нет повторов вразброс и трёх уроков предмета в день");

    // инкрементальная оценка совпадает с полной
    var fresh = new SolverState(a.Model);
    foreach (var u in a.Model.Units) if (a.Pos[u.Index] >= 0) fresh.Place(u.Index, a.Pos[u.Index]);
    fresh.RecomputeAll();
    Check(fresh.Total == res.Score, $"оценка решателя верна ({fresh.Total:N0})");
}

int PairCount(ScheduleAnalysis a) => a.Model.Units.Count(u => a.PairMate(u.Index) >= 0) / 2 + a.Model.Units.Count(u => u.Length == 2);

void Editing(Project p)
{
    Console.WriteLine("  -- правки");
    var ed = new ScheduleEditor();
    ed.Reset(p);
    var a = ed.Analysis!;
    var total = a.State.Total;
    var checkedMoves = 0;
    var wrong = 0;
    foreach (var u in a.Model.Units.Where(x => x.Index % 9 == 0 && a.Pos[x.Index] >= 0))
    {
        var mate = a.PairMate(u.Index);
        int[] group = mate < 0 ? [u.Index] : a.Pos[mate] > a.Pos[u.Index] ? [u.Index, mate] : [mate, u.Index];
        var choices = MovePlanner.Evaluate(a, group);
        for (var s = 0; s < choices.Length; s += 5)
        {
            if (choices[s].Fit is not (SlotFit.Good or SlotFit.Warning)) continue;
            checkedMoves++;
            var keep = p.Placements.Select(x => x.Clone()).ToList();
            ed.Move(group, s / a.Model.Periods, s % a.Model.Periods);
            if (ed.Analysis!.ErrorCount > 0 || ed.Analysis.State.Total != total + choices[s].Delta) wrong++;
            p.Placements = keep;
            ed.Refresh();
            a = ed.Analysis!;
        }
    }
    Check(checkedMoves > 20 && wrong == 0, $"подсветка «можно» не врёт: {checkedMoves} ходов, неверных {wrong}");
    Check(a.State.Total == total, "пробные ходы не меняют расписание");

    // замена учителя: сдвигается минимум уроков
    // самый загруженный из тех, чьи уроки помещаются в оставшиеся дни с небольшим запасом
    var t = p.Teachers.Where(x => p.TeacherHours(x.Id) <= Validator.FreeSlots(x, p.Settings.DaysPerWeek, p.Settings.PeriodsPerDay, 0) - p.Settings.PeriodsPerDay - 2)
        .OrderByDescending(x => p.TeacherHours(x.Id)).First();
    var before = p.Placements.Select(x => x.Clone()).ToList();
    for (var per = 0; per < Week.MaxPeriods; per++) t.Availability[2][per] = (int)SlotState.Unavailable;
    ed.Refresh();
    var broken = ed.Analysis!.ErrorUnits.Count;
    var m = CompiledModel.Build(p, p.Placements);
    var res = Solver.Solve(m, new SolveOptions { Mode = SolveMode.Adjust, Seed = 1 });
    var diff = ed.Diff(res.Placements);
    ed.ApplyGenerated(res.Placements);
    Console.WriteLine($"     {t.Display} не может в среду: сломано уроков {broken}, сдвинуто {diff.Count} из {before.Count}, {res.Elapsed.TotalSeconds:F1} с");
    foreach (var d in diff.Take(5)) Console.WriteLine($"       {d.Text}");
    foreach (var i in ed.Analysis!.Issues.Where(i => i.Severity == IssueSeverity.Error)) Console.WriteLine($"       осталось: {i.Text}");
    Check(ed.Analysis!.ErrorCount == 0 && ed.Analysis.UnplacedCount == 0, "после «Підлаштувати» накладок нет");
    Check(diff.Count <= Math.Max(8, broken * 4), "сдвинуто немного");

    // тот же случай, но менять можно только среду и пятницу
    p.Placements = before.Select(x => x.Clone()).ToList();
    m = CompiledModel.Build(p, p.Placements);
    HashSet<int> days = [2, 4];
    m.Restrict(_ => true, days);
    res = Solver.Solve(m, new SolveOptions { Mode = SolveMode.Adjust, Seed = 1 });
    var outside = before.Where(x => !days.Contains(x.Day)).Count(x => !res.Placements.Any(y => y.ItemId == x.ItemId && y.Unit == x.Unit && y.Day == x.Day && y.Period == x.Period));
    Check(outside == 0, "уроки вне выбранных дней не тронуты");

    for (var per = 0; per < Week.MaxPeriods; per++) t.Availability[2][per] = 0;
    p.Placements = before;
}

void Duties(Project p)
{
    Console.WriteLine("  -- дежурства");
    var d = p.Settings.Duty;
    (d.Morning, d.Evening, d.Study, d.StudyUntil) = (true, true, true, p.Settings.PeriodsPerDay);
    p.Duties = [];
    var a = Analyzer.Analyze(p);
    p.Duties = DutyPlanner.Distribute(p, a, 5);
    var main = p.Duties.Where(x => x.Kind != DutyKind.Study).ToList();
    var load = DutyPlanner.Load(p);
    var both = main.Where(x => x.TeacherId != null).GroupBy(x => (x.Day, x.TeacherId)).Count(g => g.Count() > 1);
    Console.WriteLine("     " + string.Join("; ", main.GroupBy(x => x.Day).Select(g => $"{Week.DayShort[g.Key]}: {string.Join(", ", g.Select(x => (x.Kind == DutyKind.Morning ? "ранок " : "") + p.FindTeacher(x.TeacherId)?.Display))}")));
    var empty = main.Where(x => x.TeacherId == null).ToList();
    Console.WriteLine($"     мест {main.Count}, пусто {empty.Count}");
    Check(empty.All(x => DutyPlanner.Candidates(p, a, x).All(c => !c.Fit.Ok || main.Any(y => y.Day == x.Day && y.TeacherId == c.Teacher.Id))), "пустое место — только если никто не подходит");
    Check(both == 0, "никто не дежурит дважды в один день");
    Check(p.Duties.Where(x => x.TeacherId != null).All(x => Enumerable.Range(0, a.Model.Periods).Any(per => a.State.TeacherCount(a.Model.TeacherIndex[x.TeacherId!.Value], x.Day * a.Model.Periods + per) > 0)), "никого не вызываем в день без уроков");
    if (empty.Count > 0) foreach (var (tt, f) in DutyPlanner.Candidates(p, a, empty[0]).Take(4)) Console.WriteLine($"       {Week.DayShort[empty[0].Day]} {empty[0].Kind}: {tt.Display} — {f.Reason}");
    var busy = main.First(x => x.TeacherId != null && x.Kind == DutyKind.Evening);
    var bt = p.FindTeacher(busy.TeacherId)!;
    bt.SetDutyBlocked(false, busy.Day, true);
    Check(!DutyPlanner.Explain(p, a, busy, bt.Id).Ok && DutyPlanner.Distribute(p, a, 7).All(x => x.Day != busy.Day || x.Kind != DutyKind.Evening || x.TeacherId != bt.Id), "отметка «не залишається після уроків» соблюдается");
    bt.SetDutyBlocked(false, busy.Day, false);
    Check(load.Values.Max() <= (int)Math.Ceiling(main.Count / (double)Math.Min(p.Teachers.Count(t => t.CanDuty), main.Count)) + 1, $"нагрузка ровная (не больше {load.Values.Max()})");
    Check(Analyzer.Analyze(p).Issues.Count(i => i.Kind == IssueKind.Duty && i.Severity == IssueSeverity.Warning) == 0, "дежурства подходят к расписанию");
    foreach (var day in main.Where(x => x.Kind == DutyKind.Evening).GroupBy(x => x.Day))
        if (day.Any(x => x.TeacherId != null) && day.SelectMany(x => x.ClassIds).Distinct().Count() != p.Classes.Count) Check(false, "каждый класс под присмотром");
    Check(p.Duties.Where(x => x.Kind == DutyKind.Study && x.TeacherId != null)
        .All(x => a.State.TeacherCount(a.Model.TeacherIndex[x.TeacherId!.Value], x.Day * a.Model.Periods + x.Index) == 0), "ДЗ в пустых уроках ведут свободные учителя");
    main[0].Locked = true;
    var again = DutyPlanner.Distribute(p, a, 99);
    Check(again.First(x => x.Kind == main[0].Kind && x.Day == main[0].Day && x.Index == main[0].Index).TeacherId == main[0].TeacherId, "закреплённый дежурный не меняется");
}

/// <summary>Группы меняются предметами: 3 ч «А / Б» и 2 ч «Б / А» — одно занятие, не три урока подряд и не три дня подряд.</summary>
void Swaps(Project src)
{
    Console.WriteLine("\n== Обмен групп предметами");
    var p = ProjectStore.CloneProject(src);
    var cls = p.SortedClasses().Last();
    var t = Enumerable.Range(1, 2).Select(i => new Teacher { FullName = $"Обмін {i}" }).ToList();
    var s = Enumerable.Range(1, 2).Select(i => new Subject { Name = $"Обмін {i}", AllowTwicePerDay = true }).ToList();
    foreach (var x in t) p.Teachers.Add(x);
    foreach (var x in s) p.Subjects.Add(x);
    foreach (var x in p.Curriculum.Where(x => x.ClassId == cls.Id && x.JointId is null).TakeLast(4).ToList()) p.Curriculum.Remove(x);
    for (var i = 0; i < 2; i++)
        p.Curriculum.Add(new CurriculumItem { ClassId = cls.Id, SubjectId = s[i].Id, TeacherId = t[i].Id, HoursPerWeek = 3 - i, IsSplit = true, Group2SubjectId = s[1 - i].Id, Group2TeacherId = t[1 - i].Id });
    p.Placements = [];
    var ids = p.Curriculum.TakeLast(2).Select(x => x.Id).ToHashSet();
    for (var seed = 1; seed <= 2; seed++)
    {
        p.Placements = Solver.Solve(CompiledModel.Build(p), new SolveOptions { Seed = seed }).Placements;
        var days = Enumerable.Range(0, p.Settings.DaysPerWeek).Select(d => p.Placements.Where(x => ids.Contains(x.ItemId) && x.Day == d).Sum(x => x.Length)).ToList();
        Check(days.Sum() == 5 && days.Max() <= 2 && !Enumerable.Range(0, days.Count - 2).Any(d => days.Skip(d).Take(3).All(n => n > 0)), $"по дням: {string.Join(" ", days)}");
    }
}

void Groups(Project p)
{
    Console.WriteLine("\n== Группы предметов и общий урок");
    // в файле группы уже могут быть: начинаем без них
    foreach (var s in p.Subjects) s.GroupId = null;
    p.SubjectGroups.Clear();
    var hints = KinFinder.Suggest(p);
    foreach (var h in hints) Console.WriteLine($"     подсказка «{h.Name}»: {string.Join(", ", h.Subjects.Select(s => s.Name))}");
    Check(hints.Count == 1 && hints[0].Subjects.Any(s => s.Name == "Алгебра") && hints[0].Subjects.Any(s => s.Name == "Геометрія"), "похожие предметы найдены, лишнего не предложено");
    var g = new SubjectGroup { Name = hints[0].Name };
    p.SubjectGroups.Add(g);
    foreach (var s in hints[0].Subjects) s.GroupId = g.Id;
    Check(KinFinder.Suggest(p).Count == 0, "после объединения подсказка пропадает");
    Report("Школа с группой «Математика»", p, out var a);
    Check(Solver.Stats(a.Model, a.Pos).KinOver == 0 && a.Issues.All(i => i.Kind != IssueKind.Kin), "алгебры с геометрией не больше двух в день");

    var hour = p.Subjects.First(s => s.Name == "Виховна година");
    var pair = p.Curriculum.Where(i => i.SubjectId == hour.Id && p.FindClass(i.ClassId)!.Grade == 9).ToList();
    hour.ByDay = false; // в файле у классного часа может не быть учителя в плане
    foreach (var x in pair) x.TeacherId ??= p.Teachers.Last().Id;
    var hours = p.TeacherHours(pair[0].TeacherId!.Value);
    pair[0].JointId = pair[1].JointId = Guid.NewGuid();
    Check(p.TeacherHours(pair[0].TeacherId!.Value) == hours - 1 && p.ClassHours(pair[0].ClassId) == p.ClassHours(pair[1].ClassId), "общий урок у учителя считается один раз");
    Report("Школа с общей виховной 9А + 9Б", p, out a);
    var at = pair.Select(i => p.Placements.Single(x => x.ItemId == i.Id)).ToList();
    Check((at[0].Day, at[0].Period) == (at[1].Day, at[1].Period), "у обоих классов одно время");
    var sheet = TimetableBuilder.ForTeacher(p, p.FindTeacher(pair[0].TeacherId)!);
    Check(sheet.Cells[at[0].Day, at[0].Period].Parts is [{ ClassName: "9А + 9Б" }], "у учителя — одна клетка «9А + 9Б»");
    foreach (var i in a.Issues.Where(i => i.Kind == IssueKind.ShortDay)) Console.WriteLine($"     {i.Text}");
    Editing(p);
    // перенос общего урока двигает оба класса
    var ed = new ScheduleEditor();
    ed.Reset(p);
    var u = ed.Analysis!.Model.Units.First(x => x.IsJoint).Index;
    var ch = MovePlanner.Evaluate(ed.Analysis, [u]);
    var bad = 0;
    var tried = 0;
    for (var s = 0; s < ch.Length; s++)
    {
        if (ch[s].Fit is not (SlotFit.Good or SlotFit.Warning)) continue;
        tried++;
        var keep = p.Placements.Select(x => x.Clone()).ToList();
        var total = ed.Analysis!.State.Total;
        ed.Move([u], s / ed.Analysis.Model.Periods, s % ed.Analysis.Model.Periods);
        if (ed.Analysis!.ErrorCount > 0 || ed.Analysis.UnplacedCount > 0 || ed.Analysis.State.Total != total + ch[s].Delta) bad++;
        p.Placements = keep;
        ed.Refresh();
    }
    Check(tried > 0 && bad == 0, $"перенос общего урока: {tried} мест, ошибок {bad}");
    p.Settings.Duty.Morning = true;
    Export(p, "groups");
    var html = File.ReadAllText(Path.Combine(outDir, "groups.html"));
    Check(!html.Contains("Сформовано") && !html.Contains("Уроків на тиждень"), "даты и числа уроков на листах нет");
    p.Settings.Duty.Morning = false;
}

/// Половины класса меняются местами, дежурства идут за расписанием, свободные аудитории.
void Follow(Project src)
{
    Console.WriteLine("\n== Половины класса, дежурства и аудитории");
    // 9А и 9Б вместе: пока одна половина на английском, другая на информатике, потом наоборот
    var p = new Project();
    p.Settings.PeriodsPerDay = 7;
    p.Settings.EnsureBells();
    Subject Subj(string n) { var s = new Subject { Name = n, Difficulty = 5 }; p.Subjects.Add(s); return s; }
    Teacher Teach(string n) { var t = new Teacher { FullName = n }; p.Teachers.Add(t); return t; }
    var (eng, it) = (Subj("Англійська мова"), Subj("ІТ"));
    var (anna, tanya, ivan) = (Teach("Анна"), Teach("Таня"), Teach("Іван"));
    var g = new SubjectGroup { Name = "Англійська", MaxPerDay = 2 };
    p.SubjectGroups.Add(g);
    eng.GroupId = g.Id;
    var cls = new[] { "А", "Б" }.Select(l => new SchoolClass { Grade = 9, Letter = l }).ToList();
    foreach (var c in cls) p.Classes.Add(c);
    void Both(Subject s1, Teacher t1, Subject s2, Teacher t2)
    {
        var id = Guid.NewGuid();
        foreach (var c in cls) p.Curriculum.Add(new CurriculumItem { ClassId = c.Id, SubjectId = s1.Id, TeacherId = t1.Id, HoursPerWeek = 2, DoubleLessons = 1, IsSplit = true, Group2SubjectId = s2.Id, Group2TeacherId = t2.Id, JointId = id });
    }
    Both(it, ivan, eng, anna);
    Both(eng, tanya, it, ivan);
    var m = CompiledModel.Build(p);
    p.Placements = Solver.ToPlacements(m, [0, 2]);
    var a = Analyzer.Analyze(p);
    Check(a.ErrorCount == 0 && a.Issues.All(i => i.Kind != IssueKind.Kin) && Solver.Stats(m, a.Pos).KinOver == 0, "половины меняются местами — это не четыре английских подряд");
    g.MaxPerDay = 1;
    a = Analyzer.Analyze(p);
    Check(a.Issues.Count(i => i.Kind == IssueKind.Kin) == 2 && a.State.Total == new SolverState(a.Model).Let(st => { foreach (var u in a.Model.Units) st.Place(u.Index, a.Pos[u.Index]); st.RecomputeAll(); return st.Total; }), "а при лимите 1 замечание есть у обоих классов");

    p = ProjectStore.CloneProject(src);
    var ds = p.Settings.Duty;
    (ds.Morning, ds.Evening, ds.Study) = (true, true, true);
    ds.StudyMax = 3;
    var ed = new ScheduleEditor();
    ed.Reset(p);
    p.Duties = DutyPlanner.Distribute(p, ed.Analysis!, 1);
    foreach (var x in p.Duties.Where(x => x.Kind == DutyKind.Study).GroupBy(x => (x.Day, x.Index)))
        if (x.Select(y => y.TeacherId).Distinct().Count() != x.Count() || x.SelectMany(y => y.ClassIds).Distinct().Count() != x.Sum(y => y.ClassIds.Count)) Check(false, "на ДЗ один человек дважды или класс у двоих");
    Console.WriteLine("     классов на одного: " + string.Join(" ", p.Duties.Where(x => x.Kind == DutyKind.Study).Select(x => x.ClassIds.Count)));
    Check(p.Duties.Where(x => x.Kind == DutyKind.Study).All(x => x.ClassIds.Count <= 3 || DutyPlanner.Candidates(p, ed.Analysis!, new DutyAssignment { Kind = DutyKind.Study, Day = x.Day, Index = x.Index, Place = 99 }).All(c => !c.Fit.Ok)), "не больше трёх классов на одного, пока есть свободные люди");
    var fixedDuty = p.Duties.First(x => x.Kind == DutyKind.Morning && x.TeacherId != null);
    fixedDuty.Locked = true;
    var res = Solver.Solve(CompiledModel.Build(p), new SolveOptions { Seed = 77 });
    ed.ApplyGenerated(res.Placements);
    Check(ed.Analysis!.Issues.Where(i => i.Kind == IssueKind.Duty && i.Severity == IssueSeverity.Warning).All(i => i.TeacherId == fixedDuty.TeacherId), $"после нового расписания дежурства обновились сами (сменилось {ed.DutiesChanged})");
    Check(p.Duties.Any(x => x.Kind == DutyKind.Morning && x.Day == fixedDuty.Day && x.TeacherId == fixedDuty.TeacherId && x.Locked), "закреплённый дежурный остался");
    var were = p.Duties.Where(x => x.TeacherId != null).ToDictionary(x => (x.Kind, x.Day, x.Index, x.Place), x => x.TeacherId);
    var blank = p.Duties.Count(x => x.TeacherId is null);
    ed.RepairDuties(); // просьба исправить ещё и заполняет пустые места
    Console.WriteLine($"     пустых было {blank}, стало {p.Duties.Count(x => x.TeacherId is null)}, изменено {ed.DutiesChanged}");
    Check(ed.DutiesChanged <= blank && were.All(w => p.Duties.Any(x => (x.Kind, x.Day, x.Index, x.Place) == w.Key && x.TeacherId == w.Value)), "исправление дежурств трогает только пустые места");
    ed.RepairDuties();
    Check(ed.DutiesChanged == 0, "повторная проверка дежурств ничего не меняет");

    // аудитории из старых мест (учитель, предмет, класс) переезжают в план
    {
        var q = new Project { FormatVersion = 3 };
        Room own = new() { Name = "своя" }, sub1 = new() { Name = "предмета" }, spare = new() { Name = "ничья" };
        q.Rooms.Add(own); q.Rooms.Add(sub1); q.Rooms.Add(spare);
        var lit = new Subject { Name = "Література", DefaultRoomId = sub1.Id };
        var pe = new Subject { Name = "Фізична культура", DefaultRoomId = sub1.Id };
        q.Subjects.Add(lit); q.Subjects.Add(pe);
        Teacher t = new() { FullName = "Марія", RoomId = own.Id }, t2 = new() { FullName = "Без кабинета" };
        q.Teachers.Add(t); q.Teachers.Add(t2);
        SchoolClass c9 = new() { Grade = 9, Letter = "А" }, c8 = new() { Grade = 8, Letter = "А" };
        q.Classes.Add(c9); q.Classes.Add(c8);
        CurriculumItem Row(SchoolClass c, Subject s, Teacher x) { var i = new CurriculumItem { ClassId = c.Id, SubjectId = s.Id, TeacherId = x.Id, HoursPerWeek = 2 }; q.Curriculum.Add(i); return i; }
        Row(c9, lit, t); Row(c9, pe, t); Row(c8, lit, t2);
        q = ProjectStore.CloneProject(q);
        Check(q.Curriculum[0].RoomId == own.Id && q.Curriculum[1].RoomId == sub1.Id && q.Curriculum[2].RoomId == sub1.Id, "старые аудитории перенесены в план: своя у учителя, спортзал, предмета");
        Check(q.Teachers.All(x => x.RoomId is null) && q.Subjects.All(x => x.DefaultRoomId is null) && !ProjectStore.ToJson(q).Contains("DefaultRoomId"), "в старых местах аудиторий больше нет");
        q.Curriculum[0].RoomId = null;
        Check(ProjectStore.CloneProject(q).Curriculum[0].RoomId is null, "убранная из плана аудитория не возвращается");
        // подсказки
        var more = new CurriculumItem { ClassId = c8.Id, SubjectId = lit.Id, TeacherId = t.Id, HoursPerWeek = 3 };
        q.Curriculum[0].RoomId = own.Id;
        q.Curriculum.Add(more);
        var slot = RoomPlan.Slots(q, more).Single();
        Check(RoomPlan.Usual(q, slot) == own.Id && RoomPlan.SameTeacher(q, slot).Count == 1 && RoomPlan.SameSubject(q, slot).Count == 2, "обычная аудитория учителя — без физкультуры");
        q.Curriculum[2].RoomId = null;
        var res0 = RoomPlan.FillEmpty(q);
        Check(res0 == (2, 0) && more.RoomId == own.Id && q.Curriculum[2].RoomId == spare.Id, "пустые заполнены: кто сидел — там же, новый — в ничью");
        Check(RoomFinder.Overfull(q).Count == 0, "переполненных аудиторий нет");
        more.HoursPerWeek = q.Settings.DaysPerWeek * q.Settings.PeriodsPerDay - 1;
        Check(RoomFinder.Overfull(q) is [{ Load.Hours: var h1, Load.Places: var pl1 }] && h1 == pl1 + 1 && Validator.Check(q).Any(i => i.Severity == IssueSeverity.Error && i.Text.Contains("своя")), "переполненная аудитория найдена до составления");
    }

    // у половины учителей аудитория в плане не указана
    var half = p.Teachers.Where((_, i) => i % 2 == 0).Select(t => (Guid?)t.Id).ToHashSet();
    foreach (var x in RoomPlan.Slots(p).Where(x => half.Contains(x.TeacherId)).ToList()) { var y = x; y.Room = null; }
    p.Settings.AutoRooms = true;
    ed.Refresh();
    List<(string key, Guid room)> Used() => p.Placements.SelectMany(pl =>
    {
        var row = p.FindItem(pl.ItemId)!;
        if (!p.IsMainOfJoint(row)) return [];
        return Enumerable.Range(1, TimetableBuilder.IsSplit(p, row) ? 2 : 1).Select(n => TimetableBuilder.RoomAt(p, row, n, pl)).OfType<Guid>()
            .SelectMany(r => Enumerable.Range(0, pl.Length).Select(k => ($"{pl.Day}:{pl.Period + k}:{r}", r)));
    }).ToList();
    var used = Used();
    var auto = p.Placements.Count(x => x.RoomId != null || x.Room2Id != null);
    Check(auto > 0 && used.GroupBy(x => x.key).All(x => x.Count() <= p.FindRoom(x.First().room)!.Capacity), $"подобрано свободных аудиторий: {auto}, двух уроков в одной нет");
    var before = p.Placements.Select(x => x.RoomId).ToList();
    ed.Refresh();
    Check(before.SequenceEqual(p.Placements.Select(x => x.RoomId)), "без изменений аудитории не прыгают");
    p.Settings.AutoRooms = false;
    ed.Refresh();
    Check(p.Placements.All(x => x.RoomId is null && x.Room2Id is null), "выключатель убирает подобранные аудитории");
}

void Dates(Project p)
{
    Console.WriteLine("  -- изменения на дату");
    var date = new DateOnly(2026, 12, 14); // понедельник
    var baseJson = string.Join(";", p.Placements.Select(x => $"{x.ItemId}{x.Unit}{x.Day}{x.Period}"));
    var day = DatePlanner.Build(p, date);
    var les = day.First(x => x.TeacherIds.Count > 0);
    var cancel = DatePlanner.Cancel(p, date, les, needsMakeup: true);
    Check(DatePlanner.Debts(p).Count == 1, "отменённый урок попал в «до відпрацювання»");
    day = DatePlanner.Build(p, date);
    Check(day.Single(x => x.ClassId == les.ClassId && x.Period == les.Period).State == DayLessonState.Cancelled, "урок отменён");
    var sat = new DateOnly(2026, 12, 19);
    Check(DatePlanner.Blocker(p, DatePlanner.Build(p, sat), sat, les.ClassId, 0, les.TeacherIds[0], null) is null, "в субботу место свободно");
    p.DateChanges.Add(new DateChange { Date = sat, Kind = DateChangeKind.Extra, ClassId = les.ClassId, Period = 0, SubjectId = les.Subject!.Id, TeacherId = les.TeacherIds[0], MakeupOf = cancel.Id });
    Check(DatePlanner.Debts(p).Count == 0 && DatePlanner.Build(p, sat).Single().State == DayLessonState.Makeup, "отработка поставлена на субботу");
    var other = DatePlanner.Build(p, date).First(x => x.Active && x.ClassId != les.ClassId && x.TeacherIds.Count > 0);
    Check(DatePlanner.Blocker(p, DatePlanner.Build(p, date), date, les.ClassId, other.Period, other.TeacherIds[0], null) != null, "занятого учителя поставить нельзя");
    Check(TimetableBuilder.ForDate(p, date).Cells.Cast<SheetCell>().Any(c => c.Changed), "лист на дату отмечает изменения");
    DateExporter.Pdf(p, [date], Path.Combine(outDir, "date.pdf"));
    DateExporter.Excel(p, [date], Path.Combine(outDir, "date.xlsx"));
    DatePlanner.Remove(p, cancel);
    Check(p.DateChanges.Count == 0, "отмена изменения убирает и отработку");
    Check(baseJson == string.Join(";", p.Placements.Select(x => $"{x.ItemId}{x.Unit}{x.Day}{x.Period}")), "основное расписание не изменилось");
}

if (file != null)
{
    // работаем с копией: файл пользователя не меняется
    var copy = Path.Combine(outDir, "school" + ProjectStore.Extension);
    File.Copy(file, copy, true);
    foreach (var f in Directory.GetFiles(outDir, "school (*")) File.Delete(f);
    Console.WriteLine("\n== Перенос файла прежней версии");
    var raw = File.ReadAllText(copy);
    var p = ProjectStore.Load(copy);
    Check(ProjectStore.PeekVersion(raw) == 1 && p.FormatVersion == Project.CurrentFormat, "формат обновлён");
    Check(p.Placements.Count == 164 || p.Placements.Count > 0, $"расписание на месте ({p.Placements.Count})");
    Check(p.Rooms.All(r => !r.Name.StartsWith("Каб")), "«Каб. N» переименованы: " + string.Join(", ", p.Rooms.Take(3).Select(r => r.Name)));
    Check(p.Settings.Bells[0].Start == "09:00", "время звонков в одном виде");
    Check(p.Curriculum.All(i => i.IsAutoPairs) && p.Teachers.All(t => t.MaxLessonsPerDay == 0), "пары — «Авто», лимит — без ограничений");
    Check(p.Teachers.First(t => t.FullName == "Алла").SubjectIds.Count > 0, "предметы учителей взяты из плана");
    var backup = ProjectStore.BackupOldFormat(copy);
    ProjectStore.Save(p, copy);
    Check(backup != null && File.ReadAllText(backup) == raw && ProjectStore.BackupOldFormat(copy) is null, "перед перезаписью сделана копия, повторно — нет");
    var again = ProjectStore.Load(copy);
    Check(again.Curriculum.Count == p.Curriculum.Count && again.Placements.Count == p.Placements.Count && again.Teachers.Count == p.Teachers.Count, "сохранение и чтение без потерь");
    File.WriteAllText(Path.Combine(outDir, "newer.scheduler"), ProjectStore.ToJson(p).Replace($"\"FormatVersion\":{Project.CurrentFormat}", "\"FormatVersion\":9"));
    var newer = false;
    try { ProjectStore.Load(Path.Combine(outDir, "newer.scheduler")); } catch (NewerFormatException) { newer = true; }
    Check(newer, "файл более новой версии распознан");

    var oldA = Analyzer.Analyze(p);
    Console.WriteLine($"     как было: пар {PairCount(oldA)}, вразброс {Solver.Stats(oldA.Model, oldA.Pos).ApartLessons}, окон {oldA.TeacherGaps}");
    Report("Школа", p, out var a);
    Console.WriteLine($"     стало: пар {PairCount(a)}");
    var quick = a.State.Total;
    var lng = Solver.Solve(CompiledModel.Build(p), new SolveOptions { Seed = 2, MaxTime = TimeSpan.FromSeconds(60) });
    Console.WriteLine($"     другой запуск: {lng.Elapsed.TotalSeconds:F1} с, {lng.Score:N0} против {quick:N0}");
    Check(Math.Abs(quick - lng.Score) < quick * 0.08, "разные запуски дают близкое качество");
    Editing(p);

    Swaps(p);
    Groups(p);
    Follow(p);
    {
        // испорченный файл: чего нельзя понять — убирается, остальное открывается
        var node = System.Text.Json.Nodes.JsonNode.Parse(ProjectStore.ToJson(p))!;
        foreach (var key in new[] { "Teachers", "Placements", "Classes" }) node[key]!.AsArray()[1] = null;
        node["Duties"] = null;
        node["DateChanges"] = null;
        node["Subjects"]![0]!["Name"] = null;
        node["Placements"]![0]!["Day"] = 9999;
        var q = ProjectStore.FromJson(node.ToJsonString());
        var ed = new ScheduleEditor();
        ed.Reset(q);
        Check(q.Teachers.Count == p.Teachers.Count - 1 && q.Classes.Count == p.Classes.Count - 1 && q.Duties.Count == 0 && TimetableBuilder.Overview(q).Count > 0, "испорченный файл открывается, целые данные на месте");
    }
    Console.WriteLine("  -- ответственный по дням");
    var pe = p.Subjects.First(s => s.Name == "Фізична культура");
    var yak = p.Teachers.First(t => t.FullName.Contains("Яковенко"));
    var sag = p.Teachers.First(t => t.FullName.Contains("Сагітова"));
    pe.ByDay = true;
    for (var d = 0; d < 4; d++) pe.DayTeacherIds[d] = yak.Id;
    pe.DayTeacherIds[4] = sag.Id;
    Report("Школа, физкультура по дням", p, out a);
    Check(p.Placements.Where(x => p.FindItem(x.ItemId)!.SubjectId == pe.Id)
        .All(x => TimetableBuilder.TeacherName(p, p.FindItem(x.ItemId)!, x.Day)!.Contains(x.Day == 4 ? "Сагітова" : "Яковенко")), "имя ответственной зависит от дня");
    pe.DayTeacherIds[1] = null;
    var r2 = Solver.Solve(CompiledModel.Build(p), new SolveOptions { Seed = 3 });
    Check(!r2.Placements.Any(x => x.Day == 1 && p.FindItem(x.ItemId)!.SubjectId == pe.Id), "без ответственного во вторник физры нет");
    pe.DayTeacherIds[1] = yak.Id;
    Duties(p);
    Dates(p);

    Console.WriteLine("  -- автоназначение учителей");
    var nineB = p.Classes.First(c => c.Grade == 9 && c.Letter == "Б");
    var want = p.Curriculum.Where(i => i.ClassId == nineB.Id).ToDictionary(i => i.Id, i => i.TeacherId);
    foreach (var i in p.Curriculum.Where(i => i.ClassId == nineB.Id)) { i.TeacherId = null; i.Group2TeacherId = null; }
    var others = p.Curriculum.Where(i => i.ClassId != nineB.Id).Count(i => i.TeacherId == null);
    var asg = TeacherAssigner.AssignClasses(p, [nineB.Id]);
    var same = p.Curriculum.Where(i => i.ClassId == nineB.Id).Count(i => want[i.Id] == i.TeacherId);
    Console.WriteLine($"     9Б: совпало с прежним {same} из {want.Count}; без учителя: {string.Join(", ", asg.Missing)}");
    Check(same >= want.Count - 1 && p.Curriculum.Where(i => i.ClassId != nineB.Id).Count(i => i.TeacherId == null) == others, "9Б назначен по 9А, другие классы не тронуты");

    Export(p, "school");
    var y = YearRoller.Roll(p);
    Check(y.Classes.Any(c => c.Name == "6А") && y.Classes.Any(c => c.Name == "10Б") && y.Classes.Any(c => c.Name == "5А") && y.Settings.AcademicYear.StartsWith("2027/2028"),
        "новый год: " + string.Join(", ", y.SortedClasses().Select(c => $"{c.Name} {y.ClassHours(c.Id)}")));
    Check(y.ClassHours(y.Classes.First(c => c.Name == "7А").Id) == p.ClassHours(p.Classes.First(c => c.Name == "7А").Id), "план 7 класса взят из прошлогоднего 7 класса");
}

Report("Демо-школа", DemoData.Create(), out var da);
Editing(da.Model.Project);
Duties(da.Model.Project);
Export(da.Model.Project, "demo");

Console.WriteLine("\n== Автокопии");
var auto = Path.Combine(outDir, "autosave");
if (Directory.Exists(auto)) Directory.Delete(auto, true);
var store = new AutosaveStore(auto, 111);
var now = new DateTime(2026, 12, 11, 14, 0, 0);
var json = ProjectStore.ToJson(da.Model.Project);
for (var i = 0; i < 30; i++) store.Write(json, @"D:\school.scheduler", now.AddMinutes(i * 6));
for (var i = 1; i < 40; i++) store.AddHistory(json, null, now.AddDays(-i));
store.AddHistory(json, null, now.AddHours(5));
var hist = store.History();
Check(hist.Count(x => x.Time.Date == now.Date) <= 20 && hist.Count(x => x.Time.Date != now.Date) <= 30, $"история ограничена ({hist.Count})");
var crash = new AutosaveStore(auto, 222).FindCrashed(_ => false);
Check(crash is { Classes: 18, HasSchedule: true, OriginalPath: @"D:\school.scheduler" }, "копия после сбоя найдена");
Check(new AutosaveStore(auto, 222).FindCrashed(_ => true) is null, "копия работающей программы не предлагается");
store.Finish(false, now.AddHours(6));
Check(new AutosaveStore(auto, 222).FindCrashed(_ => false) is null, "после обычного выхода ничего не предлагается");

void Export(Project p, string name)
{
    var opts = new ExportOptions { IncludeTeachers = true, IncludeOverview = true };
    var pages = PdfExporter.Export(p, opts, Path.Combine(outDir, name + ".pdf"));
    PdfExporter.Build(p, opts, out _).GenerateImages(i => Path.Combine(outDir, $"{name}{i:00}.png"),
        new QuestPDF.Infrastructure.ImageGenerationSettings { RasterDpi = 80 });
    ExcelExporter.Export(p, opts, Path.Combine(outDir, name + ".xlsx"));
    HtmlExporter.Export(p, opts, Path.Combine(outDir, name + ".html"));
    Console.WriteLine($"     экспорт {name}: PDF {pages} стр., Excel, HTML");
}

Console.WriteLine(failed == 0 ? "\nВСЕ ПРОВЕРКИ ПРОЙДЕНЫ" : $"\nНЕ ПРОЙДЕНО: {failed}");
return failed;

static class Ext
{
    public static R Let<T, R>(this T x, Func<T, R> f) => f(x);
}
