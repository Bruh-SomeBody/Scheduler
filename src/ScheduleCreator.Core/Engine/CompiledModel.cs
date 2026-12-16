using ScheduleCreator.Core.Data;
using ScheduleCreator.Core.Models;

namespace ScheduleCreator.Core.Engine;

/// <summary>Одна «единица» расписания: одиночный урок или пара (два урока подряд).</summary>
public sealed class UnitInfo
{
    public int Index;
    public required CurriculumItem Item;
    public int UnitNo;
    public int Length;
    /// <summary>Класс урока (у общего урока — первый из классов).</summary>
    public int Class;
    /// <summary>Все классы, которые сидят на уроке, и их строки плана в том же порядке.</summary>
    public int[] Classes = [];
    public CurriculumItem[] Items = [];
    public bool IsJoint => Classes.Length > 1;
    /// <summary>
    /// Уроки разных классов в одно время (у каждого свой предмет): то, что относится к классу, — у <see cref="For"/>.
    /// У общего урока и обычного — null.
    /// </summary>
    public UnitInfo[]? Parts;
    public bool IsSync => Parts != null;

    /// <summary>Урок глазами класса c: его предмет, группа предметов и сложность.</summary>
    public UnitInfo For(int c)
    {
        if (Parts is null) return this;
        for (var i = 0; i < Classes.Length; i++) if (Classes[i] == c) return Parts[i];
        return this;
    }

    /// <summary>Урок глазами учителя t (у одновременных — часть, которую он ведёт).</summary>
    public UnitInfo ForTeacher(int t) => Parts?.FirstOrDefault(x => x.AffectedTeachers.Contains(t)) ?? Parts?[0] ?? this;
    /// <summary>Группа родственных предметов у первой и у второй половины класса (без деления — одна и та же); -1 — нет.</summary>
    public int Kin = -1, Kin2 = -1;
    /// <summary>Учителя урока; для предметов «по дням» пусто — смотри <see cref="DayTeachers"/>.</summary>
    public int[] Teachers = [];
    /// <summary>Ответственный по дням недели (-1 — нет) или null для обычных предметов.</summary>
    public int[]? DayTeachers;
    /// <summary>Все, кого может затронуть урок (для пересчёта штрафа).</summary>
    public int[] AffectedTeachers = [];
    public int[] Rooms = [];
    public int Subject;
    public int Subject2 = -1;
    public int Difficulty;
    /// <summary>Допустимые стартовые слоты (day*P + period).</summary>
    public int[] Domain = [];
    public bool[] DomainMask = [];
    public bool Locked;
    /// <summary>Исходная позиция (из сохранённого расписания), -1 если нет.</summary>
    public int InitialSlot = -1;
}

/// <summary>Как ставить уроки предмета у класса: парами, можно парами, не парами.</summary>
public enum PairRule : byte { Never, Allowed, Wanted }

