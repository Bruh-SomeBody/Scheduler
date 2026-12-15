using System.Diagnostics;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Microsoft.Win32;
using Wpf.Ui.Appearance;
using Ui = Wpf.Ui.Controls;

namespace ScheduleCreator.App.Setup;

/// <summary>Окно установки, обновления и удаления: шапка с названием и одна страница под ней.</summary>
public sealed class SetupWindow : Ui.FluentWindow
{
    private readonly Installer.Mode _mode;
    private readonly (Version Version, string Dir)? _installed;
    private readonly int _waitPid;
    private readonly ContentControl _page = new();
    private readonly StackPanel _buttons = new() { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right };

    private Ui.TextBox? _dir;
    private CheckBox? _desktop, _files;

    public SetupWindow(Installer.Mode mode, int waitPid = 0)
    {
        _mode = mode;
        _waitPid = waitPid;
        _installed = Installer.Installed();
        if (_mode == Installer.Mode.Install && _installed != null) _mode = Installer.Mode.Update;

        Title = _mode == Installer.Mode.Uninstall ? L.T("Видалення Scheduler") : L.T("Встановлення Scheduler");
        Width = 560;
        Height = 470;
        ResizeMode = ResizeMode.NoResize;
        WindowStartupLocation = WindowStartupLocation.CenterScreen;
        ExtendsContentIntoTitleBar = true;
        WindowBackdropType = Ui.WindowBackdropType.Mica;
        WindowCornerPreference = Ui.WindowCornerPreference.Round;
        Icon = new BitmapImage(new Uri("pack://application:,,,/Assets/app.ico"));
        ApplicationThemeManager.ApplySystemTheme();
        Loaded += (_, _) => SystemThemeWatcher.Watch(this);

        var root = new Grid();
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        root.RowDefinitions.Add(new RowDefinition());
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        var bar = new Ui.TitleBar { Title = Title, ShowMaximize = false, ShowMinimize = false, Icon = new Ui.ImageIcon { Source = Icon } };
        root.Children.Add(bar);

        // шапка: значок, название, версия
        var head = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(32, 18, 32, 8) };
        // из .ico берётся самый крупный кадр: по умолчанию WPF взял бы 16×16 и растянул
        var frames = BitmapDecoder.Create(new Uri("pack://application:,,,/Assets/app.ico"), BitmapCreateOptions.None, BitmapCacheOption.OnLoad).Frames;
        head.Children.Add(new Image { Source = frames.OrderByDescending(f => f.PixelWidth).First(), Width = 64, Height = 64, Margin = new Thickness(0, 0, 18, 0) });
        var names = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
        names.Children.Add(new TextBlock { Text = "Scheduler", FontSize = 30, FontWeight = FontWeights.SemiBold });
        names.Children.Add(Secondary(L.F("Шкільний розклад · версія {0}", Installer.Current.ToString(3)), 14));
        head.Children.Add(names);
        Grid.SetRow(head, 1);
        root.Children.Add(head);

        _page.Margin = new Thickness(32, 12, 32, 0);
        Grid.SetRow(_page, 2);
        root.Children.Add(_page);

        var foot = new Border
        {
            Padding = new Thickness(24, 16, 24, 16),
            Child = _buttons,
        };
        foot.SetResourceReference(Border.BackgroundProperty, "LayerFillColorDefaultBrush");
        Grid.SetRow(foot, 3);
        root.Children.Add(foot);
        Content = root;

