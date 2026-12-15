using System.Text.RegularExpressions;
using ScheduleCreator.Core.Models;

namespace ScheduleCreator.Core.Data;

/// <summary>Переход на новый учебный год: классы переводятся дальше, план берётся из прошлогоднего плана той же параллели.</summary>
public static class YearRoller
{
    public static Project Roll(Project old)
    {
        var p = ProjectStore.CloneProject(old);
        var oldClasses = p.SortedClasses().ToList();
        var plans = oldClasses.ToDictionary(c => c.Id, c => p.Curriculum.Where(i => i.ClassId == c.Id).ToList());
        p.Classes.Clear();
        p.Curriculum.Clear();
        p.Placements.Clear();
        p.Duties.Clear();
        p.DateChanges.Clear();
        p.Variants.Clear();
        p.GeneratedAt = null;
        p.Settings.AcademicYear = Regex.Replace(p.Settings.AcademicYear, @"\d{4}", m => (int.Parse(m.Value) + 1).ToString());
        if (oldClasses.Count == 0) return p;

        void Add(SchoolClass c)
        {
            // план прошлогоднего класса той же параллели: сначала с той же буквой
            var source = oldClasses.Where(x => x.Grade == c.Grade).OrderBy(x => x.Letter != c.Letter).FirstOrDefault();
            p.Classes.Add(c);
            if (source is null) return;
            c.MaxLessonsPerDay = source.MaxLessonsPerDay;
            c.StartPeriod = source.StartPeriod;
            foreach (var it in plans[source.Id])
            {
                var copy = it.Clone();
                copy.ClassId = c.Id;
                // классный час ведёт классный руководитель, он переходит вместе с классом
                if (c.ClassTeacherId != null && p.FindSubject(it.SubjectId) is { } s && TeacherAssigner.IsHomeroom(s))
                    copy.TeacherId = c.ClassTeacherId;
                p.Curriculum.Add(copy);
            }
        }

        var intake = oldClasses.Min(c => c.Grade);
        foreach (var c in oldClasses.Where(c => c.Grade == intake))
            Add(new SchoolClass { Grade = c.Grade, Letter = c.Letter });
        foreach (var c in oldClasses.Where(c => c.Grade < 11))
            Add(new SchoolClass { Grade = c.Grade + 1, Letter = c.Letter, ClassTeacherId = c.ClassTeacherId });
        // общий урок остаётся общим, только если ведёт его по-прежнему один учитель и классов столько же
        foreach (var g in p.Curriculum.Where(i => i.JointId != null).GroupBy(i => i.JointId).ToList())
            if (g.Select(i => i.TeacherId).Distinct().Count() > 1 || g.Count() != plans.Values.Sum(x => x.Count(i => i.JointId == g.Key)))
                foreach (var it in g) it.JointId = null;
        return p;
    }
}