public sealed class Weights
{
    /// <summary>Накладка. По нему же считается число накладок (оценка / Hard), поэтому больше суммы всех пожеланий.</summary>
    public long Hard = 1_000_000;
    public long ClassGap = 12_000;
    /// <summary>Класс начинает день не с первого урока: × квадрат пропущенных — со 2-го терпимо, с 4-го уже плохо.</summary>
    public long LateStart = 4_000;
    /// <summary>Урок позже, чем нужно при ровной неделе: × квадрат лишних номеров. Прижимает уроки к первым и бережёт от 7-х.</summary>
    public long LateEnd = 700;
    /// <summary>День короче, чем при ровной неделе: × квадрат недостающих уроков. Иначе выходит 7 + 7 + 7 + 7 + 4 вместо 7 + 7 + 6 + 6 + 6.</summary>
    public long Uneven;
    /// <summary>Сложный предмет 7-м уроком и позже: дети уже не работают, туда — то, что полегче.</summary>
    public long HardLast;
    /// <summary>Урок с номером больше, чем разрешено классу: «не больше 6» значит и «без 7-го», даже если день начат позже.</summary>
    public long PastMax = 200_000;
    public long TeacherOverMax = 6_000;
    /// <summary>Второй урок предмета в день, когда пары не разрешены.</summary>
    public long SameSubject;
    /// <summary>Тот же запрет внутри обмена групп: «англ./IT» и «IT/англ.» в один день — у каждой группы по одному уроку, поэтому мягко.</summary>
    public long SwapSame;
    /// <summary>Два урока предмета в день вразброс.</summary>
    public long Apart;
    /// <summary>Третий и следующие уроки предмета в день.</summary>
    // три урока одного предмета в день — почти ошибка: в одной школе при 2 500 решатель охотно ставил IT 1+3 вместо 2+2
    public long Triple = 30_000;
    /// <summary>Урок, оставшийся без пары.</summary>
    public long Single;
    /// <summary>Пара разорвана большой переменой.</summary>
    public long PairBreak = 20;
    /// <summary>Сдвиг урока с прежнего места (режим минимальных правок).</summary>
    public long Moved;
    public long Position;
    public double Load;
    public long Balance;
    public long HardInRow;
    public long Spread;
    /// <summary>Занятие с обменом групп два дня подряд и три дня подряд.</summary>
    public long SwapNextDay, SwapThreeDays;
    /// <summary>За каждый день, которого не хватает группе схожих предметов, чтобы разойтись по неделе.</summary>
    public long KinSpread;
    public long TeacherGap;
    /// <summary>Лишний за день урок из группы родственных предметов.</summary>
    // лимит в день задаёт сам человек («алгебра + геометрия не больше 2») — нарушать почти так же плохо, как три урока
    public long Kin = 8_000;
    /// <summary>День учителя ради единственного урока.</summary>
    public long ShortDay;
    /// <summary>У класса в день 1–2 урока при обычных 4+: детям ехать в школу ради одного-двух уроков.</summary>
    public long ClassShortDay;
    /// <summary>Каждый день, когда учителю нужно приезжать.</summary>
    public long TeacherDay;
    public long Undesired = 900;

    public static Weights From(SchoolSettings s) => new()
    {
        // предмет, которому в «Предметах» запрещено два урока в день: это прямой запрет, а не пожелание.
        // При 600 он был дешевле любого другого правила, и решатель ставил физкультуру подряд.
        SameSubject = 40_000,
        SwapSame = s.AvoidSameSubjectTwice ? 600 : 0,
        // 600 было мало: в одной школе в 4 из 6 попыток предмет дважды в день вразброс; окно (12 000) по-прежнему дороже
        Apart = s.AvoidSameSubjectTwice ? 6_000 : 60,
        Single = s.PreferPairs ? 170 : 0,
        Position = s.HardSubjectsInMorning ? 2 : 0,
        Uneven = s.BalanceLessonCount ? 2_500 : 0,
        HardLast = s.HardSubjectsInMorning ? 1_200 : 0,
        Load = s.BalanceDailyDifficulty ? 1.5 : 0,
        Balance = s.BalanceLessonCount ? 60 : 0,
        HardInRow = s.AvoidHardInRow ? 10 : 0,
        Spread = s.SpreadSubjectOverWeek ? 25 : 0,
        SwapNextDay = s.SpreadSubjectOverWeek ? 60 : 0,
        KinSpread = s.SpreadSubjectOverWeek ? 150 : 0,
        SwapThreeDays = s.SpreadSubjectOverWeek ? 500 : 0,
        TeacherGap = s.MinimizeTeacherGaps ? 200 : 2,
        ShortDay = s.AvoidShortDays ? 420 : 0,
        ClassShortDay = s.BalanceLessonCount || s.AvoidShortDays ? 6_000 : 0,
        TeacherDay = s.AvoidShortDays ? 50 : 0,
    };
}

/// <summary>Неизменяемая «скомпилированная» модель задачи для решателя и анализатора.</summary>
public sealed class CompiledModel
{
    public required Project Project;
    public int Days, Periods, Slots;
    public List<SchoolClass> Classes = [];
    public List<Teacher> Teachers = [];
    public List<Room> Rooms = [];
    public List<Subject> Subjects = [];
    public List<SubjectGroup> Kins = [];
    public int[] KinMax = [];
    /// <summary>[класс][группа предметов]: часов в неделю.</summary>
    public int[][] KinHours = [];
    /// <summary>В сколько дней хотелось бы разнести группу схожих предметов: пара — один день, одиночный урок — тоже.</summary>
    public int[][] KinDays = [];
    public UnitInfo[] Units = [];
    public int[][] ClassUnits = [];

