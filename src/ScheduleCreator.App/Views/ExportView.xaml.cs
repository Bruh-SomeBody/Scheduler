using System.Diagnostics;
using CommunityToolkit.Mvvm.ComponentModel;
using Microsoft.Win32;
using ScheduleCreator.Core.Export;
using Ui = Wpf.Ui.Controls;

namespace ScheduleCreator.App.Views;

public sealed partial class Checkable : ObservableObject
{
    public required Guid Id { get; init; }
    public required string Name { get; init; }
    [ObservableProperty] private bool isChecked = true;
}

public partial class ExportView : UserControl, IActivatable
{
    private static readonly string[] Accents = ["#2563EB", "#0F766E", "#7C3AED", "#BE123C", "#C2410C", "#334155"];
    private List<Checkable> _classes = [];
    private string? _lastFile;

    public ExportView()
    {
        InitializeComponent();
        Accent.ItemsSource = Accents;
        (ShowHours.IsChecked, ShowGenerated.IsChecked, ShowDuties.IsChecked, ShowHomework.IsChecked) = (Saved.ExportHours, Saved.ExportGenerated, Saved.ExportDuties, Saved.ExportHomework ?? Saved.ExportDuties);
    }

    private static UserSettings Saved => AppState.Instance.Settings;

    private void Remember_Click(object sender, RoutedEventArgs e)
    {
        (Saved.ExportHours, Saved.ExportGenerated, Saved.ExportDuties, Saved.ExportHomework) = (ShowHours.IsChecked == true, ShowGenerated.IsChecked == true, ShowDuties.IsChecked == true, ShowHomework.IsChecked == true);
        Saved.Save();
    }

    private Project P => AppState.Instance.Project;

    public void OnActivated()
    {
        var old = _classes.ToDictionary(c => c.Id, c => c.IsChecked);
        _classes = P.SortedClasses().Select(c => new Checkable { Id = c.Id, Name = c.Name, IsChecked = old.GetValueOrDefault(c.Id, true) }).ToList();
        ClassChecks.ItemsSource = _classes;

        var a = AppState.Instance.Editor.Analysis;
        ScheduleState.Text = P.Placements.Count == 0
            ? L.T("⚠ Расписание ещё не составлено — листы будут пустыми.")
            : a is { ErrorCount: > 0 } || a is { UnplacedCount: > 0 }
                ? L.F("⚠ Накладок: {0}, не розміщено уроків: {1}. Перевірте вкладку «Розклад».", a.ErrorCount, a.UnplacedCount)
                : L.T("✓ Расписание без ошибок, можно печатать.");
    }

    private void SelectAll_Click(object sender, RoutedEventArgs e) { foreach (var c in _classes) c.IsChecked = true; }
    private void SelectNone_Click(object sender, RoutedEventArgs e) { foreach (var c in _classes) c.IsChecked = false; }

    private ExportOptions Options() => new()
    {
        IncludeClasses = IncludeClasses.IsChecked == true,
        IncludeTeachers = IncludeTeachers.IsChecked == true,
        IncludeOverview = IncludeOverview.IsChecked == true,
        ClassFilter = _classes.Where(c => c.IsChecked).Select(c => c.Id).ToHashSet(),
        Landscape = Landscape.IsChecked == true,
        ShowTeacher = ShowTeacher.IsChecked == true,
        ShowRoom = ShowRoom.IsChecked == true,
        ShowTimes = ShowTimes.IsChecked == true,
        Colored = Colored.IsChecked == true,
        ShowHours = ShowHours.IsChecked == true,
        ShowGenerated = ShowGenerated.IsChecked == true,
        ShowDuties = ShowDuties.IsChecked == true,
        ShowHomework = ShowHomework.IsChecked == true,
        AccentColor = Accent.SelectedItem as string ?? Accents[0],
    };

    /// <summary>Один класс сразу в PDF (из меню расписания).</summary>
    public static async void SaveClassPdf(SchoolClass c)
    {
        var dlg = new SaveFileDialog { Filter = "PDF (*.pdf)|*.pdf", DefaultExt = ".pdf", FileName = L.F("Розклад {0}", c.Name) + ".pdf" };
        if (dlg.ShowDialog(Application.Current.MainWindow) != true) return;
        var p = AppState.Instance.Project;
        await TryWrite(() => PdfExporter.Export(p, new ExportOptions { ClassFilter = [c.Id], ShowHours = Saved.ExportHours, ShowGenerated = Saved.ExportGenerated, ShowDuties = Saved.ExportDuties, ShowHomework = Saved.ExportHomework ?? Saved.ExportDuties }, dlg.FileName), dlg.FileName);
    }

    /// <summary>Запись файла с понятной ошибкой и предложением его открыть.</summary>
    public static async Task TryWrite(Action write, string path)
    {
        try
        {
            write();
            if (await Dialogs.Confirm(L.T("Готово"), path, L.T("Открыть файл"), L.T("Закрити")))
                Process.Start(new ProcessStartInfo(path) { UseShellExecute = true });
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.ComponentModel.Win32Exception)
        {
            await Dialogs.Info(L.T("Не удалось сохранить"), L.F("Файл занят другой программой или недоступен. Закройте его и повторите.\n{0}", ex.Message));
        }
    }

