using CommunityToolkit.Mvvm.ComponentModel;
using ScheduleCreator.Core.Engine;
using Ui = Wpf.Ui.Controls;

namespace ScheduleCreator.App;

/// <summary>Пункт меню слева. Для шагов (1–8) показывается отметка «готово».</summary>
public sealed partial class NavItem(string key, string titleKey, Ui.SymbolRegular symbol, Func<FrameworkElement> create, int step = 0)
    : ObservableObject
{
    public string Key { get; } = key;
    public string TitleKey { get; } = titleKey;
    public Ui.SymbolRegular Symbol { get; } = symbol;
    public Func<FrameworkElement> Create { get; } = create;
    /// <summary>Номер шага (0 — не шаг, например «Головна»).</summary>
    public int Step { get; } = step;

    public string Title => L.T(TitleKey);
    public string Tip => Status.Length > 0 ? $"{Title}: {Status}" : Title;

    [ObservableProperty] private bool done;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(Tip))]
    private string status = "";

    public void RefreshTitle()
    {
        OnPropertyChanged(nameof(Title));
        OnPropertyChanged(nameof(Tip));
    }
}

/// <summary>Готовность шагов: одна логика для меню, главной и кнопки «Далі».</summary>
public static class Steps
{
    /// <summary>Каждый шаг опирается только на предыдущие: аудитории и предметы нужны учителям, учителя — классам.</summary>
    public static readonly string[] Order = ["school", "rooms", "subjects", "teachers", "classes", "curriculum", "schedule", "export"];

    /// <summary>Шаг «Школа» считается пройденным, когда его открыли или уже есть данные.</summary>
    public static bool SchoolVisited { get; set; }

    public static (string Status, bool Done) Get(string key, Project p, ScheduleAnalysis? a)
    {
        switch (key)
        {
            case "school":
                var bells = BellTime.Check(p.Settings.Bells, p.Settings.PeriodsPerDay).Count;
                return (bells > 0 ? L.T("перевірте дзвінки") : L.F("{0} дн. × {1} уроков", p.Settings.DaysPerWeek, p.Settings.PeriodsPerDay),
                    bells == 0 && (SchoolVisited || p.Classes.Count > 0 || p.Subjects.Count > 0));
            case "rooms":
                return (p.Rooms.Count == 0 ? L.T("необязательно") : L.F("{0} ауд.", p.Rooms.Count), p.Rooms.Count > 0 && p.Rooms.All(r => r.Name.Length > 0));
            case "subjects":
                var noName = p.Subjects.Count(s => string.IsNullOrWhiteSpace(s.Name));
                return (noName > 0 ? L.F("без назви: {0}", noName) : L.F("{0} предм.", p.Subjects.Count), p.Subjects.Count > 0 && noName == 0);
            case "teachers":
                var blank = p.Teachers.Count(t => string.IsNullOrWhiteSpace(t.FullName));
                return (blank > 0 ? L.F("без імені: {0}", blank) : L.F("{0} учит.", p.Teachers.Count), p.Teachers.Count > 0 && blank == 0);
            case "classes":
                return (L.F("{0} кл.", p.Classes.Count), p.Classes.Count > 0);
            case "curriculum":
                if (p.Curriculum.Count == 0) return (L.T("не заповнено"), false);
                var empty = p.Classes.Where(c => p.ClassHours(c.Id) == 0).Select(c => c.Name).ToList();
                if (empty.Count > 0) return (L.F("не заповнено: {0}", string.Join(", ", empty)), false);
                var open = p.Curriculum.Count(i => !p.IsComplete(i));
                return (open > 0 ? L.F("рядків без учителя чи предмета: {0}", open) : L.F("{0} год на тиждень", p.Curriculum.Sum(i => i.HoursPerWeek)), open == 0);
            case "schedule":
                if (a is null || a.PlacedCount == 0) return (L.T("не составлено"), false);
                if (a.ErrorCount > 0) return (L.F("накладок: {0}", a.ErrorCount), false);
                return (a.UnplacedCount > 0 ? L.F("не розміщено {0} год", a.UnplacedCount) : L.T("без накладок"), a.UnplacedCount == 0);
            default:
                return ("", false);
        }
    }

    public static string? Next(string key)
    {
        var i = Array.IndexOf(Order, key);
        return i >= 0 && i + 1 < Order.Length ? Order[i + 1] : null;
    }

    public static string? Prev(string key)
    {
        var i = Array.IndexOf(Order, key);
        return i > 0 ? Order[i - 1] : null;
    }
}
