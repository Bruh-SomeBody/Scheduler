using System.Windows.Threading;

namespace ScheduleCreator.App;

public partial class App : Application
{
    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        UserSettings.ReadOnly = e.Args.Contains("--selftest");
        var forced = e.Args.FirstOrDefault(a => a.StartsWith("--lang=", StringComparison.Ordinal))?[7..];
        L.Language = forced ?? UserSettings.Load().Language ?? L.SystemDefault();
        UiKit.Register();
        if (e.Args is ["--setup-test", var testDir, ..])
        {
            ShutdownMode = ShutdownMode.OnExplicitShutdown;
            _ = Setup.SetupTest.Run(testDir);
            return;
        }
        // этот же файл — установщик: «Scheduler-Setup-….exe», --update, --uninstall
        if (Setup.Installer.Detect(e.Args) is { } mode)
        {
            var i = Array.IndexOf(e.Args, "--wait");
            var pid = i >= 0 && i + 1 < e.Args.Length && int.TryParse(e.Args[i + 1], out var n) ? n : 0;
            var setup = new Setup.SetupWindow(mode, pid);
            MainWindow = setup;
            setup.Show();
            return;
        }
        var window = new MainWindow();
        MainWindow = window;
        window.Show();
    }

    private void OnUnhandledException(object sender, DispatcherUnhandledExceptionEventArgs e)
    {
        e.Handled = true;
        if (MainWindow is not { IsLoaded: true })
        {
            // окно так и не появилось: сообщаем и выходим, иначе процесс остался бы висеть невидимым
            System.Windows.MessageBox.Show(L.F("Не вдалося запустити програму:\n\n{0}", e.Exception.Message),
                L.T("Составитель расписания"), MessageBoxButton.OK, MessageBoxImage.Error);
            Shutdown(1);
            return;
        }
        // аварийная копия, чтобы не потерять работу
        AppState.Instance.EmergencySave();
        System.Windows.MessageBox.Show(
            L.F("Сталася помилка:\n\n{0}\n\nВашу роботу збережено в автоматичній копії: її видно на головній сторінці в «Автозбереженнях».", e.Exception.Message),
            L.T("Составитель расписания"), MessageBoxButton.OK, MessageBoxImage.Warning);
    }
}
