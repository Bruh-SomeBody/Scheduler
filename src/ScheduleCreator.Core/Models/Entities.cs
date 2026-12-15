using System.Collections.ObjectModel;
using System.Text.Json.Serialization;
using CommunityToolkit.Mvvm.ComponentModel;

namespace ScheduleCreator.Core.Models;

/// <summary>Доступность учителя в конкретный урок.</summary>
public enum SlotState
{
    Available = 0,
    Undesired = 1,
    Unavailable = 2,
}

public static class Week
{
    public const int MaxDays = 6;
    public const int MaxPeriods = 10;

    private static readonly string[] DayNamesRu = ["Понедельник", "Вторник", "Среда", "Четверг", "Пятница", "Суббота"];
    private static readonly string[] DayShortRu = ["Пн", "Вт", "Ср", "Чт", "Пт", "Сб"];
    private static readonly string[] DayInRu = ["в понедельник", "во вторник", "в среду", "в четверг", "в пятницу", "в субботу"];

    /// <summary>Названия дней на текущем языке.</summary>
    public static string[] DayNames => DayNamesRu.Select(L.T).ToArray();
    public static string[] DayShort => DayShortRu.Select(L.T).ToArray();
    /// <summary>«в понедельник», «во вторник»… на текущем языке.</summary>
    public static string DayIn(int day) => L.T(DayInRu[day]);

    public static string SlotText(int day, int period) => L.F("{0}, {1} урок", L.T(DayShortRu[day]), period + 1);
}

public partial class BellPeriod : ObservableObject
{
    [ObservableProperty] private int number;
    [ObservableProperty] private string start = "";
    [ObservableProperty] private string end = "";

    [JsonIgnore]
    public string Display => string.IsNullOrWhiteSpace(Start) ? "" : $"{Start}–{End}";
}

/// <summary>Разбор и проверка времени звонков.</summary>
public static class BellTime
{
    public static int? Minutes(string? s)
    {
        if (string.IsNullOrWhiteSpace(s)) return null;
        var parts = s.Trim().Replace('.', ':').Split(':');
        return parts.Length == 2 && int.TryParse(parts[0], out var h) && int.TryParse(parts[1], out var m) &&
               h is >= 0 and < 24 && m is >= 0 and < 60 ? h * 60 + m : null;
    }

    public static string Format(int minutes) => $"{minutes / 60:00}:{minutes % 60:00}";

    /// <summary>«9:00» → «09:00»; null — время неправильное.</summary>
    public static string? Normalize(string? s) => Minutes(s) is { } m ? Format(m) : null;

    /// <summary>Ошибки в расписании звонков: накладки, порядок, незаполненное время.</summary>
    public static List<string> Check(IReadOnlyList<BellPeriod> bells, int periods)
    {
        var list = new List<string>();
        int? prevEnd = null;
        var prevNo = 0;
        for (var i = 0; i < Math.Min(periods, bells.Count); i++)
        {
            var b = bells[i];
            var no = i + 1;
            var hasStart = !string.IsNullOrWhiteSpace(b.Start);
            var hasEnd = !string.IsNullOrWhiteSpace(b.End);
            if (!hasStart && !hasEnd) continue;
            if (hasStart != hasEnd)
            {
                list.Add(hasStart ? L.F("{0} урок: не вказано кінець.", no) : L.F("{0} урок: не вказано початок.", no));
                continue;
            }
            if (Minutes(b.Start) is not { } s || Minutes(b.End) is not { } e)
            {
                list.Add(L.F("{0} урок: час введено не до кінця.", no));
                continue;
            }
            if (e <= s) list.Add(L.F("{0} урок закінчується о {1}, а починається о {2}.", no, b.End, b.Start));
            if (prevEnd is { } pe && s < pe)
                list.Add(L.F("{0} урок починається о {1}, а {2} урок закінчується о {3}.", no, b.Start, prevNo, Format(pe)));
            prevEnd = Math.Max(e, prevEnd ?? 0);
            prevNo = no;
        }
        return list;
    }
}

public partial class SchoolSettings : ObservableObject
{
    [ObservableProperty] private string schoolName = L.T("Средняя общеобразовательная школа № 1");
    [ObservableProperty] private string academicYear = L.T("2026/2027 учебный год");
    [ObservableProperty] private int daysPerWeek = 5;
    [ObservableProperty] private int periodsPerDay = 7;

