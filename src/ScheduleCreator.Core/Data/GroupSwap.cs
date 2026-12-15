using ScheduleCreator.Core.Models;

namespace ScheduleCreator.Core.Data;

/// <summary>
/// «Групи міняються предметами»: пока 1 группа на предмете А, 2 группа на Б, потом наоборот; группы могут быть
/// смешаны из нескольких классов. В плане это несколько строк с одним <see cref="CurriculumItem.SwapId"/>:
/// А/Б и Б/А по min(часов), остаток — А/А (обе группы на А, у каждой свой учитель) или Б всем классом.
/// </summary>
public sealed class SwapSpec
{
    public Guid? Id;
    public Guid? A, B;
    public int HoursA = 1, HoursB = 1;
    /// <summary>А у 1 и 2 группы; Б у 1 группы (TeacherB) и у 2 группы (TeacherB2 — обычно тот же учитель).</summary>
    public Guid? TeacherA1, RoomA1, TeacherA2, RoomA2, TeacherB, RoomB, TeacherB2, RoomB2;
    /// <summary>Классы, чьи группы смешаны (первый — тот, откуда открыли).</summary>
    public List<Guid> Classes = [];

    /// <summary>У обеих групп один учитель предмета: лишние часы этого предмета — всем классом (каждый класс отдельно).</summary>
    public bool OneA => TeacherA1 == TeacherA2;
    public bool OneB => TeacherB2 is null || TeacherB2 == TeacherB;

    public SwapSpec Copy() => (SwapSpec)MemberwiseClone() is var c ? WithClasses(c, [.. Classes]) : this;
    private static SwapSpec WithClasses(SwapSpec c, List<Guid> list) { c.Classes = list; return c; }
}

public static class GroupSwap
{
    /// <summary>Строки набора: (1 группа, 2 группа или null — весь класс, часов).</summary>
    public static List<(Guid a, Guid? b, int hours)> Rows(SwapSpec s) => Rows(s.A!.Value, s.B!.Value, s.HoursA, s.HoursB, s.OneA, s.OneB);

    /// <summary>Лишние часы предмета: у групп разные учителя — обе группы в одно время (А/А), один учитель — весь класс.</summary>
    public static List<(Guid a, Guid? b, int hours)> Rows(Guid a, Guid b, int hoursA, int hoursB, bool oneA = false, bool oneB = true)
    {
        var n = Math.Min(hoursA, hoursB);
        var list = new List<(Guid, Guid?, int)>();
        if (n > 0) { list.Add((a, b, n)); list.Add((b, a, n)); }
        if (hoursA > n) list.Add((a, oneA ? null : a, hoursA - n));
        if (hoursB > n) list.Add((b, oneB ? null : b, hoursB - n));
        return list;
    }

    /// <summary>Наборы обмена, в которых участвует класс.</summary>
    public static List<SwapSpec> Of(Project p, Guid classId) =>
        p.Curriculum.Where(x => x.ClassId == classId && x.SwapId != null).Select(x => x.SwapId!.Value).Distinct()
            .Select(id => Read(p, id, classId)).OfType<SwapSpec>().ToList();

    /// <summary>Настройки набора глазами класса.</summary>
    public static SwapSpec? Read(Project p, Guid id, Guid classId)
    {
        var rows = p.Curriculum.Where(x => x.ClassId == classId && x.SwapId == id).ToList();
        var ab = rows.FirstOrDefault(x => x.IsSplit && x.Group2SubjectId is { } g && g != x.SubjectId);
        if (ab is null) return null;
        // лишние часы одного из предметов: обе группы сразу или весь класс; этот предмет и считаем А
        var aa = rows.FirstOrDefault(x => x.IsSplit && x.Group2SubjectId == x.SubjectId) ?? rows.FirstOrDefault(x => !x.IsSplit);
        CurriculumItem? bOnly = null;
        var a = aa?.SubjectId ?? ab.SubjectId;
        var b = a == ab.SubjectId ? ab.Group2SubjectId!.Value : ab.SubjectId;
        var first = rows.FirstOrDefault(x => x.IsSplit && x.SubjectId == a && x.Group2SubjectId == b) ?? ab;
        var back = rows.FirstOrDefault(x => x.IsSplit && x.SubjectId == b && x.Group2SubjectId == a);
        var n = first.HoursPerWeek;
        return new SwapSpec
        {
            Id = id, A = a, B = b,
            HoursA = n + (aa?.HoursPerWeek ?? 0), HoursB = n + (bOnly?.HoursPerWeek ?? 0),
            TeacherA1 = first.SubjectId == a ? first.TeacherId : first.Group2TeacherId,
            RoomA1 = first.SubjectId == a ? first.RoomId : first.Group2RoomId,
            // Б: у 1 группы — в строке «Б/А», у 2 группы — в строке «А/Б»
            TeacherB = back?.TeacherId ?? bOnly?.TeacherId ?? first.Group2TeacherId,
            RoomB = back?.RoomId ?? bOnly?.RoomId ?? first.Group2RoomId,
            TeacherB2 = first.Group2TeacherId,
            RoomB2 = first.Group2RoomId,
            TeacherA2 = back?.Group2TeacherId ?? aa?.Group2TeacherId,
            RoomA2 = back?.Group2RoomId ?? aa?.Group2RoomId,
            Classes = [classId, .. p.JointItems(first).Select(x => x.ClassId).Where(c => c != classId)],
        };
    }

