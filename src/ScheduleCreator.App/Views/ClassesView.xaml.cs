using System.Windows.Data;
using ScheduleCreator.Core.Data;
using Ui = Wpf.Ui.Controls;

namespace ScheduleCreator.App.Views;

public partial class ClassesView : UserControl, IActivatable
{
    public ClassesView()
    {
        InitializeComponent();
        UiKit.RowMenu<SchoolClass>(Grid, c =>
        [
            UiKit.Item(L.T("Відкрити план"), Ui.SymbolRegular.ClipboardTask24, () => S.OpenPlan(c.Id)),
            UiKit.Item(L.T("Показати розклад"), Ui.SymbolRegular.CalendarLtr24, () => S.OpenSchedule("class", c.Id), S.Project.Placements.Count > 0),
            UiKit.Item(L.T("Взяти план з іншого класу…"), Ui.SymbolRegular.Copy24, () => PlanCopy.Into(c), S.Project.Classes.Count > 1),
            new Separator(),
            UiKit.Item(L.T("Удалить"), Ui.SymbolRegular.Delete24, () => Delete(c)),
        ]);
    }

    private static AppState S => AppState.Instance;

    public void OnActivated()
    {
        var order = S.Project.SortedClasses().Select((c, i) => (c.Id, i)).ToDictionary(x => x.Id, x => x.i);
        Grid.ItemsSource = new ListCollectionView(S.Project.Classes)
        {
            CustomSort = Comparer<object>.Create((a, b) =>
                order.GetValueOrDefault(((SchoolClass)a).Id, int.MaxValue).CompareTo(order.GetValueOrDefault(((SchoolClass)b).Id, int.MaxValue))),
        };
    }

    private void Create_Click(object sender, RoutedEventArgs e)
    {
        var from = (int)(FromGrade.SelectedItem ?? 1);
        var to = (int)(ToGrade.SelectedItem ?? 11);
        if (from > to) (from, to) = (to, from);
        var letters = (Letters.Text ?? "").Where(ch => !char.IsWhiteSpace(ch) && ch != ',').Select(ch => char.ToUpper(ch).ToString()).Distinct().ToList();
        if (letters.Count == 0) letters.Add("");

        var created = 0;
        for (var g = from; g <= to; g++)
            foreach (var l in letters)
            {
                if (S.Project.Classes.Any(c => c.Grade == g && c.Letter == l)) continue;
                S.Project.Classes.Add(new SchoolClass { Grade = g, Letter = l, MaxLessonsPerDay = Norms.MaxLessonsPerDay(g) });
                created++;
            }
        OnActivated();
        S.Toast(created == 0 ? L.T("Все такие классы уже есть.") : L.F("Створено класів: {0}. Далі заповніть їхній навчальний план.", created), undo: created > 0);
    }

    private void Add_Click(object sender, RoutedEventArgs e)
    {
        var grade = S.Project.Classes.Count > 0 ? S.Project.Classes.Max(c => c.Grade) : 5;
        var used = S.Project.Classes.Where(c => c.Grade == grade).Select(c => c.Letter).ToHashSet();
        var letter = L.T("АБВГДЕЖЗИКЛМН").Select(ch => ch.ToString()).FirstOrDefault(l => !used.Contains(l)) ?? "";
        var c = new SchoolClass { Grade = grade, Letter = letter, MaxLessonsPerDay = Norms.MaxLessonsPerDay(grade) };
        S.Project.Classes.Add(c);
        OnActivated();
        Grid.SelectedItem = c;
        Grid.ScrollIntoView(c);
    }

    private void Delete_Click(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { DataContext: SchoolClass c }) Delete(c);
    }

    private static async void Delete(SchoolClass c)
    {
        var hours = S.Project.ClassHours(c.Id);
        if (hours > 0 && !await Dialogs.Confirm(L.T("Удалить класс?"),
                L.F("Класс {0} будет удалён вместе с учебным планом ({1} ч.) и уроками в расписании.", c.Name, hours), L.T("Удалить"))) return;
        S.DeleteClass(c);
        S.Editor.Refresh();
        S.Toast(L.F("Клас {0} видалено.", c.Name), undo: true);
    }
}