    // --- Правила составления ---
    /// <summary>Сложные предметы — на первые уроки, лёгкие — на последние.</summary>
    [ObservableProperty] private bool hardSubjectsInMorning = true;
    /// <summary>Распределять нагрузку по дням по СанПиН (пик во вт/ср, лёгкая пятница).</summary>
    [ObservableProperty] private bool balanceDailyDifficulty = true;
    /// <summary>Равное число уроков по дням.</summary>
    [ObservableProperty] private bool balanceLessonCount = true;
    /// <summary>Не ставить один предмет дважды в день (кроме сдвоенных).</summary>
    [ObservableProperty] private bool avoidSameSubjectTwice = true;
    /// <summary>Не ставить два сложных предмета подряд.</summary>
    [ObservableProperty] private bool avoidHardInRow = true;
    /// <summary>Разносить уроки одного предмета по неделе (не в соседние дни).</summary>
    [ObservableProperty] private bool spreadSubjectOverWeek = true;
    /// <summary>Минимизировать «окна» у учителей.</summary>
    [ObservableProperty] private bool minimizeTeacherGaps = true;
    /// <summary>Не предлагать объединить похожие предметы в группу.</summary>
    [ObservableProperty] private bool hideKinHint;
    /// <summary>Не вызывать учителя в школу ради одного урока.</summary>
    [ObservableProperty] private bool avoidShortDays = true;
    /// <summary>Урокам без аудитории подбирать любую свободную.</summary>
    [ObservableProperty] private bool autoRooms;
    /// <summary>Стараться ставить уроки предмета парами (два подряд), если предмету это разрешено.</summary>
    [ObservableProperty] private bool preferPairs = true;
    /// <summary>Порог «сложного» предмета по шкале трудности (1–13).</summary>
    [ObservableProperty] private int hardDifficultyThreshold = 8;
    /// <summary>Максимум часов в неделю по классам: индекс 0 — 1 класс. Можно менять в настройках школы.</summary>
    public List<int> WeeklyLimits { get; set; } = [];

    public DutySettings Duty { get; set; } = new();

    public int WeeklyLimit(int grade)
    {
        EnsureLimits();
        return WeeklyLimits[Math.Clamp(grade, 1, WeeklyLimits.Count) - 1];
    }

    public void SetWeeklyLimit(int grade, int hours)
    {
        EnsureLimits();
        WeeklyLimits[Math.Clamp(grade, 1, WeeklyLimits.Count) - 1] = Math.Clamp(hours, 1, 60);
        OnPropertyChanged(nameof(WeeklyLimits));
    }

    public void EnsureLimits()
    {
        var def = Data.Norms.DefaultWeeklyLimits;
        WeeklyLimits ??= [];
        while (WeeklyLimits.Count < def.Length) WeeklyLimits.Add(def[WeeklyLimits.Count]);
    }

    public ObservableCollection<BellPeriod> Bells { get; set; } = [];

    public void EnsureBells()
    {
        var defaults = DefaultBells();
        while (Bells.Count < Week.MaxPeriods)
        {
            var i = Bells.Count;
            Bells.Add(new BellPeriod { Number = i + 1, Start = defaults[i].Start, End = defaults[i].End });
        }
        for (var i = 0; i < Bells.Count; i++)
        {
            Bells[i].Number = i + 1;
            Bells[i].Start = BellTime.Normalize(Bells[i].Start) ?? Bells[i].Start;
            Bells[i].End = BellTime.Normalize(Bells[i].End) ?? Bells[i].End;
        }
        FixSpareBells();
    }

    partial void OnPeriodsPerDayChanging(int value) => FixSpareBells();

    /// <summary>
    /// Звонки уроков сверх дневного максимума на экране школы не видны, но нужны для отработок и если уроков станет больше.
    /// Если основные звонки сдвинули и запасные на них наехали, продолжаем ряд с перерывом 10 минут.
    /// </summary>
    private void FixSpareBells()
    {
        for (var i = Math.Max(1, PeriodsPerDay); i < Bells.Count; i++)
        {
            if (BellTime.Minutes(Bells[i - 1].End) is not { } prev) return;
            if (BellTime.Minutes(Bells[i].Start) is { } s && s >= prev && BellTime.Minutes(Bells[i].End) is { } e && e > s) continue;
            var start = prev + 10;
            if (start + 45 >= 24 * 60) return;
            (Bells[i].Start, Bells[i].End) = ($"{start / 60:00}:{start % 60:00}", $"{(start + 45) / 60:00}:{(start + 45) % 60:00}");
        }
    }