    public int[] ClassStart = [];
    public int[] ClassMax = [];
    /// <summary>Сколько уроков в день занято у класса каждый день при ровной неделе (часы / дни, вниз).</summary>
    public int[] ClassFull = [];
    public int[] TeacherMax = [];
    public int[][] TeacherAvail = [];
    public int[] RoomCap = [];
    public int[] SubjDifficulty = [];
    /// <summary>[класс][предмет]: правило пар и часов в неделю.</summary>
    public PairRule[][] Pairs = [];
    public int[][] SubjHours = [];
    /// <summary>
    /// [класс][предмет]: под каким предметом считать его повторы. Когда группы меняются («англ. / ІТ» и «ІТ / англ.»),
    /// для класса это одно занятие, и у обоих предметов здесь стоит один и тот же.
    /// </summary>
    public int[][] Same = [];
    /// <summary>[класс][предмет из <see cref="Same"/>]: правило пар, часов в неделю и сколько уроков в день — не много.</summary>
    public PairRule[][] SamePairs = [];
    public int[][] SameHours = [], SameMax = [];
    /// <summary>[класс][предмет из <see cref="Same"/>]: занятие, где группы меняются предметами.</summary>
    public bool[][] Swaps = [];
    /// <summary>После урока p большая перемена.</summary>
    public bool[] LongBreakAfter = [];
    public double[] DayProfile = [];
    public int HardThreshold;
    public required Weights W;

    public Dictionary<(Guid item, int unit), int> UnitByKey = [];
    public Dictionary<Guid, int> ClassIndex = [], TeacherIndex = [], RoomIndex = [], SubjectIndex = [];

