using System.Windows.Media;
using Ui = Wpf.Ui.Controls;

namespace ScheduleCreator.App.Views;

public sealed record StepInfo(int Number, string Key, string Title, string Description, string Status, bool Done)
{
    public Brush Badge => Done ? ColorUtil.FromHex("#16A34A") : ColorUtil.FromHex("#2563EB");
}

public partial class HomeView : UserControl, IActivatable
{
    private static readonly Dictionary<string, (string title, string text)> Info = new()
    {
        ["school"] = ("Школа и звонки", "Назва, дзвінки та правила, за якими складається розклад"),
        ["rooms"] = ("Аудиторії", "Необов’язково: аудиторії, спортзал на кілька класів"),
        ["subjects"] = ("Предметы", "Список предметів, складність, чи можна ставити парою"),
        ["teachers"] = ("Учителя", "Які предмети ведуть і коли не можуть працювати"),
        ["classes"] = ("Классы", "Паралелі та літери, класний керівник"),
        ["curriculum"] = ("Учебный план", "Скільки годин кожного предмета в кожного класу, хто веде і в якій аудиторії"),
        ["schedule"] = ("Расписание", "Складання, правки мишею, чергування та зміни на дату"),
        ["export"] = ("Экспорт и печать", "PDF (клас на аркуші A4), Excel, HTML"),
    };

    public HomeView()
    {
        InitializeComponent();
    }

    private static AppState S => AppState.Instance;

    public void OnActivated()
    {
        Steps.ItemsSource = ScheduleCreator.App.Steps.Order.Select((key, i) =>
        {
            var (status, done) = ScheduleCreator.App.Steps.Get(key, S.Project, S.Editor.Analysis);
            return new StepInfo(i + 1, key, L.T(Info[key].title), L.T(Info[key].text), status, done);
        }).ToList();
        NewYearButton.IsEnabled = S.Project.Classes.Count > 0;
    }

    private static MainWindow Window => (MainWindow)Application.Current.MainWindow;

    private void Step_Click(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { Tag: string key }) S.Navigate(key);
    }

    private async void Demo_Click(object sender, RoutedEventArgs e) => await Window.LoadDemoAsync();
    private async void New_Click(object sender, RoutedEventArgs e) => await Window.NewProjectAsync();
    private async void Open_Click(object sender, RoutedEventArgs e) => await Window.OpenProjectAsync();
    private async void NewYear_Click(object sender, RoutedEventArgs e) => await Window.NewYearAsync();

    private async void Autosaves_Click(object sender, RoutedEventArgs e)
    {
        var list = S.AutosaveHistory();
        if (list.Count == 0)
        {
            await Dialogs.Info(L.T("Автозбереження"), L.T("Копій ще немає. Вони з'являться самі, щойно ви почнете працювати."));
            return;
        }
        var box = new ListBox { MaxHeight = 320, MinWidth = 440, BorderThickness = new Thickness(0), Background = Brushes.Transparent, SelectedIndex = 0 };
        box.SetResourceReference(ItemsControl.ItemContainerStyleProperty, "SoftItem");
        foreach (var i in list)
            box.Items.Add(new StackPanel
            {
                Tag = i,
                Children =
                {
                    new TextBlock { Text = (i.Time.Date == DateTime.Today ? L.F("Сьогодні, {0:HH:mm}", i.Time) : $"{i.Time:dd.MM.yyyy HH:mm}") + (i.OriginalPath is { } o ? " · " + Path.GetFileNameWithoutExtension(o) : ""), FontWeight = FontWeights.SemiBold },
                    new TextBlock { Text = L.F("{0} · класів: {1} · {2}", i.SchoolName, i.Classes, i.HasSchedule ? L.T("розклад є") : L.T("без розкладу")), FontSize = 12, Opacity = 0.75, TextTrimming = TextTrimming.CharacterEllipsis },
                },
            });
        var body = new StackPanel { Children = { new TextBlock { Text = L.T("Копія відкриється як новий проєкт, ваш файл не зміниться."), Margin = new Thickness(0, 0, 0, 8) }, box } };
        if (await Dialogs.Confirm(L.T("Автозбереження"), body, L.T("Открыть")) && box.SelectedItem is FrameworkElement { Tag: AutosaveInfo info })
            await Window.OpenAutosaveAsync(info);
    }
}
