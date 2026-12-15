using System.Diagnostics;
using System.Reflection;
using System.Runtime.InteropServices;
using Microsoft.Win32;

namespace ScheduleCreator.App.Setup;

/// <summary>
/// Установка без прав администратора: программа сама себе установщик. Файл «Scheduler-Setup-2.5.1.exe»
/// (тот же Scheduler.exe под другим именем) копирует себя в папку пользователя, создаёт ярлыки, запись
/// в «Программы и компоненты» и связь с файлами .scheduler. Новая версия ставится поверх старой.
/// </summary>
public static class Installer
{
    public const string AppName = "Scheduler";
    public const string ExeName = "Scheduler.exe";
    /// <summary>Проверка установщика: ярлыки — в эту папку, запись в реестре — под другим именем, файлы .scheduler не трогаются.</summary>
    public static string? TestRoot { get; set; }
    private static string UninstallKey => @"Software\Microsoft\Windows\CurrentVersion\Uninstall\Scheduler" + (TestRoot != null ? ".SelfTest" : "");
    private static string Folder(Environment.SpecialFolder f) => TestRoot != null ? Path.Combine(TestRoot, f.ToString()) : Environment.GetFolderPath(f);
    private const string FileType = "Scheduler.Project";

    public enum Mode { Install, Update, Uninstall }

    /// <summary>Что делать при запуске: установщик по имени файла или по ключу, иначе null — обычная работа.</summary>
    public static Mode? Detect(string[] args)
    {
        if (args.Contains("--uninstall")) return Mode.Uninstall;
        if (args.Contains("--update")) return Mode.Update;
        if (args.Contains("--install")) return Mode.Install;
        var name = Path.GetFileNameWithoutExtension(Environment.ProcessPath ?? "");
        return name.Contains("setup", StringComparison.OrdinalIgnoreCase) || name.Contains("install", StringComparison.OrdinalIgnoreCase) ? Mode.Install : null;
    }

    public static Version Current => Assembly.GetEntryAssembly()?.GetName().Version is { } v ? new Version(v.Major, v.Minor, Math.Max(0, v.Build)) : new Version(1, 0, 0);

    public static string DefaultDir => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Programs", AppName);

    /// <summary>Уже установленная версия и её папка (null — не установлено).</summary>
    public static (Version Version, string Dir)? Installed()
    {
        using var key = Registry.CurrentUser.OpenSubKey(UninstallKey);
        if (key?.GetValue("InstallLocation") is not string dir || !File.Exists(Path.Combine(dir, ExeName))) return null;
        return (Version.TryParse(key.GetValue("DisplayVersion") as string, out var v) ? v : new Version(0, 0), dir);
    }

    private static bool HadDesktopIcon() => Registry.CurrentUser.OpenSubKey(UninstallKey)?.GetValue("DesktopIcon") is 1;

    /// <summary>Открытые окна программы из этой папки (кроме самого установщика).</summary>
    public static List<Process> Running(string dir)
    {
        var me = Environment.ProcessId;
        var list = new List<Process>();
        foreach (var p in Process.GetProcessesByName(AppName))
        {
            try
            {
                if (p.Id != me && p.MainModule?.FileName is { } f && string.Equals(Path.GetDirectoryName(f), dir.TrimEnd('\\'), StringComparison.OrdinalIgnoreCase))
                    list.Add(p);
            }
            catch { /* чужой процесс без доступа — не наш */ }
        }
        return list;
    }

    public sealed record Options(string Dir, bool DesktopIcon, bool OpenFiles);

    /// <summary>Ставит или обновляет программу. progress — (доля, что делается).</summary>
    public static void Install(Options o, Action<double, string> progress)
    {
        var dir = o.Dir;
        Directory.CreateDirectory(dir);
        var target = Path.Combine(dir, ExeName);
        var self = Environment.ProcessPath!;

        progress(0.1, L.T("Копіюю файли…"));
        if (!string.Equals(Path.GetFullPath(self), Path.GetFullPath(target), StringComparison.OrdinalIgnoreCase))
        {
            // сначала во временный файл: если копирование прервётся, прежняя версия останется рабочей
            var tmp = target + ".new";
            File.Copy(self, tmp, true);
            File.Move(tmp, target, true);
        }
        progress(0.6, L.T("Копіюю файли…"));
        WriteFonts(dir);
        var fileIcon = WriteFileIcon(dir);

        progress(0.75, L.T("Створюю ярлики…"));
        var menu = Path.Combine(Folder(Environment.SpecialFolder.Programs), AppName + ".lnk");
        Directory.CreateDirectory(Path.GetDirectoryName(menu)!);
        Shortcut(menu, target, dir);
        var desk = Path.Combine(Folder(Environment.SpecialFolder.DesktopDirectory), AppName + ".lnk");
        if (o.DesktopIcon) Shortcut(desk, target, dir);
        else if (File.Exists(desk)) File.Delete(desk);

        progress(0.9, L.T("Реєструю програму…"));
        using (var key = Registry.CurrentUser.CreateSubKey(UninstallKey))
        {
            key.SetValue("DisplayName", AppName + " — " + L.T("шкільний розклад"));
            key.SetValue("DisplayVersion", Current.ToString(3));
            key.SetValue("Publisher", AppName);
            key.SetValue("DisplayIcon", target + ",0");
            key.SetValue("InstallLocation", dir);
            key.SetValue("UninstallString", $"\"{target}\" --uninstall");
            key.SetValue("QuietUninstallString", $"\"{target}\" --uninstall");
            key.SetValue("EstimatedSize", (int)(new FileInfo(target).Length / 1024), RegistryValueKind.DWord);
            key.SetValue("NoModify", 1, RegistryValueKind.DWord);
            key.SetValue("NoRepair", 1, RegistryValueKind.DWord);
            key.SetValue("DesktopIcon", o.DesktopIcon ? 1 : 0, RegistryValueKind.DWord);
        }
        if (TestRoot != null) { }
        else if (o.OpenFiles) Associate(target, fileIcon);
        else Unassociate();
        progress(1, L.T("Готово"));
    }

