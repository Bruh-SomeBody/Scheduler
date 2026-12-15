using System.Globalization;
using System.Text.Json;

namespace ScheduleCreator.Core.Models;

/// <summary>Копия проекта в списке автосохранений.</summary>
public sealed record AutosaveInfo(string Path, DateTime Time, string SchoolName, int Classes, bool HasSchedule, string? OriginalPath);

/// <summary>
/// Автосохранение: текущая копия каждые несколько секунд после правки и история копий.
/// Копии лежат отдельно от файлов пользователя и никогда их не перезаписывают.
/// </summary>
public sealed class AutosaveStore(string dir, int pid)
{
    private const string Stamp = "yyyy-MM-dd_HH-mm-ss";
    private static readonly TimeSpan HistoryStep = TimeSpan.FromMinutes(5);
    private DateTime _lastHistory = DateTime.MinValue;

    private string CurrentPath => System.IO.Path.Combine(dir, $"current-{pid}{ProjectStore.Extension}");

    /// <summary>Записать текущее состояние; раз в несколько минут — ещё и в историю.</summary>
    public void Write(string json, string? originalPath, DateTime now)
    {
        Directory.CreateDirectory(dir);
        ProjectStore.WriteAtomic(CurrentPath, json);
        WriteMeta(CurrentPath, originalPath);
        if (now - _lastHistory < HistoryStep) return;
        _lastHistory = now;
        AddHistory(json, originalPath, now);
    }

    public void AddHistory(string json, string? originalPath, DateTime now)
    {
        Directory.CreateDirectory(dir);
        var path = System.IO.Path.Combine(dir, now.ToString(Stamp, CultureInfo.InvariantCulture) + ProjectStore.Extension);
        ProjectStore.WriteAtomic(path, json);
        WriteMeta(path, originalPath);
        Prune(now);
    }

    /// <summary>Обычное завершение: рабочая копия больше не нужна (несохранённое уходит в историю).</summary>
    public void Finish(bool keepInHistory, DateTime now)
    {
        if (!File.Exists(CurrentPath)) return;
        if (keepInHistory) AddHistory(File.ReadAllText(CurrentPath), ReadMeta(CurrentPath), now);
        Delete(CurrentPath);
    }

    /// <summary>Копия, оставшаяся после сбоя: её процесс уже не работает.</summary>
    public AutosaveInfo? FindCrashed(Func<int, bool> isAlive)
    {
        if (!Directory.Exists(dir)) return null;
        return Directory.GetFiles(dir, "current-*" + ProjectStore.Extension)
            .Where(f => int.TryParse(System.IO.Path.GetFileNameWithoutExtension(f)["current-".Length..], out var id) && id != pid && !isAlive(id))
            .Select(Describe).Where(x => x != null).OrderByDescending(x => x!.Time).FirstOrDefault();
    }

    /// <summary>Убрать оставшуюся после сбоя копию, сохранив её в истории.</summary>
    public void Archive(AutosaveInfo info)
    {
        if (!File.Exists(info.Path)) return;
        AddHistory(File.ReadAllText(info.Path), info.OriginalPath, info.Time);
        Delete(info.Path);
    }

    public List<AutosaveInfo> History()
    {
        if (!Directory.Exists(dir)) return [];
        return Directory.GetFiles(dir, "*" + ProjectStore.Extension)
            .Where(f => TimeOf(f) != null)
            .Select(Describe).OfType<AutosaveInfo>().OrderByDescending(x => x.Time).ToList();
    }

    /// <summary>20 последних копий за сегодня и по одной за каждый из 30 предыдущих дней.</summary>
    private void Prune(DateTime now)
    {
        var files = Directory.GetFiles(dir, "*" + ProjectStore.Extension)
            .Select(f => (f, t: TimeOf(f))).Where(x => x.t != null).OrderByDescending(x => x.t).ToList();
        var keep = files.Where(x => x.t!.Value.Date == now.Date).Take(20).Select(x => x.f).ToHashSet();
        foreach (var g in files.Where(x => x.t!.Value.Date != now.Date && x.t.Value.Date >= now.Date.AddDays(-30)).GroupBy(x => x.t!.Value.Date))
            keep.Add(g.First().f);
        foreach (var (f, _) in files) if (!keep.Contains(f)) Delete(f);
    }

    private static DateTime? TimeOf(string path) =>
        DateTime.TryParseExact(System.IO.Path.GetFileNameWithoutExtension(path), Stamp, CultureInfo.InvariantCulture, DateTimeStyles.None, out var t) ? t : null;

    private static AutosaveInfo? Describe(string path)
    {
        try
        {
            using var doc = JsonDocument.Parse(File.ReadAllText(path));
            var r = doc.RootElement;
            // пустой проект восстанавливать незачем
            if (r.GetProperty("Classes").GetArrayLength() + r.GetProperty("Teachers").GetArrayLength() + r.GetProperty("Subjects").GetArrayLength() == 0) return null;
            var name = r.GetProperty("Settings").GetProperty("SchoolName").GetString() ?? "";
            return new AutosaveInfo(path, TimeOf(path) ?? File.GetLastWriteTime(path), name,
                r.GetProperty("Classes").GetArrayLength(), r.GetProperty("Placements").GetArrayLength() > 0, ReadMeta(path));
        }
        catch (Exception ex) when (ex is IOException or JsonException or KeyNotFoundException or InvalidOperationException or UnauthorizedAccessException)
        {
            return null; // повреждённая копия в списке не нужна
        }
    }

    private static string MetaPath(string path) => path + ".path";

    private static void WriteMeta(string path, string? original)
    {
        if (original is null) { if (File.Exists(MetaPath(path))) File.Delete(MetaPath(path)); }
        else File.WriteAllText(MetaPath(path), original);
    }

    private static string? ReadMeta(string path) => File.Exists(MetaPath(path)) ? File.ReadAllText(MetaPath(path)) : null;

    private static void Delete(string path)
    {
        File.Delete(path);
        File.Delete(MetaPath(path));
    }
}
