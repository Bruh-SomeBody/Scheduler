using ScheduleCreator.Core.Data;
using ScheduleCreator.Core.Engine;
using System.Windows.Automation;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using Ui = Wpf.Ui.Controls;

namespace ScheduleCreator.App;

public enum PickKind { Teacher, Room, Subject, Subject2 }

/// <summary>Пункт списка выбора.</summary>
public sealed record PickItem(Guid? Id, string Text, string? Note = null, bool Dim = false, bool IsHeader = false, bool IsAdd = false, string? Details = null, bool Alert = false)
{
    public double Opacity => Dim ? 0.55 : 1;
    public FontWeight Weight => IsHeader || IsAdd ? FontWeights.SemiBold : FontWeights.Normal;
    public bool Selectable => !IsHeader;
}

/// <summary>
/// Выбор учителя, предмета или аудитории: список с поиском, подходящие — сверху, «+ Додати…» — внизу.
/// Список открывается под полем, не закрывая его, и не меняется от колеса мыши.
/// </summary>
public sealed class Picker : Button
{
    public static readonly DependencyProperty ValueProperty = DependencyProperty.Register(nameof(Value), typeof(Guid?), typeof(Picker),
        new FrameworkPropertyMetadata(null, FrameworkPropertyMetadataOptions.BindsTwoWayByDefault, (d, _) => ((Picker)d).Refresh()));
    public static readonly DependencyProperty SubjectIdProperty = DependencyProperty.Register(nameof(SubjectId), typeof(Guid?), typeof(Picker),
        new PropertyMetadata(null, (d, _) => ((Picker)d).Refresh()));
    public static readonly DependencyProperty TextProperty = DependencyProperty.Register(nameof(Text), typeof(string), typeof(Picker), new PropertyMetadata("—"));
    public static readonly DependencyProperty IsEmptyProperty = DependencyProperty.Register(nameof(IsEmpty), typeof(bool), typeof(Picker), new PropertyMetadata(true));

    public Guid? Value { get => (Guid?)GetValue(ValueProperty); set => SetValue(ValueProperty, value); }
    public Guid? SubjectId { get => (Guid?)GetValue(SubjectIdProperty); set => SetValue(SubjectIdProperty, value); }
    public string Text { get => (string)GetValue(TextProperty); private set => SetValue(TextProperty, value); }
    public bool IsEmpty { get => (bool)GetValue(IsEmptyProperty); private set => SetValue(IsEmptyProperty, value); }
    public PickKind Kind { get; set; }
    /// <summary>Аудитория строки плана (первая группа): можно отметить несколько на выбор.</summary>
    public bool AllowChoice { get; set; }
    private static readonly Guid SeveralId = new("6c0f3a52-1d7e-4c55-9e1a-2b7d3f0c9a11");
    private CurriculumItem? Row => AllowChoice && Kind == PickKind.Room ? DataContext as CurriculumItem : null;
    /// <summary>Свой список вместо обычного (например, кто подходит на дежурство и почему).</summary>
    public Func<List<PickItem>>? Source { get; set; }

    /// <summary>То же, что <see cref="Picked"/>, но доходит до страницы с таблицей.</summary>
    public static readonly RoutedEvent PickedByUserEvent = EventManager.RegisterRoutedEvent("PickedByUser", RoutingStrategy.Bubble, typeof(RoutedEventHandler), typeof(Picker));

    /// <summary>Пользователь выбрал пункт (а не изменилась привязка).</summary>
    public event Action<Guid?>? Picked;

    private Popup? _popup;
    private ListBox? _list;
    private Ui.TextBox? _search;
    private List<PickItem> _items = [];
    private object? _pressed;

    private static AppState S => AppState.Instance;

    public Picker()
    {
        SetResourceReference(StyleProperty, "PickerStyle");
        Loaded += (_, _) => { S.NamesChanged += Refresh; Refresh(); };
        Unloaded += (_, _) => S.NamesChanged -= Refresh;
        DataContextChanged += (_, _) => Refresh();
        Click += (_, _) => Open();
    }

    internal Popup? OpenedPopup => _popup is { IsOpen: true } ? _popup : null;

