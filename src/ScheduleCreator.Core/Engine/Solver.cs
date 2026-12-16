using System.Diagnostics;
using ScheduleCreator.Core.Models;

namespace ScheduleCreator.Core.Engine;

public enum SolveMode
{
    /// <summary>Построить расписание заново.</summary>
    Fresh,
    /// <summary>Искать лучше, начиная с текущего.</summary>
    Improve,
    /// <summary>Исправить, сдвинув как можно меньше уроков.</summary>
    Adjust,
}

public sealed class SolveOptions
{
    public SolveMode Mode { get; set; } = SolveMode.Fresh;
    public int Threads { get; set; } = Math.Clamp(Environment.ProcessorCount - 1, 1, 15);
    public int Seed { get; set; } = Environment.TickCount;
    /// <summary>Предохранитель: дольше не искать. Обычно поиск останавливается сам.</summary>
    public TimeSpan MaxTime { get; set; } = TimeSpan.FromSeconds(120);
}

/// <summary>Понятные показатели качества найденного варианта.</summary>
public readonly record struct SolveStats(int TeacherGaps, int HardLate, int ApartLessons, int ShortDays, int KinOver);

public sealed record SolveProgress(TimeSpan Elapsed, double Fraction, int HardViolations, int Unplaced, SolveStats Start, SolveStats Best);

public sealed class SolveResult
{
    public required List<Placement> Placements { get; init; }
    public long Score { get; init; }
    public int HardViolations { get; init; }
    public long Iterations { get; init; }
    public int Rounds { get; init; }
    public TimeSpan Elapsed { get; init; }
}

