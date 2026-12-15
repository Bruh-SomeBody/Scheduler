using ScheduleCreator.Core.Data;
using ScheduleCreator.Core.Engine;
using ScheduleCreator.Core.Export;
using Ui = Wpf.Ui.Controls;

namespace ScheduleCreator.App.Views;

public partial class RoomsView : UserControl, IActivatable
{
    public RoomsView()
    {
        InitializeComponent();
        RowFocus.OnLastRow(Grid, () => Add(new Room()));
        UiKit.RowMenu<Room>(Grid, r =>
        [
            UiKit.Item(L.T("Де використовується"), Ui.SymbolRegular.Search24, () => ShowUsage(r)),
            UiKit.Item(L.T("Дублювати"), Ui.SymbolRegular.Copy24, () => Duplicate(r)),
            new Separator(),
            UiKit.Item(L.T("Удалить"), Ui.SymbolRegular.Delete24, () => Delete(r)),
        ]);
    }

    private static AppState S => AppState.Instance;

    public void OnActivated()
    {
        Grid.ItemsSource = S.Project.Rooms;
        AutoRooms.IsChecked = S.Project.Settings.AutoRooms;
        ShowMissing();
        ShowFull();
    }

    /// <summary>У кого уроки без аудитории: иначе это видно только на распечатке.</summary>
    private void ShowMissing()
    {
        var p = S.Project;
        var bare = p.Rooms.Count == 0 || p.Settings.AutoRooms ? [] : p.Curriculum.Where(i => p.IsMainOfJoint(i) && p.IsComplete(i))
            .SelectMany(i => Enumerable.Range(1, TimetableBuilder.IsSplit(p, i) ? 2 : 1).Where(g => TimetableBuilder.ResolveRoom(p, i, g) is null).Select(g => (hours: i.HoursPerWeek, who: p.IsByDay(i) ? p.FindSubject(i.SubjectId)?.Name : p.TeacherFor(i, 0, g)?.Display)))
            .ToList();
        NoRoom.Visibility = bare.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        var names = bare.Select(x => x.who).Distinct().ToList();
        NoRoom.Text = bare.Count == 0 ? "" : L.F("Аудиторію не вказано: {0} год на тиждень ({1})", bare.Sum(x => x.hours), string.Join(", ", names.Take(8)) + (names.Count > 8 ? "…" : ""));
    }

    /// <summary>Переполненные аудитории, а если таких нет — почти полные: из-за них у учителей окна.</summary>
    private void ShowFull()
    {
        var p = S.Project;
        var over = RoomFinder.Overfull(p);
        var tight = over.Count > 0 ? [] : RoomFinder.Loads(p).Where(x => x.Hours > x.Places * 0.9).ToList();
        Full.Visibility = over.Count + tight.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        Full.SetResourceReference(TextBlock.ForegroundProperty, over.Count > 0 ? "SystemFillColorCriticalBrush" : "TextFillColorSecondaryBrush");
        Full.Text = over.Count > 0 ? string.Join("\n", over.Select(x => x.Text))
            : string.Join("\n", tight.Select(x => L.F("Аудиторія {0} майже повна: {1} з {2} год ({3}). Через це можуть з’являтися вікна.", x.Room.Name, x.Hours, x.Places, x.Who)));
    }

    private void AutoRooms_Click(object sender, RoutedEventArgs e)
    {
        S.Project.Settings.AutoRooms = AutoRooms.IsChecked == true;
        S.Editor.Refresh();
        ShowMissing();
    }

    private void Add_Click(object sender, RoutedEventArgs e) => Add(new Room());

    private void Add(Room r)
    {
        S.Project.Rooms.Add(r);
        Pages.FocusRow(Grid, r);
    }

    private void Duplicate(Room r) => Add(new Room { Name = L.F("{0} (копія)", r.Name), Capacity = r.Capacity, Notes = r.Notes });

    private static async void ShowUsage(Room r)
    {
        var p = S.Project;
        var list = RoomPlan.Slots(p).Where(x => x.Room == r.Id).GroupBy(x => (x.TeacherId, x.SubjectId)).OrderBy(g => p.FindTeacher(g.Key.TeacherId)?.Display)
            .Select(g => string.Join(" · ", new[] { p.FindTeacher(g.Key.TeacherId)?.Display, p.FindSubject(g.Key.SubjectId)?.Name, string.Join(", ", g.Select(x => p.FindClass(x.Item.ClassId)?.Name)) }.Where(x => x != null))).ToList();
        await Dialogs.Info(r.Name, list.Count == 0 ? L.T("Поки що ніде не використовується.") : string.Join("\n", list.Select(x => "• " + x)));
    }

    private void Delete_Click(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { DataContext: Room r }) Delete(r);
    }

    private static void Delete(Room r)
    {
        S.DeleteRoom(r);
        S.Editor.Refresh();
        S.Toast(L.F("Аудиторію «{0}» видалено.", r.Name), undo: true);
    }
}
