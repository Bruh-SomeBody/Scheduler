using System.Windows.Media;
using System.Windows.Media.Imaging;
using Microsoft.Win32;

namespace ScheduleCreator.App.Setup;

/// <summary>Проверка установщика в отдельной папке: установка, обновление поверх, удаление и снимки окон.</summary>
public static class SetupTest
{
    public static async Task Run(string dir)
    {
        Directory.CreateDirectory(dir);
        var log = new List<string>();
        void Check(bool ok, string what) => log.Add((ok ? "ok   " : "FAIL ") + what);
        Installer.TestRoot = dir;
        var app = Path.Combine(dir, "app");
        try
        {
            await Snap(new SetupWindow(Installer.Mode.Install), Path.Combine(dir, "setup_start.png"));
            Installer.Install(new Installer.Options(app, true, true), (_, _) => { });
            Check(File.Exists(Path.Combine(app, Installer.ExeName)), "программа скопирована");
            Check(File.Exists(Path.Combine(app, "questpdf_fonts_lato.br")), "шрифт PDF рядом");
            Check(File.Exists(Path.Combine(app, "file.ico")), "значок файлов расписания рядом");
            Check(File.Exists(Path.Combine(dir, "Programs", "Scheduler.lnk")) && File.Exists(Path.Combine(dir, "DesktopDirectory", "Scheduler.lnk")), "ярлыки в меню и на столе");
            Check(Installer.Installed() is { } i && i.Dir == app && i.Version == Installer.Current, "запись в «Програми та компоненти»");
            var prev = Installer.Previous(app);
            Check(prev.DesktopIcon, "обновление помнит ярлык на столе");
            await Snap(new SetupWindow(Installer.Mode.Install), Path.Combine(dir, "setup_update.png"));
            Installer.Install(prev, (_, _) => { });
            Check(Installer.Installed() is not null, "обновление поверх");
            await UpdateFeed(dir, Check);
            await Snap(new SetupWindow(Installer.Mode.Uninstall), Path.Combine(dir, "setup_uninstall.png"));
            Installer.Uninstall(app, (_, _) => { });
            Check(Installer.Installed() is null && !File.Exists(Path.Combine(dir, "Programs", "Scheduler.lnk")), "удаление: ярлыки и запись убраны");
            await Task.Delay(5000);
            Check(!Directory.Exists(app), "удаление: папка программы стёрта");
        }
        catch (Exception ex) { log.Add("FAIL " + ex); }
        finally { Registry.CurrentUser.DeleteSubKeyTree(@"Software\Microsoft\Windows\CurrentVersion\Uninstall\Scheduler.SelfTest", false); }
        log.Add(log.Any(x => x.StartsWith("FAIL")) ? "ЕСТЬ ОШИБКИ" : "ВСЕ ПРОВЕРКИ ПРОЙДЕНЫ");
        File.WriteAllLines(Path.Combine(dir, "log.txt"), log);
        Application.Current.Shutdown();
    }

    /// <summary>Лента обновлений с местного сервера: новая версия видна, целый файл скачан, испорченный отвергнут.</summary>
    private static async Task UpdateFeed(string dir, Action<bool, string> check)
    {
        const string root = "http://localhost:48731/";
        var data = new byte[3_000_000];
        new Random(1).NextBytes(data);
        var sha = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(data)).ToLowerInvariant();
        using var server = new System.Net.HttpListener();
        server.Prefixes.Add(root);
        server.Start();
        _ = Task.Run(async () =>
        {
            try
            {
                while (true)
                {
                    var c = await server.GetContextAsync();
                    var body = c.Request.Url!.AbsolutePath == "/version.json"
                        ? System.Text.Encoding.UTF8.GetBytes($$"""{ "version": "99.0.0", "url": "{{root}}setup.exe", "sha256": "{{sha}}", "notes": "" }""") : data;
                    c.Response.ContentLength64 = body.Length;
                    await c.Response.OutputStream.WriteAsync(body);
                    c.Response.Close();
                }
            }
            catch { /* сервер остановлен */ }
        });
        var feed = await Updates.ReadAsync(root + "version.json");
        check(Updates.Newer(feed, Installer.Current) == new Version(99, 0, 0), "обновление: новая версия видна");
        check(Updates.Newer(feed! with { Version = Installer.Current.ToString(3) }, Installer.Current) is null, "обновление: та же версия не предлагается");
        var file = Path.Combine(dir, "update.exe");
        await Updates.DownloadAsync(feed, file, null);
        check(File.ReadAllBytes(file).AsSpan().SequenceEqual(data), "обновление: файл скачан целым");
        File.Delete(file);
        var refused = false;
        try { await Updates.DownloadAsync(feed with { Sha256 = new string('0', 64) }, file, null); }
        catch (InvalidDataException) { refused = true; }
        check(refused && !File.Exists(file) && !File.Exists(file + ".part"), "обновление: испорченный файл отвергнут");
    }

    private static async Task Snap(Window w, string file)
    {
        w.Show();
        await Task.Delay(700);
        var root = (FrameworkElement)w.Content;
        var bmp = new RenderTargetBitmap((int)root.ActualWidth, (int)root.ActualHeight, 96, 96, PixelFormats.Pbgra32);
        var dv = new DrawingVisual();
        using (var dc = dv.RenderOpen())
        {
            dc.DrawRectangle(Application.Current.TryFindResource("SolidBackgroundFillColorBaseBrush") as Brush ?? Brushes.White, null, new Rect(0, 0, root.ActualWidth, root.ActualHeight));
            dc.DrawRectangle(new VisualBrush(root), null, new Rect(0, 0, root.ActualWidth, root.ActualHeight));
        }
        bmp.Render(dv);
        var enc = new PngBitmapEncoder();
        enc.Frames.Add(BitmapFrame.Create(bmp));
        await using (var fs = File.Create(file)) enc.Save(fs);
        w.Close();
    }
}