    /// <summary>Заготовка из строки «А / Б» с группами: часы, учителя, параллельный класс.</summary>
    public static SwapSpec FromRow(Project p, CurriculumItem it)
    {
        var cls = p.FindClass(it.ClassId);
        var own = p.Curriculum.Where(x => x.ClassId == it.ClassId).ToList();
        int Hours(Guid? s) => own.Where(x => x.SubjectId == s).Sum(x => x.HoursPerWeek);
        Guid? Room(Guid? subject, Guid? teacher) => teacher is null ? null :
            RoomPlan.Slots(p).Where(x => x.SubjectId == subject && x.TeacherId == teacher && x.Room != null).Select(x => x.Room).FirstOrDefault();
        var (a, b) = (it.SubjectId, it.Group2SubjectId);
        // учитель 2 группы по А: из этого класса, из параллели, иначе любой, кто ведёт предмет
        var t2 = own.Where(x => x.IsSplit && x.Group2SubjectId == a && x.Group2TeacherId != it.TeacherId).Select(x => x.Group2TeacherId).FirstOrDefault(t => t != null)
                 ?? p.Curriculum.Where(x => x.ClassId != it.ClassId && p.FindClass(x.ClassId)?.Grade == cls?.Grade)
                     .Select(x => x.SubjectId == a ? x.TeacherId : x.IsSplit && x.Group2SubjectId == a ? x.Group2TeacherId : null).FirstOrDefault(t => t != null && t != it.TeacherId)
                 ?? p.Teachers.Where(t => t.Id != it.TeacherId && t.Teaches(a)).Select(t => (Guid?)t.Id).FirstOrDefault();
        return new SwapSpec
        {
            A = a, B = b,
            HoursA = Math.Max(1, Hours(a)), HoursB = Math.Max(1, Hours(b)),
            TeacherA1 = it.TeacherId, RoomA1 = it.RoomId ?? Room(a, it.TeacherId),
            TeacherB = it.Group2TeacherId, RoomB = it.Group2RoomId ?? Room(b, it.Group2TeacherId),
            TeacherB2 = it.Group2TeacherId, RoomB2 = it.Group2RoomId ?? Room(b, it.Group2TeacherId),
            TeacherA2 = t2, RoomA2 = Room(a, t2),
            Classes = [it.ClassId, .. p.SortedClasses().Where(c => c.Id != it.ClassId && c.Grade == cls?.Grade).Select(c => c.Id)],
        };
    }