/// <summary>
/// Генератор расписания: жадное построение (самые «трудные» уроки первыми)
/// + имитация отжига в нескольких потоках, раундами. Поиск останавливается сам,
/// когда новые раунды перестают давать заметное улучшение.
/// </summary>
public static class Solver
{
    public static SolveResult Solve(CompiledModel m, SolveOptions opt, CancellationToken ct = default, IProgress<SolveProgress>? progress = null)
    {
        var sw = Stopwatch.StartNew();
        var threads = Math.Max(1, opt.Threads);
        var adjust = opt.Mode == SolveMode.Adjust;
        if (adjust) m.W.Moved = 4_000;

        var gate = new object();
        int[]? best = null;
        var bestScore = long.MaxValue;
        long totalIter = 0;
        var lastReport = TimeSpan.FromSeconds(-1);
        SolveStats? startStats = null;
        var fraction = 0.0;

        void Publish(bool force)
        {
            // вызывается под блокировкой
            if (progress is null || best is null || !force && sw.Elapsed - lastReport < TimeSpan.FromMilliseconds(300)) return;
            lastReport = sw.Elapsed;
            var hard = (int)(bestScore / m.W.Hard);
            var stats = Stats(m, best);
            if (hard == 0) startStats ??= stats;
            progress.Report(new SolveProgress(sw.Elapsed, fraction, hard, best.Count(x => x < 0), startStats ?? stats, stats));
        }

        void Offer(int[] pos, long score, long iters)
        {
            lock (gate)
            {
                totalIter += iters;
                if (score < bestScore)
                {
                    bestScore = score;
                    best = (int[])pos.Clone();
                }
                Publish(false);
            }
        }

        // точный поиск после первого раунда отжига; следующие раунды доводят мелочи
        var exact = false;
        void Exact()
        {
            var left = opt.MaxTime - sw.Elapsed;
            if (ct.IsCancellationRequested || left < TimeSpan.FromSeconds(2)) return;
            var from = sw.Elapsed;
            var was = fraction;
            using var done = new CancellationTokenSource();
            var tick = Task.Run(async () =>
            {
                while (!done.IsCancellationRequested)
                {
                    lock (gate) { fraction = was + (0.95 - was) * (1 - Math.Exp(-(sw.Elapsed - from).TotalSeconds / 20)); Publish(false); }
                    try { await Task.Delay(300, done.Token); } catch (OperationCanceledException) { }
                }
            }, CancellationToken.None);
            try
            {
                void Found(int[] pos) => Offer(pos, Score(m, pos), 0);
                int[]? hint;
                lock (gate) hint = (int[]?)best?.Clone();
                var limit = TimeSpan.FromSeconds(Math.Min(75, left.TotalSeconds * 0.8));
                var patience = TimeSpan.FromSeconds(Math.Clamp(m.Units.Length / 25.0, 8, 12));
                // сначала без уступок; не выходит — разрешаем прийти позже, и только потом остальное
                foreach (var rules in new[] { ExactSolver.Strict.All, ExactSolver.Strict.LateStart, ExactSolver.Strict.None })
                {
                    var rest = limit - (sw.Elapsed - from);
                    if (ct.IsCancellationRequested || rest < TimeSpan.FromSeconds(1)) break;
                    if (rules != ExactSolver.Strict.None) rest *= 0.6;
                    var res = ExactSolver.Solve(m, rules, rules == ExactSolver.Strict.None ? hint : null, opt.Seed, threads, rest, patience, ct, Found);
                    if (res is null) continue;
                    Found(res);
                    exact = true;
                    break;
                }
            }
            // не загрузилась библиотека или данные не складываются без накладок — остаётся отжиг
            catch (Exception ex) when (ex is DllNotFoundException or TypeInitializationException or BadImageFormatException or EntryPointNotFoundException) { Debug.WriteLine(ex); }
            finally { done.Cancel(); tick.Wait(); }
        }

        // длина раунда — по размеру школы
        var roundTime = TimeSpan.FromSeconds(Math.Clamp(m.Units.Length / 100.0, adjust ? 1.0 : 1.5, 8));
        var round = 0;
        var stagnant = 0;
        while (true)
        {
            var before = bestScore;
            var roundStart = sw.Elapsed;
            var endAt = roundStart + roundTime;
            if (endAt > opt.MaxTime) endAt = opt.MaxTime;
            var scores = new long[threads];
            var r = round;
            int[]? seed;
            lock (gate) seed = best is null ? null : (int[])best.Clone();

            var tasks = Enumerable.Range(0, threads).Select(i => Task.Run(() =>
            {
                var rng = new Random(unchecked(opt.Seed + i * 7919 + r * 104_729));
                var st = new SolverState(m, adjust);
                // часть потоков продолжает лучший вариант, часть ищет с нуля — независимая проверка результата
                var fresh = opt.Mode == SolveMode.Fresh && (r == 0 || !exact && r < 3 && i % 2 == 1);
                if (fresh) Initialize(st, rng, null, false);
                else Initialize(st, rng, seed, true);
                Offer(st.Pos, st.Total, 0);
                var t0 = adjust ? (i % 2 == 0 ? 900 : 250) : fresh ? (i % 2 == 0 ? 400 : 1_500) : i % 4 == 0 ? 900 : i % 4 == 2 ? 200 : 60;
                scores[i] = Anneal(st, rng, sw, t0, roundStart, endAt, ct, Offer);
            }, CancellationToken.None)).ToArray();

            while (!Task.WaitAll(tasks, 200))
            {
                lock (gate)
                {
                    // доля выполнения: раунды заранее не известны, поэтому приближаемся к 100 % плавно
                    var inRound = Math.Clamp((sw.Elapsed - roundStart) / roundTime, 0, 1);
                    fraction = 1 - 1 / (1 + (r + inRound) * 0.55);
                    Publish(false);
                }
            }
            round++;

            if (r == 0 && !adjust) Exact();

            var hardLeft = bestScore >= m.W.Hard;
            if (ct.IsCancellationRequested || sw.Elapsed >= opt.MaxTime) break;
            if (adjust && bestScore == 0) break;
            var gain = before == long.MaxValue ? 1.0 : (before - bestScore) / (double)Math.Max(1, before);
            // без накладок: хватит двух раундов почти без улучшений; с накладками ищем дольше
            stagnant = gain < (hardLeft ? 0.001 : 0.004) ? stagnant + 1 : 0;
            // раунды короткие (2–3 с): после двух пустых поиск бросал, хотя окно или запрет ещё можно было убрать
            if (stagnant >= (hardLeft ? 5 : adjust || exact ? 2 : 4)) break;
            // независимые поиски сошлись к одной оценке — лучше вряд ли найдётся
            if (!hardLeft && round >= 6 && opt.Mode == SolveMode.Fresh && stagnant >= 2 &&
                scores.Max() - scores.Min() < bestScore * 0.01) break;
        }

        lock (gate) { fraction = 1; Publish(true); }
        var final = best ?? Enumerable.Repeat(-1, m.Units.Length).ToArray();
        return new SolveResult
        {
            Placements = ToPlacements(m, final),
            Score = bestScore,
            HardViolations = (int)(bestScore / m.W.Hard),
            Iterations = totalIter,
            Rounds = round,
            Elapsed = sw.Elapsed,
        };
    }