    public static List<BellPeriod> DefaultBells()
    {
        // 45 минут урок, перемены 10/20 минут
        string[][] t =
        [
            ["08:30", "09:15"], ["09:25", "10:10"], ["10:30", "11:15"], ["11:35", "12:20"],
            ["12:30", "13:15"], ["13:25", "14:10"], ["14:20", "15:05"], ["15:15", "16:00"],
            ["16:10", "16:55"], ["17:05", "17:50"],
        ];
        return t.Select((x, i) => new BellPeriod { Number = i + 1, Start = x[0], End = x[1] }).ToList();
    }
}

public partial class Subject : ObservableObject
{
    public Guid Id { get; set; } = Guid.NewGuid();

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(Display), nameof(OutsideNorm))]
    private string name = "";

    /// <summary>Уроки не входят в недельную норму класса; null — как принято (физкультура не входит).</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(OutsideNorm))]
    private bool? outsideLimit;

    [JsonIgnore]
    public bool OutsideNorm
    {
        get => OutsideLimit ?? Data.Norms.IsSport(Name);
        set => OutsideLimit = value;
    }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(Display))]
    private string shortName = "";

    /// <summary>Сложность по шкале трудности СанПиН (1 — самый лёгкий, 13 — самый трудный).</summary>
    [ObservableProperty] private int difficulty = 5;

    [ObservableProperty] private string color = "#D0EBFF";

    /// <summary>Уроки можно ставить парой — два подряд в один день (но не вразброс и не три).</summary>
    [ObservableProperty] private bool allowTwicePerDay = true;

    /// <summary>Вместо учителя класса — ответственный, который зависит от дня недели (физкультура в манеже и т.п.).</summary>
    [ObservableProperty] private bool byDay;

    /// <summary>Ответственные по дням недели (для ByDay); null — в этот день предмет не ставится.</summary>
    public Guid?[] DayTeacherIds { get; set; } = new Guid?[Week.MaxDays];

    public void SetDayTeacher(int day, Guid? id)
    {
        DayTeacherIds[day] = id;
        OnPropertyChanged(nameof(DayTeacherIds));
    }

    /// <summary>Группа родственных предметов (<see cref="SubjectGroup"/>); null — сам по себе.</summary>
    [ObservableProperty] private Guid? groupId;

    /// <summary>Только для чтения файлов до версии 4: аудитории теперь указывают в учебном плане.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] public Guid? DefaultRoomId { get; set; }
    /// <summary>То же: предмет проходил только в своей аудитории.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] public bool? RoomOnly { get; set; }

    [JsonIgnore] public string Display => string.IsNullOrWhiteSpace(ShortName) ? Name : ShortName;

    public override string ToString() => Name;
}

/// <summary>
/// Родственные предметы (алгебра и геометрия, английский и подготовка к экзамену): у класса за день
/// их вместе не больше <see cref="MaxPerDay"/>. Состав и название задаёт человек.
/// </summary>
public partial class SubjectGroup : ObservableObject
{
    public Guid Id { get; set; } = Guid.NewGuid();
    [ObservableProperty] private string name = "";
    [ObservableProperty] private int maxPerDay = 2;

    public override string ToString() => Name;
}

