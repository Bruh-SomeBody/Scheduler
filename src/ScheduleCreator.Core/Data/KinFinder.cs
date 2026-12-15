using System.Text.RegularExpressions;
using ScheduleCreator.Core.Models;

namespace ScheduleCreator.Core.Data;

/// <summary>Предложение объединить предметы в группу.</summary>
public sealed record KinSuggestion(string Name, List<Subject> Subjects);

/// <summary>
/// Ищет предметы, которые по сути об одном: «Алгебра» и «Геометрія», «Англійська мова» и «НМТ англійська».
/// Это только подсказка — группу создаёт и меняет человек.
/// </summary>
public static class KinFinder
{
    // слова, которые не говорят, о чём предмет
    private static readonly string[] Noise =
    [
        "нмт", "зно", "дпа", "підгот", "поглиб", "додатк", "практик", "гурток", "факульт", "консульт", "курс", "основи", "вступ", "семінар", "рівень",
        "prepar", "exam", "skill", "nmt", "advanced", "extra", "basic", "club", "practice", "course", "introduction", "lesson", "level",
    ];

    // разные названия одной области
    private static readonly (string stem, string area)[] Same =
    [
        ("алгебр", "math"), ("геометр", "math"), ("математ", "math"), ("ймовірн", "math"), ("тригоном", "math"), ("algebra", "math"), ("geometry", "math"), ("math", "math"),
        ("англ", "eng"), ("english", "eng"), ("eng", "eng"), ("ielts", "eng"), ("toefl", "eng"),
        ("німец", "ger"), ("german", "ger"), ("фізик", "phys"), ("physics", "phys"), ("хімі", "chem"), ("chemistry", "chem"), ("біолог", "bio"), ("biology", "bio"),
    ];

    /// <summary>Область предмета: по известным словам, иначе — по первому значимому слову названия.</summary>
    private static string? Area(Subject s)
    {
        var words = Regex.Matches(s.Name.ToLower(), @"[\p{L}]+").Select(x => x.Value).Where(w => w.Length > 2 && !Noise.Any(n => w.StartsWith(n, StringComparison.Ordinal))).ToList();
        foreach (var w in words)
            foreach (var (stem, area) in Same)
                if (w.StartsWith(stem, StringComparison.Ordinal)) return area;
        // «Українська мова» и «Українська література» — разные предметы, поэтому сравниваем два слова, если они есть
        return words.Count == 0 ? null : string.Join(" ", words.Take(2).Select(w => w.Length > 6 ? w[..6] : w));
    }

    public static List<KinSuggestion> Suggest(Project p)
    {
        if (p.Settings.HideKinHint) return [];
        var list = new List<KinSuggestion>();
        foreach (var g in p.Subjects.Where(s => s.GroupId is null && !s.ByDay).GroupBy(Area).Where(g => g.Key != null && g.Count() > 1))
        {
            // предметы, которые ни у кого не встречаются вместе, мешать друг другу не могут
            var all = g.ToList();
            var together = p.Classes.Select(c => all.Where(s => p.Curriculum.Any(i => i.ClassId == c.Id && i.HoursPerWeek > 0 && (i.SubjectId == s.Id || i.IsSplit && i.Group2SubjectId == s.Id))).ToList())
                .Where(x => x.Count > 1).SelectMany(x => x).ToHashSet();
            if (together.Count > 1) list.Add(new KinSuggestion(NameFor(g.Key!, all), all));
        }
        return list;
    }

    private static string NameFor(string area, List<Subject> subjects) => area switch
    {
        "math" => L.T("Математика"),
        "eng" => L.T("Англійська мова"),
        _ => subjects.OrderBy(s => s.Name.Length).First().Name,
    };
}