    /// <summary>
    /// Записывает набор в план. Строки, которые остались того же вида, правятся на месте (расписание у них сохраняется);
    /// лишние удаляются через <paramref name="delete"/>, недостающие добавляются. Старые строки А и Б этих классов
    /// (не из набора) заменяются. Классы, убранные из набора, получают такой же обмен, но без смешивания.
    /// </summary>
    public static Guid Apply(Project p, SwapSpec s, Action<CurriculumItem> delete, CurriculumItem? near = null)
    {
        if (s.A is not { } a || s.B is not { } b || a == b) throw new ArgumentException("subjects");
        var id = s.Id ?? Guid.NewGuid();
        var classes = s.Classes.Distinct().Where(c => p.FindClass(c) != null).ToList();
        var before = p.Curriculum.Where(x => x.SwapId == id).Select(x => x.ClassId).Distinct().ToList();
        var existing = p.Curriculum.Where(x => x.SwapId == id && classes.Contains(x.ClassId)).ToList();
        // прежние отдельные строки этих двух предметов — их заменит набор
        var loose = p.Curriculum.Where(x => x.SwapId is null && classes.Contains(x.ClassId) && (x.SubjectId == a || x.SubjectId == b)
                                            && (!x.IsSplit || x.Group2SubjectId is null || x.Group2SubjectId == a || x.Group2SubjectId == b)).ToList();
        var index = near is null ? -1 : p.Curriculum.IndexOf(near);
        var keep = new HashSet<CurriculumItem>();
        foreach (var (s1, s2, h) in Rows(s))
        {
            var rows = classes.Select(c => existing.FirstOrDefault(x => x.ClassId == c && !keep.Contains(x) && x.SubjectId == s1
                                                                       && (s2 is null ? !x.IsSplit : x.IsSplit && x.Group2SubjectId == s2))).ToList();
            // весь класс — каждый класс отдельно; группы — смешаны общим уроком
            Guid? joint = classes.Count < 2 || s2 is null ? null
                : rows.All(r => r != null) && rows.Select(r => r!.JointId).Distinct().Count() == 1 && rows[0]!.JointId != null ? rows[0]!.JointId : Guid.NewGuid();
            for (var i = 0; i < classes.Count; i++)
            {
                var row = rows[i];
                if (row is null)
                {
                    row = new CurriculumItem { ClassId = classes[i], DoubleLessons = -1, SwapId = id }; // помечена сразу: в таблицу плана не попадёт
                    var at = classes[i] == near?.ClassId && index >= 0 ? Math.Min(index++, p.Curriculum.Count) : -1;
                    if (at >= 0) p.Curriculum.Insert(at, row); else p.Curriculum.Add(row);
                }
                keep.Add(row);
                row.SubjectId = s1;
                row.HoursPerWeek = h;
                (row.TeacherId, row.RoomId) = s1 == a ? (s.TeacherA1, s.RoomA1) : (s.TeacherB, s.RoomB);
                row.IsSplit = s2 != null;
                row.Group2SubjectId = s2;
                (row.Group2TeacherId, row.Group2RoomId) = s2 is null ? (null, null) : s2 == b ? (s.TeacherB2 ?? s.TeacherB, s.TeacherB2 is null ? s.RoomB : s.RoomB2) : (s.TeacherA2, s.RoomA2);
                row.RoomChoiceIds = null;
                row.SyncId = null;
                row.JointId = joint;
                row.SwapId = id;
            }
        }
        foreach (var x in existing.Where(x => !keep.Contains(x)).Concat(loose.Where(x => !keep.Contains(x))).ToList()) delete(x);
        // класс убрали из смешанных групп — у него остаётся свой обмен
        foreach (var c in before.Where(c => !classes.Contains(c)))
        {
            foreach (var x in p.Curriculum.Where(x => x.ClassId == c && x.SwapId == id).ToList()) delete(x);
            var own = s.Copy();
            own.Id = null;
            own.Classes = [c];
            Apply(p, own, delete);
        }
        return id;
    }

    /// <summary>Удаляет набор целиком (во всех классах).</summary>
    public static void Remove(Project p, Guid id, Action<CurriculumItem> delete)
    {
        foreach (var x in p.Curriculum.Where(x => x.SwapId == id).ToList()) delete(x);
    }

    /// <summary>
    /// Старые файлы: строки «А/Б» и «Б/А» поровну часов (и, может быть, «А/А» или «Б» всем классом) с одними
    /// и теми же классами — это набор обмена, хоть и записанный вручную.
    /// </summary>
    public static void Detect(Project p)
    {
        HashSet<Guid> Mates(CurriculumItem x) => p.JointItems(x).Select(y => y.ClassId).ToHashSet();
        foreach (var c in p.Classes)
        {
            var rows = p.Curriculum.Where(x => x.ClassId == c.Id && x.SwapId is null).ToList();
            foreach (var ab in rows.Where(x => x.IsSplit && x.Group2SubjectId is { } g && g != x.SubjectId).ToList())
            {
                if (ab.SwapId != null) continue;
                var mates = Mates(ab);
                var ba = rows.FirstOrDefault(x => x.SwapId is null && x != ab && x.IsSplit && x.SubjectId == ab.Group2SubjectId && x.Group2SubjectId == ab.SubjectId
                                                  && x.HoursPerWeek == ab.HoursPerWeek && Mates(x).SetEquals(mates));
                if (ba is null) continue;
                var extra = rows.FirstOrDefault(x => x.SwapId is null && x.IsSplit && x.Group2SubjectId == x.SubjectId && (x.SubjectId == ab.SubjectId || x.SubjectId == ab.Group2SubjectId) && Mates(x).SetEquals(mates))
                            ?? rows.FirstOrDefault(x => x.SwapId is null && !x.IsSplit && (x.SubjectId == ab.SubjectId || x.SubjectId == ab.Group2SubjectId) && x.JointId != null && Mates(x).SetEquals(mates) && mates.Count > 1);
                var id = Guid.NewGuid();
                foreach (var x in new[] { ab, ba, extra }.OfType<CurriculumItem>().SelectMany(p.JointItems)) x.SwapId = id;
            }
        }
    }
}