    /// <summary>Предмет ведут ответственные по дням — учителя в плане выбирать не нужно.</summary>
    private bool ByDay => Kind == PickKind.Teacher && SubjectId != null && S.Project.FindSubject(SubjectId) is { ByDay: true };

    private void Refresh()
    {
        var p = S.Project;
        string? name;
        if (ByDay) name = L.T("за днем тижня");
        else
            name = Kind switch
            {
                PickKind.Teacher => p.FindTeacher(Value)?.Display,
                PickKind.Room => p.FindRoom(Value)?.Name,
                _ => p.FindSubject(Value)?.Name,
            };
        if (Row is { } row && RoomPlan.Choice(p, row) is { } ch) name = string.Join(" / ", ch.Select(id => p.FindRoom(id)!.Name));
        if (name is { Length: 0 }) name = L.T("(без назви)");
        IsEmpty = name is null || ByDay;
        Text = name ?? None;
        AutomationProperties.SetName(this, Text);
        if (Kind == PickKind.Teacher && SubjectId != null) IsHitTestVisible = !ByDay;
    }

    private string None => Kind switch
    {
        PickKind.Subject => L.T("— оберіть предмет —"),
        PickKind.Subject2 => L.T("(тот же предмет)"),
        _ => "—",
    };

    private List<PickItem> BuildItems()
    {
        var p = S.Project;
        var cmp = StringComparer.CurrentCulture;
        var list = new List<PickItem>();
        string Name(string s) => s.Length == 0 ? L.T("(без назви)") : s;
        if (Kind != PickKind.Subject) list.Add(new PickItem(null, None));
        switch (Kind)
        {
            case PickKind.Teacher:
                PickItem T(Teacher t) => new(t.Id, Name(t.Display), L.F("{0} год", p.TeacherHours(t.Id)));
                var all = p.Teachers.OrderBy(t => t.Display, cmp).ToList();
                var fit = SubjectId is { } sid ? all.Where(t => t.Teaches(sid)).ToList() : [];
                if (fit.Count > 0)
                {
                    list.Add(new PickItem(null, L.T("Ведуть цей предмет"), IsHeader: true));
                    list.AddRange(fit.Select(T));
                    list.Add(new PickItem(null, L.T("Усі інші"), IsHeader: true));
                }
                list.AddRange(all.Except(fit).Select(T));
                list.Add(new PickItem(null, L.T("+ Додати вчителя…"), IsAdd: true));
                break;
            case PickKind.Room:
                // сразу видно, кто там уже сидит и сколько места осталось
                var loads = RoomFinder.Loads(p).ToDictionary(x => x.Room.Id);
                list.AddRange(p.Rooms.OrderBy(r => r.Name, new NaturalComparer()).Select(r => loads[r.Id]).Select(x => x.Hours == 0
                    ? new PickItem(x.Room.Id, Name(x.Room.Name), L.T("вільна"))
                    : new PickItem(x.Room.Id, Name(x.Room.Name), L.F("{0} год", $"{x.Hours}/{x.Places}"), Details: x.Who.Replace(" — ", "\u00A0—\u00A0"), Alert: x.Hours > x.Places)));
                if (Row != null && p.Rooms.Count > 1) list.Add(new PickItem(SeveralId, L.T("Кілька на вибір…"), L.T("програма візьме вільну")));
                list.Add(new PickItem(null, L.T("+ Додати аудиторію…"), IsAdd: true));
                break;
            default:
                var used = Kind == PickKind.Subject && DataContext is CurriculumItem it
                    ? p.Curriculum.Where(x => x.ClassId == it.ClassId && x != it).Select(x => x.SubjectId).ToHashSet() : [];
                list.AddRange(p.Subjects.OrderBy(s => used.Contains(s.Id)).ThenBy(s => s.Name, cmp)
                    .Select(s => new PickItem(s.Id, Name(s.Name), used.Contains(s.Id) ? L.T("вже є") : null, used.Contains(s.Id))));
                list.Add(new PickItem(null, L.T("+ Додати предмет…"), IsAdd: true));
                break;
        }
        return list;
    }

