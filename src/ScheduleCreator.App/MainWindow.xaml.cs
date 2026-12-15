using System.ComponentModel;
using System.Windows.Input;
using System.Windows.Threading;
using Microsoft.Win32;
using ScheduleCreator.App.Views;
using ScheduleCreator.Core.Data;
using Wpf.Ui.Appearance;
using Ui = Wpf.Ui.Controls;

namespace ScheduleCreator.App;

public partial class MainWindow : Ui.FluentWindow
{
    public static readonly DependencyProperty NavCollapsedProperty =
        DependencyProperty.Register(nameof(NavCollapsed), typeof(bool), typeof(MainWindow), new PropertyMetadata(false));

    public bool NavCollapsed { get => (bool)GetValue(NavCollapsedProperty); set => SetValue(NavCollapsedProperty, value); }

    private readonly Dictionary<string, FrameworkElement> _views = [];
    private readonly List<NavItem> _items;
    private readonly DispatcherTimer _toastTimer = new() { Interval = TimeSpan.FromSeconds(7) };
    private bool _closingConfirmed;
    private bool _stepsQueued;
    private bool _revertingNav;
    private static AppState S => AppState.Instance;

    public MainWindow()
    {
        InitializeComponent();
        DataContext = S;

        _items =
        [
            new("home", "Главная", Ui.SymbolRegular.Home24, () => new HomeView()),
            new("school", "Школа и звонки", Ui.SymbolRegular.Building24, () => new SchoolView(), 1),
            new("rooms", "Аудиторії", Ui.SymbolRegular.ConferenceRoom24, () => new RoomsView(), 2),
            new("subjects", "Предметы", Ui.SymbolRegular.Book24, () => new SubjectsView(), 3),
            new("teachers", "Учителя", Ui.SymbolRegular.PersonBoard24, () => new TeachersView(), 4),
            new("classes", "Классы", Ui.SymbolRegular.PeopleTeam24, () => new ClassesView(), 5),
            new("curriculum", "Учебный план", Ui.SymbolRegular.ClipboardTask24, () => new CurriculumView(), 6),
            new("schedule", "Расписание", Ui.SymbolRegular.CalendarLtr24, () => new ScheduleView(), 7),
            new("export", "Экспорт и печать", Ui.SymbolRegular.Print24, () => new ExportView(), 8),
        ];
        Nav.ItemsSource = _items;

        S.NavigateRequested += key => Navigate(key, force: true);
        S.ProjectLoaded += () =>
        {
            // представления пересоздаются, чтобы не держать ссылки на старый проект
            DropViews();
            Show(CurrentItem);
        };
        S.AnyChange += () =>
        {
            QueueStepsRefresh();
            // «Скасувати» в сообщении относится только к действию, о котором оно говорит
            if (!_showingToast && ToastUndo.Visibility == Visibility.Visible) HideToast();
        };
        S.Editor.Changed += QueueStepsRefresh;
        S.ToastRequested += ShowToast;
        _toastTimer.Tick += (_, _) => HideToast();
        L.LanguageChanged += OnLanguageChanged;

        ApplyTheme(S.Settings.Theme);
        ApplyCulture();
        Loaded += OnLoaded;
        SizeChanged += (_, _) => UpdateNavWidth();
        PreviewKeyDown += OnPreviewKeyDown;
    }

    private NavItem CurrentItem => Nav.SelectedItem as NavItem ?? _items[0];

    private async void OnLoaded(object sender, RoutedEventArgs e)
    {
        UpdateNavWidth();
        var cmd = Environment.GetCommandLineArgs();
        if (cmd.Length >= 3 && cmd[1] == "--selftest")
        {
            await SelfTest.Run(this, cmd[2], cmd.Skip(3).ToArray());
            return;
        }
        Navigate("home", force: true);
        var arg = cmd.Skip(1).FirstOrDefault(File.Exists);
        if (arg is null && await OfferCrashedAsync()) return;
        var last = S.Settings.LastFile;
        if (arg != null) await OpenFileAsync(arg);
        else if (File.Exists(last)) await OpenFileAsync(last);
        else if (last != null) await OfferLostFileAsync(last);
        await Setup.Updates.CheckAsync(this);
    }