    /// <summary>Полная оценка готовой расстановки.</summary>
    private static long Score(CompiledModel m, int[] pos)
    {
        var st = new SolverState(m, false);
        for (var u = 0; u < pos.Length; u++) if (pos[u] >= 0) st.Place(u, pos[u]);
        st.RecomputeAll();
        return st.Total;
    }

    /// <summary>Показатели, понятные человеку: окна, сложные предметы в конце дня, повторы вразброс.</summary>
    public static SolveStats Stats(CompiledModel m, int[] pos)
    {
        int P = m.Periods, D = m.Days;
        var teach = new int[m.Teachers.Count * D];
        var subj = new Dictionary<(int c, int d, int s), int>();
        var kin = new Dictionary<(int c, int d, int g, int half), int>();
        var late = 0;
        for (var u = 0; u < pos.Length; u++)
        {
            if (pos[u] < 0) continue;
            var ui = m.Units[u];
            int d = pos[u] / P, per = pos[u] % P;
            for (var k = 0; k < ui.Length; k++)
            {
                foreach (var t in ui.Teachers) teach[t * D + d] |= 1 << (per + k);
                if (ui.DayTeachers is { } dt && dt[d] >= 0) teach[dt[d] * D + d] |= 1 << (per + k);
                foreach (var c in ui.Classes)
                {
                    var uc = ui.For(c);
                    var key = (c, d, m.Same[c][uc.Subject]);
                    subj[key] = subj.GetValueOrDefault(key) | 1 << (per + k);
                    if (uc.Kin >= 0) kin[(c, d, uc.Kin, 0)] = kin.GetValueOrDefault((c, d, uc.Kin, 0)) | 1 << (per + k);
                    if (uc.Kin2 >= 0) kin[(c, d, uc.Kin2, 1)] = kin.GetValueOrDefault((c, d, uc.Kin2, 1)) | 1 << (per + k);
                }
                if (ui.Difficulty >= m.HardThreshold && per + k >= 5) late++;
            }
        }
        var gaps = teach.Where(x => x != 0).Sum(x =>
            32 - System.Numerics.BitOperations.LeadingZeroCount((uint)x) - System.Numerics.BitOperations.TrailingZeroCount(x) - System.Numerics.BitOperations.PopCount((uint)x));
        var apart = subj.Values.Count(x => IsApart(x));
        // учитель с одним уроком в неделю всё равно приезжает ради него
        var lone = Enumerable.Range(0, m.Teachers.Count).Sum(t =>
        {
            var days = teach.AsSpan(t * D, D).ToArray().Where(x => x != 0).ToArray();
            return days.Length > 1 ? days.Count(x => System.Numerics.BitOperations.PopCount((uint)x) == 1) : 0;
        });
        var over = kin.GroupBy(x => (x.Key.c, x.Key.d, x.Key.g)).Sum(x => Math.Max(0, x.Max(y => System.Numerics.BitOperations.PopCount((uint)y.Value)) - m.KinMax[x.Key.g]));
        return new SolveStats(gaps, late, apart, lone, over);
    }

    /// <summary>Уроки предмета в дне стоят не подряд или их больше двух.</summary>
    internal static bool IsApart(int slots)
    {
        var n = System.Numerics.BitOperations.PopCount((uint)slots);
        return n > 2 || n == 2 && (slots & (slots >> 1)) == 0;
    }

    public static List<Placement> ToPlacements(CompiledModel m, int[] pos)
    {
        var list = new List<Placement>();
        for (var u = 0; u < m.Units.Length; u++)
        {
            if (pos[u] < 0) continue;
            var ui = m.Units[u];
            foreach (var it in ui.Items) list.Add(new Placement
            {
                ItemId = it.Id,
                Unit = ui.UnitNo,
                Day = pos[u] / m.Periods,
                Period = pos[u] % m.Periods,
                Length = ui.Length,
                Locked = ui.Locked,
            });
        }
        return list;
    }

