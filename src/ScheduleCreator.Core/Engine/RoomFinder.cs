using ScheduleCreator.Core.Data;
using ScheduleCreator.Core.Export;
using ScheduleCreator.Core.Localization;
using ScheduleCreator.Core.Models;

namespace ScheduleCreator.Core.Engine;

/// <summary>
/// Подбирает свободные аудитории урокам, для которых аудитория нигде не указана (в плане пусто).
/// Считается заново после каждой правки, поэтому не может стать источником накладок.
/// </summary>
public static class RoomFinder
{
    /// <summary>Спортзал: случайным урокам его не отдаём.</summary>
    private static HashSet<Guid?> Special(Project p) =>
        RoomPlan.Slots(p).Where(x => x.Room != null && p.FindSubject(x.SubjectId) is { } s && (s.ByDay || Norms.IsSport(s.Name))).Select(x => x.Room).ToHashSet();

    /// <summary>Сколько часов в неделю приходится на каждую аудиторию, сколько помещается и чьи это уроки.</summary>
    public static List<RoomLoad> Loads(Project p)
    {
        var cap = p.Settings.DaysPerWeek * p.Settings.PeriodsPerDay;
        var map = p.Rooms.ToDictionary(r => r.Id, r => new RoomLoad(r, cap * Math.Max(1, r.Capacity)));
        foreach (var it in p.Curriculum)
        {
            if (!p.IsMainOfJoint(it) || p.FindClass(it.ClassId) is null || p.FindSubject(it.SubjectId) is not { } s) continue;
            // урок с аудиториями на выбор отмечаем в каждой из них, а часы считаем отдельно (см. Overfull)
            if (RoomPlan.Choice(p, it) is { } choice)
                foreach (var id in choice) if (map.TryGetValue(id, out var cl)) cl.Add(s.Display + " (" + L.T("на вибір") + ")", 0);
            var seen = new HashSet<Guid>();
            for (var g = 1; g <= (TimetableBuilder.IsSplit(p, it) ? 2 : 1); g++)
                if (TimetableBuilder.ResolveRoom(p, it, g) is { } id && seen.Add(id) && map.TryGetValue(id, out var load))
                    load.Add(s.ByDay ? s.Display : TimetableBuilder.ShortName(p.FindTeacher(g == 1 ? it.TeacherId : it.Group2TeacherId)) ?? s.Display, it.HoursPerWeek);
        }
        return [.. p.Rooms.Select(r => map[r.Id])];
    }

    /// <summary>Аудитории, куда записано больше уроков, чем есть мест: расписания без накладок не существует.</summary>
    public static List<(RoomLoad Load, string Text)> Overfull(Project p)
    {
        var all = Loads(p);
        var special = Special(p);
        var free = all.Where(x => x.Hours == 0 && !special.Contains(x.Room.Id)).Select(x => x.Room.Name).ToList();
        var tip = free.Count > 0
            ? L.F("Поставте комусь із них іншу в навчальному плані. Вільні: {0}", string.Join(", ", free.Take(4)) + (free.Count > 4 ? "…" : "."))
            : L.T("Поставте комусь із них іншу в навчальному плані.");
        var list = all.Where(x => x.Hours > x.Places).Select(x => (x, L.F("Аудиторія {0} переповнена: {1} год на тиждень, а вміщується {2} ({3}).", x.Room.Name, x.Hours, x.Places, x.Who) + " " + tip)).ToList();
        // набор «на выбор»: его уроки вместе с постоянными уроками этих аудиторий
        var byId = all.ToDictionary(x => x.Room.Id);
        foreach (var g in p.Curriculum.Where(p.IsMainOfJoint).Select(it => (it, ch: RoomPlan.Choice(p, it))).Where(x => x.ch != null).GroupBy(x => string.Join(",", x.ch!.Order())))
        {
            var ids = g.First().ch!;
            int hours = g.Sum(x => x.it.HoursPerWeek) + ids.Sum(id => byId[id].Hours), places = ids.Sum(id => byId[id].Places);
            if (hours > places && ids.All(id => byId[id].Hours <= byId[id].Places))
                list.Add((byId[ids[0]], L.F("Аудиторіям {0} разом не вистачає місця: {1} год на тиждень, а вміщується {2}.", string.Join(", ", ids.Select(id => byId[id].Room.Name)), hours, places) + " " + tip));
        }
        return list;
    }

