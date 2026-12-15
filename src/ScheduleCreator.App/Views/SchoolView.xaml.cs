using Ui = Wpf.Ui.Controls;

namespace ScheduleCreator.App.Views;

public partial class SchoolView : UserControl, IActivatable, ILeaveGuard
{
    public SchoolView()
    {
        InitializeComponent();
    }

    private static Project P => AppState.Instance.Project;

    public void OnActivated()
    {
        RefreshBells();
        BuildLimits();
    }

    /// <summary>Проверка звонков — только при уходе со страницы, чтобы не мешать вводу.</summary>
    public (string Title, string Text)? LeaveProblem()
    {
        // время из поля, где ещё стоит курсор
        System.Windows.Input.Keyboard.ClearFocus();
        var problems = BellTime.Check(P.Settings.Bells, P.Settings.PeriodsPerDay);
        return problems.Count == 0 ? null : (L.T("Перевірте розклад дзвінків"), string.Join("\n", problems.Select(x => "• " + x)));
    }

    private void RefreshBells()
    {
        P.Settings.EnsureBells();
        BellsGrid.ItemsSource = P.Settings.Bells.Take(P.Settings.PeriodsPerDay).ToList();
    }

    private void BuildLimits()
    {
        Limits.Children.Clear();
        for (var g = 1; g <= 11; g++)
        {
            var grade = g;
            var box = new Ui.TextBox { Text = P.Settings.WeeklyLimit(g).ToString(), Width = 52, ClearButtonEnabled = false, MaxLength = 2 };
            box.PreviewTextInput += (_, e) => e.Handled = !e.Text.All(char.IsDigit);
            box.LostKeyboardFocus += (_, _) =>
            {
                if (int.TryParse(box.Text, out var n) && n > 0) P.Settings.SetWeeklyLimit(grade, n);
                box.Text = P.Settings.WeeklyLimit(grade).ToString();
            };
            var label = new TextBlock { Text = L.F("{0} кл.", g), Width = 40, VerticalAlignment = VerticalAlignment.Center };
            Limits.Children.Add(new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 0, 14, 6), Children = { label, box } });
        }
    }

    private void Periods_Changed(object sender, SelectionChangedEventArgs e)
    {
        if (IsLoaded) RefreshBells();
    }

    private void DefaultBells_Click(object sender, RoutedEventArgs e)
    {
        var def = SchoolSettings.DefaultBells();
        for (var i = 0; i < P.Settings.Bells.Count && i < def.Count; i++)
        {
            P.Settings.Bells[i].Start = def[i].Start;
            P.Settings.Bells[i].End = def[i].End;
        }
        AppState.Instance.Toast(L.T("Встановлено типовий розклад дзвінків."), undo: true);
    }
}
