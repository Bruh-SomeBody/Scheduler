using System.Collections.ObjectModel;
using System.Collections.Specialized;
using System.ComponentModel;
using System.Diagnostics;
using System.Text.Json;
using System.Windows.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using ScheduleCreator.Core.Data;
using ScheduleCreator.Core.Engine;

namespace ScheduleCreator.App;

public static class Lists
{
    public static int[] Range(int from, int to) => Enumerable.Range(from, to - from + 1).ToArray();
    public static int[] Grades { get; } = Range(1, 11);
    public static int[] Days { get; } = [5, 6];
    public static int[] Periods { get; } = Range(4, 10);
    public static int[] Hours { get; } = Range(1, 10);
    public static int[] MaxPerDay { get; } = Range(1, 10);
    public static int[] StartPeriods { get; } = Range(1, 6);
    public static int[] Difficulty { get; } = Range(1, 13);
    public static int[] Capacity { get; } = Range(1, 8);
    public static int[] People { get; } = Range(1, 6);
    public static string[] Palette => Norms.Palette;

    /// <summary>Пары в плане: авто, без пар или точное число.</summary>
    public static Choice[] Pairs =>
    [
        new(CurriculumItem.AutoPairs, L.T("Авто")), new(0, L.T("Без пар")),
        .. Range(1, 5).Select(n => new Choice(n, n.ToString())),
    ];

    /// <summary>Сколько классов у одного человека на «Виконанні ДЗ».</summary>
    public static Choice[] StudyMax => [.. Range(1, 8).Select(n => new Choice(n, n.ToString())), new(0, L.T("без обмежень"))];

    /// <summary>Сколько минут дежурный может ждать.</summary>
    public static Choice[] Waits => [new(20, L.T("20 хв")), new(45, L.T("45 хв")), new(60, L.T("1 год")), new(90, L.T("1,5 год")), new(120, L.T("2 год")), new(180, L.T("3 год")), new(0, L.T("не важливо"))];

    /// <summary>Лимит уроков учителя в день.</summary>
    public static Choice[] TeacherLimit => [new(0, L.T("без обмежень")), .. Range(1, 8).Select(n => new Choice(n, n.ToString()))];
}

public sealed class UserSettings
{
    public string? LastFile { get; set; }
    public string Theme { get; set; } = "system";
    /// <summary>Язык интерфейса: uk, en (null — как в Windows).</summary>
    public string? Language { get; set; }
    /// <summary>Меню слева свёрнуто до значков; null — по ширине окна.</summary>
    public bool? NavCollapsed { get; set; }
    /// <summary>Что печатать на листах.</summary>
    public bool ExportHours { get; set; }
    public bool ExportGenerated { get; set; }
    public bool ExportDuties { get; set; } = true;
    /// <summary>Раньше была одна галочка с дежурствами: пока не выбрано отдельно, берём её.</summary>
    public bool? ExportHomework { get; set; }

    private static string Dir => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "Scheduler");
    private static string OldDir => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "Raspisanie");
    private static string FilePath => Path.Combine(Dir, "settings.json");
    public static string AutosaveDir => ReadOnly ? Path.Combine(Path.GetTempPath(), "scheduler-selftest-autosave") : Path.Combine(Dir, "autosave");

    /// <summary>Самопроверка не должна трогать настройки и автокопии пользователя.</summary>
    public static bool ReadOnly { get; set; }

    public static UserSettings Load()
    {
        // самопроверка запускается с указанной темой, а не с настройками пользователя
        if (ReadOnly) return new UserSettings { Theme = Environment.GetCommandLineArgs().FirstOrDefault(a => a is "dark" or "light") ?? "system" };
        try
        {
            // перенос настроек из старой версии (Raspisanie)
            var old = Path.Combine(OldDir, "settings.json");
            if (!ReadOnly && !File.Exists(FilePath) && File.Exists(old))
            {
                Directory.CreateDirectory(Dir);
                File.Copy(old, FilePath);
            }
            if (File.Exists(FilePath))
                return JsonSerializer.Deserialize<UserSettings>(File.ReadAllText(FilePath)) ?? new UserSettings();
        }
        catch (Exception ex) when (ex is IOException or JsonException or UnauthorizedAccessException) { /* повреждённые настройки — начинаем с чистых */ }
        return new UserSettings();
    }

    public void Save()
    {
        if (ReadOnly) return;
        try
        {
            Directory.CreateDirectory(Dir);
            File.WriteAllText(FilePath, JsonSerializer.Serialize(this));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { /* не критично */ }
    }
}