public partial class Teacher : ObservableObject
{
    public Guid Id { get; set; } = Guid.NewGuid();

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(Display))]
    private string fullName = "";

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(Display))]
    private string shortName = "";

    /// <summary>Не больше уроков в день; 0 — без ограничений.</summary>
    [ObservableProperty] private int maxLessonsPerDay;

    /// <summary>Какие предметы может вести (для автоназначения).</summary>
    public List<Guid> SubjectIds { get; set; } = [];

    /// <summary>Может дежурить (утром, на проверке домашних заданий).</summary>
    [ObservableProperty] private bool canDuty = true;

    public bool Teaches(Guid subjectId) => SubjectIds.Contains(subjectId);

    public void SetTeaches(Guid subjectId, bool on)
    {
        if (on == SubjectIds.Contains(subjectId)) return;
        if (on) SubjectIds.Add(subjectId);
        else SubjectIds.Remove(subjectId);
        OnPropertyChanged(nameof(SubjectIds));
    }

    /// <summary>Только для чтения файлов до версии 4: аудитории теперь указывают в учебном плане.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] public Guid? RoomId { get; set; }

    [ObservableProperty] private string notes = "";

    /// <summary>Доступность [день][урок]: 0 — свободен, 1 — нежелательно, 2 — не может.</summary>
    public int[][] Availability { get; set; } = NewGrid();

    [JsonIgnore] public string Display => !string.IsNullOrWhiteSpace(ShortName) ? ShortName : FullName;

    /// <summary>По дням: не может прийти до уроков / остаться после них (для дежурств).</summary>
    public bool[] NoMorningDuty { get; set; } = new bool[Week.MaxDays];
    public bool[] NoEveningDuty { get; set; } = new bool[Week.MaxDays];

    public bool DutyBlocked(bool morning, int day) => (morning ? NoMorningDuty : NoEveningDuty)[day];

    public void SetDutyBlocked(bool morning, int day, bool blocked)
    {
        (morning ? NoMorningDuty : NoEveningDuty)[day] = blocked;
        OnPropertyChanged(nameof(Availability));
    }

    public static int[][] NewGrid() =>
        Enumerable.Range(0, Week.MaxDays).Select(_ => new int[Week.MaxPeriods]).ToArray();

    public void NormalizeGrid()
    {
        if (NoMorningDuty is not { Length: Week.MaxDays }) NoMorningDuty = new bool[Week.MaxDays];
        if (NoEveningDuty is not { Length: Week.MaxDays }) NoEveningDuty = new bool[Week.MaxDays];
        if (Availability is null || Availability.Length < Week.MaxDays) Availability = NewGrid();
        for (var d = 0; d < Week.MaxDays; d++)
            if (Availability[d] is null || Availability[d].Length < Week.MaxPeriods)
            {
                var n = new int[Week.MaxPeriods];
                Availability[d]?.CopyTo(n, 0);
                Availability[d] = n;
            }
    }

    public SlotState GetSlot(int day, int period) => (SlotState)Availability[day][period];

    public void SetSlot(int day, int period, SlotState state)
    {
        Availability[day][period] = (int)state;
        OnPropertyChanged(nameof(Availability));
    }

    public static string MakeShort(string full)
    {
        var parts = full.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length == 0) return "";
        // English style: "Mary Johnson" -> "M. Johnson"
        if (parts.Length == 2 && L.Language == "en") return parts[0][0] + ". " + parts[1];
        var s = parts[0];
        if (parts.Length > 1) s += " " + parts[1][0] + ".";
        if (parts.Length > 2) s += parts[2][0] + ".";
        return s;
    }

    public override string ToString() => Display;
}

public partial class Room : ObservableObject
{
    public Guid Id { get; set; } = Guid.NewGuid();

    [ObservableProperty] private string name = "";

    /// <summary>Сколько классов/групп может заниматься одновременно (спортзал — 2 и т.п.).</summary>
    [ObservableProperty] private int capacity = 1;

    [ObservableProperty] private string notes = "";

    public override string ToString() => Name;
}

public partial class SchoolClass : ObservableObject
{
    public Guid Id { get; set; } = Guid.NewGuid();

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(Name))]
    private int grade = 5;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(Name))]
    private string letter = L.T("А");

    [ObservableProperty] private int maxLessonsPerDay = 6;

    /// <summary>С какого урока начинаются занятия (1 — с первого; 2 — для второй смены/позднего начала).</summary>
    [ObservableProperty] private int startPeriod = 1;

    /// <summary>Только для чтения файлов до версии 4: аудитории теперь указывают в учебном плане.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] public Guid? HomeRoomId { get; set; }
    [ObservableProperty] private Guid? classTeacherId;

    [JsonIgnore] public string Name => $"{Grade}{Letter}";

    public override string ToString() => Name;
}

/// <summary>Строка учебного плана: класс × предмет × учитель × часов в неделю.</summary>
public partial class CurriculumItem : ObservableObject
{
    public Guid Id { get; set; } = Guid.NewGuid();

    [ObservableProperty] private Guid classId;
    [ObservableProperty] private Guid subjectId;
    [ObservableProperty] private Guid? teacherId;
    [ObservableProperty] private Guid? roomId;

    [ObservableProperty] private int hoursPerWeek = 1;

    /// <summary>Пары: -1 — авто (программа старается ставить парами), 0 — без пар, N — ровно N пар.</summary>
    [ObservableProperty] private int doubleLessons = AutoPairs;
    public const int AutoPairs = -1;

    /// <summary>Класс делится на две группы (ин. яз., информатика, труд).</summary>
    [ObservableProperty] private bool isSplit;

    [ObservableProperty] private Guid? group2TeacherId;
    /// <summary>Другой предмет у второй группы в это же время (например, немецкий параллельно с английским).</summary>
    [ObservableProperty] private Guid? group2SubjectId;
    [ObservableProperty] private Guid? group2RoomId;

    /// <summary>Несколько аудиторий на выбор (история — Ауд. 4 или 7): программа берёт свободную. null — одна, <see cref="RoomId"/>.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public List<Guid>? RoomChoiceIds
    {
        get => _roomChoiceIds;
        set { _roomChoiceIds = value is { Count: > 1 } ? value : null; OnPropertyChanged(); }
    }
    private List<Guid>? _roomChoiceIds;

