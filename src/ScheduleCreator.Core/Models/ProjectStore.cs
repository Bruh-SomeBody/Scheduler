using System.Text.Encodings.Web;
using System.Text.Json;

namespace ScheduleCreator.Core.Models;

/// <summary>Файл создан в более новой версии программы.</summary>
public sealed class NewerFormatException(Project project) : Exception
{
    public Project Project { get; } = project;
}

public static class ProjectStore
{
    public const string Extension = ".scheduler";
    // старые файлы .raspisanie открываются, но в списке не показываются; сохраняется только .scheduler
    public static string FileFilter => L.T("Проект расписания") + " (*.scheduler)|*.scheduler;*.raspisanie|JSON (*.json)|*.json|" + L.T("Все файлы") + "|*.*";
    public static string SaveFilter => L.T("Проект расписания") + " (*.scheduler)|*.scheduler";

    private static readonly JsonSerializerOptions Options = new()
    {
        WriteIndented = true,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
    };

    private static readonly JsonSerializerOptions Compact = new() { Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping };

    public static string ToJson(Project p, bool indented = false) => JsonSerializer.Serialize(p, indented ? Options : Compact);

    public static Project FromJson(string json)
    {
        var p = JsonSerializer.Deserialize<Project>(json, Options)
                ?? throw new InvalidDataException(L.T("Файл проекта пуст или повреждён."));
        p.Normalize();
        return p;
    }

    public static void Save(Project project, string path) => WriteAtomic(path, ToJson(project, indented: true));

    public static void WriteAtomic(string path, string text)
    {
        var tmp = path + ".tmp";
        File.WriteAllText(tmp, text);
        File.Move(tmp, path, overwrite: true);
    }

    /// <summary>Открывает проект. Файл из более новой версии — через <see cref="NewerFormatException"/>.</summary>
    public static Project Load(string path)
    {
        var json = File.ReadAllText(path);
        var version = PeekVersion(json);
        var p = FromJson(json);
        if (version > Project.CurrentFormat) throw new NewerFormatException(p);
        return p;
    }

    public static int PeekVersion(string json)
    {
        using var doc = JsonDocument.Parse(json);
        return doc.RootElement.ValueKind == JsonValueKind.Object &&
               doc.RootElement.TryGetProperty(nameof(Project.FormatVersion), out var v) && v.ValueKind == JsonValueKind.Number && v.TryGetInt32(out var n) ? n : 1;
    }

    /// <summary>
    /// Перед первой перезаписью файла старого формата сохраняет рядом его копию.
    /// Возвращает путь копии или null, если копия не нужна.
    /// </summary>
    public static string? BackupOldFormat(string path)
    {
        if (!File.Exists(path)) return null;
        try
        {
            if (PeekVersion(File.ReadAllText(path)) >= Project.CurrentFormat) return null;
        }
        catch (JsonException) { /* файл повреждён — копия тем более нужна */ }
        var dir = Path.GetDirectoryName(path) ?? "";
        string Name(string n) => Path.Combine(dir, $"{Path.GetFileNameWithoutExtension(path)} ({L.T("копія до оновлення")}{n}){Path.GetExtension(path)}");
        var copy = Name("");
        for (var i = 2; File.Exists(copy); i++) copy = Name($" {i}"); // копия от прошлого обновления остаётся
        File.Copy(path, copy);
        return copy;
    }

    public static Project CloneProject(Project p) => FromJson(ToJson(p));
}