    /// <summary>Настройки прошлой установки — чтобы обновление их не меняло.</summary>
    public static Options Previous(string dir) =>
        new(dir, HadDesktopIcon(), Registry.CurrentUser.OpenSubKey(@"Software\Classes\.scheduler")?.GetValue("") as string == FileType);

    /// <summary>Удаляет ярлыки и записи; саму папку удаляет cmd после выхода программы.</summary>
    public static void Uninstall(string dir, Action<double, string> progress)
    {
        progress(0.2, L.T("Видаляю ярлики…"));
        foreach (var lnk in new[] { Environment.SpecialFolder.Programs, Environment.SpecialFolder.DesktopDirectory }
                     .Select(f => Path.Combine(Folder(f), AppName + ".lnk")))
            if (File.Exists(lnk)) File.Delete(lnk);
        progress(0.6, L.T("Видаляю записи в системі…"));
        if (TestRoot is null) Unassociate();
        Registry.CurrentUser.DeleteSubKeyTree(UninstallKey, false);
        progress(0.9, L.T("Видаляю файли…"));
        // программа запущена из этой папки и сама себя стереть не может
        Process.Start(new ProcessStartInfo("cmd.exe", $"/c timeout /t 3 /nobreak > nul & rmdir /s /q \"{dir}\"")
        {
            CreateNoWindow = true,
            UseShellExecute = false,
            WorkingDirectory = Path.GetTempPath(),
        });
        progress(1, L.T("Готово"));
    }

    /// <summary>Запасной шрифт для PDF лежит рядом с программой.</summary>
    private static void WriteFonts(string dir)
    {
        using var src = typeof(Core.Export.PdfExporter).Assembly.GetManifestResourceStream("questpdf_fonts_lato.br");
        if (src is null) return;
        using var dst = File.Create(Path.Combine(dir, "questpdf_fonts_lato.br"));
        src.CopyTo(dst);
    }

    /// <summary>Значок файлов расписания (лист с календарём) — рядом с программой.</summary>
    private static string? WriteFileIcon(string dir)
    {
        try
        {
            using var src = Application.GetResourceStream(new Uri("pack://application:,,,/Assets/file.ico"))?.Stream;
            if (src is null) return null;
            var path = Path.Combine(dir, "file.ico");
            using var dst = File.Create(path);
            src.CopyTo(dst);
            return path;
        }
        catch { return null; }
    }

    private static void Shortcut(string path, string target, string dir)
    {
        var type = Type.GetTypeFromProgID("WScript.Shell");
        if (type is null) return;
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        dynamic shell = Activator.CreateInstance(type)!;
        try
        {
            var lnk = shell.CreateShortcut(path);
            lnk.TargetPath = target;
            lnk.WorkingDirectory = dir;
            lnk.IconLocation = target + ",0";
            lnk.Description = L.T("Шкільний розклад");
            lnk.Save();
            Marshal.FinalReleaseComObject(lnk);
        }
        finally { Marshal.FinalReleaseComObject(shell); }
    }

    private static void Associate(string target, string? fileIcon)
    {
        using (var ext = Registry.CurrentUser.CreateSubKey(@"Software\Classes\.scheduler")) ext.SetValue("", FileType);
        using (var type = Registry.CurrentUser.CreateSubKey(@"Software\Classes\" + FileType))
        {
            type.SetValue("", L.T("Розклад Scheduler"));
            using (var icon = type.CreateSubKey("DefaultIcon")) icon.SetValue("", fileIcon ?? target + ",0");
            using var cmd = type.CreateSubKey(@"shell\open\command");
            cmd.SetValue("", $"\"{target}\" \"%1\"");
        }
        Notify();
    }

    private static void Unassociate()
    {
        using (var ext = Registry.CurrentUser.OpenSubKey(@"Software\Classes\.scheduler", true))
            if (ext?.GetValue("") as string == FileType) ext.DeleteValue("", false);
        Registry.CurrentUser.DeleteSubKeyTree(@"Software\Classes\" + FileType, false);
        Notify();
    }

    [DllImport("shell32.dll")]
    private static extern void SHChangeNotify(int eventId, int flags, IntPtr item1, IntPtr item2);

    /// <summary>Проводник сразу показывает новые значки файлов.</summary>
    private static void Notify() => SHChangeNotify(0x08000000, 0, IntPtr.Zero, IntPtr.Zero);
}