    private static void Initialize(SolverState st, Random rng, int[]? seed, bool fromCurrent)
    {
        var m = st.M;
        foreach (var ui in m.Units)
            if (ui.Locked && ui.InitialSlot >= 0) st.Place(ui.Index, ui.InitialSlot);
        if (fromCurrent)
            foreach (var ui in m.Units)
            {
                if (ui.Locked && ui.InitialSlot >= 0) continue;
                var slot = seed is null ? ui.InitialSlot : seed[ui.Index];
                if (slot >= 0 && ui.DomainMask[slot]) st.Place(ui.Index, slot);
            }
        st.RecomputeAll();

        // Жадно: сначала уроки с наименьшей свободой выбора
        var order = m.Units.Where(u => st.Pos[u.Index] < 0 && u.Domain.Length > 0)
            .OrderBy(u => u.Domain.Length / (double)(u.Teachers.Length + 1) / u.Classes.Length)
            .ThenByDescending(u => u.Length)
            .ThenBy(_ => rng.Next())
            .ToList();
        foreach (var ui in order)
        {
            long best = long.MaxValue;
            var bestSlot = -1;
            var ties = 0;
            foreach (var slot in ui.Domain)
            {
                var d = st.InsertionDelta(ui.Index, slot);
                if (d < best) { best = d; bestSlot = slot; ties = 1; }
                else if (d == best && rng.Next(++ties) == 0) bestSlot = slot;
            }
            if (bestSlot >= 0) st.PlaceCommitted(ui.Index, bestSlot);
        }
        st.RecomputeAll();
    }

    private static long Anneal(SolverState st, Random rng, Stopwatch sw, double t0, TimeSpan startTime, TimeSpan limit, CancellationToken ct,
        Action<int[], long, long> report)
    {
        var m = st.M;
        var movable = m.Units.Where(u => !u.Locked && u.Domain.Length > 0 && st.Pos[u.Index] >= 0).Select(u => u.Index).ToArray();
        if (movable.Length == 0) { report(st.Pos, st.Total, 0); return st.Total; }
        var classMovable = m.ClassUnits.Select(list => list.Where(u => !m.Units[u].Locked).ToArray()).ToArray();
        // одиночные уроки каждого учителя: для обмена «два класса меняются временем его уроков»
        var byTeacher = Enumerable.Range(0, m.Teachers.Count)
            .Select(t => m.Units.Where(u => !u.Locked && !u.IsJoint && u.Length == 1 && u.Teachers.Contains(t)).Select(u => u.Index).ToArray()).ToArray();

        const double tEnd = 0.5;
        var temp = t0;
        var best = st.Total;
        var bestPos = (int[])st.Pos.Clone();
        long iter = 0, sinceReport = 0, sinceImprove = 0;
        var seqA = new int[m.Periods + 1];
        var seqB = new int[m.Periods + 2];
        var mvU = new int[2 * m.Periods + 2];
        var mvT = new int[2 * m.Periods + 2];
        var span = limit - startTime;
        if (span <= TimeSpan.Zero) span = TimeSpan.FromSeconds(1);

        while (true)
        {
            if ((iter & 511) == 0)
            {
                if (ct.IsCancellationRequested) break;
                var frac = (sw.Elapsed - startTime) / span;
                if (frac >= 1) break;
                temp = t0 * Math.Pow(tEnd / t0, frac);
                // Перезапуск из лучшего при долгом застое
                if (sinceImprove > 400_000)
                {
                    for (var u = 0; u < bestPos.Length; u++) st.Remove(u);
                    for (var u = 0; u < bestPos.Length; u++) if (bestPos[u] >= 0) st.Place(u, bestPos[u]);
                    st.RecomputeAll();
                    sinceImprove = 0;
                }
                if (sinceReport > 20_000)
                {
                    report(bestPos, best, sinceReport);
                    sinceReport = 0;
                }
            }
            iter++;
            sinceReport++;
            sinceImprove++;

            var u0 = movable[rng.Next(movable.Length)];
            var ui = m.Units[u0];
            var cur = st.Pos[u0];
            int target, v = -1;
            var kind = rng.Next(100);

            if (kind >= 70 || ui.IsJoint)
            {
                // Составные ходы: перестановка внутри дня или перенос в другой день со сдвигом остальных уроков
                var n = ui.IsJoint ? BuildJoint(st, rng, u0, mvU, mvT) : kind >= 94 ? BuildTeacherSwap(st, rng, u0, byTeacher, mvU, mvT) : kind >= 85 ? BuildRotate(st, rng, u0, seqA, seqB, mvU, mvT) : BuildTransfer(st, rng, u0, seqA, seqB, mvU, mvT);
                if (n <= 0) continue;
                var dm = st.TryMoveMany(mvU, mvT, n);
                if (dm <= 0 || rng.NextDouble() < Math.Exp(-dm / temp))
                {
                    st.Accept(dm);
                    if (st.Total < best)
                    {
                        best = st.Total;
                        Array.Copy(st.Pos, bestPos, bestPos.Length);
                        sinceImprove = 0;
                    }
                }
                else st.RejectMany();
                continue;
            }

            if (kind < 35)
            {
                var cand = classMovable[ui.Class];
                if (cand.Length < 2) continue;
                v = cand[rng.Next(cand.Length)];
                if (v == u0 || m.Units[v].Length != ui.Length || m.Units[v].IsJoint) continue;
                var pv = st.Pos[v];
                if (pv < 0 || !ui.DomainMask[pv] || !m.Units[v].DomainMask[cur]) continue;
                target = pv;
            }
            else
            {
                target = ui.Domain[rng.Next(ui.Domain.Length)];
                if (target == cur) continue;
                var cell = st.ClassCell(ui.Class, target);
                if (cell.Count == 1)
                {
                    var w = cell[0];
                    var uw = m.Units[w];
                    if (uw.IsJoint && w != u0) continue;
                    if (w != u0 && st.Pos[w] == target && uw.Length == ui.Length && !uw.Locked && uw.DomainMask[cur])
                        v = w;
                }
            }

            var delta = st.TryMove(u0, target, v, out var oldU, out var oldV);
            if (delta <= 0 || rng.NextDouble() < Math.Exp(-delta / temp))
            {
                st.Accept(delta);
                if (st.Total < best)
                {
                    best = st.Total;
                    Array.Copy(st.Pos, bestPos, bestPos.Length);
                    sinceImprove = 0;
                }
            }
            else st.Reject(u0, v, oldU, oldV);
        }
        report(bestPos, best, sinceReport);
        return best;
    }