    // ------------------------------------------------------------------ восстановление

    /// <summary>После сбоя предлагает вернуть несохранённую работу.</summary>
    private static async Task<bool> OfferCrashedAsync()
    {
        if (S.FindCrashed() is not { } copy) return false;
        var name = copy.OriginalPath is { } o ? Path.GetFileNameWithoutExtension(o) : copy.SchoolName;
        var yes = await Dialogs.Confirm(L.T("Знайдено незбережений проєкт"),
            L.F("Минулого разу програма закрилася не як слід. Є автоматична копія:\n\n{0}\n{1:dd.MM.yyyy HH:mm}, класів: {2}\n\nВідновити її?", name, copy.Time, copy.Classes),
            L.T("Відновити"), L.T("Ні, дякую"));
        if (yes) S.OpenAutosave(copy);
        S.ArchiveCrashed(copy); // отказались — копия всё равно остаётся в истории
        return yes;
    }

    private static async Task OfferLostFileAsync(string path)
    {
        var copy = S.AutosaveHistory().FirstOrDefault(x => string.Equals(x.OriginalPath, path, StringComparison.OrdinalIgnoreCase));
        S.Settings.LastFile = null;
        S.Settings.Save();
        if (copy is null) return;
        if (await Dialogs.Confirm(L.T("Файл не знайдено"),
                L.F("Файл «{0}» переміщено або видалено, але є автоматична копія від {1:dd.MM.yyyy HH:mm}. Відкрити її?", Path.GetFileName(path), copy.Time), L.T("Відкрити копію"), L.T("Ні")))
            S.OpenAutosave(copy);
    }

    // ------------------------------------------------------------------ навигация

    /// <param name="force">Показать страницу, даже если она уже открыта (обновить выбранный класс и т.п.).</param>
    public void Navigate(string key, bool force = false)
    {
        var item = _items.FirstOrDefault(i => i.Key == key) ?? _items[0];
        if (CurrentItem != item || Nav.SelectedItem is null) Nav.SelectedItem = item; // вызовет Nav_SelectionChanged
        else if (force) Show(item);
    }

