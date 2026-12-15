using ScheduleCreator.Core.Models;

namespace ScheduleCreator.Core.Engine;

/// <summary>Один сдвинутый урок: откуда и куда (null — не стоял / снят).</summary>
public sealed record PlacementChange(int Unit, string Title, int? From, int? To, int Periods)
{
    private string At(int? slot) => slot is { } s ? Week.SlotText(s / Periods, s % Periods) : L.T("не стояв");
    public string Text => $"{Title}: {At(From)} → {(To is null ? L.T("не розміщено") : At(To))}";
}

/// <summary>Ручная правка расписания: перенос/обмен уроков, закрепление, просмотр предложенных изменений.</summary>
public sealed class ScheduleEditor
{
    private List<Placement>? _beforePreview;

    public Project Project { get; private set; } = new();
    public ScheduleAnalysis? Analysis { get; private set; }

    /// <summary>Анализ пересчитан, вид нужно перерисовать.</summary>
    public event Action? Changed;
    /// <summary>Изменено само расписание (а не только вид).</summary>
    public event Action? Edited;

    /// <summary>Показываются предложенные изменения, ещё не применённые.</summary>
    public bool IsPreview => _beforePreview != null;
    public HashSet<int> PreviewUnits { get; } = [];

    public void Reset(Project p)
    {
        Project = p;
        _beforePreview = null;
        PreviewUnits.Clear();
        Refresh();
    }

    /// <summary>Пересчитать анализ (после правок данных или расписания).</summary>
    public void Refresh()
    {
        var m = CompiledModel.Build(Project, Project.Placements);
        // убираем размещения уроков, которых больше нет в плане
        Project.Placements.RemoveAll(pl =>
            !m.UnitByKey.TryGetValue((pl.ItemId, pl.Unit), out var u) || m.Units[u].Length != pl.Length ||
            pl.Day >= m.Days || pl.Period + pl.Length > m.Periods);
        // дубликаты
        var seen = new HashSet<(Guid, int)>();
        Project.Placements.RemoveAll(pl => !seen.Add((pl.ItemId, pl.Unit)));
        SyncJoint(m);
        RoomFinder.Assign(Project);
        Analysis = Analyzer.Analyze(Project);
        Changed?.Invoke();
    }

    /// <summary>У классов общего урока он стоит в одно и то же время.</summary>
    private void SyncJoint(CompiledModel m)
    {
        foreach (var ui in m.Units.Where(u => u.IsJoint))
        {
            var main = FindAll(ui).FirstOrDefault();
            if (main is null) continue;
            foreach (var it in ui.Items)
            {
                var pl = Project.Placements.FirstOrDefault(x => x.ItemId == it.Id && x.Unit == ui.UnitNo);
                if (pl == main) continue;
                if (pl is null) Project.Placements.Add(pl = new Placement { ItemId = it.Id, Unit = ui.UnitNo, Length = ui.Length });
                (pl.Day, pl.Period, pl.Locked) = (main.Day, main.Period, main.Locked);
            }
        }
    }

    private void Commit()
    {
        Refresh();
        Edited?.Invoke();
    }

    public void ApplyGenerated(List<Placement> placements)
    {
        _beforePreview = null;
        PreviewUnits.Clear();
        Project.Placements = placements;
        Project.GeneratedAt = DateTime.Now;
        Refresh();
        DutiesChanged = DutyPlanner.Repair(Project, Analysis!);
        Commit();
    }

    // ------------------------------------------------------------------ просмотр изменений