    /// <summary>Строки разных классов с одним JointId — общий урок: один учитель, время и аудитория.</summary>
    [ObservableProperty] private Guid? jointId;

    /// <summary>
    /// Строки разных классов с одним SyncId идут в одно время, но у каждого класса свой урок
    /// (в 9А IT, а в 9Б в это время английский). Часов должно быть поровну.
    /// </summary>
    [ObservableProperty] private Guid? syncId;

    /// <summary>Строки одного «групи міняються предметами» (<see cref="Data.GroupSwap"/>): в плане показываются одним блоком.</summary>
    [ObservableProperty] private Guid? swapId;

    /// <summary>Делает строку такой же, как у общего урока (кроме класса).</summary>
    public void CopyLessonFrom(CurriculumItem x)
    {
        (SubjectId, TeacherId, RoomId, HoursPerWeek, DoubleLessons) = (x.SubjectId, x.TeacherId, x.RoomId, x.HoursPerWeek, x.DoubleLessons);
        (IsSplit, Group2TeacherId, Group2SubjectId, Group2RoomId) = (x.IsSplit, x.Group2TeacherId, x.Group2SubjectId, x.Group2RoomId);
        RoomChoiceIds = x.RoomChoiceIds?.ToList();
    }

    public CurriculumItem Clone() => new()
    {
        Id = Guid.NewGuid(),
        ClassId = ClassId, SubjectId = SubjectId, TeacherId = TeacherId, RoomId = RoomId,
        HoursPerWeek = HoursPerWeek, DoubleLessons = DoubleLessons, IsSplit = IsSplit,
        Group2TeacherId = Group2TeacherId, Group2SubjectId = Group2SubjectId, Group2RoomId = Group2RoomId,
        RoomChoiceIds = RoomChoiceIds?.ToList(),
    };

    /// <summary>Число «единиц» расписания: сдвоенные уроки — одна единица длиной 2.</summary>
    [JsonIgnore] public bool IsAutoPairs => DoubleLessons < 0;
    [JsonIgnore] public int EffectiveDoubles => Math.Clamp(DoubleLessons, 0, Math.Max(0, HoursPerWeek) / 2);
    [JsonIgnore] public int UnitCount => Math.Max(0, HoursPerWeek) - EffectiveDoubles;
    public int UnitLength(int unit) => unit < EffectiveDoubles ? 2 : 1;
}

/// <summary>Размещение одной «единицы» урока в сетке.</summary>
public sealed class Placement
{
    public Guid ItemId { get; set; }
    public int Unit { get; set; }
    public int Day { get; set; }
    public int Period { get; set; }
    public int Length { get; set; } = 1;
    public bool Locked { get; set; }
    /// <summary>Аудитории, подобранные программой (первая и вторая группа); действуют, только если другой не указано.</summary>
    public Guid? RoomId { get; set; }
    public Guid? Room2Id { get; set; }

    public Placement Clone() => (Placement)MemberwiseClone();
}

public enum DutyKind { Morning = 0, Evening = 1, Study = 2 }

/// <summary>Настройки дежурств: утреннее и проверка домашних заданий.</summary>
public partial class DutySettings : ObservableObject
{
    [ObservableProperty] private bool morning;
    [ObservableProperty] private string morningStart = "08:30";
    [ObservableProperty] private string morningEnd = "09:00";
    [ObservableProperty] private int morningCount = 1;

    [ObservableProperty] private bool evening;
    [ObservableProperty] private string eveningStart = "16:00";
    [ObservableProperty] private string eveningEnd = "17:00";
    [ObservableProperty] private int eveningCount = 2;

    /// <summary>Заполнять пустые последние уроки выполнением домашних заданий.</summary>
    [ObservableProperty] private bool study;
    /// <summary>По какой урок заполнять (включительно).</summary>
    [ObservableProperty] private int studyUntil = 7;
    /// <summary>«Виконання ДЗ»: сколько классов у одного человека (0 — сколько угодно).</summary>
    [ObservableProperty] private int studyMax = 4;

    /// <summary>Сколько минут дежурный может ждать между своим уроком и дежурством; 0 — не важно.</summary>
    [ObservableProperty] private int maxWait = 90;

    /// <summary>Классы, которые не остаются на ДЗ.</summary>
    public List<Guid> SkipClassIds { get; set; } = [];
}