        if (_mode == Installer.Mode.Uninstall) UninstallPage();
        else if (_waitPid != 0) Loaded += async (_, _) => await RunAsync(Installer.Previous(_installed?.Dir ?? Installer.DefaultDir), relaunch: true);
        else StartPage();
    }

    // ------------------------------------------------------------------ страницы

    private void StartPage()
    {
        var p = new StackPanel();
        string button;
        if (_installed is { } inst)
        {
            var cmp = Installer.Current.CompareTo(inst.Version);
            p.Children.Add(Text(cmp > 0
                ? L.F("На комп'ютері вже є версія {0}. Її буде оновлено до {1} — ваші розклади й налаштування залишаться.", inst.Version.ToString(3), Installer.Current.ToString(3))
                : cmp == 0
                    ? L.F("Версію {0} уже встановлено. Можна встановити її ще раз, якщо програма працює неправильно.", inst.Version.ToString(3))
                    : L.F("Встановлено новішу версію {0}. Якщо продовжити, її буде замінено на старішу {1}.", inst.Version.ToString(3), Installer.Current.ToString(3))));
            p.Children.Add(Secondary(L.F("Папка: {0}", inst.Dir), 13, new Thickness(0, 12, 0, 0)));
            button = cmp > 0 ? L.T("Оновити") : L.T("Перевстановити");
        }
        else
        {
            p.Children.Add(Text(L.T("Програма для складання шкільного розкладу. Встановлюється лише для вас — права адміністратора не потрібні.")));
            p.Children.Add(Secondary(L.T("Папка встановлення"), 13, new Thickness(0, 16, 0, 6)));
            var row = new DockPanel();
            var change = new Ui.Button { Content = L.T("Змінити…"), Margin = new Thickness(8, 0, 0, 0) };
            DockPanel.SetDock(change, Dock.Right);
            _dir = new Ui.TextBox { Text = Installer.DefaultDir, ClearButtonEnabled = false };
            change.Click += (_, _) =>
            {
                var dlg = new OpenFolderDialog { Title = L.T("Папка встановлення") };
                if (dlg.ShowDialog(this) == true) _dir.Text = Path.Combine(dlg.FolderName, Installer.AppName);
            };
            row.Children.Add(change);
            row.Children.Add(_dir);
            p.Children.Add(row);
            _desktop = new CheckBox { Content = L.T("Ярлик на робочому столі"), IsChecked = true, Margin = new Thickness(0, 16, 0, 0) };
            p.Children.Add(_desktop);
            _files = new CheckBox { Content = L.T("Відкривати файли .scheduler цією програмою"), IsChecked = true, Margin = new Thickness(0, 4, 0, 0) };
            p.Children.Add(_files);
            button = L.T("Встановити");
        }
        _page.Content = p;
        Buttons((button, true, async () =>
        {
            var o = _installed is { } i ? Installer.Previous(i.Dir) : new Installer.Options(_dir!.Text.Trim(), _desktop!.IsChecked == true, _files!.IsChecked == true);
            await RunAsync(o, relaunch: false);
        }), (L.T("Скасувати"), false, () => { Close(); return Task.CompletedTask; }));
    }

    private async Task RunAsync(Installer.Options o, bool relaunch)
    {
        if (string.IsNullOrWhiteSpace(o.Dir)) return;
        var (bar, status) = ProgressPage(_installed != null ? L.T("Оновлення…") : L.T("Встановлення…"));
        try
        {
            if (_waitPid != 0)
            {
                status.Text = L.T("Чекаю, поки закриється Scheduler…");
                try { await Process.GetProcessById(_waitPid).WaitForExitAsync(); } catch { /* уже закрыта */ }
            }
            // открытая программа держит свой файл: просим закрыть и ждём
            while (Installer.Running(o.Dir) is { Count: > 0 })
            {
                status.Text = L.T("Scheduler зараз відкрито. Закрийте програму — встановлення продовжиться саме.");
                await Task.Delay(1000);
            }
            await Task.Run(() => Installer.Install(o, (f, s) => Dispatcher.Invoke(() => { bar.Value = f * 100; status.Text = s; })));
        }
        catch (Exception ex)
        {
            ErrorPage(ex.Message);
            return;
        }
        var exe = Path.Combine(o.Dir, Installer.ExeName);
        if (relaunch)
        {
            Start(exe);
            Close();
            return;
        }
        DonePage(_installed != null ? L.F("Scheduler оновлено до версії {0}.", Installer.Current.ToString(3)) : L.T("Scheduler встановлено. Його можна знайти в меню «Пуск»."), exe);
    }

    private void UninstallPage()
    {
        var dir = _installed?.Dir ?? Path.GetDirectoryName(Environment.ProcessPath)!;
        _page.Content = new StackPanel
        {
            Children =
            {
                Text(L.T("Видалити Scheduler з комп'ютера?")),
                Secondary(L.T("Ваші файли розкладів (.scheduler) залишаться там, де ви їх зберегли."), 13, new Thickness(0, 10, 0, 0)),
            },
        };
        Buttons((L.T("Видалити"), true, async () =>
        {
            var (bar, status) = ProgressPage(L.T("Видалення…"));
            try
            {
                while (Installer.Running(dir) is { Count: > 0 })
                {
                    status.Text = L.T("Scheduler зараз відкрито. Закрийте програму — видалення продовжиться саме.");
                    await Task.Delay(1000);
                }
                await Task.Run(() => Installer.Uninstall(dir, (f, s) => Dispatcher.Invoke(() => { bar.Value = f * 100; status.Text = s; })));
            }
            catch (Exception ex)
            {
                ErrorPage(ex.Message);
                return;
            }
            DonePage(L.T("Scheduler видалено."), null);
        }), (L.T("Скасувати"), false, () => { Close(); return Task.CompletedTask; }));
    }

    private (ProgressBar, TextBlock) ProgressPage(string title)
    {
        var bar = new ProgressBar { Height = 6, Margin = new Thickness(0, 18, 0, 10), Maximum = 100 };
        var status = Secondary("", 13);
        _page.Content = new StackPanel { Children = { Text(title), bar, status } };
        _buttons.Children.Clear();
        return (bar, status);
    }

    private void DonePage(string text, string? exe)
    {
        var p = new StackPanel();
        var row = new StackPanel { Orientation = Orientation.Horizontal };
        var icon = new Ui.SymbolIcon { Symbol = Ui.SymbolRegular.CheckmarkCircle24, Filled = true, FontSize = 40, Margin = new Thickness(0, 0, 14, 0) };
        icon.SetResourceReference(ForegroundProperty, "SystemFillColorSuccessBrush");
        row.Children.Add(icon);
        row.Children.Add(new TextBlock { Text = L.T("Готово!"), FontSize = 24, FontWeight = FontWeights.SemiBold, VerticalAlignment = VerticalAlignment.Center });
        p.Children.Add(row);
        p.Children.Add(Text(text, new Thickness(0, 14, 0, 0)));
        CheckBox? run = null;
        if (exe != null)
        {
            run = new CheckBox { Content = L.T("Запустити Scheduler"), IsChecked = true, Margin = new Thickness(0, 16, 0, 0) };
            p.Children.Add(run);
        }
        _page.Content = p;
        Buttons((L.T("Готово"), true, () =>
        {
            if (run?.IsChecked == true) Start(exe!);
            Close();
            return Task.CompletedTask;
        }));
    }

    private void ErrorPage(string message)
    {
        _page.Content = new StackPanel
        {
            Children =
            {
                Text(L.T("Не вдалося завершити.")),
                Secondary(message, 13, new Thickness(0, 10, 0, 0)),
            },
        };
        Buttons((L.T("Закрити"), true, () => { Close(); return Task.CompletedTask; }));
    }

    // ------------------------------------------------------------------ мелочи

    private void Buttons(params (string text, bool primary, Func<Task> click)[] list)
    {
        _buttons.Children.Clear();
        foreach (var (text, primary, click) in list)
        {
            var b = new Ui.Button { Content = text, MinWidth = 120, Margin = new Thickness(8, 0, 0, 0), Appearance = primary ? Ui.ControlAppearance.Primary : Ui.ControlAppearance.Secondary, IsDefault = primary };
            b.Click += async (_, _) => await click();
            _buttons.Children.Add(b);
        }
    }

    private static TextBlock Text(string s, Thickness? margin = null) =>
        new() { Text = s, FontSize = 15, TextWrapping = TextWrapping.Wrap, Margin = margin ?? new Thickness(0) };

    private static TextBlock Secondary(string s, double size, Thickness? margin = null)
    {
        var t = new TextBlock { Text = s, FontSize = size, TextWrapping = TextWrapping.Wrap, Margin = margin ?? new Thickness(0) };
        t.SetResourceReference(TextBlock.ForegroundProperty, "TextFillColorSecondaryBrush");
        return t;
    }

    private static void Start(string exe)
    {
        try { Process.Start(new ProcessStartInfo(exe) { UseShellExecute = true, WorkingDirectory = Path.GetDirectoryName(exe) }); }
        catch { /* запустят из меню «Пуск» */ }
    }
}
