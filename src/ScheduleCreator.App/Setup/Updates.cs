using System.Diagnostics;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text.Json;

namespace ScheduleCreator.App.Setup;

/// <summary>
/// Проверка обновлений при запуске. В последнем релизе на GitHub лежат установщик и version.json (его пишет tools/make_installer.sh):
/// { "version": "2.9.1", "url": "https://…/Scheduler-Setup-2.9.1.exe", "sha256": "…", "notes": "что нового" }.
/// Нашлась новая версия — программа спрашивает, и только после согласия скачивает установщик и обновляется поверх.
/// </summary>
public static class Updates
{
    /// <summary>
    /// version.json последнего релиза. Пусто — проверка выключена.
    /// После переноса репозитория GitHub перенаправляет со старого адреса, но новый лучше вписать и сюда, и в make_installer.sh.
    /// </summary>
    public const string FeedUrl = "https://github.com/Bruh-SomeBody/Scheduler/releases/latest/download/version.json";

    internal sealed record Feed(string? Version, string? Url, string? Sha256, string? Notes);

    public static async Task CheckAsync(MainWindow w)
    {
        if (FeedUrl.Length == 0 || UserSettings.ReadOnly || Installer.Installed() is null) return;
        Feed? feed;
        try { feed = await ReadAsync(FeedUrl); }
        catch { return; } // нет интернета — молча, проверим в следующий раз
        if (Newer(feed, Installer.Current) is not { } v || !feed!.Url!.StartsWith("https://", StringComparison.OrdinalIgnoreCase)) return;

        var text = L.F("Вийшла нова версія {0} (у вас {1}). Оновити зараз? Ваші розклади й налаштування залишаться.", v.ToString(3), Installer.Current.ToString(3));
        if (!string.IsNullOrWhiteSpace(feed.Notes)) text += "\n\n" + feed.Notes.Trim();
        if (!await Dialogs.Confirm(L.T("Є оновлення"), text, L.T("Оновити"))) return;

        var toast = new Progress<int>(p => AppState.Instance.Toast(L.F("Завантажую оновлення… {0}%", p)));
        AppState.Instance.Toast(L.F("Завантажую оновлення… {0}%", 0));
        var file = Path.Combine(Path.GetTempPath(), $"Scheduler-Setup-{v.ToString(3)}.exe");
        try
        {
            await DownloadAsync(feed, file, toast);
            // установщик дождётся, пока программа закроется, обновит её и запустит снова
            Process.Start(new ProcessStartInfo(file, $"--update --wait {Environment.ProcessId}") { UseShellExecute = false });
        }
        catch (Exception ex)
        {
            AppState.Instance.Toast(L.F("Не вдалося завантажити оновлення: {0}", ex.Message));
            return;
        }
        w.Close(); // несохранённое спросит как обычно
    }

    internal static async Task<Feed?> ReadAsync(string url)
    {
        using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(10) };
        return JsonSerializer.Deserialize<Feed>(await http.GetStringAsync(url), new JsonSerializerOptions { PropertyNameCaseInsensitive = true });
    }

    /// <summary>Версия из ленты, если она новее текущей и её можно скачать и проверить.</summary>
    internal static Version? Newer(Feed? feed, Version current) =>
        feed is { Url.Length: > 0, Sha256.Length: 64 } && Version.TryParse(feed.Version, out var v) && v.Build >= 0 && v > current ? v : null;

    /// <summary>Скачивает рядом и сверяет контрольную сумму: недокачанный или чужой файл не запустится.</summary>
    internal static async Task DownloadAsync(Feed feed, string file, IProgress<int>? progress)
    {
        var part = file + ".part";
        try
        {
            using var http = new HttpClient { Timeout = TimeSpan.FromMinutes(1) }; // на ответ сервера, не на всё скачивание
            using var res = await http.GetAsync(feed.Url, HttpCompletionOption.ResponseHeadersRead);
            res.EnsureSuccessStatusCode();
            var total = res.Content.Headers.ContentLength ?? 0;
            using var sha = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
            await using (var src = await res.Content.ReadAsStreamAsync())
            await using (var dst = File.Create(part))
            {
                var buf = new byte[1 << 17];
                long done = 0;
                var shown = 0;
                while (true)
                {
                    // сеть пропала посреди скачивания — не ждать вечно
                    using var idle = new CancellationTokenSource(TimeSpan.FromSeconds(60));
                    var n = await src.ReadAsync(buf, idle.Token);
                    if (n == 0) break;
                    sha.AppendData(buf, 0, n);
                    await dst.WriteAsync(buf.AsMemory(0, n));
                    done += n;
                    if (total > 0 && (int)(done * 100 / total) is var p && p >= shown + 5) progress?.Report(shown = p);
                }
            }
            if (!Convert.ToHexString(sha.GetHashAndReset()).Equals(feed.Sha256, StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException(L.T("файл пошкоджено, спробуйте ще раз"));
            File.Move(part, file, true);
        }
        finally { if (File.Exists(part)) File.Delete(part); }
    }
}