    /// <summary>Чем новое расписание отличается от текущего. Одинаковые уроки одной строки плана взаимозаменяемы.</summary>
    public List<PlacementChange> Diff(List<Placement> next)
    {
        var list = new List<PlacementChange>();
        if (Analysis is null) return list;
        var m = Analysis.Model;
        var old = Project.Placements.ToLookup(p => (p.ItemId, p.Length));
        var now = next.ToLookup(p => (p.ItemId, p.Length));
        foreach (var key in old.Select(g => g.Key).Union(now.Select(g => g.Key)))
        {
            var a = old[key].Select(p => p.Day * m.Periods + p.Period).Order().ToList();
            var b = now[key].DistinctBy(p => p.Day * m.Periods + p.Period).ToDictionary(p => p.Day * m.Periods + p.Period, p => p.Unit);
            var gone = a.Where(x => !b.ContainsKey(x)).ToList();
            var come = b.Where(x => !a.Contains(x.Key)).OrderBy(x => x.Key).ToList();
            for (var i = 0; i < Math.Max(gone.Count, come.Count); i++)
            {
                var unitNo = i < come.Count ? come[i].Value : old[key].First(p => p.Day * m.Periods + p.Period == gone[i]).Unit;
                if (!m.UnitByKey.TryGetValue((key.ItemId, unitNo), out var u)) continue;
                var ui = m.Units[u];
                if (ui.Item.Id != key.ItemId) continue; // общий урок уже учтён по первому классу
                list.Add(new PlacementChange(u, $"{m.ClassNames(ui)}, {m.UnitTitle(ui)}",
                    i < gone.Count ? gone[i] : null, i < come.Count ? come[i].Key : null, m.Periods));
            }
        }
        return list.OrderBy(x => x.Title, StringComparer.CurrentCulture).ToList();
    }

    public void ShowPreview(List<Placement> next, IEnumerable<int> units)
    {
        _beforePreview ??= Project.Placements;
        PreviewUnits.Clear();
        foreach (var u in units) PreviewUnits.Add(u);
        Project.Placements = next;
        Refresh();
    }

    public void AcceptPreview()
    {
        if (_beforePreview is null) return;
        _beforePreview = null;
        PreviewUnits.Clear();
        Refresh();
        DutiesChanged = DutyPlanner.Repair(Project, Analysis!);
        Commit();
    }

    /// <summary>Сколько дежурств сменило человека после последнего составления расписания.</summary>
    public int DutiesChanged { get; private set; }

    /// <summary>Заменяет дежурных, которым расписание больше не подходит.</summary>
    public void RepairDuties()
    {
        if (Analysis is null) return;
        DutiesChanged = DutyPlanner.Repair(Project, Analysis, fillEmpty: true);
        Commit();
    }

    public void CancelPreview()
    {
        if (_beforePreview is null) return;
        Project.Placements = _beforePreview;
        _beforePreview = null;
        PreviewUnits.Clear();
        Refresh();
    }

    // ------------------------------------------------------------------ правки

    private Placement? Find(UnitInfo ui) => FindAll(ui).FirstOrDefault();

    /// <summary>Размещения урока: у общего — по одному на класс.</summary>
    private List<Placement> FindAll(UnitInfo ui) =>
        ui.Items.Select(it => Project.Placements.FirstOrDefault(p => p.ItemId == it.Id && p.Unit == ui.UnitNo)).OfType<Placement>().ToList();

    public bool IsLocked(int u)
    {
        if (Analysis is null || u < 0 || u >= Analysis.Model.Units.Length) return false;
        return Find(Analysis.Model.Units[u])?.Locked == true;
    }