    private async void Nav_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_revertingNav || Nav.SelectedItem is not NavItem item) return;
        if (e.RemovedItems.Count > 0 && e.RemovedItems[0] is NavItem from && Host.Content is ILeaveGuard guard && guard.LeaveProblem() is { } problem)
        {
            // остаёмся на месте, пока человек не решит
            _revertingNav = true;
            Nav.SelectedItem = from;
            _revertingNav = false;
            await Dispatcher.Yield(DispatcherPriority.Background);
            if (!await Dialogs.Confirm(problem.Title, problem.Text, L.T("Виправити"), L.T("Все одно перейти"), closeIsYes: true)) return;
            _revertingNav = true;
            Nav.SelectedItem = item;
            _revertingNav = false;
        }
        Show(item);
        // подсказка прошлой страницы на новой уже ни к чему; с кнопкой отмены — остаётся
        if (ToastUndo.Visibility != Visibility.Visible && DateTime.Now - _toastShown > TimeSpan.FromSeconds(1)) HideToast();
    }

    private void DropViews()
    {
        foreach (var v in _views.Values) (v as IDisposable)?.Dispose();
        _views.Clear();
    }

    private void Show(NavItem item)
    {
        if (Host.Content is IActivatable old && (!_views.TryGetValue(item.Key, out var same) || !ReferenceEquals(Host.Content, same))) old.OnDeactivated();
        if (!_views.TryGetValue(item.Key, out var view))
        {
            view = item.Create();
            view.DataContext = S;
            _views[item.Key] = view;
        }
        Host.Content = view;
        if (view is IActivatable a) a.OnActivated();
        if (item.Key == "school") Steps.SchoolVisited = true;
        UpdateFooter(item);
        QueueStepsRefresh();
    }

    // ------------------------------------------------------------------ ширина меню

    private void UpdateNavWidth()
    {
        NavCollapsed = S.Settings.NavCollapsed == true || ActualWidth < 1120;
        NavColumn.Width = new GridLength(NavCollapsed ? 58 : 220);
        // на низком экране второстепенные кнопки уступают место шагам (они есть на главной и по Ctrl+N)
        NewButton.Visibility = SaveAsButton.Visibility = ActualHeight < 600 ? Visibility.Collapsed : Visibility.Visible;
    }

    private void Collapse_Click(object sender, RoutedEventArgs e)
    {
        S.Settings.NavCollapsed = S.Settings.NavCollapsed == true ? null : true;
        S.Settings.Save();
        UpdateNavWidth();
    }

    // ------------------------------------------------------------------ шаги

    /// <summary>Пересчёт отметок «готово» (не чаще одного раза за цикл диспетчера).</summary>
    private void QueueStepsRefresh()
    {
        if (_stepsQueued) return;
        _stepsQueued = true;
        Dispatcher.BeginInvoke(DispatcherPriority.Background, () =>
        {
            _stepsQueued = false;
            foreach (var it in _items.Where(i => i.Step > 0)) (it.Status, it.Done) = Steps.Get(it.Key, S.Project, S.Editor.Analysis);
            UpdateFooter(CurrentItem);
        });
    }

    private void UpdateFooter(NavItem item)
    {
        if (item.Step == 0)
        {
            Footer.Visibility = Visibility.Collapsed;
            return;
        }
        Footer.Visibility = Visibility.Visible;
        StepText.Text = L.F("Шаг {0} из {1}", item.Step, Steps.Order.Length);
        var (status, done) = Steps.Get(item.Key, S.Project, S.Editor.Analysis);
        StepStatus.Text = status;
        StepDoneIcon.Visibility = done ? Visibility.Visible : Visibility.Collapsed;

        var prev = Steps.Prev(item.Key);
        PrevButton.Visibility = prev is null ? Visibility.Collapsed : Visibility.Visible;
        PrevButton.Tag = prev;

        var next = Steps.Next(item.Key);
        NextButton.Visibility = next is null ? Visibility.Collapsed : Visibility.Visible;
        if (next is null) return;
        NextButton.Tag = next;
        NextButton.Content = L.F("Далее: {0}  →", _items.First(i => i.Key == next).Title);
        NextButton.Appearance = done || item.Key == "rooms" ? Ui.ControlAppearance.Primary : Ui.ControlAppearance.Secondary;
    }

    private void Step_Click(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { Tag: string key }) Navigate(key);
    }

    // ------------------------------------------------------------------ сообщения

    private bool _showingToast;
    private DateTime _toastShown;

    private void Toast_Click(object sender, System.Windows.Input.MouseButtonEventArgs e) => HideToast();

    private void ShowToast(string text, bool undo)
    {
        _showingToast = true;
        S.CommitHistory();
        _showingToast = false;
        ToastText.Text = text;
        ToastUndo.Visibility = undo ? Visibility.Visible : Visibility.Collapsed;
        ToastBox.Visibility = Visibility.Visible;
        _toastShown = DateTime.Now;
        _toastTimer.Stop();
        _toastTimer.Start();
    }

    private void HideToast()
    {
        _toastTimer.Stop();
        ToastBox.Visibility = Visibility.Collapsed;
    }

    private void ToastUndo_Click(object sender, RoutedEventArgs e)
    {
        HideToast();
        S.Undo();
    }

    // ------------------------------------------------------------------ файл

    private async Task<bool> ConfirmDiscardAsync()
    {
        S.CommitHistory();
        if (!S.IsDirty) return true;
        var r = await Dialogs.Ask(L.T("Сохранить изменения?"),
            L.T("В проекте есть несохранённые изменения. Сохранить их перед продолжением?"),
            L.T("Сохранить"), L.T("Не сохранять"), L.T("Отмена"));
        if (r == Ui.MessageBoxResult.Primary) return Save(false);
        return r == Ui.MessageBoxResult.Secondary;
    }

    public bool Save(bool saveAs)
    {
        // значение из поля, в котором стоит курсор, тоже должно попасть в файл
        Keyboard.ClearFocus();
        var path = S.FilePath;
        if (saveAs || path is null)
        {
            var dlg = new SaveFileDialog
            {
                Filter = ProjectStore.SaveFilter,
                DefaultExt = ProjectStore.Extension,
                FileName = path is null ? L.T("Расписание") : Path.GetFileNameWithoutExtension(path),
            };
            if (dlg.ShowDialog(this) != true) return false;
            path = dlg.FileName;
        }
        try
        {
            var backup = S.SaveTo(path!);
            S.Toast(backup is null
                ? L.F("Збережено: {0}", Path.GetFileName(path))
                : L.F("Збережено. Попередню версію файлу залишено поруч: {0}", Path.GetFileName(backup)));
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            _ = Dialogs.Info(L.T("Не удалось сохранить"), ex.Message);
            return false;
        }
    }

    private async void New_Click(object sender, RoutedEventArgs e) => await NewProjectAsync();
    private async void Open_Click(object sender, RoutedEventArgs e) => await OpenProjectAsync();

    public async Task NewProjectAsync()
    {
        if (!await ConfirmDiscardAsync()) return;
        Steps.SchoolVisited = false;
        S.Load(new Project(), null);
        Navigate("school");
    }

    public async Task OpenProjectAsync()
    {
        if (!await ConfirmDiscardAsync()) return;
        var dlg = new OpenFileDialog { Filter = ProjectStore.FileFilter };
        if (dlg.ShowDialog(this) == true) await OpenFileAsync(dlg.FileName);
    }

    private static async Task OpenFileAsync(string path)
    {
        try { S.Open(path); }
        catch (NewerFormatException ex)
        {
            // файл новее программы: открываем как новый проект, чтобы не испортить оригинал
            S.Load(ex.Project, null);
            await Dialogs.Info(L.T("Файл з новішої версії"),
                L.T("Цей файл створено в новішій версії програми, тож частина даних може не показуватися. Щоб не зіпсувати його, він відкритий як копія. Краще оновіть програму."));
        }
        catch (Exception ex) when (ex is IOException or System.Text.Json.JsonException or UnauthorizedAccessException or InvalidDataException)
        {
            await Dialogs.Info(L.T("Не удалось открыть файл"), ex.Message);
        }
    }

    public async Task OpenAutosaveAsync(AutosaveInfo info)
    {
        if (!await ConfirmDiscardAsync()) return;
        try
        {
            S.OpenAutosave(info);
            S.Toast(L.T("Копію відкрито як новий проєкт. Збережіть її, щоб не загубити."));
        }
        catch (Exception ex) when (ex is IOException or System.Text.Json.JsonException or InvalidDataException)
        {
            await Dialogs.Info(L.T("Не удалось открыть файл"), ex.Message);
        }
    }

    private void Save_Click(object sender, RoutedEventArgs e) => Save(false);
    private void SaveAs_Click(object sender, RoutedEventArgs e) => Save(true);

    public async Task LoadDemoAsync()
    {
        if (!await ConfirmDiscardAsync()) return;
        S.Load(DemoData.Create(), null);
    }

    /// <summary>Новый учебный год на основе открытого проекта; сам файл прошлого года не меняется.</summary>
    public async Task NewYearAsync()
    {
        if (S.Project.Classes.Count == 0)
        {
            await Dialogs.Info(L.T("Новий навчальний рік"), L.T("Спочатку відкрийте файл минулого року."));
            return;
        }
        if (!await ConfirmDiscardAsync()) return;
        var next = YearRoller.Roll(S.Project);
        if (!await Dialogs.Confirm(L.T("Новий навчальний рік"),
                L.F("Буде створено новий проєкт «{0}» з класами: {1}.\n\nКласи переводяться далі разом із класними керівниками. План кожного класу береться з торішнього плану тієї ж паралелі — вам залишиться виправити те, що змінилося. Розклад складається заново. Файл минулого року не зміниться.",
                    next.Settings.AcademicYear, string.Join(", ", next.SortedClasses().Select(c => c.Name))), L.T("Створити"))) return;
        S.Load(next, null);
        S.MarkDirty();
        var empty = next.SortedClasses().Where(c => next.ClassHours(c.Id) == 0).Select(c => c.Name).ToList();
        Navigate("curriculum");
        if (empty.Count > 0) S.Toast(L.F("Без плану залишилися: {0} — торік такої паралелі не було.", string.Join(", ", empty)));
    }

    protected override async void OnClosing(CancelEventArgs e)
    {
        if (!_closingConfirmed) S.CommitHistory();
        if (_closingConfirmed || !S.IsDirty)
        {
            S.FinishSession();
            base.OnClosing(e);
            return;
        }
        // Диалог нельзя показывать, пока окно закрывается: отменяем закрытие
        // и спрашиваем уже после выхода из обработчика.
        e.Cancel = true;
        base.OnClosing(e);
        await Dispatcher.Yield(DispatcherPriority.Background);
        if (await ConfirmDiscardAsync())
        {
            _closingConfirmed = true;
            Close();
        }
    }

    private void OnPreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (Keyboard.Modifiers != ModifierKeys.Control) return;
        switch (e.Key)
        {
            case Key.S: Save(false); e.Handled = true; break;
            case Key.O: Open_Click(this, new RoutedEventArgs()); e.Handled = true; break;
            case Key.N: New_Click(this, new RoutedEventArgs()); e.Handled = true; break;
            // в поле ввода сначала отменяется набранный текст
            case Key.Z when Keyboard.FocusedElement is not TextBox { CanUndo: true, IsReadOnly: false }: S.Undo(); e.Handled = true; break;
            case Key.Y when Keyboard.FocusedElement is not TextBox { CanRedo: true, IsReadOnly: false }: S.Redo(); e.Handled = true; break;
        }
    }

    // ------------------------------------------------------------------ язык и тема

    private void Settings_Click(object sender, RoutedEventArgs e)
    {
        var langs = L.Languages.Select((code, i) => (object)UiKit.Plain(L.LanguageNames[i], () => SetLanguage(code), L.Language == code));
        var themes = new (string key, string name)[] { ("system", L.T("Як у системі")), ("light", L.T("Світла")), ("dark", L.T("Темна")) }
            .Select(t => (object)UiKit.Plain(t.name, () => SetTheme(t.key), S.Settings.Theme == t.key));
        UiKit.Open((UIElement)sender,
        [
            UiKit.Sub(L.T("Мова"), Ui.SymbolRegular.LocalLanguage24, langs),
            UiKit.Sub(L.T("Тема"), Ui.SymbolRegular.WeatherMoon24, themes),
        ]);
    }

    private static void SetLanguage(string code)
    {
        S.Settings.Language = code;
        S.Settings.Save();
        L.Language = code;
    }

    internal void SetTheme(string theme)
    {
        S.Settings.Theme = theme;
        S.Settings.Save();
        ApplyTheme(theme);
    }

    /// <summary>Календарь и даты — на языке программы, а не Windows.</summary>
    private void ApplyCulture() => Language = System.Windows.Markup.XmlLanguage.GetLanguage(L.Language == "en" ? "en-GB" : "uk-UA");

    private void OnLanguageChanged()
    {
        ApplyCulture();
        // строки из кода (не из XAML) обновляются пересозданием страниц
        foreach (var it in _items) it.RefreshTitle();
        DropViews();
        S.RefreshTitle();
        S.Editor.Refresh();
        Show(CurrentItem);
    }

    /// <summary>До показа окна следить ещё не за чем, а UnWatch в этом случае бросает исключение.</summary>
    private void StopWatchingTheme()
    {
        if (IsLoaded) SystemThemeWatcher.UnWatch(this);
    }

    private void ApplyTheme(string theme)
    {
        switch (theme)
        {
            case "light":
                StopWatchingTheme();
                ApplicationThemeManager.Apply(ApplicationTheme.Light, Ui.WindowBackdropType.Mica);
                break;
            case "dark":
                StopWatchingTheme();
                ApplicationThemeManager.Apply(ApplicationTheme.Dark, Ui.WindowBackdropType.Mica);
                break;
            default:
                ApplicationThemeManager.ApplySystemTheme();
                if (IsLoaded) SystemThemeWatcher.Watch(this);
                else Loaded += (_, _) => { if (S.Settings.Theme == "system") SystemThemeWatcher.Watch(this); };
                break;
        }
    }
}