/// <summary>Где пользователь находился: сохраняется при отмене действий и смене языка.</summary>
public static class UiState
{
    public static Guid? PlanClass, Teacher, ScheduleEntity;
    public static string ScheduleMode = "class";
    public static int FocusUnit = -1;
    /// <summary>Расставлять вручную: показывать пустую сетку, пока расписания нет.</summary>
    public static bool Manual;
    public static DateOnly Date = DateOnly.FromDateTime(DateTime.Today);

    public static void Reset()
    {
        PlanClass = Teacher = ScheduleEntity = null;
        ScheduleMode = "class";
        FocusUnit = -1;
        Manual = false;
        Date = DateOnly.FromDateTime(DateTime.Today);
    }
}

/// <summary>Глобальное состояние приложения: открытый проект, отмена действий, автосохранение, редактор расписания.</summary>
public sealed partial class AppState : ObservableObject
{
    public static AppState Instance { get; } = new();

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(WindowTitle))]
    private Project project = new();

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(WindowTitle))]
    private string? filePath;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(WindowTitle))]
    private bool isDirty;

    public UserSettings Settings { get; } = UserSettings.Load();
    public ScheduleEditor Editor { get; } = new();

    /// <summary>Открыт другой проект или выполнена отмена — страницы нужно построить заново.</summary>
    public event Action? ProjectLoaded;
    public event Action<string>? NavigateRequested;
    /// <summary>Любое изменение проекта (данные или расписание).</summary>
    public event Action? AnyChange;
    /// <summary>Изменилось поле данных проекта (sender — изменённый объект).</summary>
    public event Action<object?, string?>? DataChanged;
    /// <summary>Изменились названия или состав учителей, предметов, аудиторий.</summary>
    public event Action? NamesChanged;
    /// <summary>Короткое сообщение внизу окна: текст и можно ли отменить действие.</summary>
    public event Action<string, bool>? ToastRequested;

    private bool _suspend;
    private readonly DispatcherTimer _commitTimer = new() { Interval = TimeSpan.FromMilliseconds(400) };
    private readonly DispatcherTimer _autosaveTimer = new() { Interval = TimeSpan.FromSeconds(3) };
    private readonly AutosaveStore _autosave = new(UserSettings.AutosaveDir, Environment.ProcessId);

    private AppState()
    {
        Editor.Edited += MarkDirty;
        _commitTimer.Tick += (_, _) => CommitHistory();
        _autosaveTimer.Tick += (_, _) => WriteAutosave();
        Load(new Project(), null);
    }

    public string WindowTitle =>
        L.F("{0}{1} — Составитель расписания", FilePath is null ? L.T("Новый проект") : Path.GetFileNameWithoutExtension(FilePath), IsDirty ? " •" : "");

    public void Navigate(string key) => NavigateRequested?.Invoke(key);
    public void RefreshTitle() => OnPropertyChanged(nameof(WindowTitle));
    public void Toast(string text, bool undo = false) => ToastRequested?.Invoke(text, undo);

    /// <summary>Открыть расписание класса, учителя или сводную и (если указан) выделить урок.</summary>
    public void OpenSchedule(string mode, Guid? id = null, int unit = -1)
    {
        (UiState.ScheduleMode, UiState.ScheduleEntity, UiState.FocusUnit) = (mode, id, unit);
        Navigate("schedule");
    }

    public void OpenPlan(Guid classId)
    {
        UiState.PlanClass = classId;
        Navigate("curriculum");
    }

    // ------------------------------------------------------------------ файл

    public void Load(Project p, string? path)
    {
        UiState.Reset();
        Attach(p, path);
        _undo.Clear();
        _redo.Clear();
        _current = _saved = ProjectStore.ToJson(p);
        IsDirty = false;
        _autosaveTimer.Stop();
        ProjectLoaded?.Invoke();
    }

    private void Attach(Project p, string? path)
    {
        _suspend = true;
        _commitTimer.Stop();
        p.Normalize();
        Project = p;
        FilePath = path;
        p.Settings.PropertyChanged += OnChanged;
        p.Settings.Duty.PropertyChanged += OnChanged;
        foreach (var b in p.Settings.Bells) b.PropertyChanged += OnChanged;
        Hook(p.Subjects, true);
        Hook(p.Teachers, true);
        Hook(p.Rooms, true);
        Hook(p.Classes, false);
        Hook(p.Curriculum, false);
        Hook(p.SubjectGroups, false);
        Editor.Reset(p);
        _suspend = false;
    }

    public void Open(string path)
    {
        Load(ProjectStore.Load(path), path);
        Settings.LastFile = path;
        Settings.Save();
    }

    /// <summary>Сохраняет проект. Перед первой перезаписью файла старого формата рядом остаётся его копия (возвращается её путь).</summary>
    public string? SaveTo(string path)
    {
        Editor.CancelPreview();
        CommitHistory();
        var backup = ProjectStore.BackupOldFormat(path);
        ProjectStore.Save(Project, path);
        FilePath = path;
        _saved = _current;
        IsDirty = false;
        Settings.LastFile = path;
        Settings.Save();
        return backup;
    }

    // ------------------------------------------------------------------ автосохранение

    private bool IsEmpty => Project.Classes.Count + Project.Teachers.Count + Project.Subjects.Count == 0;

    private void WriteAutosave()
    {
        _autosaveTimer.Stop();
        if (IsEmpty) return;
        var (json, path, now) = (_current, FilePath, DateTime.Now);
        Task.Run(() => Quietly(() => { lock (_autosave) _autosave.Write(json, path, now); }));
    }

    public List<AutosaveInfo> AutosaveHistory() => _autosave.History();

    /// <summary>Копия, оставшаяся после сбоя программы.</summary>
    public AutosaveInfo? FindCrashed()
    {
        static bool Alive(int pid)
        {
            try { using var p = Process.GetProcessById(pid); return p.ProcessName == Process.GetCurrentProcess().ProcessName; }
            catch (ArgumentException) { return false; }
        }
        return _autosave.FindCrashed(Alive);
    }

    public void ArchiveCrashed(AutosaveInfo info) => Quietly(() => _autosave.Archive(info));

    /// <summary>Открывает автокопию как новый проект — основной файл остаётся нетронутым.</summary>
    public void OpenAutosave(AutosaveInfo info)
    {
        Load(ProjectStore.FromJson(File.ReadAllText(info.Path)), null);
        _saved = "";
        IsDirty = true;
        _autosaveTimer.Start();
    }

    /// <summary>Обычное завершение программы: несохранённое остаётся в истории автокопий.</summary>
    public void FinishSession()
    {
        CommitHistory();
        var dirty = IsDirty;
        Quietly(() =>
        {
            lock (_autosave)
            {
                if (dirty && Project.Classes.Count > 0) _autosave.Write(_current, FilePath, DateTime.Now);
                _autosave.Finish(dirty, DateTime.Now);
            }
        });
    }

    /// <summary>Аварийная запись перед возможным закрытием программы.</summary>
    public void EmergencySave()
    {
        if (IsEmpty) return;
        Quietly(() => { lock (_autosave) _autosave.Write(ProjectStore.ToJson(Project), FilePath, DateTime.Now); });
    }

    private static void Quietly(Action a)
    {
        try { a(); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { /* автокопия не должна мешать работе */ }
    }

    // ------------------------------------------------------------------ отмена и повтор

    private const int UndoLimit = 80;
    private readonly LinkedList<string> _undo = new();
    private readonly Stack<string> _redo = new();
    private string _current = "", _saved = "";

    public bool CanUndo => _undo.Count > 0 || _commitTimer.IsEnabled;
    public bool CanRedo => _redo.Count > 0;

    /// <summary>Запоминает состояние после правки (частые правки подряд — один шаг).</summary>
    public void CommitHistory()
    {
        _commitTimer.Stop();
        if (Editor.IsPreview) return;
        var json = ProjectStore.ToJson(Project);
        if (json == _current) return;
        _undo.AddLast(_current);
        if (_undo.Count > UndoLimit) _undo.RemoveFirst();
        _redo.Clear();
        _current = json;
        IsDirty = json != _saved;
        _autosaveTimer.Stop();
        _autosaveTimer.Start();
    }

    public void Undo()
    {
        if (Editor.IsPreview) { Editor.CancelPreview(); return; }
        CommitHistory();
        if (_undo.Last is not { } last) return;
        _undo.RemoveLast();
        _redo.Push(_current);
        Restore(last.Value);
    }

    public void Redo()
    {
        if (Editor.IsPreview) return;
        CommitHistory();
        if (_redo.Count == 0) return;
        _undo.AddLast(_current);
        Restore(_redo.Pop());
    }

    internal void Restore(string json)
    {
        Attach(ProjectStore.FromJson(json), FilePath);
        _current = json;
        IsDirty = json != _saved;
        _autosaveTimer.Stop();
        _autosaveTimer.Start();
        ProjectLoaded?.Invoke();
        AnyChange?.Invoke();
    }

    // ------------------------------------------------------------------ отслеживание изменений

    public void MarkDirty()
    {
        if (_suspend) return;
        IsDirty = true;
        _commitTimer.Stop();
        _commitTimer.Start();
        AnyChange?.Invoke();
    }

    private void Hook<T>(ObservableCollection<T> col, bool names) where T : INotifyPropertyChanged
    {
        foreach (var x in col) x.PropertyChanged += OnChanged;
        col.CollectionChanged += (_, e) =>
        {
            if (e.NewItems != null) foreach (INotifyPropertyChanged x in e.NewItems) x.PropertyChanged += OnChanged;
            if (e.OldItems != null) foreach (INotifyPropertyChanged x in e.OldItems) x.PropertyChanged -= OnChanged;
            if (names && e.Action != NotifyCollectionChangedAction.Move) NamesChanged?.Invoke();
            MarkDirty();
        };
    }

    private void OnChanged(object? sender, PropertyChangedEventArgs e)
    {
        // учитель назначен в плане — предмет добавляется в его список
        if (sender is CurriculumItem it && e.PropertyName is nameof(CurriculumItem.TeacherId) or nameof(CurriculumItem.Group2TeacherId)
                or nameof(CurriculumItem.SubjectId) or nameof(CurriculumItem.Group2SubjectId))
        {
            LearnSubjects((CurriculumItem)sender!);
            if (!_syncing) FillRoom((CurriculumItem)sender!);
        }
        if (sender is CurriculumItem { JointId: not null } joint && !_syncing) SyncJoint(joint);
        MarkDirty();
        if (sender is Teacher or Room or Subject &&
            e.PropertyName is nameof(Teacher.Display) or nameof(Room.Name) or nameof(Subject.ByDay)) NamesChanged?.Invoke();
        DataChanged?.Invoke(sender, e.PropertyName);
    }

    private bool _syncing;

    /// <summary>Общий урок меняется сразу во всех своих классах.</summary>
    private void SyncJoint(CurriculumItem it)
    {
        _syncing = true;
        try { foreach (var x in Project.JointItems(it)) if (x != it) x.CopyLessonFrom(it); }
        finally { _syncing = false; }
    }

    /// <summary>
    /// Делает урок общим для выбранных классов (пустой набор — снова отдельный). Если предмета в классе нет,
    /// строка добавляется в его план. Возвращает, сколько классов вместе.
    /// </summary>
    public int SetJoint(CurriculumItem it, IReadOnlyCollection<Guid> classes)
    {
        var p = Project;
        foreach (var x in p.JointItems(it)) if (x != it) x.JointId = null;
        var others = classes.Where(id => id != it.ClassId && p.FindClass(id) != null).ToList();
        it.JointId = null;
        if (others.Count > 0)
        {
            var joint = Guid.NewGuid();
            foreach (var id in others)
            {
                // та же строка: тот же предмет и то же у второй группы; из похожих — ближайшая по часам.
                // Иначе новая строка, чтобы не переписать другой урок этого предмета (англ./IT и англ./англ.)
                var row = p.Curriculum.Where(x => x.ClassId == id && x.SubjectId == it.SubjectId && x.JointId is null && x.SyncId is null && x.SwapId is null
                                                  && x.IsSplit == it.IsSplit && (!it.IsSplit || x.Group2SubjectId == it.Group2SubjectId))
                    .OrderBy(x => Math.Abs(x.HoursPerWeek - it.HoursPerWeek)).FirstOrDefault();
                if (row is null) p.Curriculum.Add(row = new CurriculumItem { ClassId = id });
                row.CopyLessonFrom(it);
                row.JointId = joint;
            }
            it.JointId = joint;
        }
        Editor.Refresh();
        return others.Count + 1;
    }

    /// <summary>Аудитория пустая, а учитель уже где-то сидит — ставим туда же.</summary>
    private void FillRoom(CurriculumItem it)
    {
        foreach (var x in RoomPlan.Slots(Project, it).ToList())
        {
            var slot = x;
            if (slot.Room is null && RoomPlan.Usual(Project, slot) is { } room) slot.Room = room;
        }
    }

    private void LearnSubjects(CurriculumItem it)
    {
        var p = Project;
        if (p.FindSubject(it.SubjectId) is not { ByDay: false } s) return;
        p.FindTeacher(it.TeacherId)?.SetTeaches(s.Id, true);
        if (it.IsSplit) p.FindTeacher(it.Group2TeacherId)?.SetTeaches((p.FindSubject(it.Group2SubjectId) ?? s).Id, true);
    }

    // ------------------------------------------------------------------ создание и удаление со ссылками

    public Subject NewSubject(string name) => new()
    {
        Name = name,
        Difficulty = Norms.GuessDifficulty(name) ?? 5,
        AllowTwicePerDay = !Norms.UsuallySingle(name),
        Color = Norms.Palette[Project.Subjects.Count % Norms.Palette.Length],
    };

    public void DeleteClass(SchoolClass c)
    {
        foreach (var it in Project.Curriculum.Where(i => i.ClassId == c.Id).ToList()) DeleteItem(it);
        foreach (var d in Project.Duties) d.ClassIds.Remove(c.Id);
        Project.DateChanges.RemoveAll(x => x.ClassId == c.Id);
        Project.Settings.Duty.SkipClassIds.Remove(c.Id);
        Project.Classes.Remove(c);
    }

    /// <summary>
    /// Ставит урок it в одно время с уроками других классов (пустой список — снова сам по себе).
    /// Если в выбранной строке часов больше, нужные часы отделяются в новую строку. Возвращает, сколько классов связано.
    /// </summary>
    public int SetSync(CurriculumItem it, IReadOnlyCollection<CurriculumItem> rows)
    {
        var p = Project;
        foreach (var x in p.SyncItems(it)) x.SyncId = null;
        var others = rows.Where(x => x.ClassId != it.ClassId && x.HoursPerWeek >= it.HoursPerWeek).ToList();
        if (others.Count > 0)
        {
            var id = Guid.NewGuid();
            foreach (var row in others)
            {
                var r = row;
                if (r.HoursPerWeek > it.HoursPerWeek)
                {
                    r = row.Clone();
                    r.HoursPerWeek = it.HoursPerWeek;
                    r.DoubleLessons = Math.Min(row.DoubleLessons, it.HoursPerWeek / 2);
                    row.HoursPerWeek -= it.HoursPerWeek;
                    row.DoubleLessons = Math.Min(row.DoubleLessons, row.HoursPerWeek / 2);
                    Project.Placements.RemoveAll(x => x.ItemId == row.Id);
                    p.Curriculum.Insert(p.Curriculum.IndexOf(row) + 1, r);
                }
                r.SyncId = id;
            }
            it.SyncId = id;
        }
        Editor.Refresh();
        return others.Count + 1;
    }

    public void DeleteItem(CurriculumItem it)
    {
        Project.Placements.RemoveAll(p => p.ItemId == it.Id);
        Project.DateChanges.RemoveAll(p => p.ItemId == it.Id);
        Project.Curriculum.Remove(it);
        // от общего урока остался один класс — он снова обычный
        if (it.JointId is { } j && Project.Curriculum.Where(x => x.JointId == j).ToList() is [var last]) last.JointId = null;
        if (it.SyncId is { } y && Project.Curriculum.Where(x => x.SyncId == y).ToList() is [var one]) one.SyncId = null;
    }

    public void DeleteTeacher(Teacher t)
    {
        foreach (var it in Project.Curriculum)
        {
            if (it.TeacherId == t.Id) it.TeacherId = null;
            if (it.Group2TeacherId == t.Id) it.Group2TeacherId = null;
        }
        foreach (var s in Project.Subjects)
            for (var d = 0; d < s.DayTeacherIds.Length; d++)
                if (s.DayTeacherIds[d] == t.Id) s.SetDayTeacher(d, null);
        foreach (var c in Project.Classes) if (c.ClassTeacherId == t.Id) c.ClassTeacherId = null;
        foreach (var d in Project.Duties) if (d.TeacherId == t.Id) (d.TeacherId, d.Locked) = (null, false);
        foreach (var d in Project.DateChanges) if (d.TeacherId == t.Id) d.TeacherId = null;
        Project.Teachers.Remove(t);
    }

    public void DeleteSubject(Subject s)
    {
        foreach (var it in Project.Curriculum.Where(i => i.SubjectId == s.Id).ToList()) DeleteItem(it);
        foreach (var it in Project.Curriculum) if (it.Group2SubjectId == s.Id) it.Group2SubjectId = null;
        foreach (var t in Project.Teachers) t.SetTeaches(s.Id, false);
        Project.DateChanges.RemoveAll(x => x.Kind == DateChangeKind.Extra && x.SubjectId == s.Id);
        Project.Subjects.Remove(s);
    }

    public void DeleteRoom(Room r)
    {
        foreach (var it in Project.Curriculum)
        {
            if (it.RoomId == r.Id) it.RoomId = null;
            if (it.Group2RoomId == r.Id) it.Group2RoomId = null;
        }
        foreach (var d in Project.DateChanges) if (d.RoomId == r.Id) d.RoomId = null;
        Project.Rooms.Remove(r);
    }

    /// <summary>Заменяет учителя на другого во всех строках плана выбранных классов. Возвращает число строк.</summary>
    public int ReplaceTeacher(Guid from, Guid to, HashSet<Guid>? classes)
    {
        var n = 0;
        foreach (var it in Project.Curriculum.Where(i => classes is null || classes.Contains(i.ClassId)))
        {
            var hit = false;
            if (it.TeacherId == from) { it.TeacherId = to; hit = true; }
            if (it.Group2TeacherId == from) { it.Group2TeacherId = to; hit = true; }
            if (hit) n++;
        }
        if (classes is null)
        {
            foreach (var s in Project.Subjects)
                for (var d = 0; d < s.DayTeacherIds.Length; d++)
                    if (s.DayTeacherIds[d] == from) { s.SetDayTeacher(d, to); n++; }
            foreach (var c in Project.Classes) if (c.ClassTeacherId == from) c.ClassTeacherId = to;
        }
        Editor.Refresh();
        return n;
    }

    /// <summary>Копирует план одного класса в другой (прежний план класса заменяется).</summary>
    public void CopyPlan(Guid from, Guid to, bool withTeachers)
    {
        var source = Project.Curriculum.Where(i => i.ClassId == from).ToList();
        foreach (var old in Project.Curriculum.Where(i => i.ClassId == to).ToList()) DeleteItem(old);
        var head = Project.FindClass(to)?.ClassTeacherId;
        foreach (var it in source)
        {
            var copy = it.Clone();
            copy.ClassId = to;
            copy.JointId = null;
            var homeroom = Project.FindSubject(it.SubjectId) is { } s && TeacherAssigner.IsHomeroom(s);
            if (!withTeachers) copy.TeacherId = copy.Group2TeacherId = copy.RoomId = copy.Group2RoomId = null;
            if (homeroom) copy.TeacherId = head;
            Project.Curriculum.Add(copy);
        }
        Editor.Refresh();
    }
}