    /// <summary>Перенести общий урок сразу у всех его классов; мешающие уроки каждого класса уезжают на прежнее место.</summary>
    private static int BuildJoint(SolverState st, Random rng, int u, int[] mvU, int[] mvT)
    {
        var m = st.M;
        var ui = m.Units[u];
        var cur = st.Pos[u];
        var target = ui.Domain[rng.Next(ui.Domain.Length)];
        if (target == cur) return 0;
        mvU[0] = u;
        mvT[0] = target;
        var cnt = 1;
        foreach (var c in ui.Classes)
            for (var k = 0; k < ui.Length; k++)
                foreach (var w in st.ClassCell(c, target + k))
                {
                    if (w == u || Array.IndexOf(mvU, w, 0, cnt) >= 0) continue;
                    var uw = m.Units[w];
                    var to = cur + st.Pos[w] - target;
                    if (uw.Locked || uw.IsJoint || cnt >= mvU.Length || st.Pos[w] < target || st.Pos[w] + uw.Length > target + ui.Length || !uw.DomainMask[to]) return 0;
                    mvU[cnt] = w;
                    mvT[cnt] = to;
                    cnt++;
                }
        return cnt;
    }

    /// <summary>
    /// Урок u и другой урок того же учителя меняются временем, а в обоих классах на освободившиеся места
    /// встают уроки, которые там стояли. Помогает, когда учитель занят почти весь день (информатика через урок).
    /// </summary>
    private static int BuildTeacherSwap(SolverState st, Random rng, int u, int[][] byTeacher, int[] mvU, int[] mvT)
    {
        var m = st.M;
        var ui = m.Units[u];
        if (ui.Length != 1 || ui.Teachers.Length == 0) return 0;
        var list = byTeacher[ui.Teachers[rng.Next(ui.Teachers.Length)]];
        if (list.Length < 2) return 0;
        var w = list[rng.Next(list.Length)];
        var uw = m.Units[w];
        int s1 = st.Pos[u], s2 = st.Pos[w];
        if (w == u || s1 < 0 || s2 < 0 || s1 == s2 || uw.Class == ui.Class || !ui.DomainMask[s2] || !uw.DomainMask[s1]) return 0;
        var cnt = 0;
        mvU[cnt] = u; mvT[cnt++] = s2;
        mvU[cnt] = w; mvT[cnt++] = s1;
        foreach (var (c, from, to) in new[] { (ui.Class, s2, s1), (uw.Class, s1, s2) })
            foreach (var x in st.ClassCell(c, from))
            {
                if (x == u || x == w) continue;
                var ux = m.Units[x];
                if (ux.Locked || ux.IsJoint || ux.Length != 1 || !ux.DomainMask[to] || cnt >= mvU.Length || Array.IndexOf(mvU, x, 0, cnt) >= 0) return 0;
                mvU[cnt] = x; mvT[cnt++] = to;
            }
        return cnt;
    }

