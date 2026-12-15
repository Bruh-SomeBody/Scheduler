using System.Globalization;
using System.Reflection;

namespace ScheduleCreator.Core.Localization;

/// <summary>
/// Простая локализация: ключ — исходная русская строка, перевод берётся из встроенного
/// ресурса Strings.tsv (столбцы: ru, uk, en). Если перевода нет — возвращается ключ.
/// </summary>
public static class L
{
    /// <summary>Внутренние столбцы таблицы: ключи — русские строки (в интерфейсе не показываются).</summary>
    private static readonly string[] Codes = ["ru", "uk", "en"];

    /// <summary>Доступные языки интерфейса.</summary>
    public static readonly string[] Languages = ["uk", "en"];
    public static readonly string[] LanguageNames = ["Українська", "English"];

    private static readonly Dictionary<string, string>[] Tables = Load();
    private static int index = 1;

    public static event Action? LanguageChanged;

    /// <summary>Текущий язык: ru, uk или en.</summary>
    public static string Language
    {
        get => Codes[index];
        set
        {
            var i = Array.IndexOf(Codes, value);
            if (i < 1) i = 1; // русский убран — по умолчанию украинский
            if (i == index) return;
            index = i;
            Culture = CultureInfo.GetCultureInfo(Codes[i]);
            LanguageChanged?.Invoke();
        }
    }

    public static CultureInfo Culture { get; private set; } = CultureInfo.GetCultureInfo("uk");

    /// <summary>Язык по умолчанию — по языку Windows.</summary>
    public static string SystemDefault()
    {
        var two = CultureInfo.CurrentUICulture.TwoLetterISOLanguageName;
        return two == "en" ? "en" : "uk";
    }

    /// <summary>Перевод строки.</summary>
    public static string T(string ru)
    {
        if (string.IsNullOrEmpty(ru)) return ru;
        return Tables[index].TryGetValue(ru, out var s) ? s : ru;
    }

    /// <summary>Перевод строки с подстановкой аргументов {0}, {1}…</summary>
    public static string F(string ru, params object?[] args) => string.Format(Culture, T(ru), args);

    /// <summary>Перевод на заданный язык (для сопоставления названий).</summary>
    public static string In(string lang, string ru)
    {
        var i = Array.IndexOf(Codes, lang);
        if (i <= 0) return ru;
        return Tables[i].TryGetValue(ru, out var s) ? s : ru;
    }

    /// <summary>Все варианты строки на всех языках.</summary>
    public static IEnumerable<string> AllForms(string ru)
    {
        yield return ru;
        for (var i = 1; i < Tables.Length; i++)
            if (Tables[i].TryGetValue(ru, out var s)) yield return s;
    }

    /// <summary>Ключи без перевода (для проверки полноты).</summary>
    public static IEnumerable<string> Missing(IEnumerable<string> keys, string lang)
    {
        var i = Array.IndexOf(Codes, lang);
        return keys.Where(k => i > 0 && !Tables[i].ContainsKey(k));
    }

    private static Dictionary<string, string>[] Load()
    {
        var tables = new[] { new Dictionary<string, string>(), new Dictionary<string, string>(), new Dictionary<string, string>() };
        Read("Strings.tsv", 3, parts =>
        {
            var key = Unescape(parts[0]);
            for (var i = 1; i < 3; i++)
            {
                var v = Unescape(parts[i]);
                if (v.Length > 0) tables[i][key] = v;
            }
        });
        // строки, ключ которых — сразу украинский текст: нужен только английский перевод
        Read("Extra.tsv", 2, parts => tables[2][Unescape(parts[0])] = Unescape(parts[1]));
        return tables;
    }

    private static void Read(string file, int columns, Action<string[]> row)
    {
        var asm = Assembly.GetExecutingAssembly();
        var name = asm.GetManifestResourceNames().FirstOrDefault(n => n.EndsWith("." + file, StringComparison.Ordinal));
        if (name == null) return;
        using var reader = new StreamReader(asm.GetManifestResourceStream(name)!);
        while (reader.ReadLine() is { } line)
        {
            if (line.Length == 0 || line.StartsWith('#')) continue;
            var parts = line.Split('\t');
            if (parts.Length >= columns) row(parts);
        }
    }

    private static string Unescape(string s) => s.Replace("\\n", "\n").Replace("\\t", "\t");
}