    public static CompiledModel Build(Project p, IEnumerable<Placement>? placements = null, bool keepLocked = true)
    {
        var s = p.Settings;
        var m = new CompiledModel
        {
            Project = p,
            Days = Math.Clamp(s.DaysPerWeek, 1, Week.MaxDays),
            Periods = Math.Clamp(s.PeriodsPerDay, 1, Week.MaxPeriods),
            W = Weights.From(s),
            HardThreshold = s.HardDifficultyThreshold,
        };
        m.Slots = m.Days * m.Periods;
        m.DayProfile = Norms.DayProfile(m.Days);

        m.Classes = p.SortedClasses().ToList();
        m.Teachers = p.Teachers.ToList();
        m.Rooms = p.Rooms.ToList();
        m.Subjects = p.Subjects.ToList();
        m.Kins = p.SubjectGroups.ToList();
        m.KinMax = m.Kins.Select(g => Math.Max(1, g.MaxPerDay)).ToArray();
        var kinOf = m.Subjects.Select(x => m.Kins.FindIndex(g => g.Id == x.GroupId)).ToArray();
        for (var i = 0; i < m.Classes.Count; i++) m.ClassIndex[m.Classes[i].Id] = i;
        for (var i = 0; i < m.Teachers.Count; i++) m.TeacherIndex[m.Teachers[i].Id] = i;
        for (var i = 0; i < m.Rooms.Count; i++) m.RoomIndex[m.Rooms[i].Id] = i;
        // аудитории на выбор: набор считается одной «аудиторией» на столько мест, сколько в нём аудиторий;
        // уроки, которые стоят в одной из них, занимают и место в наборе
        var poolOf = new Dictionary<string, int>();
        var pools = new List<(int index, HashSet<int> rooms)>();
        string? PoolKey(CurriculumItem it) => Data.RoomPlan.Choice(p, it) is { } ch ? string.Join(",", ch.Select(id => m.RoomIndex[id]).Order()) : null;
        foreach (var it in p.Curriculum)
        {
            if (PoolKey(it) is not { } key || poolOf.ContainsKey(key)) continue;
            var idx = key.Split(',').Select(int.Parse).ToArray();
            var pool = new Room { Name = string.Join(" / ", idx.Select(i => m.Rooms[i].Name)), Capacity = idx.Sum(i => Math.Max(1, m.Rooms[i].Capacity)) };
            m.Rooms.Add(pool);
            m.RoomIndex[pool.Id] = poolOf[key] = m.Rooms.Count - 1;
            pools.Add((m.Rooms.Count - 1, idx.ToHashSet()));
        }
        for (var i = 0; i < m.Subjects.Count; i++) m.SubjectIndex[m.Subjects[i].Id] = i;

        m.ClassStart = m.Classes.Select(c => Math.Clamp(c.StartPeriod - 1, 0, m.Periods - 1)).ToArray();
        m.ClassMax = m.Classes.Select(c => c.MaxLessonsPerDay <= 0 ? m.Periods : c.MaxLessonsPerDay).ToArray();
        m.TeacherMax = m.Teachers.Select(t => t.MaxLessonsPerDay <= 0 ? m.Periods : t.MaxLessonsPerDay).ToArray();
        m.TeacherAvail = m.Teachers.Select(t =>
        {
            t.NormalizeGrid();
            var a = new int[m.Slots];
            for (var d = 0; d < m.Days; d++)
                for (var per = 0; per < m.Periods; per++)
                    a[d * m.Periods + per] = t.Availability[d][per];
            return a;
        }).ToArray();
        m.RoomCap = m.Rooms.Select(r => Math.Max(1, r.Capacity)).ToArray();
        m.SubjDifficulty = m.Subjects.Select(x => Math.Clamp(x.Difficulty, 1, 13)).ToArray();
        m.LongBreakAfter = Enumerable.Range(0, m.Periods).Select(i =>
            i + 1 < s.Bells.Count && BellTime.Minutes(s.Bells[i].End) is { } e && BellTime.Minutes(s.Bells[i + 1].Start) is { } st && st - e >= 30).ToArray();
        m.Pairs = m.Classes.Select(_ => new PairRule[m.Subjects.Count]).ToArray();
        m.SubjHours = m.Classes.Select(_ => new int[m.Subjects.Count]).ToArray();
        m.KinHours = m.Classes.Select(_ => new int[m.Kins.Count]).ToArray();

        var placementMap = new Dictionary<(Guid, int), Placement>();
        if (placements != null)
            foreach (var pl in placements)
                placementMap[(pl.ItemId, pl.Unit)] = pl;

        // общие уроки: одна единица на несколько классов; строка, которая разошлась с остальными, живёт сама по себе
        var joints = p.Curriculum.Where(x => x.JointId != null && m.ClassIndex.ContainsKey(x.ClassId) && x.HoursPerWeek > 0)
            .GroupBy(x => x.JointId!.Value).ToDictionary(g => g.Key, g =>
            {
                var list = g.DistinctBy(x => x.ClassId).OrderBy(x => m.ClassIndex[x.ClassId]).ToList();
                return list.Where(x => x.SubjectId == list[0].SubjectId && x.HoursPerWeek == list[0].HoursPerWeek && x.UnitCount == list[0].UnitCount).ToArray();
            });

        // уроки разных классов в одно время: у каждого класса свой предмет, учитель и аудитория
        var syncs = p.Curriculum.Where(x => x.SyncId != null && x.JointId is null && m.ClassIndex.ContainsKey(x.ClassId) && x.HoursPerWeek > 0 && m.SubjectIndex.ContainsKey(x.SubjectId))
            .GroupBy(x => x.SyncId!.Value).ToDictionary(g => g.Key, g =>
            {
                var list = g.DistinctBy(x => x.ClassId).OrderBy(x => m.ClassIndex[x.ClassId]).ToList();
                return list.Where(x => x.HoursPerWeek == list[0].HoursPerWeek && x.UnitCount == list[0].UnitCount).ToArray();
            });

        var units = new List<UnitInfo>();
        var kinHours2 = m.Classes.Select(_ => new int[m.Kins.Count]).ToArray();
        // что известно об уроке одной строки плана
        UnitInfo Part(CurriculumItem it)
        {
            var subj = m.Subjects[m.SubjectIndex[it.SubjectId]];
            var si = m.SubjectIndex[subj.Id];
            var ui = new UnitInfo { Item = it, Class = m.ClassIndex[it.ClassId], Subject = si, Difficulty = m.SubjDifficulty[si] };
            var teachers = new List<int>();
            if (subj.ByDay)
                ui.DayTeachers = Enumerable.Range(0, m.Days)
                    .Select(d => subj.DayTeacherIds[d] is { } g && m.TeacherIndex.TryGetValue(g, out var x) ? x : -1).ToArray();
            else if (p.FindTeacher(it.TeacherId) is { } t1) teachers.Add(m.TeacherIndex[t1.Id]);
            var rooms = new List<int>();
            if (Export.TimetableBuilder.ResolveRoom(p, it, 1) is { } rr1 && m.RoomIndex.TryGetValue(rr1, out var ri1)) rooms.Add(ri1);
            if (it.IsSplit && !subj.ByDay)
            {
                if (p.FindTeacher(it.Group2TeacherId) is { } t2 && !teachers.Contains(m.TeacherIndex[t2.Id])) teachers.Add(m.TeacherIndex[t2.Id]);
                if (p.FindSubject(it.Group2SubjectId) is { } subj2 && m.SubjectIndex.TryGetValue(subj2.Id, out var si2))
                {
                    ui.Subject2 = si2;
                    ui.Difficulty = Math.Max(ui.Difficulty, m.SubjDifficulty[si2]);
                }
                if (Export.TimetableBuilder.ResolveRoom(p, it, 2) is { } rr2 && m.RoomIndex.TryGetValue(rr2, out var ri2) && !rooms.Contains(ri2)) rooms.Add(ri2);
            }
            if (PoolKey(it) is { } pk) rooms.Add(poolOf[pk]);
            foreach (var (pi, set) in pools) if (!rooms.Contains(pi) && rooms.Any(set.Contains)) rooms.Add(pi);
            ui.Kin = kinOf[si];
            ui.Kin2 = ui.Subject2 >= 0 && it.IsSplit ? kinOf[ui.Subject2] : ui.Kin;
            ui.Teachers = teachers.ToArray();
            ui.Rooms = rooms.ToArray();
            ui.AffectedTeachers = ui.DayTeachers is null ? ui.Teachers : ui.DayTeachers.Where(x => x >= 0).Distinct().ToArray();
            return ui;
        }
        foreach (var it in p.Curriculum)
        {
            if (it.HoursPerWeek <= 0) continue;
            if (!m.ClassIndex.TryGetValue(it.ClassId, out var ci)) continue;
            if (!m.SubjectIndex.TryGetValue(it.SubjectId, out var si)) continue;
            var cls = m.Classes[ci];
            var subj = m.Subjects[si];

            m.SubjHours[ci][si] += it.HoursPerWeek;
            var rule = it.DoubleLessons == 0 || it.IsAutoPairs && (cls.Grade <= 4 || !subj.AllowTwicePerDay) ? PairRule.Never
                : it.IsAutoPairs && s.PreferPairs ? PairRule.Wanted : PairRule.Allowed;
            if (rule > m.Pairs[ci][si]) m.Pairs[ci][si] = rule;

            CurriculumItem[] members = it.JointId is { } jid && joints.TryGetValue(jid, out var js) && js.Contains(it) ? js
                : it.SyncId is { } sid && syncs.TryGetValue(sid, out var ss) && ss.Contains(it) ? ss : [it];
            var info = Part(it);
            var (kin, kin2) = (info.Kin, info.Kin2);
            if (kin >= 0) m.KinHours[ci][kin] += it.HoursPerWeek;
            if (kin2 >= 0) kinHours2[ci][kin2] += it.HoursPerWeek;
            if (members[0] != it) continue; // урок уже описан строкой первого класса

            // у одновременных уроков учителя и аудитории всех классов вместе, а предмет — у каждого свой
            var sync = members.Length > 1 && it.JointId is null;
            var first = sync ? members.Select(Part).ToArray() : null;
            var teachers = sync ? first!.SelectMany(x => x.Teachers).Distinct().ToList() : info.Teachers.ToList();
            var rooms = sync ? first!.SelectMany(x => x.Rooms).Distinct().ToList() : info.Rooms.ToList();
            var dayTeachers = info.DayTeachers;
            var s2 = info.Subject2;
            var diff = info.Difficulty;
            for (var u = 0; u < it.UnitCount; u++)
            {
                var parts = sync ? members.Select(Part).ToArray() : null;
                var ui = new UnitInfo
                {
                    Index = units.Count,
                    Item = it,
                    UnitNo = u,
                    Length = it.UnitLength(u),
                    Class = ci,
                    Classes = members.Select(x => m.ClassIndex[x.ClassId]).ToArray(),
                    Items = members,
                    Kin = kin, Kin2 = kin2,
                    Teachers = teachers.ToArray(),
                    DayTeachers = dayTeachers,
                    AffectedTeachers = sync ? parts!.SelectMany(x => x.AffectedTeachers).Distinct().ToArray()
                        : dayTeachers is null ? teachers.ToArray() : dayTeachers.Where(x => x >= 0).Distinct().ToArray(),
                    Parts = parts,
                    Rooms = rooms.ToArray(),
                    Subject = si,
                    Subject2 = s2,
                    Difficulty = diff,
                };
                m.BuildDomain(ui);
                foreach (var x in parts ?? [])
                    (x.Index, x.UnitNo, x.Length, x.Classes, x.Items, x.Domain, x.DomainMask) = (ui.Index, u, ui.Length, [x.Class], [x.Item], ui.Domain, ui.DomainMask);
                if (members.Select(x => placementMap.GetValueOrDefault((x.Id, u))).FirstOrDefault(x => x != null) is { } pl && pl.Length == ui.Length &&
                    pl.Day >= 0 && pl.Day < m.Days && pl.Period >= 0 && pl.Period + ui.Length <= m.Periods)
                {
                    ui.InitialSlot = pl.Day * m.Periods + pl.Period;
                    ui.Locked = keepLocked && pl.Locked;
                }
                units.Add(ui);
                foreach (var x in members) m.UnitByKey[(x.Id, u)] = ui.Index;
            }
        }
        for (var c = 0; c < m.Classes.Count; c++)
            for (var g = 0; g < m.Kins.Count; g++) m.KinHours[c][g] = Math.Max(m.KinHours[c][g], kinHours2[c][g]);
        m.Units = units.ToArray();
        // алгебра 3 + геометрия 3 с парами: пара и урок у каждой — 4 дня, а не 3 с «алгебра + геометрия» в один
        m.KinDays = m.Classes.Select((_, c) => Enumerable.Range(0, m.Kins.Count).Select(g => Math.Min(m.Days,
            Enumerable.Range(0, m.Subjects.Count).Where(s => kinOf[s] == g).Sum(s => m.Pairs[c][s] == PairRule.Wanted ? (m.SubjHours[c][s] + 1) / 2 : m.SubjHours[c][s]))).ToArray()).ToArray();
        m.JoinSwaps();
        m.ClassFull = m.Classes.Select((_, c) => m.Units.Where(u => u.Classes.Contains(c)).Sum(u => u.Length) / m.Days).ToArray();
        m.ClassUnits = Enumerable.Range(0, m.Classes.Count)
            .Select(c => m.Units.Where(u => u.Classes.Contains(c)).Select(u => u.Index).ToArray()).ToArray();
        return m;
    }