    public static void Assign(Project p)
    {
        // аудитории на выбор подбираются всегда, остальные — только когда включён автоподбор
        var auto = p.Settings.AutoRooms;
        if (p.Rooms.Count == 0 || !auto && !p.Curriculum.Any(it => RoomPlan.Choice(p, it) != null))
        {
            foreach (var pl in p.Placements) pl.RoomId = pl.Room2Id = null;
            return;
        }
        int P = Week.MaxPeriods, S = Week.MaxDays * P;
        var special = Special(p);
        var rooms = p.Rooms.Where(r => !special.Contains(r.Id)).OrderBy(r => r.Name, StringComparer.CurrentCulture).ToList();
        var used = p.Rooms.ToDictionary(r => r.Id, _ => new int[S]);
        void Take(Guid? id, Placement pl)
        {
            if (id is { } r && used.TryGetValue(r, out var u)) for (var k = 0; k < pl.Length; k++) u[pl.Day * P + pl.Period + k]++;
        }

        var items = p.Curriculum.ToDictionary(x => x.Id);
        var open = new List<(Placement pl, CurriculumItem it, int group, List<Placement> all)>();
        var choices = p.Curriculum.Select(it => (it.Id, ch: RoomPlan.Choice(p, it))).Where(x => x.ch != null).ToDictionary(x => x.Id, x => x.ch!);
        List<Guid>? ChoiceOf((Placement pl, CurriculumItem it, int group, List<Placement> all) x) => x.group == 1 ? choices.GetValueOrDefault(x.it.Id) : null;
        foreach (var pl in p.Placements.OrderBy(x => x.Day).ThenBy(x => x.Period).ToList())
        {
            if (!items.TryGetValue(pl.ItemId, out var it) || !p.IsMainOfJoint(it) || pl.Period + pl.Length > P) continue;
            var all = it.JointId is null ? [pl] : p.JointItems(it).Select(x => p.Placements.FirstOrDefault(y => y.ItemId == x.Id && y.Unit == pl.Unit)).OfType<Placement>().ToList();
            for (var g = 1; g <= (TimetableBuilder.IsSplit(p, it) ? 2 : 1); g++)
            {
                if (TimetableBuilder.ResolveRoom(p, it, g) is { } fix)
                {
                    Take(fix, pl);
                    foreach (var x in all) if (g == 1) x.RoomId = null; else x.Room2Id = null;
                }
                else if (g == 1 && RoomPlan.Choice(p, it) is null && p.FindSubject(it.SubjectId) is { } s && Norms.IsSport(s.Name)) foreach (var x in all) x.RoomId = null;
                else if (auto || g == 1 && RoomPlan.Choice(p, it) != null) open.Add((pl, it, g, all));
                else foreach (var x in all) if (g == 1) x.RoomId = null; else x.Room2Id = null;
            }
        }

        bool Fits(Guid id, Placement pl) => used.TryGetValue(id, out var u) &&
            Enumerable.Range(pl.Day * P + pl.Period, pl.Length).All(s => u[s] < Math.Max(1, p.FindRoom(id)!.Capacity));
        bool Free(Guid id, Placement pl) => used.TryGetValue(id, out var u) && !special.Contains(id) &&
            Enumerable.Range(pl.Day * P + pl.Period, pl.Length).All(s => u[s] < Math.Max(1, p.FindRoom(id)!.Capacity));

        // прежние подобранные аудитории по возможности остаются
        var left = new List<(Placement pl, CurriculumItem it, int group, List<Placement> all)>();
        foreach (var x in open)
        {
            var old = x.group == 1 ? x.pl.RoomId : x.pl.Room2Id;
            if (old is { } id && (ChoiceOf(x) is { } ch ? ch.Contains(id) && Fits(id, x.pl) : Free(id, x.pl))) { Set(x, id); Take(id, x.pl); }
            else left.Add(x);
        }
        // где по плану уже кто-то сидит — только если ничьих не осталось
        var personal = RoomPlan.Slots(p).Select(x => x.Room).OfType<Guid>().ToHashSet();
        var last = new Dictionary<(Guid? teacher, int day), Guid>();
        // сначала уроки с аудиториями на выбор: им подходят только свои
        foreach (var x in left.OrderBy(x => ChoiceOf(x) is null))
        {
            var key = (p.TeacherFor(x.it, x.pl.Day, x.group)?.Id, x.pl.Day);
            if (ChoiceOf(x) is { } ch)
            {
                var got = last.TryGetValue(key, out var was) && ch.Contains(was) && Fits(was, x.pl) ? was : ch.FirstOrDefault(id => Fits(id, x.pl));
                Set(x, got == Guid.Empty ? null : got);
                if (got == Guid.Empty) continue;
                Take(got, x.pl);
                last[key] = got;
                continue;
            }
            // учителю удобнее оставаться в той же аудитории; свободнее всего — та, где меньше занято
            var pick = last.TryGetValue(key, out var same) && Free(same, x.pl) ? same
                : rooms.Where(r => Free(r.Id, x.pl)).OrderBy(r => personal.Contains(r.Id)).ThenBy(r => used[r.Id].Skip(x.pl.Day * P).Take(P).Sum()).Select(r => (Guid?)r.Id).FirstOrDefault();
            Set(x, pick);
            if (pick is not { } room) continue;
            Take(room, x.pl);
            last[key] = room;
        }
    }

    private static void Set((Placement pl, CurriculumItem it, int group, List<Placement> all) x, Guid? room)
    {
        foreach (var pl in x.all)
            if (x.group == 1) pl.RoomId = room;
            else pl.Room2Id = room;
    }
}

/// <summary>Загрузка аудитории за неделю.</summary>
public sealed class RoomLoad(Room room, int places)
{
    private readonly Dictionary<string, int> _who = [];

    public Room Room => room;
    public int Places => places;
    public int Hours { get; private set; }
    public string Who => string.Join(", ", _who.OrderByDescending(x => x.Value).Select(x => x.Value == 0 ? x.Key : $"{x.Key} — {x.Value}"));

    public void Add(string who, int hours)
    {
        Hours += hours;
        _who[who] = _who.GetValueOrDefault(who) + hours;
    }
}
