using ScheduleCreator.Core.Export;
using ScheduleCreator.Core.Models;

namespace ScheduleCreator.Core.Data;

/// <summary>Место в плане, где указывают аудиторию: строка и группа (у неделимого урока — только первая).</summary>
public readonly record struct RoomSlot(CurriculumItem Item, int Group, Guid SubjectId, Guid? TeacherId)
{
    public Guid? Room
    {
        get => Group == 1 ? Item.RoomId : Item.Group2RoomId;
        set { if (Group == 1) Item.RoomId = value; else Item.Group2RoomId = value; }
    }
}

/// <summary>Аудитории живут только в учебном плане. Здесь — чтобы не заполнять каждую строку вручную.</summary>
public static class RoomPlan
{
    public static IEnumerable<RoomSlot> Slots(Project p, CurriculumItem it)
    {
        if (p.FindSubject(it.SubjectId) is not { } s) yield break;
        yield return new RoomSlot(it, 1, s.Id, s.ByDay ? null : it.TeacherId);
        if (TimetableBuilder.IsSplit(p, it)) yield return new RoomSlot(it, 2, p.FindSubject(it.Group2SubjectId)?.Id ?? s.Id, it.Group2TeacherId);
    }

    /// <summary>Аудитории на выбор у строки плана (две и больше), иначе null.</summary>
    public static List<Guid>? Choice(Project p, CurriculumItem it) =>
        it.RoomChoiceIds?.Where(id => p.FindRoom(id) != null).Distinct().ToList() is { Count: > 1 } list ? list : null;

    public static IEnumerable<RoomSlot> Slots(Project p) => p.Curriculum.SelectMany(it => Slots(p, it));

    private static bool IsSport(Project p, RoomSlot x) => p.FindSubject(x.SubjectId) is { } s && (s.ByDay || Norms.IsSport(s.Name));

    /// <summary>Тот же предмет во всех классах, где аудитория сейчас другая. Две группы одного класса в одну аудиторию не попадают.</summary>
    public static List<RoomSlot> SameSubject(Project p, RoomSlot x) =>
        Slots(p).Where(y => y.Item != x.Item && y.SubjectId == x.SubjectId)
            .GroupBy(y => y.Item).Select(g => g.OrderByDescending(y => y.TeacherId == x.TeacherId).First())
            .Where(y => y.Room != x.Room).ToList();

    /// <summary>Остальные уроки того же учителя, где аудитория сейчас другая (кроме физкультуры).</summary>
    public static List<RoomSlot> SameTeacher(Project p, RoomSlot x) => x.TeacherId is null || IsSport(p, x) ? [] :
        Slots(p).Where(y => (y.Item != x.Item || y.Group != x.Group) && y.TeacherId == x.TeacherId && !IsSport(p, y) && y.Room != x.Room).ToList();

    /// <summary>Где этот урок обычно проходит: у физкультуры — где остальная физкультура, у прочих — где сидит учитель.</summary>
    public static Guid? Usual(Project p, RoomSlot x)
    {
        var sport = IsSport(p, x);
        if (!sport && x.TeacherId is null) return null;
        return Slots(p).Where(y => (y.Item != x.Item || y.Group != x.Group) && p.FindRoom(y.Room) != null &&
                                   (sport ? y.SubjectId == x.SubjectId : y.TeacherId == x.TeacherId && !IsSport(p, y)))
            .GroupBy(y => y.Room).OrderByDescending(g => g.Where(y => y.SubjectId == x.SubjectId).Sum(y => y.Item.HoursPerWeek)).ThenByDescending(g => g.Sum(y => y.Item.HoursPerWeek))
            .Select(g => g.Key).FirstOrDefault();
    }

    /// <summary>
    /// Заполняет только пустые: учитель остаётся там, где уже ведёт уроки, а кто нигде не сидит — получает ничью аудиторию.
    /// </summary>
    public static (int Filled, int Left) FillEmpty(Project p)
    {
        var used = Slots(p).Select(x => x.Room).Where(x => x != null).ToHashSet();
        var free = new Queue<Guid>(p.Rooms.Where(r => !used.Contains(r.Id) && r.Capacity <= 1).Select(r => r.Id));
        int filled = 0, left = 0;
        foreach (var slot in Slots(p).Where(x => p.FindRoom(x.Room) is null).ToList())
        {
            var x = slot;
            if (x.Room != null && p.FindRoom(x.Room) != null) continue; // вторая строка общего урока уже заполнилась
            var room = Usual(p, x);
            if (room is null && x.TeacherId != null && !IsSport(p, x) && free.TryDequeue(out var f)) room = f;
            if (room is null) { left++; continue; }
            x.Room = room;
            filled++;
        }
        return (filled, left);
    }

    /// <summary>
    /// Раньше аудиторию можно было указать ещё у учителя, предмета и класса. Переносит всё это в план,
    /// чтобы у каждого урока осталась та же аудитория, что и была.
    /// </summary>
    internal static void MoveFromOldPlaces(Project p)
    {
        static Guid? Pick(Subject s, Teacher? t) => s.RoomOnly ?? Norms.IsSport(s.Name) ? s.DefaultRoomId ?? t?.RoomId : t?.RoomId ?? s.DefaultRoomId;
        if (p.Subjects.Any(s => s.DefaultRoomId != null) || p.Teachers.Any(t => t.RoomId != null) || p.Classes.Any(c => c.HomeRoomId != null))
            foreach (var it in p.Curriculum)
            {
                if (p.FindSubject(it.SubjectId) is not { } s) continue;
                it.RoomId ??= (s.ByDay
                    ? s.DefaultRoomId ?? s.DayTeacherIds.Take(p.Settings.DaysPerWeek).Select(x => p.FindTeacher(x)?.RoomId).FirstOrDefault(x => x != null)
                    : Pick(s, p.FindTeacher(it.TeacherId))) ?? p.FindClass(it.ClassId)?.HomeRoomId;
                if (!TimetableBuilder.IsSplit(p, it)) continue;
                it.Group2RoomId ??= p.FindSubject(it.Group2SubjectId) is { } s2 ? Pick(s2, p.FindTeacher(it.Group2TeacherId)) : p.FindTeacher(it.Group2TeacherId)?.RoomId;
            }
        foreach (var g in p.Curriculum.Where(i => i.JointId != null).GroupBy(i => i.JointId))
            foreach (var it in g.Skip(1)) (it.RoomId, it.Group2RoomId) = (g.First().RoomId, g.First().Group2RoomId);
        foreach (var s in p.Subjects) { s.DefaultRoomId = null; s.RoomOnly = null; }
        foreach (var t in p.Teachers) t.RoomId = null;
        foreach (var c in p.Classes) c.HomeRoomId = null;
    }
}
