using System.Numerics;
using ScheduleCreator.Core.Models;

namespace ScheduleCreator.Core.Engine;

/// <summary>
/// Изменяемое состояние расписания с инкрементальным подсчётом штрафа.
/// Штраф раскладывается на независимые части: по классам, учителям и кабинетам —
/// при перемещении урока пересчитываются только затронутые части.
/// </summary>
public sealed class SolverState
{
    public readonly CompiledModel M;
    public readonly int[] Pos;
    private readonly List<int>[] _classCell;
    private readonly int[] _tCount;
    /// <summary>Уроки, которые учитель ведёт как ответственный дня: несколько классов сразу — не накладка.</summary>
    private readonly int[] _dCount;
    private readonly int[]? _base;
    private long _moved;
    private readonly int[] _rCount;
    private readonly long[] _classCost, _teacherCost, _roomCost;
    public long Total { get; private set; }

    // рабочие буферы
    private readonly int[] _subjDay, _subjMask, _subjSlots, _subjOdd, _ownDay, _kinSlots, _kinSlots2;
    private readonly List<int> _dayTouched = [], _weekTouched = [], _ownTouched = [];
    private readonly int[] _kinDays;
    private readonly long[] _dayLoad;
    private readonly int[] _dayCount;
    private const int AffMax = 96;
    private readonly int[] _affC = new int[AffMax], _affT = new int[AffMax], _affR = new int[AffMax];
    private int _nC, _nT, _nR;
    private readonly long[] _newC = new long[AffMax], _newT = new long[AffMax], _newR = new long[AffMax];
    private readonly int[] _mvU = new int[32], _mvOld = new int[32];
    private int _mvN;

    /// <param name="keepInitial">Штрафовать за сдвиг уроков с исходных мест (режим минимальных правок).</param>
    public SolverState(CompiledModel m, bool keepInitial = false)
    {
        M = m;
        if (keepInitial && m.W.Moved > 0) _base = m.Units.Select(u => u.InitialSlot).ToArray();
        Pos = Enumerable.Repeat(-1, m.Units.Length).ToArray();
        _classCell = new List<int>[m.Classes.Count * m.Slots];
        for (var i = 0; i < _classCell.Length; i++) _classCell[i] = new List<int>(2);
        _tCount = new int[m.Teachers.Count * m.Slots];
        _dCount = new int[m.Teachers.Count * m.Slots];
        _rCount = new int[m.Rooms.Count * m.Slots];
        _classCost = new long[m.Classes.Count];
        _teacherCost = new long[m.Teachers.Count];
        _roomCost = new long[m.Rooms.Count];
        _subjDay = new int[Math.Max(1, m.Subjects.Count)];
        _subjMask = new int[Math.Max(1, m.Subjects.Count)];
        _subjSlots = new int[Math.Max(1, m.Subjects.Count)];
        _subjOdd = new int[Math.Max(1, m.Subjects.Count)];
        _ownDay = new int[Math.Max(1, m.Subjects.Count)];
        _kinSlots = new int[m.Kins.Count];
        _kinSlots2 = new int[m.Kins.Count];
        _kinDays = new int[m.Kins.Count];
        _dayLoad = new long[m.Days];
        _dayCount = new int[m.Days];
    }

    public List<int> ClassCell(int c, int slot) => _classCell[c * M.Slots + slot];
    /// <summary>Сколько уроков у учителя в этот момент (дежурство дня считается одним занятием).</summary>
    public int TeacherCount(int t, int slot) => _tCount[t * M.Slots + slot] + (_dCount[t * M.Slots + slot] > 0 ? 1 : 0);
    /// <summary>Уроки группы предметов у класса за день — у той половины класса, где их больше.</summary>
    public List<int> KinUnits(int c, int d, int g)
    {
        List<int> Half(bool second) => Enumerable.Range(d * M.Periods, M.Periods)
            .SelectMany(s => ClassCell(c, s).Where(u => (second ? M.Units[u].For(c).Kin2 : M.Units[u].For(c).Kin) == g).Take(1)).ToList();
        var (a, b) = (Half(false), Half(true));
        return b.Count > a.Count ? b : a;
    }