    public void Open()
    {
        if (ByDay || !IsEnabled) return;
        if (_popup is null) CreatePopup();
        _items = Source?.Invoke() ?? BuildItems();
        if (Source != null) _list!.MaxWidth = 640;
        _search!.Text = "";
        _search.Visibility = _items.Count > 8 ? Visibility.Visible : Visibility.Collapsed;
        Filter();

        // сначала докручиваем страницу до поля: иначе список откроется там, где поле было раньше
        BringIntoView();
        UpdateLayout();
        var (above, below) = UiKit.FreeSpace(this);
        var down = below >= 260 || below >= above;
        _popup!.Placement = down ? PlacementMode.Bottom : PlacementMode.Top;
        _list!.MaxHeight = Math.Clamp((down ? below : above) - 70, 80, 380);
        ((FrameworkElement)_popup.Child).MinWidth = Math.Max(ActualWidth, 220);
        _popup.IsOpen = true;
        _list.SelectedItem = _items.FirstOrDefault(i => i.Selectable && !i.IsAdd && i.Id == Value);
        if (_list.SelectedItem != null) _list.ScrollIntoView(_list.SelectedItem);
        Dispatcher.BeginInvoke(() => { if (_search.Visibility == Visibility.Visible) _search.Focus(); else _list.Focus(); });
    }

    private void CreatePopup()
    {
        _search = new Ui.TextBox { PlaceholderText = L.T("Пошук…"), Margin = new Thickness(4, 4, 4, 6), ClearButtonEnabled = false, Icon = new Ui.SymbolIcon { Symbol = Ui.SymbolRegular.Search24 } };
        _search.TextChanged += (_, _) => Filter();
        _list = new ListBox { BorderThickness = new Thickness(0), Background = System.Windows.Media.Brushes.Transparent, MaxWidth = 420 };
        _list.SetResourceReference(ItemsControl.ItemTemplateProperty, "PickItemTemplate");
        _list.SetResourceReference(ItemsControl.ItemContainerStyleProperty, "SoftItem");
        VirtualizingPanel.SetScrollUnit(_list, ScrollUnit.Pixel); // строки бывают разной высоты
        ScrollViewer.SetHorizontalScrollBarVisibility(_list, ScrollBarVisibility.Disabled);
        _list.PreviewMouseLeftButtonDown += (_, e) => _pressed = ItemAt(e);
        _list.PreviewMouseLeftButtonUp += (_, e) =>
        {
            if (ItemAt(e) is { } i && ReferenceEquals(i, _pressed)) Choose(i);
            _pressed = null;
        };
        var panel = new DockPanel();
        DockPanel.SetDock(_search, Dock.Top);
        panel.Children.Add(_search);
        panel.Children.Add(_list);
        var box = new Border { Child = panel, CornerRadius = new CornerRadius(8), BorderThickness = new Thickness(1), Padding = new Thickness(4), Margin = new Thickness(0, 2, 0, 2) };
        box.SetResourceReference(Border.BackgroundProperty, "SolidBackgroundFillColorTertiaryBrush");
        box.SetResourceReference(Border.BorderBrushProperty, "ControlStrokeColorDefaultBrush");
        box.SetResourceReference(System.Windows.Documents.TextElement.ForegroundProperty, "TextFillColorPrimaryBrush");
        box.PreviewKeyDown += OnPopupKey;
        _popup = new Popup { PlacementTarget = this, StaysOpen = false, AllowsTransparency = true, Child = box };
    }

    private static PickItem? ItemAt(RoutedEventArgs e) =>
        UiKit.FindParent<ListBoxItem>(e.OriginalSource as DependencyObject)?.DataContext as PickItem;

    private void Filter()
    {
        var q = _search!.Text.Trim();
        _list!.ItemsSource = q.Length == 0
            ? _items
            : _items.Where(i => i.IsAdd || !i.IsHeader && (i.Text.Contains(q, StringComparison.CurrentCultureIgnoreCase) || i.Details?.Contains(q, StringComparison.CurrentCultureIgnoreCase) == true)).ToList();
        if (q.Length > 0) _list.SelectedIndex = 0;
    }