    /// <summary>Находит предметы, которыми группы класса меняются, и объединяет их счёт.</summary>
    private void JoinSwaps()
    {
        Same = Classes.Select(_ => Enumerable.Range(0, Subjects.Count).ToArray()).ToArray();
        Swaps = Classes.Select(_ => new bool[Subjects.Count]).ToArray();
        foreach (var whole in Units)
            foreach (var c in whole.Classes)
            {
                var ui = whole.For(c);
                if (ui.Subject2 < 0 || ui.Subject2 == ui.Subject) continue;
                // обмен — только когда второй предмет и сам стоит в плане класса, а не просто идёт параллельно
                if (SubjHours[c][ui.Subject2] == 0) continue;
                int a = Same[c][ui.Subject], b = Same[c][ui.Subject2];
                for (var s = 0; s < Same[c].Length; s++) if (Same[c][s] == b) Same[c][s] = a;
            }
        SamePairs = Pairs.Select(x => x.ToArray()).ToArray();
        SameHours = SubjHours.Select(x => x.ToArray()).ToArray();
        SameMax = Classes.Select(_ => Enumerable.Repeat(2, Subjects.Count).ToArray()).ToArray();
        for (var c = 0; c < Classes.Count; c++)
            foreach (var g in Enumerable.Range(0, Subjects.Count).GroupBy(s => Same[c][s]).Where(g => g.Count() > 1))
            {
                Swaps[c][g.Key] = true;
                SameHours[c][g.Key] = g.Sum(s => SubjHours[c][s]);
                SamePairs[c][g.Key] = g.Any(s => Pairs[c][s] == PairRule.Wanted) ? PairRule.Wanted : PairRule.Allowed;
                SameMax[c][g.Key] = Math.Max(2, (SameHours[c][g.Key] + Days - 1) / Days);
            }
    }