    public int RoomCount(int r, int slot) => _rCount[r * M.Slots + slot];

    public void Place(int u, int slot)
    {
        var ui = M.Units[u];
        Pos[u] = slot;
        if (_base != null && _base[u] >= 0 && _base[u] != slot) _moved++;
        var S = M.Slots;
        var dt = ui.DayTeachers is null ? -1 : ui.DayTeachers[slot / M.Periods];
        for (var k = 0; k < ui.Length; k++)
        {
            var s = slot + k;
            foreach (var c in ui.Classes) _classCell[c * S + s].Add(u);
            foreach (var t in ui.Teachers) _tCount[t * S + s]++;
            if (dt >= 0) _dCount[dt * S + s]++;
            foreach (var r in ui.Rooms) _rCount[r * S + s]++;
        }
    }

    public void Remove(int u)
    {
        var slot = Pos[u];
        if (slot < 0) return;
        var ui = M.Units[u];
        var S = M.Slots;
        if (_base != null && _base[u] >= 0 && _base[u] != slot) _moved--;
        var dt = ui.DayTeachers is null ? -1 : ui.DayTeachers[slot / M.Periods];
        for (var k = 0; k < ui.Length; k++)
        {
            var s = slot + k;
            foreach (var c in ui.Classes) _classCell[c * S + s].Remove(u);
            foreach (var t in ui.Teachers) _tCount[t * S + s]--;
            if (dt >= 0) _dCount[dt * S + s]--;
            foreach (var r in ui.Rooms) _rCount[r * S + s]--;
        }
        Pos[u] = -1;
    }

    public void RecomputeAll()
    {
        Total = 0;
        for (var c = 0; c < _classCost.Length; c++) Total += _classCost[c] = ClassCost(c);
        for (var t = 0; t < _teacherCost.Length; t++) Total += _teacherCost[t] = TeacherCost(t);
        for (var r = 0; r < _roomCost.Length; r++) Total += _roomCost[r] = RoomCost(r);
        Total += _moved * M.W.Moved;
    }

    // ------------------------------------------------------------------ стоимость

