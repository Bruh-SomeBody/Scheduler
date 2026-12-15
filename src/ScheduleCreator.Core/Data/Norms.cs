using ScheduleCreator.Core.Models;

namespace ScheduleCreator.Core.Data;

/// <summary>Санітарні норми та орієнтовний типовий навчальний план (НУШ), спрощено.</summary>
public static class Norms
{
    public static readonly string[] Palette =
    [
        "#FFD8D8", "#FFE3C4", "#FFF1B8", "#E4F5C0", "#CDEFD3", "#C2EEE3", "#C4ECF5",
        "#CFE3FF", "#D9DEFF", "#E4D8FF", "#F2D6F7", "#FFD9E8", "#E6E9EC", "#F3E6D3",
    ];

    /// <summary>Максимум уроков в день по СанПиН.</summary>
    public static int MaxLessonsPerDay(int grade) => grade switch
    {
        <= 1 => 5,
        <= 4 => 5,
        <= 6 => 6,
        _ => 7,
    };

    /// <summary>Гранично допустиме тижневе навантаження за замовчуванням (1–11 класи); змінюється в налаштуваннях школи.</summary>
    public static readonly int[] DefaultWeeklyLimits = [20, 22, 23, 23, 28, 31, 32, 33, 33, 33, 33];

    /// <summary>Предмет, який зазвичай не ставлять парою (фізкультура, виховна година, музика).</summary>
    public static bool IsSport(string name) => new[] { "фізична культура", "фізкульт", "physical education" }.Any(name.ToLowerInvariant().Contains);

    public static bool UsuallySingle(string name)
    {
        var n = name.ToLowerInvariant();
        string[] keys = ["фізична культура", "фізкульт", "виховн", "музик", "physical education", "class hour", "homeroom", "music"];
        return keys.Any(n.Contains);
    }

    /// <summary>Профиль дневной нагрузки: пик во вторник-среду, облегчённые пятница/суббота.</summary>
    public static double[] DayProfile(int days) => days switch
    {
        6 => [0.95, 1.08, 1.08, 1.0, 0.97, 0.92],
        5 => [0.96, 1.08, 1.06, 1.0, 0.90],
        _ => Enumerable.Repeat(1.0, days).ToArray(),
    };