    private void BuildDomain(UnitInfo ui)
    {
        var list = new List<int>();
        var fallback = new List<int>();
        var start = ui.Classes.Max(c => ClassStart[c]);
        for (var d = 0; d < Days; d++)
        {
            var dayTeacher = ui.DayTeachers is null ? -1 : ui.DayTeachers[d];
            for (var per = start; per + ui.Length <= Periods; per++)
            {
                var slot = d * Periods + per;
                fallback.Add(slot);
                var ok = true;
                foreach (var t in ui.Teachers)
                    for (var k = 0; k < ui.Length && ok; k++)
                        if (TeacherAvail[t][slot + k] == (int)SlotState.Unavailable) ok = false;
                if (ui.DayTeachers != null)
                {
                    if (dayTeacher < 0) ok = false; // в этот день некому вести
                    else
                        for (var k = 0; k < ui.Length && ok; k++)
                            if (TeacherAvail[dayTeacher][slot + k] == (int)SlotState.Unavailable) ok = false;
                }
                if (ok) list.Add(slot);
            }
        }
        ui.Domain = (list.Count > 0 ? list : fallback).ToArray();
        ui.DomainMask = new bool[Slots];
        foreach (var x in ui.Domain) ui.DomainMask[x] = true;
    }

    /// <summary>Ведёт ли учитель этот урок, если он стоит в указанный день (для «по дням» — ответственный дня).</summary>
    public bool Teaches(UnitInfo u, int teacher, int day) =>
        u.DayTeachers is { } dt ? day >= 0 && day < dt.Length && dt[day] == teacher : Array.IndexOf(u.Teachers, teacher) >= 0;