/// <summary>Одно дежурство: кто, в какой день и с какими классами.</summary>
public sealed class DutyAssignment
{
    public DutyKind Kind { get; set; }
    public int Day { get; set; }
    /// <summary>Номер места (если дежурных несколько) или урока — для Study.</summary>
    public int Index { get; set; }
    /// <summary>Который по счёту человек на том же «Виконанні ДЗ».</summary>
    public int Place { get; set; }
    public Guid? TeacherId { get; set; }
    public List<Guid> ClassIds { get; set; } = [];
    public bool Locked { get; set; }
}

public enum DateChangeKind { Cancel = 0, Substitute = 1, Activity = 2, Extra = 3 }

/// <summary>Изменение на конкретную дату. Основное расписание при этом не меняется.</summary>
public sealed class DateChange
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public DateOnly Date { get; set; }
    public DateChangeKind Kind { get; set; }
    public Guid ClassId { get; set; }
    public int Period { get; set; }
    /// <summary>Урок основного расписания (для отмены и замены).</summary>
    public Guid? ItemId { get; set; }
    public int Unit { get; set; }
    public Guid? SubjectId { get; set; }
    public Guid? TeacherId { get; set; }
    public Guid? RoomId { get; set; }
    public string Text { get; set; } = "";
    /// <summary>Отменённый урок нужно отработать.</summary>
    public bool NeedsMakeup { get; set; }
    /// <summary>Этот дополнительный урок — отработка отменённого (Id изменения с Kind = Cancel).</summary>
    public Guid? MakeupOf { get; set; }
}

/// <summary>Сохранённый вариант расписания.</summary>
public sealed class ScheduleVariant
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public string Name { get; set; } = "";
    public DateTime SavedAt { get; set; } = DateTime.Now;
    public List<Placement> Placements { get; set; } = [];
}

public sealed class Project
{
    public const int CurrentFormat = 4;

    public int FormatVersion { get; set; } = CurrentFormat;
    public SchoolSettings Settings { get; set; } = new();
    public ObservableCollection<Subject> Subjects { get; set; } = [];
    public ObservableCollection<SubjectGroup> SubjectGroups { get; set; } = [];
    public ObservableCollection<Teacher> Teachers { get; set; } = [];
    public ObservableCollection<Room> Rooms { get; set; } = [];
    public ObservableCollection<SchoolClass> Classes { get; set; } = [];
    public ObservableCollection<CurriculumItem> Curriculum { get; set; } = [];
    public List<Placement> Placements { get; set; } = [];
    public DateTime? GeneratedAt { get; set; }
    public List<DutyAssignment> Duties { get; set; } = [];
    public List<DateChange> DateChanges { get; set; } = [];
    public List<ScheduleVariant> Variants { get; set; } = [];

    public Subject? FindSubject(Guid? id) => id is null ? null : Subjects.FirstOrDefault(x => x.Id == id);
    public Teacher? FindTeacher(Guid? id) => id is null ? null : Teachers.FirstOrDefault(x => x.Id == id);
    public Room? FindRoom(Guid? id) => id is null ? null : Rooms.FirstOrDefault(x => x.Id == id);
    public SchoolClass? FindClass(Guid? id) => id is null ? null : Classes.FirstOrDefault(x => x.Id == id);
    public CurriculumItem? FindItem(Guid? id) => id is null ? null : Curriculum.FirstOrDefault(x => x.Id == id);

    public IEnumerable<SchoolClass> SortedClasses() =>
        Classes.OrderBy(c => c.Grade).ThenBy(c => c.Letter, StringComparer.CurrentCulture);

    public IEnumerable<Teacher> SortedTeachers() =>
        Teachers.OrderBy(t => t.Display, StringComparer.CurrentCulture);

    public int ClassHours(Guid classId) => Curriculum.Where(c => c.ClassId == classId).Sum(c => Math.Max(0, c.HoursPerWeek));

    /// <summary>Часы, которые сравнивают с недельной нормой: без предметов «поза нормою».</summary>
    public int ClassLoad(Guid classId) => Curriculum.Where(c => c.ClassId == classId && FindSubject(c.SubjectId) is not { OutsideNorm: true }).Sum(c => Math.Max(0, c.HoursPerWeek));

    /// <summary>Строки общего урока по порядку классов; у обычного урока — только он сам.</summary>
    public List<CurriculumItem> JointItems(CurriculumItem it) => it.JointId is not { } id ? [it]
        : SortedClasses().SelectMany(c => Curriculum.Where(x => x.ClassId == c.Id && x.JointId == id)).ToList();