    /// <summary>Подбор сложности предмета по шкале трудности СанПиН (усреднённо для 5–9 кл.).</summary>
    public static int? GuessDifficulty(string name)
    {
        var n = name.ToLowerInvariant();
        (string key, int value)[] table =
        [
            ("физическая культура", 2), ("физкульт", 2), ("физ-ра", 2), ("физра", 2),
            ("геометр", 11), ("физик", 11), ("хими", 11),
            ("алгебр", 10), ("математ", 10),
            ("русск", 10),
            ("иностран", 10), ("англ", 10), ("немец", 10), ("француз", 10), ("ин. яз", 10),
            ("вероятн", 7), ("статист", 7),
            ("литературное чтение", 5), ("чтение", 5),
            ("литератур", 6),
            ("биолог", 8), ("экономик", 8),
            ("информат", 7), ("истори", 7),
            ("обществ", 6), ("географ", 6), ("окружающ", 6), ("право", 6),
            ("мхк", 5), ("черчен", 5), ("астроном", 5),
            ("проект", 4),
            ("орксэ", 3), ("однкнр", 3), ("обж", 3), ("обзр", 3),
            ("изо", 2), ("изобраз", 2), ("технолог", 2), ("труд", 2),
            ("музык", 1), ("хор", 1),
            // українською
            ("українська літ", 6), ("досліджую", 6), ("пізнаємо природу", 7), ("природ", 7),
            ("виховн", 1), ("здоров", 3), ("правознав", 6), ("технолог", 2),
            ("фізична культура", 2), ("фізкульт", 2), ("фізкультура", 2),
            ("фізик", 11), ("хімі", 11),
            ("українськ", 10), ("іноземн", 10), ("німец", 10), ("іноз. м", 10),
            ("ймовірн", 7),
            ("літературне читання", 5), ("читання", 5),
            ("літератур", 6),
            ("біолог", 8), ("економік", 8),
            ("інформат", 7), ("істор", 7),
            ("суспільств", 6), ("громадян", 6), ("пізнаємо світ", 6), ("природозн", 6), ("довкілл", 6),
            ("захист україни", 3), ("основи здоров", 3), ("етик", 3),
            ("образотвор", 2), ("мистецтв", 2), ("трудов", 2),
            ("музик", 1),
            // english
            ("ukrainian lit", 6), ("ukrainian", 10),
            ("physical education", 2), ("phys. ed", 2), ("p.e.", 2),
            ("geometry", 11), ("physics", 11), ("chemistry", 11),
            ("algebra", 10), ("math", 10), ("foreign", 10), ("english", 10), ("german", 10), ("french", 10), ("spanish", 10), ("language", 10),
            ("probability", 7), ("statistic", 7),
            ("reading", 5), ("literature", 6),
            ("biology", 8), ("economic", 8),
            ("computer", 7), ("informatics", 7), ("computing", 7), ("history", 7),
            ("social", 6), ("civics", 6), ("geography", 6), ("science", 6), ("law", 6),
            ("project", 4), ("ethics", 3), ("safety", 3),
            ("fine art", 2), ("arts", 2), ("drawing", 2), ("technology", 2), ("design", 2), ("crafts", 2),
            ("music", 1), ("choir", 1), ("class hour", 1), ("homeroom", 1), ("health", 3), ("nature", 7),
        ];
        foreach (var (key, value) in table)
            if (n.Contains(key)) return value;
        return null;
    }

    public sealed record StdSubject(string Name, string Short, int Difficulty, int[] Hours, int[]? Doubles = null, bool Split = false);

    /// <summary>Пример плана — только для демо-школы. Hours[i] — часов в неделю для (i+1)-го класса.</summary>
    public static readonly StdSubject[] Standard =
    [
        // Орієнтовний типовий навчальний план (НУШ), години на тиждень для 1–11 класів
        new("Українська мова та читання", "Укр. мова", 9, [7, 7, 7, 7, 0, 0, 0, 0, 0, 0, 0]),
        new("Українська мова", "Укр. мова", 10, [0, 0, 0, 0, 4, 4, 3, 3, 2, 2, 2]),
        new("Українська література", "Укр. літ.", 6, [0, 0, 0, 0, 2, 2, 2, 2, 2, 2, 2]),
        new("Зарубіжна література", "Зар. літ.", 6, [0, 0, 0, 0, 2, 2, 2, 2, 2, 2, 2]),
        new("Англійська мова", "Англ. мова", 10, [2, 2, 3, 3, 3, 3, 3, 3, 3, 3, 3], Split: true),
        new("Математика", "Матем.", 10, [3, 4, 4, 4, 5, 5, 0, 0, 0, 0, 0]),
        new("Алгебра", "Алгебра", 10, [0, 0, 0, 0, 0, 0, 3, 3, 3, 3, 3]),
        new("Геометрія", "Геом.", 11, [0, 0, 0, 0, 0, 0, 2, 2, 2, 2, 2]),
        new("Я досліджую світ", "Досл. світ", 6, [3, 3, 3, 3, 0, 0, 0, 0, 0, 0, 0]),
        new("Пізнаємо природу", "Природа", 7, [0, 0, 0, 0, 2, 2, 0, 0, 0, 0, 0]),
        new("Біологія", "Біол.", 8, [0, 0, 0, 0, 0, 0, 2, 2, 2, 2, 2]),
        new("Хімія", "Хімія", 11, [0, 0, 0, 0, 0, 0, 1, 2, 2, 2, 2]),
        new("Фізика", "Фізика", 11, [0, 0, 0, 0, 0, 0, 2, 2, 2, 3, 3]),
        new("Географія", "Геогр.", 6, [0, 0, 0, 0, 0, 2, 2, 2, 2, 1, 0]),
        new("Вступ до історії України та громадянської освіти", "Вступ до іст.", 6, [0, 0, 0, 0, 1, 1, 0, 0, 0, 0, 0]),
        new("Історія: Україна і світ", "Історія", 7, [0, 0, 0, 0, 0, 0, 2, 2, 2, 2, 3]),
        new("Правознавство", "Правозн.", 6, [0, 0, 0, 0, 0, 0, 0, 0, 1, 0, 0]),
        new("Громадянська освіта", "Громад. осв.", 6, [0, 0, 0, 0, 0, 0, 0, 0, 0, 1, 0]),
        new("Інформатика", "Інформ.", 7, [0, 1, 1, 1, 1, 1, 1, 2, 2, 2, 2], Split: true),
        new("Мистецтво", "Мистецтво", 2, [1, 1, 1, 1, 1, 1, 1, 0, 0, 0, 0]),
        new("Технології", "Технології", 2, [1, 1, 1, 1, 2, 2, 1, 1, 1, 0, 0], Doubles: [0, 0, 0, 0, 1, 1, 0, 0, 0, 0, 0]),
        new("Здоров'я, безпека та добробут", "ЗБД", 3, [0, 0, 0, 0, 1, 1, 1, 1, 1, 0, 0]),
        new("Захист України", "Захист Укр.", 3, [0, 0, 0, 0, 0, 0, 0, 0, 0, 2, 2]),
        new("Фізична культура", "Фізкульт.", 2, [3, 3, 3, 3, 3, 3, 3, 3, 3, 3, 3]),
        new("Виховна година", "Вих. год.", 1, [0, 0, 0, 0, 1, 1, 1, 1, 1, 1, 1]),
    ];