    /// <summary>Ограничивает, какие уроки и в какие дни можно двигать (для «Підлаштувати»).</summary>
    public void Restrict(Func<UnitInfo, bool> canMove, HashSet<int>? days)
    {
        foreach (var ui in Units)
        {
            if (ui.Locked) continue;
            var outside = days != null && ui.InitialSlot >= 0 && !days.Contains(ui.InitialSlot / Periods);
            if (ui.InitialSlot >= 0 && (outside || !canMove(ui))) { ui.Locked = true; continue; }
            if (days is null) continue;
            var allowed = ui.Domain.Where(x => days.Contains(x / Periods)).ToArray();
            if (allowed.Length == 0) continue;
            ui.Domain = allowed;
            ui.DomainMask = new bool[Slots];
            foreach (var x in allowed) ui.DomainMask[x] = true;
        }
    }

    /// <summary>«9А» или «9А + 9Б».</summary>
    public string ClassNames(UnitInfo u) => string.Join(" + ", u.Classes.Select(c => Classes[c].Name));

    /// <summary>«9А IT + 9Б Англ. м.» у одновременных уроков, иначе классы и предмет.</summary>
    public string UnitLabel(UnitInfo u) => u.IsSync
        ? string.Join(" + ", u.Classes.Select(c => Classes[c].Name + " " + Subjects[u.For(c).Subject].Display))
        : ClassNames(u) + " " + Subjects[u.Subject].Display;

    public string UnitTitle(UnitInfo u)
    {
        if (u.IsSync) return string.Join(" + ", u.Parts!.Select(UnitTitle).Distinct());
        var s = Subjects[u.Subject].Name;
        if (u.Subject2 >= 0 && u.Subject2 != u.Subject) s += " / " + Subjects[u.Subject2].Name;
        return s;
    }

    public string TeacherNames(UnitInfo u, int day = -1)
    {
        if (u.DayTeachers is { } dt)
            return day >= 0 && day < dt.Length && dt[day] >= 0 ? Teachers[dt[day]].Display : L.T("за днем тижня");
        return u.Teachers.Length == 0 ? L.T("без учителя") : string.Join(", ", u.Teachers.Select(t => Teachers[t].Display));
    }
}
