using ScheduleCreator.Core.Models;

namespace ScheduleCreator.Core.Data;

/// <summary>Автоматическое назначение учителей на строки учебного плана с учётом нагрузки.</summary>
public static class TeacherAssigner
{
    private static readonly (string key, string dept)[] Departments =
    [
        ("виховн", "homeroom"), ("class hour", "homeroom"),
        ("литературное чтение", "rus"), ("русск", "rus"), ("литератур", "rus"),
        ("вероятн", "math"), ("алгебр", "math"), ("геометр", "math"), ("математ", "math"),
        ("истори", "hist"), ("обществ", "hist"), ("право", "hist"),
        ("иностран", "lang"), ("англ", "lang"), ("немец", "lang"), ("француз", "lang"),
        ("физическая культура", "pe"), ("физкульт", "pe"), ("физ-ра", "pe"),
        ("физик", "phys"), ("астроном", "phys"),
        ("информат", "inf"), ("хими", "chem"), ("биолог", "bio"), ("географ", "geo"),
        ("музык", "music"), ("изо", "art"), ("изобраз", "art"), ("технолог", "tech"), ("труд", "tech"),
        ("обзр", "obzr"), ("обж", "obzr"), ("проект", "rus"),
        // українською
        ("літературне читання", "rus"), ("українськ", "rus"), ("літератур", "rus"),
        ("ймовірн", "math"), ("істор", "hist"), ("суспільств", "hist"), ("громадян", "hist"),
        ("іноземн", "lang"), ("німец", "lang"),
        ("фізична культура", "pe"), ("фізкульт", "pe"), ("фізик", "phys"),
        ("хімі", "chem"), ("біолог", "bio"), ("музик", "music"), ("образотвор", "art"), ("мистецтв", "art"),
        ("трудов", "tech"), ("захист україни", "obzr"), ("досліджую", "prim"),
        ("виховн", "homeroom"), ("class hour", "homeroom"), ("homeroom", "homeroom"),
        ("пізнаємо природу", "bio"), ("природ", "bio"), ("здоров", "obzr"), ("health", "obzr"), ("nature", "bio"),
        // english
        ("ukrainian", "rus"), ("reading", "rus"), ("literature", "rus"), ("english", "lang"),
        ("probability", "math"), ("statistic", "math"), ("algebra", "math"), ("geometry", "math"), ("math", "math"),
        ("history", "hist"), ("social", "hist"), ("civics", "hist"), ("law", "hist"),
        ("foreign", "lang"), ("german", "lang"), ("french", "lang"), ("spanish", "lang"),
        ("physical education", "pe"), ("p.e.", "pe"), ("physics", "phys"), ("astronomy", "phys"),
        ("computer", "inf"), ("informatics", "inf"), ("computing", "inf"), ("chemistry", "chem"), ("biology", "bio"), ("geography", "geo"),
        ("music", "music"), ("fine art", "art"), ("arts", "art"), ("technology", "tech"), ("crafts", "tech"), ("design", "tech"), ("safety", "obzr"), ("project", "rus"),
    ];

    private static readonly HashSet<string> SpecialistsInPrimary = ["lang", "music", "pe"];

    public static string Department(Subject s)
    {
        var n = s.Name.ToLowerInvariant();
        foreach (var (key, dept) in Departments)
            if (n.Contains(key)) return dept;
        return "s:" + s.Id;
    }

    public static bool IsHomeroom(Subject s) => Department(s) == "homeroom";

    /// <summary>Что получилось при автоназначении: заполненные строки и то, для чего учителя не нашлось.</summary>
    public sealed record AssignResult(List<CurriculumItem> Filled, List<string> Missing);