/// <summary>Представление, которому нужно обновиться при показе.</summary>
public interface IActivatable
{
    void OnActivated();
    void OnDeactivated() { }
}

/// <summary>Страница, которая проверяет себя, когда с неё уходят.</summary>
public interface ILeaveGuard
{
    (string Title, string Text)? LeaveProblem();
}

public static class Dialogs
{
    private static Ui.MessageBox Create(string title, object content) => new()
    {
        Title = title,
        Content = content,
        // широкое содержимое (окно «групи міняються») — шире и окно
        MaxWidth = content is FrameworkElement { MaxWidth: > 560 and < 2000 } wide ? wide.MaxWidth + 60 : 560,
        Owner = Application.Current.MainWindow,
        WindowStartupLocation = WindowStartupLocation.CenterOwner,
    };

    private static TextBlock Body(string text) => new() { Text = text, TextWrapping = TextWrapping.Wrap, MaxWidth = 480 };

    public static async Task<Ui.MessageBoxResult> Ask(string title, object content, string primary, string? secondary, string close)
    {
        var box = Create(title, content is string s ? Body(s) : content);
        box.PrimaryButtonText = primary;
        box.PrimaryButtonAppearance = Ui.ControlAppearance.Primary;
        box.SecondaryButtonText = secondary ?? "";
        box.IsSecondaryButtonEnabled = secondary != null;
        box.CloseButtonText = close;
        return await box.ShowDialogAsync();
    }