    public long ClassCost(int c)
    {
        var W = M.W;
        long cost = 0;
        int P = M.Periods, D = M.Days, S = M.Slots;
        var start = M.ClassStart[c];
        var max = M.ClassMax[c];
        var full = M.ClassFull[c];
        var thr = M.HardThreshold;
        var rules = M.SamePairs[c];
        var hours = M.SameHours[c];
        var most = M.SameMax[c];
        var same = M.Same[c];
        var swaps = M.Swaps[c];
        int totalCount = 0;
        long totalLoad = 0;

        for (var d = 0; d < D; d++)
        {
            int n = 0, first = -1, last = -1, prevU = -1;
            long load = 0;
            for (var p = 0; p < P; p++)
            {
                var slot = d * P + p;
                var cell = _classCell[c * S + slot];
                var k = cell.Count;
                if (k == 0) { prevU = -1; continue; }
                n++;
                if (first < 0) first = p;
                last = p;
                if (k > 1) cost += W.Hard * (k - 1);
                var late = p - start - full + 1;
                if (late > 0) cost += W.LateEnd * late * late;
                for (var i = 0; i < k; i++)
                {
                    var u = cell[i];
                    var ui = M.Units[u].For(c);
                    if (p - start >= 6 && ui.Difficulty >= thr) cost += W.HardLast;
                    load += ui.Difficulty;
                    cost += W.Position * ui.Difficulty * p;
                    var s = same[ui.Subject];
                    _subjSlots[s] |= 1 << p;
                    if (ui.Kin >= 0) _kinSlots[ui.Kin] |= 1 << p;
                    if (ui.Kin2 >= 0) _kinSlots2[ui.Kin2] |= 1 << p;
                    if (Pos[u] == slot)
                    {
                        if (_subjDay[s] == 0 && _subjMask[s] == 0) _weekTouched.Add(s);
                        if (_subjDay[s] == 0) _dayTouched.Add(s);
                        _subjDay[s]++;
                        // предмет «не дважды в день» остаётся таким и внутри обмена групп
                        if (swaps[s] && M.Pairs[c][ui.Subject] == PairRule.Never && _ownDay[ui.Subject]++ == 0) _ownTouched.Add(ui.Subject);
                        _subjMask[s] |= 1 << d;
                    }
                }
                var u0 = cell[0];
                if (prevU >= 0 && prevU != u0 && M.Units[prevU].For(c).Subject != M.Units[u0].For(c).Subject && M.Units[prevU].For(c).Difficulty >= thr && M.Units[u0].For(c).Difficulty >= thr)
                    cost += W.HardInRow;
                prevU = u0;
            }
            foreach (var s in _dayTouched)
            {
                var slots = _subjSlots[s];
                var cnt = BitOperations.PopCount((uint)slots);
                if ((cnt & 1) == 1) _subjOdd[s]++;
                if (cnt > 1)
                {
                    if (rules[s] == PairRule.Never)
                    {
                        // часов больше, чем дней (укр. мова 7 ч на 5 дней) — второй урок в какие-то дни неизбежен: за него мягко
                        var free = (hours[s] + D - 1) / D - 1;
                        var extra = _subjDay[s] - 1;
                        cost += W.SameSubject * Math.Max(0, extra - free) + W.SwapSame * Math.Min(extra, free);
                    }
                    if (cnt > most[s]) cost += W.Triple * (cnt - most[s]);
                    var adjacent = slots & (slots >> 1);
                    if (cnt == 2 && adjacent == 0) cost += W.Apart;
                    else if (cnt == 2 && M.LongBreakAfter[BitOperations.TrailingZeroCount(adjacent)]) cost += W.PairBreak;
                }
                _subjDay[s] = 0;
                _subjSlots[s] = 0;
            }
            _dayTouched.Clear();
            foreach (var s in _ownTouched) { cost += W.SwapSame * (_ownDay[s] - 1); _ownDay[s] = 0; }
            _ownTouched.Clear();
            for (var g = 0; g < _kinSlots.Length; g++)
            {
                // половины класса считаем отдельно: пока одна на английском, другая может быть на информатике
                var over = Math.Max(BitOperations.PopCount((uint)_kinSlots[g]), BitOperations.PopCount((uint)_kinSlots2[g])) - M.KinMax[g];
                if (over > 0) cost += W.Kin * over;
                if ((_kinSlots[g] | _kinSlots2[g]) != 0) _kinDays[g]++;
                _kinSlots[g] = _kinSlots2[g] = 0;
            }

            if (n > 0)
            {
                // дыра посреди дня — окно; день со 2-го урока — дети просто приходят позже, это мягче
                var gaps = last - first + 1 - n;
                if (gaps > 0) cost += W.ClassGap * gaps;
                if (first > start) cost += W.LateStart * (first - start) * (first - start);
                if (last >= start + max) cost += W.PastMax * (last - start - max + 1);
                if (n > max) cost += W.Hard * (n - max);
            }
            _dayLoad[d] = load;
            _dayCount[d] = n;
            totalCount += n;
            totalLoad += load;
        }

        if (totalCount > 0)
        {
            if (W.Uneven > 0)
                for (var d = 0; d < D; d++)
                    if (full - _dayCount[d] is > 0 and var miss) cost += W.Uneven * miss * miss;
            if (W.Balance > 0)
            {
                var avg = totalCount / (double)D;
                for (var d = 0; d < D; d++)
                {
                    var ex = Math.Abs(_dayCount[d] - avg) - 1.0;
                    if (ex > 0) cost += (long)(W.Balance * ex * (1 + ex));
                }
            }
            // день ради одного-двух уроков: равномерность выше этого почти не штрафует (60 × …), а детям так неудобно
            if (W.ClassShortDay > 0 && totalCount >= 4 * D)
                for (var d = 0; d < D; d++)
                    if (_dayCount[d] is > 0 and < 3) cost += W.ClassShortDay * (3 - _dayCount[d]);
            if (W.Load > 0)
            {
                var avgL = totalLoad / (double)D;
                for (var d = 0; d < D; d++)
                    cost += (long)(W.Load * Math.Abs(_dayLoad[d] - avgL * M.DayProfile[d]));
            }
        }

        for (var g = 0; g < _kinDays.Length; g++)
        {
            var miss = M.KinDays[c][g] - _kinDays[g];
            if (miss > 0 && M.KinHours[c][g] > 0) cost += W.KinSpread * miss;
            _kinDays[g] = 0;
        }

        var spreadLimit = (D + 1) / 2;
        foreach (var s in _weekTouched)
        {
            var mask = _subjMask[s];
            if (W.Spread > 0 && BitOperations.PopCount((uint)mask) <= spreadLimit)
                cost += (swaps[s] ? W.SwapNextDay : W.Spread) * BitOperations.PopCount((uint)(mask & (mask >> 1)))
                    + (swaps[s] && (mask & (mask >> 1) & (mask >> 2)) != 0 ? W.SwapThreeDays : 0);
            // 2 часа — одна пара, 3 часа — пара и одиночный: лишние одиночные уроки нежелательны
            if (W.Single > 0 && rules[s] == PairRule.Wanted)
            {
                var extra = _subjOdd[s] - (hours[s] & 1);
                if (extra > 0) cost += W.Single * extra;
            }
            _subjOdd[s] = 0;
            _subjMask[s] = 0;
        }
        _weekTouched.Clear();
        return cost;
    }