    /// <summary>Переставить урок u на другое место в том же дне, остальные сдвигаются (без окон).</summary>
    private static int BuildRotate(SolverState st, Random rng, int u, int[] seq, int[] tmp, int[] mvU, int[] mvT)
    {
        var m = st.M;
        var ui = m.Units[u];
        var P = m.Periods;
        var d = st.Pos[u] / P;
        var n = st.DaySequence(ui.Class, d, seq);
        if (n < 2) return 0;
        var i = Array.IndexOf(seq, u, 0, n);
        if (i < 0) return 0;
        var j = rng.Next(n - 1);
        if (j >= i) j++;
        // новый порядок
        var k = 0;
        for (var x = 0; x < n; x++) if (x != i) tmp[k++] = seq[x];
        for (var x = n - 1; x > j; x--) tmp[x] = tmp[x - 1];
        tmp[j] = u;

        var p = st.Pos[seq[0]] % P;
        var cnt = 0;
        for (var x = 0; x < n; x++)
        {
            var w = tmp[x];
            var uw = m.Units[w];
            var target = d * P + p;
            if (p + uw.Length > P) return 0;
            if (st.Pos[w] != target)
            {
                if (uw.Locked || uw.IsJoint || !uw.DomainMask[target]) return 0;
                mvU[cnt] = w;
                mvT[cnt] = target;
                cnt++;
            }
            p += uw.Length;
        }
        return cnt;
    }

    /// <summary>Перенести урок u в другой день на случайную позицию; в старом дне уроки подтягиваются, в новом — раздвигаются.</summary>
    private static int BuildTransfer(SolverState st, Random rng, int u, int[] seqA, int[] seqB, int[] mvU, int[] mvT)
    {
        var m = st.M;
        if (m.Days < 2) return 0;
        var ui = m.Units[u];
        var P = m.Periods;
        var c = ui.Class;
        var d1 = st.Pos[u] / P;
        var d2 = rng.Next(m.Days - 1);
        if (d2 >= d1) d2++;
        var n1 = st.DaySequence(c, d1, seqA);
        var n2 = st.DaySequence(c, d2, seqB);
        if (n1 <= 0 || n2 < 0) return 0;
        var i = Array.IndexOf(seqA, u, 0, n1);
        if (i < 0) return 0;
        var cnt = 0;

        // старый день: всё после u сдвигается вверх
        for (var x = i + 1; x < n1; x++)
        {
            var w = seqA[x];
            var uw = m.Units[w];
            var target = st.Pos[w] - ui.Length;
            if (uw.Locked || uw.IsJoint || !uw.DomainMask[target]) return 0;
            mvU[cnt] = w;
            mvT[cnt] = target;
            cnt++;
        }

        // новый день: вставляем на позицию j, последующие сдвигаются вниз
        var j = rng.Next(n2 + 1);
        int pIns;
        if (n2 == 0) pIns = m.ClassStart[c];
        else if (j < n2) pIns = st.Pos[seqB[j]] % P;
        else
        {
            var last = seqB[n2 - 1];
            pIns = st.Pos[last] % P + m.Units[last].Length;
        }
        var tIns = d2 * P + pIns;
        if (pIns + ui.Length > P || !ui.DomainMask[tIns]) return 0;
        mvU[cnt] = u;
        mvT[cnt] = tIns;
        cnt++;
        for (var x = j; x < n2; x++)
        {
            var w = seqB[x];
            var uw = m.Units[w];
            var target = st.Pos[w] + ui.Length;
            if ((target % P) + uw.Length > P || target / P != d2) return 0;
            if (uw.Locked || uw.IsJoint || !uw.DomainMask[target]) return 0;
            mvU[cnt] = w;
            mvT[cnt] = target;
            cnt++;
        }
        return cnt;
    }
}