    /// <summary>Представляет общий урок там, где он считается один раз (нагрузка учителя, его расписание).</summary>
    /// <summary>Уроки других классов, которые идут в то же время (сама строка — первой).</summary>
    public List<CurriculumItem> SyncItems(CurriculumItem it) => it.SyncId is not { } id ? [it]
        : [it, .. SortedClasses().SelectMany(c => Curriculum.Where(x => x.ClassId == c.Id && x.SyncId == id && x != it))];

    public bool IsMainOfJoint(CurriculumItem it) => it.JointId is null || JointItems(it).FirstOrDefault() is not { } first || first == it;

    /// <summary>«9А» или «9А + 9Б» для общего урока.</summary>
    public string ClassNames(CurriculumItem it) => string.Join(" + ", JointItems(it).Select(x => FindClass(x.ClassId)?.Name));

    /// <summary>Урок ведёт ответственный по дню недели, а не учитель из плана.</summary>
    public bool IsByDay(CurriculumItem it) => FindSubject(it.SubjectId)?.ByDay == true;

    public int TeacherHours(Guid teacherId)
    {
        var byDay = Subjects.Where(s => s.ByDay).Select(s => s.Id).ToHashSet();
        return Curriculum.Where(c => !byDay.Contains(c.SubjectId) && (c.TeacherId == teacherId || c.IsSplit && c.Group2TeacherId == teacherId) && IsMainOfJoint(c))
            .Sum(c => (c.TeacherId == teacherId ? c.HoursPerWeek : 0) + (c.IsSplit && c.Group2TeacherId == teacherId ? c.HoursPerWeek : 0));
    }

    /// <summary>Строка плана заполнена: выбран предмет и есть кому вести.</summary>
    public bool IsComplete(CurriculumItem it)
    {
        var s = FindSubject(it.SubjectId);
        if (s is null) return false;
        if (s.ByDay) return s.DayTeacherIds.Any(x => x != null);
        return it.TeacherId != null && (!it.IsSplit || it.Group2TeacherId != null);
    }

    /// <summary>Кто ведёт урок в этот день (с учётом ответственных по дням).</summary>
    public Teacher? TeacherFor(CurriculumItem it, int day, int group = 1)
    {
        var s = FindSubject(it.SubjectId);
        if (s is { ByDay: true }) return day >= 0 && day < s.DayTeacherIds.Length ? FindTeacher(s.DayTeacherIds[day]) : null;
        return FindTeacher(group == 2 ? it.Group2TeacherId : it.TeacherId);
    }

    /// <summary>Приводит проект в согласованное состояние после загрузки.</summary>
    public void Normalize()
    {
        RepairFile();
        Settings.EnsureBells();
        Settings.EnsureLimits();
        Settings.Duty ??= new DutySettings();
        foreach (var s in Subjects)
            if (s.DayTeacherIds is null || s.DayTeacherIds.Length != Week.MaxDays)
            {
                var old = s.DayTeacherIds ?? [];
                s.DayTeacherIds = Enumerable.Range(0, Week.MaxDays).Select(i => i < old.Length ? old[i] : null).ToArray();
            }
        if (FormatVersion < 2) Upgrade();
        Data.RoomPlan.MoveFromOldPlaces(this);
        FormatVersion = Math.Max(FormatVersion, CurrentFormat);
        SubjectGroups ??= [];
        foreach (var s in Subjects) if (s.GroupId is { } g && SubjectGroups.All(x => x.Id != g)) s.GroupId = null;
        foreach (var g in Curriculum.Where(i => i.JointId != null).GroupBy(i => i.JointId).Where(g => g.Count() < 2).ToList())
            foreach (var i in g) i.JointId = null;
        foreach (var g in Curriculum.Where(i => i.SyncId != null).GroupBy(i => i.SyncId).Where(g => g.Count() < 2).ToList())
            foreach (var i in g) i.SyncId = null;
        Data.GroupSwap.Detect(this);
        Settings.DaysPerWeek = Math.Clamp(Settings.DaysPerWeek, 1, Week.MaxDays);
        Settings.PeriodsPerDay = Math.Clamp(Settings.PeriodsPerDay, 1, Week.MaxPeriods);
        foreach (var t in Teachers) t.NormalizeGrid();
    }

