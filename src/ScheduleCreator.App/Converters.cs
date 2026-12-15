using System.Globalization;
using System.Windows.Data;
using System.Windows.Media;
using ScheduleCreator.Core.Export;

namespace ScheduleCreator.App;

public sealed class HexToBrushConverter : IValueConverter
{
    public object Convert(object value, Type targetType, object parameter, CultureInfo culture) => ColorUtil.FromHex(value as string);
    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture) => Binding.DoNothing;
}

/// <summary>Строка списка классов: сколько часов в плане и не больше ли это нормы.</summary>
public sealed class ClassRow
{
    public SchoolClass Class { get; }
    public string Name => Class.Name;
    public int Hours { get; }
    public int Limit { get; }
    public double Fill => Math.Min(1, Hours / (double)Math.Max(1, Limit)) * 100;
    public bool Over => Hours > Limit;
    // в норму — без «поза нормою», в скобках — все уроки
    public string Text => All == 0 ? L.T("не заповнено") : All > Hours ? L.F("{0} ({1}) год", Hours, All) : L.F("{0} год", All);
    public string Note => Over ? L.F("на {0} більше норми", Hours - Limit) : "";
    public Brush Color => Over ? ColorUtil.FromHex("#EF4444") : ColorUtil.FromHex("#3B82F6");
    /// <summary>Сколько всего уроков вместе с теми, что вне нормы.</summary>
    public int All { get; }
    public string Tip => L.F("{0} уроків на тиждень. Найбільше за нормами для {1} класу — {2}.", Hours, Class.Grade, Limit) +
                         (All > Hours ? "\n" + L.F("Ще {0} год поза нормою (наприклад, фізкультура).", All - Hours) : "") +
                         (Over ? "\n" + L.F("Зараз на {0} більше.", Hours - Limit) : "");

    public ClassRow(SchoolClass c)
    {
        Class = c;
        var p = AppState.Instance.Project;
        Hours = p.ClassLoad(c.Id);
        All = p.ClassHours(c.Id);
        Limit = p.Settings.WeeklyLimit(c.Grade);
    }
}

public sealed class ClassRowConverter : IValueConverter
{
    public static ClassRowConverter Instance { get; } = new();
    public object? Convert(object value, Type targetType, object parameter, CultureInfo culture) => value is SchoolClass c ? new ClassRow(c) : null;
    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture) => Binding.DoNothing;
}

/// <summary>«+ 9Б» у общего урока в учебном плане.</summary>
public sealed class JointNamesConverter : IValueConverter
{
    public static JointNamesConverter Instance { get; } = new();

    public object Convert(object value, Type targetType, object parameter, CultureInfo culture)
    {
        if (value is not CurriculumItem it) return "";
        var p = AppState.Instance.Project;
        if (it.SyncId != null)
            return "= " + string.Join(", ", p.SyncItems(it).Skip(1).Select(x => p.FindClass(x.ClassId)?.Name + " " + p.FindSubject(x.SubjectId)?.Display));
        var names = it.JointId is null ? [] : p.JointItems(it).Where(x => x != it).Select(x => p.FindClass(x.ClassId)?.Name).ToList();
        return names.Count == 0 ? "—" : "+ " + string.Join(", ", names);
    }

    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture) => Binding.DoNothing;
}

public sealed class TeacherHoursConverter : IValueConverter
{
    public object Convert(object value, Type targetType, object parameter, CultureInfo culture) =>
        value is Teacher t ? TimetableBuilder.TeacherPlaced(AppState.Instance.Project, t.Id).ToString() : "";

    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture) => Binding.DoNothing;
}

public sealed class SubjectHoursConverter : IValueConverter
{
    public object Convert(object value, Type targetType, object parameter, CultureInfo culture) =>
        value is Subject s ? AppState.Instance.Project.Curriculum.Where(i => i.SubjectId == s.Id || i.IsSplit && i.Group2SubjectId == s.Id).Sum(i => i.HoursPerWeek).ToString() : "";

    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture) => Binding.DoNothing;
}

public static class ColorUtil
{
    private static readonly Dictionary<string, SolidColorBrush> Cache = [];

    public static SolidColorBrush FromHex(string? hex, byte alpha = 255)
    {
        hex ??= "#E6E9EC";
        var key = hex + alpha;
        if (Cache.TryGetValue(key, out var b)) return b;
        Color c;
        try { c = (Color)ColorConverter.ConvertFromString(hex); }
        catch (FormatException) { c = Color.FromRgb(0xE6, 0xE9, 0xEC); }
        c.A = alpha;
        b = new SolidColorBrush(c);
        b.Freeze();
        Cache[key] = b;
        return b;
    }

    public static SolidColorBrush Darker(string? hex, double amount)
    {
        var baseColor = FromHex(hex).Color;
        var c = Color.FromRgb((byte)(baseColor.R * (1 - amount)), (byte)(baseColor.G * (1 - amount)), (byte)(baseColor.B * (1 - amount)));
        var b = new SolidColorBrush(c);
        b.Freeze();
        return b;
    }
}

/// <summary>Кто занимается в аудитории: «Алла — 17, Каріна — 15 (32 з 35)».</summary>
public sealed class RoomUseConverter : IValueConverter
{
    public static RoomUseConverter Instance { get; } = new();

    public object Convert(object value, Type targetType, object parameter, CultureInfo culture) =>
        value is not Room r || ScheduleCreator.Core.Engine.RoomFinder.Loads(AppState.Instance.Project).FirstOrDefault(x => x.Room == r) is not { } x ? ""
        : x.Hours == 0 ? L.T("вільна") : x.Who + "  " + L.F("({0} з {1})", x.Hours, x.Places);

    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture) => Binding.DoNothing;
}
