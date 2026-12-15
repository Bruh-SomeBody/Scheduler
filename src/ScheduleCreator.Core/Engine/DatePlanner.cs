using ScheduleCreator.Core.Export;
using ScheduleCreator.Core.Models;

namespace ScheduleCreator.Core.Engine;

public enum DayLessonState { Normal, Cancelled, Substituted, Activity, Extra, Makeup }

/// <summary>Занятие в расписании на конкретную дату.</summary>
public sealed class DayLesson
{
    public required Guid ClassId { get; init; }
    public required int Period { get; init; }
    public DayLessonState State { get; set; }
    public CurriculumItem? Item { get; init; }
    public int Unit { get; init; }
    public Subject? Subject { get; set; }
    public string Title { get; set; } = "";
    /// <summary>Кто ведёт (у деления на группы — оба).</summary>
    public List<Guid> TeacherIds { get; set; } = [];
    public List<Guid> RoomIds { get; set; } = [];
    /// <summary>Изменение, создавшее или поменявшее занятие.</summary>
    public DateChange? Change { get; set; }

    /// <summary>Урок действительно проводится.</summary>
    public bool Active => State != DayLessonState.Cancelled;

    /// <summary>Общий урок нескольких классов считается одним занятием.</summary>
    public object Key => Item?.JointId is { } j && State is DayLessonState.Normal or DayLessonState.Substituted ? (j, string.Join(",", TeacherIds), string.Join(",", RoomIds)) : this;
}

/// <summary>Отменённый урок, который нужно отработать.</summary>
public sealed record MakeupDebt(DateChange Cancel, string ClassName, string Subject, string? Teacher)
{
    public string Title => $"{ClassName}, {Subject}";
    public string Sub => string.Join(" · ", new[] { Teacher, L.F("з {0:dd.MM}", Cancel.Date) }.Where(x => !string.IsNullOrEmpty(x)));
}

/// <summary>Расписание на дату: основная сетка плюс временные изменения. Основное расписание не меняется.</summary>
public static class DatePlanner
{
    /// <summary>День недели в сетке (0 — понедельник); -1 — воскресенье.</summary>
    public static int DayIndex(DateOnly date) => date.DayOfWeek == DayOfWeek.Sunday ? -1 : (int)date.DayOfWeek - 1;

    public static List<DayLesson> Build(Project p, DateOnly date)
    {
        var list = new List<DayLesson>();
        var day = DayIndex(date);
        if (day < 0) return list;
        var changes = p.DateChanges.Where(c => c.Date == date).ToList();

        if (day < p.Settings.DaysPerWeek)
            foreach (var pl in p.Placements.Where(x => x.Day == day))
            {
                var it = p.FindItem(pl.ItemId);
                var subj = p.FindSubject(it?.SubjectId);
                if (it is null || subj is null || p.FindClass(it.ClassId) is null) continue;
                var split = it.IsSplit && !subj.ByDay;
                var subj2 = split ? p.FindSubject(it.Group2SubjectId) ?? subj : subj;
                for (var k = 0; k < pl.Length; k++)
                {
                    var les = new DayLesson
                    {
                        ClassId = it.ClassId, Period = pl.Period + k, Item = it, Unit = pl.Unit, Subject = subj,
                        Title = split && subj2 != subj ? $"{subj.Display} / {subj2.Display}" : subj.Name,
                    };
                    AddId(les.TeacherIds, p.TeacherFor(it, day)?.Id);
                    AddId(les.RoomIds, TimetableBuilder.RoomAt(p, it, 1, pl));
                    if (split)
                    {
                        AddId(les.TeacherIds, p.TeacherFor(it, day, 2)?.Id);
                        AddId(les.RoomIds, TimetableBuilder.RoomAt(p, it, 2, pl));
                    }
                    var ch = changes.FirstOrDefault(c => (c.Kind is DateChangeKind.Cancel or DateChangeKind.Substitute) &&
                                                         c.ItemId == it.Id && c.Unit == pl.Unit && c.Period == les.Period);
                    if (ch is { Kind: DateChangeKind.Cancel }) les.State = DayLessonState.Cancelled;
                    else if (ch != null)
                    {
                        les.State = DayLessonState.Substituted;
                        if (ch.TeacherId is { } t) les.TeacherIds = [t];
                        if (ch.RoomId is { } r) les.RoomIds = [r];
                    }
                    les.Change = ch;
                    list.Add(les);
                }
            }

        foreach (var c in changes.Where(c => c.Kind is DateChangeKind.Activity or DateChangeKind.Extra))
        {
            if (p.FindClass(c.ClassId) is null) continue;
            var subj = p.FindSubject(c.SubjectId);
            var les = new DayLesson
            {
                ClassId = c.ClassId, Period = c.Period, Subject = subj, Change = c,
                Title = string.IsNullOrWhiteSpace(c.Text) ? subj?.Name ?? L.T("Додатковий урок") : c.Text,
                State = c.Kind == DateChangeKind.Activity ? DayLessonState.Activity : c.MakeupOf != null ? DayLessonState.Makeup : DayLessonState.Extra,
            };
            AddId(les.TeacherIds, c.TeacherId);
            AddId(les.RoomIds, c.RoomId);
            list.Add(les);
        }
        return list;
    }

    private static void AddId(List<Guid> list, Guid? id)
    {
        if (id is { } g && !list.Contains(g)) list.Add(g);
    }