    /// <summary>
    /// Заполняет строки без учителя у выбранных классов: сначала кто ведёт этот предмет в параллели, затем в ближайших
    /// классах, затем те, у кого предмет отмечен. Уже назначенных учителей не меняет, новых не создаёт.
    /// </summary>
    public static AssignResult AssignClasses(Project p, IEnumerable<Guid> classIds)
    {
        var ids = classIds.ToHashSet();
        var filled = new List<CurriculumItem>();
        var missing = new List<string>();
        foreach (var it in p.Curriculum.Where(x => ids.Contains(x.ClassId)).OrderByDescending(x => x.HoursPerWeek).ToList())
        {
            var s = p.FindSubject(it.SubjectId);
            var c = p.FindClass(it.ClassId);
            if (s is null || c is null || s.ByDay) continue;
            var changed = false;
            if (it.TeacherId is null)
            {
                it.TeacherId = IsHomeroom(s) && c.ClassTeacherId != null ? c.ClassTeacherId : Choose(p, it, s, c, it.IsSplit ? it.Group2TeacherId : null, false);
                if (it.TeacherId is null) missing.Add(s.Name);
                else changed = true;
            }
            if (it.IsSplit && it.Group2TeacherId is null)
            {
                var s2 = p.FindSubject(it.Group2SubjectId) ?? s;
                it.Group2TeacherId = Choose(p, it, s2, c, it.TeacherId, true);
                if (it.Group2TeacherId is null) missing.Add(s2.Name + L.T(" (2 гр.)"));
                else changed = true;
            }
            if (changed) filled.Add(it);
        }
        return new AssignResult(filled, missing.Distinct().ToList());
    }

    private static Guid? Choose(Project p, CurriculumItem it, Subject s, SchoolClass c, Guid? exclude, bool second)
    {
        // кто ведёт предмет в других классах и насколько близок класс
        var near = new Dictionary<Guid, int>();
        foreach (var x in p.Curriculum)
        {
            if (x == it || p.FindClass(x.ClassId) is not { } cls) continue;
            var distance = cls.Grade == c.Grade ? 0 : Math.Abs(cls.Grade - c.Grade);
            void Consider(Guid? t, Guid subjectId, int extra)
            {
                if (t is not { } g || g == exclude || subjectId != s.Id) return;
                near[g] = Math.Min(near.GetValueOrDefault(g, int.MaxValue), distance * 2 + extra);
            }
            Consider(x.TeacherId, x.SubjectId, second && x.IsSplit ? 1 : 0);
            if (x.IsSplit) Consider(x.Group2TeacherId, x.Group2SubjectId ?? x.SubjectId, second ? 0 : 1);
        }
        foreach (var t in p.Teachers)
            if (t.Id != exclude && t.Teaches(s.Id)) near.TryAdd(t.Id, 1000);
        var days = p.Settings.DaysPerWeek;
        var periods = p.Settings.PeriodsPerDay;
        return near
            .Select(kv => (t: p.FindTeacher(kv.Key), rank: kv.Value)).Where(x => x.t != null)
            .Select(x => (t: x.t!, x.rank, load: p.TeacherHours(x.t!.Id)))
            .Where(x => x.load + it.HoursPerWeek <= Engine.Validator.FreeSlots(x.t, days, periods, x.t.MaxLessonsPerDay))
            .OrderBy(x => x.rank / 2 * 2).ThenBy(x => x.load).ThenBy(x => x.rank)
            .Select(x => (Guid?)x.t.Id).FirstOrDefault();
    }

    private static bool IsPrimaryClassTeacherSubject(Subject s, SchoolClass c) =>
        (c.Grade <= 4 && !SpecialistsInPrimary.Contains(Department(s))) || Department(s) == "homeroom";

