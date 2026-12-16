using System.Diagnostics;
using Google.OrTools.Sat;
using ScheduleCreator.Core.Models;

namespace ScheduleCreator.Core.Engine;

/// <summary>
/// Точный поиск (CP-SAT): правила записаны уравнениями, а не проверяются случайными перестановками.
/// Отжиг застревал там, где нужно сдвинуть сразу десяток уроков; здесь плотное расписание находится за секунды.
/// Накладки запрещены, остальное — со штрафами из <see cref="Weights"/>. Мелкие пожелания (сложность по дням,
/// ритм недели) не учтены: их потом доводит отжиг.
/// </summary>
internal static class ExactSolver
{
    /// <summary>Насколько строго: всё обязательно; обязательно всё, кроме прихода к первому уроку; только накладки.</summary>
    internal enum Strict { All, LateStart, None }

    /// <summary>Лучшая расстановка (слот на каждую единицу) или null, если найти не удалось.</summary>
    /// <param name="found">Каждый найденный по пути вариант.</param>
    /// <param name="rules">Что требовать безусловно: без штрафа такие правила решаются гораздо быстрее.</param>
    public static int[]? Solve(CompiledModel m, Strict rules, int[]? hint, int seed, int threads, TimeSpan limit, TimeSpan patience, CancellationToken ct, Action<int[]>? found = null)
    {
        int P = m.Periods, D = m.Days, S = m.Slots;
        var W = m.W;
        var g = new CpModel();
        var goal = new List<LinearExpr>();
        void Cost(LinearExpr e, long w) { if (w != 0) goal.Add(e * w); }
        // мелочи мешают найти первое плотное расписание: в строгом режиме их оставляем отжигу
        var light = rules != Strict.None;
        // крупное нарушение: запрещено или, если строго не вышло, дорого
        void Never(LinearExpr e, long w, bool strict = true) { if (w == 0) return; if (strict && rules != Strict.None) g.Add(e <= 0); else goal.Add(e * w); }

        // одинаковые уроки одной строки плана взаимозаменяемы: переменная — «строка стоит в слоте», а не «урок № 3»
        var rows = m.Units.Where(u => u.Domain.Length > 0 || u.Locked).GroupBy(u => (u.Item.Id, u.Length, Own: u.Locked ? u.Index : -1)).Select(x => x.ToArray()).ToArray();
        var x = new BoolVar?[rows.Length][];
        // кто занимает слот: cover[строка][слот] — старты, при которых урок идёт в этот слот
        IEnumerable<BoolVar> Cover(int i, int slot)
        {
            for (var k = 0; k < rows[i][0].Length; k++)
                if (slot % P - k >= 0 && x[i][slot - k] is { } v) yield return v;
        }
        for (var i = 0; i < rows.Length; i++)
        {
            var u = rows[i][0];
            x[i] = new BoolVar?[S];
            if (u.Locked && u.InitialSlot >= 0) { x[i][u.InitialSlot] = g.NewBoolVar(""); g.Add(x[i][u.InitialSlot]! == 1); continue; }
            foreach (var s in u.Domain) x[i][s] = g.NewBoolVar("");
            g.Add(LinearExpr.Sum(x[i].OfType<BoolVar>()) == rows[i].Length);
            if (hint is null) continue;
            var at = rows[i].Select(r => hint[r.Index]).ToHashSet();
            foreach (var s in u.Domain) g.AddHint(x[i][s]!, at.Contains(s) ? 1 : 0);
        }

        for (var r = 0; r < m.Rooms.Count; r++)
        {
            var mine = Enumerable.Range(0, rows.Length).Where(i => rows[i][0].Rooms.Contains(r)).ToArray();
            if (mine.Sum(i => rows[i].Length) <= m.RoomCap[r]) continue;
            for (var s = 0; s < S; s++) g.Add(LinearExpr.Sum(mine.SelectMany(i => Cover(i, s))) <= m.RoomCap[r]);
        }

        for (var t = 0; t < m.Teachers.Count; t++)
        {
            var mine = Enumerable.Range(0, rows.Length).Where(i => rows[i][0].AffectedTeachers.Contains(t)).ToArray();
            if (mine.Length == 0) continue;
            for (var d = 0; d < D; d++)
            {
                var b = new LinearExpr[P];
                for (var q = 0; q < P; q++)
                {
                    var here = mine.Where(i => m.Teaches(rows[i][0], t, d) || rows[i][0].IsSync).SelectMany(i => Cover(i, d * P + q)).ToArray();
                    b[q] = LinearExpr.Sum(here);
                    if (here.Length > 1) g.AddAtMostOne(here);
                    if (m.TeacherAvail[t][d * P + q] == (int)SlotState.Undesired) Cost(b[q], W.Undesired);
                }
                var n = LinearExpr.Sum(b);
                var on = g.NewBoolVar("");
                foreach (var e in b) g.Add(on >= e);
                if (!light) Cost(on, W.TeacherDay);
                if (m.TeacherMax[t] < P) Cost(Slack(n - m.TeacherMax[t], P), W.TeacherOverMax);
                if (W.ShortDay > 0 && !light) Cost(Slack(2 * on - n, 1), W.ShortDay);
                // окно: до и после урок есть, а сейчас нет
                var (before, after) = (Run(b, 1), Run(b, -1));
                for (var q = 1; q < P - 1; q++) Cost(Slack(before[q] + after[q] - 1 - b[q], 1), W.TeacherGap);
            }
        }

        for (var c = 0; c < m.Classes.Count; c++)
        {
            var mine = Enumerable.Range(0, rows.Length).Where(i => rows[i][0].Classes.Contains(c)).ToArray();
            if (mine.Length == 0) continue;
            var (start, max, full) = (m.ClassStart[c], m.ClassMax[c], m.ClassFull[c]);
            var hours = mine.Sum(i => rows[i].Length * rows[i][0].Length);
            var same = mine.GroupBy(i => m.Same[c][rows[i][0].For(c).Subject]).ToArray();
            var odd = same.ToDictionary(k => k.Key, _ => new List<LinearExpr>());
            var kinOn = m.Kins.Select(_ => new List<LinearExpr>()).ToArray();
            for (var d = 0; d < D; d++)
            {
                var occ = new LinearExpr[P];
                for (var q = 0; q < P; q++)
                {
                    var here = mine.SelectMany(i => Cover(i, d * P + q)).ToArray();
                    occ[q] = LinearExpr.Sum(here);
                    if (here.Length > 1) g.AddAtMostOne(here);
                    long late = Math.Max(0, q - start - full + 1);
                    var sum = occ[q];
                    if (here.Length > 1) { var o = g.NewBoolVar(""); g.Add(sum == o); occ[q] = o; }
                    Cost(occ[q], W.LateEnd * late * late);
                    // недостающий урок: 1-й с конца ровного дня стоит 1, следующий 3, 5… — вместе квадрат
                    if (q >= start && q < start + full) Cost(1 - occ[q], W.Uneven * (2 * (start + full - q) - 1));
                    if (q >= start + max) Never(occ[q], W.PastMax);
                    foreach (var i in mine)
                    {
                        var diff = rows[i][0].For(c).Difficulty;
                        var w = (light ? 0 : W.Position * diff * q) + (q - start >= 6 && diff >= m.HardThreshold ? W.HardLast : 0);
                        if (w > 0) foreach (var v in Cover(i, d * P + q)) Cost(v, w);
                    }
                }
                var n = LinearExpr.Sum(occ);
                if (max < P) g.Add(n <= max);
                // пусто, хотя дальше урок есть: в начале дня — поздний приход, иначе окно
                var after = Run(occ, -1);
                for (var q = start; q < P - 1; q++) Never(after[q] - occ[q], q == start ? W.LateStart : W.ClassGap, q > start || rules == Strict.All);
                if (W.ClassShortDay > 0 && hours >= 4 * D) Never(Slack(3 * after[0] - n, 3), W.ClassShortDay);

                foreach (var grp in same)
                {
                    var s = grp.Key;
                    var h = m.SameHours[c][s];
                    if (h < 2) continue;
                    var y = Enumerable.Range(0, P).Select(q => (LinearExpr)LinearExpr.Sum(grp.SelectMany(i => Cover(i, d * P + q)))).ToArray();
                    var cnt = LinearExpr.Sum(y);
                    if (m.SamePairs[c][s] == PairRule.Never)
                    {
                        var free = (h + D - 1) / D - 1;
                        Never(Slack(cnt - 1 - free, P), W.SameSubject);
                        if (free > 0) Cost(Slack(cnt - 1, P), W.SwapSame);
                    }
                    if (h > m.SameMax[c][s]) Never(Slack(cnt - m.SameMax[c][s], P), W.Triple);
                    if (W.Apart > 0)
                    {
                        var apart = g.NewBoolVar("");
                        for (var a = 0; a < P; a++) for (var b = a + 2; b < P; b++)
                            if (m.SameMax[c][s] == 2) g.Add(y[a] + y[b] <= 1 + apart);
                        Never(apart, W.Apart);
                    }
                    if (W.Single > 0 && !light && m.SamePairs[c][s] == PairRule.Wanted)
                    {
                        var one = g.NewBoolVar("");
                        g.Add(cnt == 2 * g.NewIntVar(0, P / 2, "") + one);
                        odd[s].Add(one);
                    }
                }
                for (var k = 0; k < m.Kins.Count; k++)
                {
                    if (m.KinHours[c][k] < 2) continue;
                    LinearExpr Half(bool second) => LinearExpr.Sum(mine.Where(i => (second ? rows[i][0].For(c).Kin2 : rows[i][0].For(c).Kin) == k)
                        .SelectMany(i => Enumerable.Range(0, P).SelectMany(q => Cover(i, d * P + q))));
                    var (h1, h2) = (Half(false), Half(true));
                    var over = g.NewIntVar(0, P, "");
                    g.Add(over >= h1 - m.KinMax[k]);
                    g.Add(over >= h2 - m.KinMax[k]);
                    Never(over, W.Kin);
                    if (light) continue;
                    var on = g.NewBoolVar("");
                    g.Add(on <= h1 + h2);
                    kinOn[k].Add(on);
                }
            }
            foreach (var (s, list) in odd) if (list.Count > 0) Cost(Slack(LinearExpr.Sum(list) - (m.SameHours[c][s] & 1), D), W.Single);
            for (var k = 0; k < m.Kins.Count; k++) if (kinOn[k].Count > 0) Cost(Slack(m.KinDays[c][k] - LinearExpr.Sum(kinOn[k]), D), W.KinSpread);
        }
        g.Minimize(LinearExpr.Sum(goal));

        int[] Read(Func<BoolVar, bool> on)
        {
            var pos = Enumerable.Repeat(-1, m.Units.Length).ToArray();
            for (var i = 0; i < rows.Length; i++)
            {
                var k = 0;
                for (var s = 0; s < S && k < rows[i].Length; s++)
                    if (x[i][s] is { } v && on(v)) pos[rows[i][k++].Index] = s;
            }
            return pos;
        }

        var solver = new CpSolver { StringParameters = $"max_time_in_seconds:{limit.TotalSeconds.ToString(System.Globalization.CultureInfo.InvariantCulture)},num_search_workers:{threads},random_seed:{seed & 0x3fffffff},relative_gap_limit:0.005" };
        var watch = new Watch(cb => found?.Invoke(Read(v => cb(v))));
        using var stop = new CancellationTokenSource();
        var status = CpSolverStatus.Unknown;
        // решатель сам не знает, что улучшения кончились: следим со стороны
        var guard = Task.Run(async () =>
        {
            while (!stop.IsCancellationRequested)
            {
                if (ct.IsCancellationRequested || watch.Idle > patience) solver.StopSearch();
                try { await Task.Delay(200, stop.Token); } catch (OperationCanceledException) { }
            }
        }, CancellationToken.None);
        try { status = solver.Solve(g, watch); }
        finally { stop.Cancel(); guard.Wait(); }
        return status is CpSolverStatus.Optimal or CpSolverStatus.Feasible ? Read(solver.BooleanValue) : null;

        // неотрицательная переменная не меньше выражения: цена превышения
        IntVar Slack(LinearExpr e, int most)
        {
            var v = g.NewIntVar(0, most, "");
            g.Add(v >= e);
            return v;
        }
        // 1 во всех клетках от первого урока вперёд (dir 1) или от последнего назад (dir -1)
        BoolVar[] Run(LinearExpr[] b, int dir)
        {
            var r = b.Select(_ => g.NewBoolVar("")).ToArray();
            for (var q = 0; q < b.Length; q++)
            {
                g.Add(r[q] >= b[q]);
                var prev = q - dir;
                if (prev >= 0 && prev < b.Length) g.Add(r[q] >= r[prev]);
            }
            return r;
        }
    }

    /// <summary>Следит, когда вариант последний раз заметно улучшился.</summary>
    private sealed class Watch(Action<Func<BoolVar, bool>> found) : CpSolverSolutionCallback
    {
        private readonly Stopwatch _sw = Stopwatch.StartNew();
        private double _mark = double.MaxValue;
        private long _last = -1;

        /// <summary>Сколько времени нет улучшений; до первого решения — ноль.</summary>
        public TimeSpan Idle => Interlocked.Read(ref _last) is var t && t < 0 ? TimeSpan.Zero : _sw.Elapsed - TimeSpan.FromMilliseconds(t);

        public override void OnSolutionCallback()
        {
            var value = ObjectiveValue();
            if (value < _mark * 0.99 || _mark == double.MaxValue)
            {
                _mark = value;
                Interlocked.Exchange(ref _last, _sw.ElapsedMilliseconds);
            }
            found(BooleanValue);
        }
    }
}