    /// <summary>Почему занятие нельзя поставить в эту клетку; null — можно.</summary>
    public static string? Blocker(Project p, List<DayLesson> lessons, DateOnly date, Guid classId, int period, Guid? teacherId, Guid? roomId, DateChange? ignore = null)
    {
        var day = DayIndex(date);
        var now = lessons.Where(x => x.Active && x.Period == period && (ignore is null || x.Change != ignore)).ToList();
        var mine = now.FirstOrDefault(x => x.ClassId == classId);
        if (mine != null) return L.F("У класу вже є: {0}", mine.Title);
        if (p.FindTeacher(teacherId) is { } t)
        {
            if (day >= 0 && day < t.Availability.Length && period < t.Availability[day].Length && t.GetSlot(day, period) == SlotState.Unavailable)
                return L.F("{0} не может работать в это время", t.Display);
            var busy = now.FirstOrDefault(x => x.TeacherIds.Contains(t.Id));
            if (busy != null) return L.F("{0} веде урок у {1}", t.Display, p.FindClass(busy.ClassId)?.Name);
        }
        if (p.FindRoom(roomId) is { } r && now.Where(x => x.RoomIds.Contains(r.Id)).Select(x => x.Key).Distinct().Count() >= Math.Max(1, r.Capacity))
            return L.F("Аудиторія {0} зайнята", r.Name);
        return null;
    }

    /// <summary>Накладки на дату (после замен и отработок).</summary>
    public static List<string> Conflicts(Project p, List<DayLesson> lessons)
    {
        var list = new List<string>();
        foreach (var slot in lessons.Where(x => x.Active).GroupBy(x => x.Period).OrderBy(g => g.Key))
        {
            foreach (var g in slot.GroupBy(x => x.ClassId).Where(g => g.Count() > 1))
                list.Add(L.F("{0} урок: у {1} кілька занять одразу", slot.Key + 1, p.FindClass(g.Key)?.Name));
            foreach (var g in slot.SelectMany(x => x.TeacherIds.Select(t => (t, x))).GroupBy(x => x.t))
            {
                // ответственный дня может вести несколько классов сразу
                var own = g.Select(x => x.x).Where(x => !(x.State == DayLessonState.Normal && x.Subject is { ByDay: true })).ToList();
                var total = own.Select(x => x.Key).Distinct().Count() + (g.Count() > own.Count ? 1 : 0);
                if (total > 1)
                    list.Add(L.F("{0} урок: {1} одночасно у {2}", slot.Key + 1, p.FindTeacher(g.Key)?.Display,
                        string.Join(", ", g.Select(x => p.FindClass(x.x.ClassId)?.Name).Distinct())));
            }
            foreach (var g in slot.SelectMany(x => x.RoomIds.Select(r => (r, x))).GroupBy(x => x.r))
                if (p.FindRoom(g.Key) is { } room && g.Select(x => x.x.Key).Distinct().Count() > Math.Max(1, room.Capacity))
                    list.Add(L.F("{0} урок: аудиторія {1} зайнята кількома класами", slot.Key + 1, room.Name));
        }
        return list;
    }

    /// <summary>Отменённые уроки, для которых ещё нет отработки.</summary>
    public static List<MakeupDebt> Debts(Project p)
    {
        var done = p.DateChanges.Where(c => c.MakeupOf != null).Select(c => c.MakeupOf!.Value).ToHashSet();
        return p.DateChanges.Where(c => c.Kind == DateChangeKind.Cancel && c.NeedsMakeup && !done.Contains(c.Id) && p.FindClass(c.ClassId) != null)
            .OrderBy(c => c.Date).ThenBy(c => c.Period)
            .Select(c => new MakeupDebt(c, p.FindClass(c.ClassId)!.Name, p.FindSubject(c.SubjectId)?.Name ?? c.Text, p.FindTeacher(c.TeacherId)?.Display))
            .ToList();
    }

    /// <summary>Отменяет урок на дату.</summary>
    public static DateChange Cancel(Project p, DateOnly date, DayLesson les, bool needsMakeup)
    {
        Remove(p, les.Change);
        var c = new DateChange
        {
            Date = date, Kind = DateChangeKind.Cancel, ClassId = les.ClassId, Period = les.Period, ItemId = les.Item?.Id, Unit = les.Unit,
            SubjectId = les.Subject?.Id, TeacherId = les.TeacherIds.Count > 0 ? les.TeacherIds[0] : null,
            RoomId = les.RoomIds.Count > 0 ? les.RoomIds[0] : null, NeedsMakeup = needsMakeup, Text = les.Title,
        };
        p.DateChanges.Add(c);
        return c;
    }

    /// <summary>Убирает изменение; отработка отменённого урока при этом тоже теряет смысл.</summary>
    public static void Remove(Project p, DateChange? c)
    {
        if (c is null) return;
        p.DateChanges.Remove(c);
        if (c.Kind == DateChangeKind.Cancel) p.DateChanges.RemoveAll(x => x.MakeupOf == c.Id);
    }

    /// <summary>Сколько уроков показывать на дату: сетка и всё, что добавлено после неё.</summary>
    public static int Periods(Project p, List<DayLesson> lessons) =>
        Math.Clamp(Math.Max(p.Settings.PeriodsPerDay, lessons.Select(x => x.Period + 1).DefaultIfEmpty(0).Max()), 1, Week.MaxPeriods);
}