    /// <summary>Находит или создаёт предмет типового плана в проекте.</summary>
    public static Subject EnsureSubject(Project p, StdSubject s)
    {
        var names = L.AllForms(s.Name).ToList();
        var existing = p.Subjects.FirstOrDefault(x => names.Any(n => string.Equals(x.Name.Trim(), n, StringComparison.CurrentCultureIgnoreCase)));
        if (existing != null) return existing;
        var idx = Array.IndexOf(Standard, s);
        var subj = new Subject
        {
            Name = L.T(s.Name),
            ShortName = L.T(s.Short),
            Difficulty = s.Difficulty,
            AllowTwicePerDay = !UsuallySingle(s.Name),
            Color = Palette[(idx < 0 ? p.Subjects.Count : idx) % Palette.Length],
        };
        p.Subjects.Add(subj);
        return subj;
    }

    /// <summary>Добавляет в проект все предметы типового плана.</summary>
    public static int AddStandardSubjects(Project p)
    {
        var before = p.Subjects.Count;
        foreach (var s in Standard) EnsureSubject(p, s);
        return p.Subjects.Count - before;
    }

    /// <summary>Заполняет учебный план класса по типовому (не трогая существующие строки).</summary>
    public static int FillStandardCurriculum(Project p, SchoolClass c)
    {
        var added = 0;
        var g = Math.Clamp(c.Grade, 1, 11) - 1;
        foreach (var s in Standard)
        {
            var h = s.Hours[g];
            if (h <= 0) continue;
            var subj = EnsureSubject(p, s);
            if (p.Curriculum.Any(x => x.ClassId == c.Id && x.SubjectId == subj.Id)) continue;
            p.Curriculum.Add(new CurriculumItem
            {
                ClassId = c.Id,
                SubjectId = subj.Id,
                HoursPerWeek = h,
                DoubleLessons = s.Doubles?[g] is > 0 and var dbl ? dbl : CurriculumItem.AutoPairs,
            });
            added++;
        }
        return added;
    }
}