    /// <summary>
    /// Назначает учителей строкам плана без учителя.
    /// createMissing — создавать новых учителей («Вакансия …»), если подходящих нет.
    /// </summary>
    public static int Assign(Project p, bool createMissing, int maxLoad = 26, IList<string>? namePool = null)
    {
        var load = p.Teachers.ToDictionary(t => t.Id, t => p.TeacherHours(t.Id));
        var depts = p.Teachers.ToDictionary(t => t.Id, _ => new HashSet<string>());
        foreach (var it in p.Curriculum)
        {
            var s = p.FindSubject(it.SubjectId);
            var c = p.FindClass(it.ClassId);
            if (s is null || c is null) continue;
            if (IsPrimaryClassTeacherSubject(s, c)) continue;
            var d = Department(s);
            if (it.TeacherId is { } t1 && depts.TryGetValue(t1, out var set1)) set1.Add(d);
            if (it.IsSplit)
            {
                var d2 = Department(p.FindSubject(it.Group2SubjectId) ?? s);
                if (it.Group2TeacherId is { } t2 && depts.TryGetValue(t2, out var set2)) set2.Add(d2);
            }
        }

        var nameIdx = 0;
        var assigned = 0;

        Teacher CreateTeacher(string deptTitle)
        {
            string full;
            if (namePool != null && nameIdx < namePool.Count) full = namePool[nameIdx++];
            else full = L.F("Вакансия ({0}) {1}", deptTitle, p.Teachers.Count + 1);
            var t = new Teacher { FullName = full, ShortName = namePool != null ? Teacher.MakeShort(full) : full };
            p.Teachers.Add(t);
            load[t.Id] = 0;
            depts[t.Id] = [];
            return t;
        }

        Guid? Pick(CurriculumItem it, Subject s, SchoolClass c, Guid? exclude)
        {
            var dept = Department(s);
            var hours = it.HoursPerWeek;
            // 1) тот, кто уже ведёт предметы этой кафедры в этом классе
            var sameClass = p.Curriculum
                .Where(x => x.ClassId == c.Id && x != it)
                .SelectMany(x =>
                {
                    var list = new List<(Guid? t, Subject? s)> { (x.TeacherId, p.FindSubject(x.SubjectId)) };
                    if (x.IsSplit) list.Add((x.Group2TeacherId, p.FindSubject(x.Group2SubjectId) ?? p.FindSubject(x.SubjectId)));
                    return list;
                })
                .Where(x => x.t is not null && x.t != exclude && x.s is not null && Department(x.s) == dept)
                .Select(x => x.t!.Value)
                .Distinct()
                .Where(t => load.GetValueOrDefault(t) + hours <= maxLoad)
                .ToList();
            if (sameClass.Count > 0) return sameClass.OrderBy(t => load[t]).First();

            // 2) любой учитель кафедры с запасом нагрузки
            var dep = depts.Where(kv => kv.Value.Contains(dept) && kv.Key != exclude)
                .Select(kv => kv.Key)
                .Where(t => load[t] + hours <= maxLoad)
                .OrderBy(t => load[t])
                .ToList();
            if (dep.Count > 0) return dep[0];

            if (createMissing)
            {
                var t = CreateTeacher(s.Name);
                depts[t.Id].Add(dept);
                return t.Id;
            }

            // 3) перегруженный учитель кафедры — лучше, чем никого
            var any = depts.Where(kv => kv.Value.Contains(dept) && kv.Key != exclude)
                .Select(kv => kv.Key).OrderBy(t => load[t]).ToList();
            return any.Count > 0 ? any[0] : null;
        }

        foreach (var it in p.Curriculum.OrderByDescending(x => x.HoursPerWeek).ToList())
        {
            var s = p.FindSubject(it.SubjectId);
            var c = p.FindClass(it.ClassId);
            if (s is null || c is null) continue;

            if (it.TeacherId is null)
            {
                Guid? t;
                if (IsPrimaryClassTeacherSubject(s, c))
                {
                    t = c.ClassTeacherId;
                    if (t is null && c.Grade >= 5)
                    {
                        // виховна година: класним керівником стає вчитель, що має найбільше годин у класі
                        var busy = p.Classes.Where(x => x.ClassTeacherId != null).Select(x => x.ClassTeacherId!.Value).ToHashSet();
                        t = p.Curriculum.Where(x => x.ClassId == c.Id && x.TeacherId != null && x != it)
                            .GroupBy(x => x.TeacherId!.Value)
                            .Where(g => load.GetValueOrDefault(g.Key) + it.HoursPerWeek <= maxLoad)
                            .OrderBy(g => busy.Contains(g.Key))
                            .ThenByDescending(g => g.Sum(x => x.HoursPerWeek))
                            .Select(g => (Guid?)g.Key).FirstOrDefault();
                        if (t != null) c.ClassTeacherId = t;
                    }
                    if (t is null && createMissing)
                    {
                        var nt = CreateTeacher(L.T("нач. классы"));
                        c.ClassTeacherId = nt.Id;
                        t = nt.Id;
                    }
                }
                else t = Pick(it, s, c, it.IsSplit ? it.Group2TeacherId : null);

                if (t is { } tv)
                {
                    it.TeacherId = tv;
                    load[tv] = load.GetValueOrDefault(tv) + it.HoursPerWeek;
                    if (!IsPrimaryClassTeacherSubject(s, c)) depts[tv].Add(Department(s));
                    assigned++;
                }
            }

            if (it.IsSplit && it.Group2TeacherId is null)
            {
                var s2 = p.FindSubject(it.Group2SubjectId) ?? s;
                var t = Pick(it, s2, c, it.TeacherId);
                if (t is { } tv)
                {
                    it.Group2TeacherId = tv;
                    load[tv] = load.GetValueOrDefault(tv) + it.HoursPerWeek;
                    depts[tv].Add(Department(s2));
                    assigned++;
                }
            }
        }
        return assigned;
    }
}