    /// <summary>
    /// Переносит урок (или пару) в клетку; занятые уроки меняются местами, а если обмен невозможен — снимаются.
    /// Возвращает текст ошибки или null.
    /// </summary>
    public string? Move(IReadOnlyList<int> group, int day, int period)
    {
        if (Analysis is null) return L.T("Расписание не загружено");
        var m = Analysis.Model;
        if (group.Count == 0 || group.Any(u => u < 0 || u >= m.Units.Length) || day < 0 || day >= m.Days) return null;
        if (group.Any(IsLocked)) return L.T("Урок закреплён — сначала открепите его (правый клик)");
        var slot = day * m.Periods + period;
        if (Analysis.Pos[group[0]] == slot) return null;
        var (set, fit, reason) = MovePlanner.Build(Analysis, group, slot);
        if (set is null)
        {
            if (fit != SlotFit.Conflict) return reason;
            // обмен невозможен (мешает пара) — снимаем мешающие уроки
            var length = group.Sum(u => m.Units[u].Length);
            var blockers = Enumerable.Range(slot, length)
                .SelectMany(s => m.Units[group[0]].Classes.SelectMany(c => Analysis.State.ClassCell(c, s))).Distinct().Where(w => !group.Contains(w)).ToList();
            var units = group.Concat(blockers).ToArray();
            var targets = new int[units.Length];
            var offset = 0;
            for (var i = 0; i < units.Length; i++)
            {
                targets[i] = i < group.Count ? slot + offset : -1;
                if (i < group.Count) offset += m.Units[units[i]].Length;
            }
            set = new MoveSet(units, targets, false);
        }
        for (var i = 0; i < set.Units.Length; i++)
        {
            var ui = m.Units[set.Units[i]];
            foreach (var pl in FindAll(ui)) Project.Placements.Remove(pl);
            if (set.Targets[i] < 0) continue;
            foreach (var it in ui.Items) Project.Placements.Add(new Placement
            {
                ItemId = it.Id, Unit = ui.UnitNo, Length = ui.Length,
                Day = set.Targets[i] / m.Periods, Period = set.Targets[i] % m.Periods,
            });
        }
        Commit();
        return null;
    }

    /// <summary>Ставит неразмещённый урок на лучшее свободное место. false — подходящего места нет.</summary>
    public bool PlaceBest(int u)
    {
        if (Analysis is null) return false;
        var choices = MovePlanner.Evaluate(Analysis, [u]);
        var st = Analysis.State;
        var m = Analysis.Model;
        var best = Enumerable.Range(0, choices.Length)
            .Where(s => choices[s].Fit >= SlotFit.Warning && Enumerable.Range(s, m.Units[u].Length).All(x => m.Units[u].Classes.All(c => st.ClassCell(c, x).Count == 0)))
            .OrderByDescending(s => choices[s].Fit).ThenBy(s => choices[s].Delta).Select(s => (int?)s).FirstOrDefault();
        return best is { } slot && Move([u], slot / m.Periods, slot % m.Periods) is null;
    }

    public void ToggleLock(IEnumerable<int> units)
    {
        if (Analysis is null) return;
        var list = units.SelectMany(u => FindAll(Analysis.Model.Units[u])).ToList();
        if (list.Count == 0) return;
        var on = !list[0].Locked;
        foreach (var pl in list) pl.Locked = on;
        Commit();
    }

    /// <summary>Убирает уроки из сетки (остаются в «Не размещено»). Закреплённые не трогает.</summary>
    public int Unplace(IEnumerable<int> units)
    {
        if (Analysis is null) return 0;
        var n = 0;
        foreach (var u in units.ToList())
        {
            var list = FindAll(Analysis.Model.Units[u]);
            if (list.Count == 0 || list[0].Locked) continue;
            foreach (var pl in list) Project.Placements.Remove(pl);
            n++;
        }
        if (n > 0) Commit();
        return n;
    }

    /// <summary>Закрепить/открепить уроки (все или по условию: урок и его день).</summary>
    public void SetLocked(bool locked, Func<UnitInfo, int, bool>? filter = null)
    {
        if (Analysis is null) return;
        var m = Analysis.Model;
        foreach (var pl in Project.Placements)
        {
            if (!m.UnitByKey.TryGetValue((pl.ItemId, pl.Unit), out var u)) continue;
            if (filter == null || filter(m.Units[u], pl.Day)) pl.Locked = locked;
        }
        Commit();
    }

    /// <summary>Снять уроки по условию; закреплённые — только если keepLocked = false.</summary>
    public void Clear(bool keepLocked, Func<UnitInfo, int, bool>? filter = null)
    {
        if (Analysis is null) return;
        var m = Analysis.Model;
        Project.Placements.RemoveAll(p =>
            (!keepLocked || !p.Locked) &&
            (filter is null || m.UnitByKey.TryGetValue((p.ItemId, p.Unit), out var u) && filter(m.Units[u], p.Day)));
        Commit();
    }
}