    private string? AskPath(string filter, string ext)
    {
        var baseName = AppState.Instance.FilePath is { } f ? Path.GetFileNameWithoutExtension(f) : L.T("Расписание");
        var dlg = new SaveFileDialog { Filter = filter, DefaultExt = ext, FileName = baseName + ext };
        return dlg.ShowDialog(Window.GetWindow(this)) == true ? dlg.FileName : null;
    }

    private async Task Run(string filter, string ext, Func<ExportOptions, string, string> export)
    {
        var o = Options();
        if (!o.IncludeClasses && !o.IncludeTeachers && !o.IncludeOverview)
        {
            Show(L.T("Нечего выгружать"), L.T("Отметьте хотя бы один пункт в «Что выгрузить»."), Ui.InfoBarSeverity.Warning);
            return;
        }
        var path = AskPath(filter, ext);
        if (path is null) return;
        try
        {
            IsEnabled = false;
            var p = P;
            _lastFile = path;
            var msg = await Task.Run(() => export(o, path));
            AfterExport.Visibility = Visibility.Visible;
            Show(L.T("Готово"), $"{msg}\n{(File.Exists(path) ? path : Path.GetDirectoryName(path))}", Ui.InfoBarSeverity.Success);
        }
        catch (IOException ex)
        {
            Show(L.T("Не удалось сохранить"), L.F("Файл занят другой программой или недоступен. Закройте его и повторите.\n{0}", ex.Message), Ui.InfoBarSeverity.Error);
        }
        catch (Exception ex)
        {
            Show(L.T("Ошибка экспорта"), ex.Message, Ui.InfoBarSeverity.Error);
        }
        finally
        {
            IsEnabled = true;
        }
    }

    /// <summary>
    /// Отмечено несколько частей — каждая в свой PDF рядом: «Розклад_Classes.pdf», «_Teachers», «_Full»
    /// (окно сохранения одно — спрашивается только имя).
    /// </summary>
    private async void Pdf_Click(object sender, RoutedEventArgs e) =>
        await Run("PDF (*.pdf)|*.pdf", ".pdf", (o, path) =>
        {
            (bool on, string suffix, Action<ExportOptions> only)[] parts =
            [
                (o.IncludeClasses, "_Classes", x => x.IncludeClasses = true),
                (o.IncludeTeachers, "_Teachers", x => x.IncludeTeachers = true),
                (o.IncludeOverview, "_Full", x => x.IncludeOverview = true),
            ];
            if (parts.Count(x => x.on) < 2) return L.F("PDF сохранён: {0} стр.", PdfExporter.Export(P, o, path));
            var stem = Path.Combine(Path.GetDirectoryName(path)!, Path.GetFileNameWithoutExtension(path));
            var files = new List<string>();
            foreach (var (_, suffix, only) in parts.Where(x => x.on))
            {
                var one = o.Copy();
                one.IncludeClasses = one.IncludeTeachers = one.IncludeOverview = false;
                only(one);
                var file = stem + suffix + ".pdf";
                PdfExporter.Export(P, one, file);
                files.Add(Path.GetFileName(file));
            }
            _lastFile = stem + parts.First(x => x.on).suffix + ".pdf";
            return L.F("Збережено окремими файлами: {0}", string.Join(", ", files));
        });

    private async void Excel_Click(object sender, RoutedEventArgs e) =>
        await Run(L.T("Книга Excel (*.xlsx)|*.xlsx"), ".xlsx", (o, path) => { ExcelExporter.Export(P, o, path); return L.T("Файл Excel сохранён."); });

    private async void Html_Click(object sender, RoutedEventArgs e) =>
        await Run(L.T("Веб-страница (*.html)|*.html"), ".html", (o, path) => { HtmlExporter.Export(P, o, path); return L.T("HTML сохранён."); });

    private void OpenFile_Click(object sender, RoutedEventArgs e)
    {
        if (_lastFile is null || !File.Exists(_lastFile)) return;
        try { Process.Start(new ProcessStartInfo(_lastFile) { UseShellExecute = true }); }
        catch (Exception ex) { Show(L.T("Не удалось открыть"), ex.Message, Ui.InfoBarSeverity.Error); }
    }

    private void OpenFolder_Click(object sender, RoutedEventArgs e)
    {
        if (_lastFile is null || !File.Exists(_lastFile)) return;
        try { Process.Start("explorer.exe", $"/select,\"{_lastFile}\""); }
        catch (Exception ex) { Show(L.T("Не удалось открыть папку"), ex.Message, Ui.InfoBarSeverity.Error); }
    }

    private void Show(string title, string text, Ui.InfoBarSeverity sev)
    {
        Info.Title = title;
        Info.Message = text;
        Info.Severity = sev;
        Info.IsOpen = true;
    }
}