    /// <summary>
    /// Файл могли обрезать, склеить или поправить руками. Всё, что можно понять, остаётся;
    /// пустые и невозможные записи убираются, чтобы программа не споткнулась о них потом.
    /// </summary>
    private void RepairFile()
    {
        Settings ??= new();
        Settings.Duty ??= new();
        Settings.Duty.SkipClassIds ??= [];
        Settings.Bells ??= [];
        Settings.WeeklyLimits ??= [];
        Subjects ??= []; SubjectGroups ??= []; Teachers ??= []; Rooms ??= []; Classes ??= []; Curriculum ??= [];
        Placements ??= []; Duties ??= []; DateChanges ??= []; Variants ??= [];
        static void Clean<T>(ObservableCollection<T> list, Func<T, Guid>? id = null) where T : class
        {
            var seen = new HashSet<Guid>();
            for (var i = 0; i < list.Count; i++)
                if (list[i] is null || id != null && !seen.Add(id(list[i]))) list.RemoveAt(i--);
        }
        Clean(Settings.Bells);
        Clean(Subjects, x => x.Id); Clean(SubjectGroups, x => x.Id); Clean(Teachers, x => x.Id);
        Clean(Rooms, x => x.Id); Clean(Classes, x => x.Id); Clean(Curriculum, x => x.Id);
        foreach (var s in Subjects) (s.Name, s.ShortName, s.Color) = (s.Name ?? "", s.ShortName ?? "", s.Color ?? "#E2E8F0");
        foreach (var g in SubjectGroups) g.Name ??= "";
        foreach (var r in Rooms) r.Name ??= "";
        foreach (var c in Classes) (c.Letter, c.StartPeriod, c.MaxLessonsPerDay) = (c.Letter ?? "", Math.Clamp(c.StartPeriod, 1, Week.MaxPeriods), Math.Clamp(c.MaxLessonsPerDay, 1, Week.MaxPeriods));
        foreach (var t in Teachers)
        {
            (t.FullName, t.ShortName) = (t.FullName ?? "", t.ShortName ?? "");
            t.SubjectIds ??= [];
        }
        foreach (var it in Curriculum) it.HoursPerWeek = Math.Clamp(it.HoursPerWeek, 0, Week.MaxDays * Week.MaxPeriods);
        static bool Fits(Placement? x) => x is { Day: >= 0 and < Week.MaxDays, Period: >= 0, Length: > 0 } && x.Period + x.Length <= Week.MaxPeriods;
        Placements.RemoveAll(x => !Fits(x));
        Variants.RemoveAll(x => x is null);
        foreach (var v in Variants) { v.Name ??= ""; (v.Placements ??= []).RemoveAll(x => !Fits(x)); }
        Duties.RemoveAll(x => x is null || x.Day is < 0 or >= Week.MaxDays || x.Index is < 0 or >= Week.MaxPeriods || x.Place < 0);
        Duties = Duties.DistinctBy(x => (x.Kind, x.Day, x.Index, x.Place)).ToList();
        foreach (var d in Duties) d.ClassIds ??= [];
        DateChanges.RemoveAll(x => x is null);
        foreach (var d in DateChanges) d.Text ??= "";
    }

    /// <summary>Перенос данных из файлов прежних версий программы.</summary>
    private void Upgrade()
    {
        // «Пар: 0» раньше стояло по умолчанию — теперь это «Авто»
        foreach (var it in Curriculum) if (it.DoubleLessons == 0) it.DoubleLessons = CurriculumItem.AutoPairs;
        // максимум, равный всей сетке, ничего не ограничивал
        foreach (var t in Teachers) if (t.MaxLessonsPerDay >= Settings.PeriodsPerDay) t.MaxLessonsPerDay = 0;
        // какие предметы ведёт учитель — из плана
        foreach (var it in Curriculum)
        {
            var s2 = it.Group2SubjectId ?? it.SubjectId;
            if (FindTeacher(it.TeacherId) is { } t1 && !t1.Teaches(it.SubjectId)) t1.SubjectIds.Add(it.SubjectId);
            if (it.IsSplit && FindTeacher(it.Group2TeacherId) is { } t2 && !t2.Teaches(s2)) t2.SubjectIds.Add(s2);
        }
        // «Каб. 5» → «Ауд. 5»; названия, введённые вручную, не трогаем
        foreach (var r in Rooms)
        {
            var m = System.Text.RegularExpressions.Regex.Match(r.Name.Trim(), @"^(?:Каб\.?|Кабінет|Кабинет)\s*(\d+)$",
                System.Text.RegularExpressions.RegexOptions.IgnoreCase);
            if (m.Success) r.Name = L.F("Ауд. {0}", m.Groups[1].Value);
        }
        foreach (var b in Settings.Bells)
        {
            b.Start = BellTime.Normalize(b.Start) ?? b.Start;
            b.End = BellTime.Normalize(b.End) ?? b.End;
        }
    }
}