    /// <param name="closeIsYes">Вторая кнопка означает согласие продолжить, главная — вернуться и исправить.</param>
    public static async Task<bool> Confirm(string title, object content, string? yes = null, string? no = null, bool closeIsYes = false)
    {
        if (!closeIsYes) return await Ask(title, content, yes ?? L.T("Да"), null, no ?? L.T("Отмена")) == Ui.MessageBoxResult.Primary;
        // крестик окна — то же, что «Виправити»: остаёмся на странице
        var box = Create(title, content is string s ? Body(s) : content);
        box.PrimaryButtonText = yes ?? L.T("Да");
        box.PrimaryButtonAppearance = Ui.ControlAppearance.Primary;
        box.SecondaryButtonText = no ?? L.T("Отмена");
        box.IsCloseButtonEnabled = false;
        return await box.ShowDialogAsync() == Ui.MessageBoxResult.Secondary;
    }

    public static async Task Info(string title, object content)
    {
        var box = Create(title, content is string s ? Body(s) : content);
        box.CloseButtonText = "OK";
        box.IsPrimaryButtonEnabled = false;
        box.IsSecondaryButtonEnabled = false;
        await box.ShowDialogAsync();
    }

    /// <summary>Запрос одной строки; null — отменено.</summary>
    public static async Task<string?> Prompt(string title, string placeholder, string initial = "")
    {
        var tb = new Ui.TextBox { PlaceholderText = placeholder, Text = initial, MinWidth = 340, ClearButtonEnabled = false };
        tb.Loaded += (_, _) => { tb.Focus(); tb.SelectAll(); };
        return await Ask(title, tb, L.T("OK"), null, L.T("Отмена")) == Ui.MessageBoxResult.Primary ? tb.Text.Trim() : null;
    }
}