    public long TeacherCost(int t)
    {
        var W = M.W;
        long cost = 0;
        int P = M.Periods, D = M.Days, S = M.Slots;
        var avail = M.TeacherAvail[t];
        var max = M.TeacherMax[t];
        for (var d = 0; d < D; d++)
        {
            int n = 0, first = -1, last = -1;
            for (var p = 0; p < P; p++)
            {
                var slot = d * P + p;
                var k = _tCount[t * S + slot] + (_dCount[t * S + slot] > 0 ? 1 : 0);
                if (k == 0) continue;
                n++;
                if (first < 0) first = p;
                last = p;
                if (k > 1) cost += W.Hard * (k - 1);
                var a = avail[slot];
                if (a == (int)SlotState.Unavailable) cost += W.Hard * k;
                else if (a == (int)SlotState.Undesired) cost += W.Undesired * k;
            }
            if (n > 0)
            {
                cost += W.TeacherGap * (last - first + 1 - n) + W.TeacherDay;
                if (n == 1) cost += W.ShortDay;
                if (n > max) cost += W.TeacherOverMax * (n - max);
            }
        }
        return cost;
    }

    public long RoomCost(int r)
    {
        long cost = 0;
        var cap = M.RoomCap[r];
        var S = M.Slots;
        for (var s = 0; s < S; s++)
        {
            var k = _rCount[r * S + s];
            if (k > cap) cost += M.W.Hard * (k - cap);
        }
        return cost;
    }

    // ------------------------------------------------------------------ ходы

    private void CollectAffected(int u, int v)
    {
        _nC = _nT = _nR = 0;
        AddAffected(M.Units[u]);
        if (v >= 0) AddAffected(M.Units[v]);
    }

    private void AddAffected(UnitInfo ui)
    {
        foreach (var c in ui.Classes) AddUnique(_affC, ref _nC, c);
        foreach (var t in ui.AffectedTeachers) AddUnique(_affT, ref _nT, t);
        foreach (var r in ui.Rooms) AddUnique(_affR, ref _nR, r);
    }

    private static void AddUnique(int[] arr, ref int n, int x)
    {
        for (var i = 0; i < n; i++) if (arr[i] == x) return;
        if (n < arr.Length) arr[n++] = x;
    }

