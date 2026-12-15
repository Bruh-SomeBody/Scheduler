using ScheduleCreator.App.Views;

namespace ScheduleCreator.App;

public sealed record LeadChoice(bool Value, string Text)
{
    public override string ToString() => Text;
}

/// <summary>Общее для страниц с таблицами.</summary>
public static class Pages
{
    /// <summary>Кто ведёт предмет: учитель из плана или ответственный по дню недели.</summary>
    public static LeadChoice[] Leads => [new(false, L.T("учитель класу")), new(true, L.T("за днем тижня"))];

    public static void FocusRow(DataGrid grid, object item) => RowFocus.Apply(grid, item);
}