    private void OnPopupKey(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape) { Close(); e.Handled = true; }
        else if (e.Key == Key.Enter && _list!.SelectedItem is PickItem i) { Choose(i); e.Handled = true; }
        else if (e.Key is Key.Down or Key.Up)
        {
            var step = e.Key == Key.Down ? 1 : -1;
            var n = _list!.Items.Count;
            var k = _list.SelectedIndex + step;
            while (k >= 0 && k < n && _list.Items[k] is PickItem { IsHeader: true }) k += step;
            if (k >= 0 && k < n) { _list.SelectedIndex = k; _list.ScrollIntoView(_list.SelectedItem); }
            e.Handled = true;
        }
    }

    private void Close()
    {
        if (_popup != null) _popup.IsOpen = false;
        Focus();
    }

    private async void Choose(PickItem i)
    {
        if (i.IsHeader) return;
        var typed = _search!.Text.Trim();
        Close();
        if (i.Id == SeveralId) { await Several(); return; }
        if (!i.IsAdd) { Set(i.Id); return; }
        var (title, hint) = Kind switch
        {
            PickKind.Teacher => (L.T("Новий учитель"), L.T("Прізвище та ім'я")),
            PickKind.Room => (L.T("Нова аудиторія"), L.T("Наприклад, Ауд. 5")),
            _ => (L.T("Новий предмет"), L.T("Назва предмета")),
        };
        if (await Dialogs.Prompt(title, hint, typed) is not { Length: > 0 } name) return;
        switch (Kind)
        {
            case PickKind.Teacher:
                var t = new Teacher { FullName = name };
                if (SubjectId is { } sid && sid != Guid.Empty) t.SubjectIds.Add(sid);
                S.Project.Teachers.Add(t);
                Set(t.Id);
                break;
            case PickKind.Room:
                var r = new Room { Name = name };
                S.Project.Rooms.Add(r);
                Set(r.Id);
                break;
            default:
                var s = S.NewSubject(name);
                S.Project.Subjects.Add(s);
                Set(s.Id);
                break;
        }
    }

    /// <summary>Несколько аудиторий на выбор: урок пойдёт в ту, что свободна.</summary>
    private async Task Several()
    {
        if (Row is not { } row) return;
        var p = S.Project;
        var now = RoomPlan.Choice(p, row) ?? (row.RoomId is { } r0 ? [r0] : []);
        var wrap = new WrapPanel();
        var boxes = p.Rooms.OrderBy(r => r.Name, new NaturalComparer())
            .Select(r => (r, b: new CheckBox { Content = r.Name, MinWidth = 96, IsChecked = now.Contains(r.Id) })).ToList();
        foreach (var x in boxes) wrap.Children.Add(x.b);
        var panel = new StackPanel { MaxWidth = 470, Children =
        {
            new TextBlock { Text = L.T("Позначте аудиторії, у яких може проходити урок. Програма поставить його в ту, що вільна в цей час."), TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 0, 0, 10) },
            wrap,
        } };
        if (!await Dialogs.Confirm(L.T("Аудиторія на вибір"), panel, L.T("Зберегти"))) return;
        var ids = boxes.Where(x => x.b.IsChecked == true).Select(x => x.r.Id).ToList();
        if (ids.Count == 0) return;
        if (ids.Count == 1) { Set(ids[0]); return; }
        row.RoomChoiceIds = ids;
        Value = ids[0];
        Refresh();
    }

    private void Set(Guid? id)
    {
        if (Row is { RoomChoiceIds: not null } row) row.RoomChoiceIds = null;
        if (Kind == PickKind.Subject && id is null) return;
        Value = id;
        Refresh();
        Picked?.Invoke(id);
        RaiseEvent(new RoutedEventArgs(PickedByUserEvent, this));
    }
}

/// <summary>«Ауд. 2» раньше «Ауд. 10».</summary>
public sealed class NaturalComparer : IComparer<string>
{
    public int Compare(string? x, string? y) => string.Compare(Key(x), Key(y), StringComparison.CurrentCulture);
    private static string Key(string? s) => System.Text.RegularExpressions.Regex.Replace(s ?? "", @"\d+", m => m.Value.PadLeft(8, '0'));
}