    private long CachedAffected()
    {
        long s = 0;
        for (var i = 0; i < _nC; i++) s += _classCost[_affC[i]];
        for (var i = 0; i < _nT; i++) s += _teacherCost[_affT[i]];
        for (var i = 0; i < _nR; i++) s += _roomCost[_affR[i]];
        if (_base != null) s += _moved * M.W.Moved;
        return s;
    }

    private long ComputeAffected()
    {
        long s = 0;
        for (var i = 0; i < _nC; i++) s += _newC[i] = ClassCost(_affC[i]);
        for (var i = 0; i < _nT; i++) s += _newT[i] = TeacherCost(_affT[i]);
        for (var i = 0; i < _nR; i++) s += _newR[i] = RoomCost(_affR[i]);
        if (_base != null) s += _moved * M.W.Moved;
        return s;
    }

    private void CommitAffected(long delta)
    {
        for (var i = 0; i < _nC; i++) _classCost[_affC[i]] = _newC[i];
        for (var i = 0; i < _nT; i++) _teacherCost[_affT[i]] = _newT[i];
        for (var i = 0; i < _nR; i++) _roomCost[_affR[i]] = _newR[i];
        Total += delta;
    }

    /// <summary>Пробное перемещение u в target (и v на старое место u, если v ≥ 0). Возвращает изменение штрафа.</summary>
    public long TryMove(int u, int target, int v, out int oldU, out int oldV)
    {
        CollectAffected(u, v);
        var before = CachedAffected();
        oldU = Pos[u];
        oldV = v >= 0 ? Pos[v] : -1;
        Remove(u);
        if (v >= 0) Remove(v);
        if (target >= 0) Place(u, target);
        if (v >= 0 && oldU >= 0) Place(v, oldU);
        return ComputeAffected() - before;
    }

    public void Accept(long delta) => CommitAffected(delta);

    /// <summary>Пробное перемещение нескольких уроков сразу (сдвиги внутри дня и т.п.).</summary>
    public long TryMoveMany(int[] units, int[] targets, int n)
    {
        _nC = _nT = _nR = 0;
        _mvN = Math.Min(n, _mvU.Length);
        for (var i = 0; i < _mvN; i++) AddAffected(M.Units[units[i]]);
        var before = CachedAffected();
        for (var i = 0; i < _mvN; i++)
        {
            _mvU[i] = units[i];
            _mvOld[i] = Pos[units[i]];
            Remove(units[i]);
        }
        for (var i = 0; i < _mvN; i++)
            if (targets[i] >= 0) Place(units[i], targets[i]);
        return ComputeAffected() - before;
    }

    public void RejectMany()
    {
        for (var i = 0; i < _mvN; i++) Remove(_mvU[i]);
        for (var i = 0; i < _mvN; i++)
            if (_mvOld[i] >= 0) Place(_mvU[i], _mvOld[i]);
    }

    /// <summary>
    /// Уроки класса в день d по порядку (по стартовым слотам). Возвращает -1, если в дне есть накладки.
    /// </summary>
    public int DaySequence(int c, int d, int[] buf)
    {
        var n = 0;
        var P = M.Periods;
        for (var p = 0; p < P; p++)
        {
            var slot = d * P + p;
            var cell = _classCell[c * M.Slots + slot];
            if (cell.Count > 1) return -1;
            if (cell.Count == 1 && Pos[cell[0]] == slot)
            {
                if (n >= buf.Length) return -1;
                buf[n++] = cell[0];
            }
        }
        return n;
    }

    public void Reject(int u, int v, int oldU, int oldV)
    {
        Remove(u);
        if (v >= 0) Remove(v);
        if (oldU >= 0) Place(u, oldU);
        if (v >= 0 && oldV >= 0) Place(v, oldV);
    }

    /// <summary>Штраф от добавления неразмещённого урока u в слот (урок остаётся снятым).</summary>
    public long InsertionDelta(int u, int slot)
    {
        var d = TryMove(u, slot, -1, out var oldU, out var oldV);
        Reject(u, -1, oldU, oldV);
        return d;
    }

    public void PlaceCommitted(int u, int slot)
    {
        var d = TryMove(u, slot, -1, out _, out _);
        Accept(d);
    }
}
