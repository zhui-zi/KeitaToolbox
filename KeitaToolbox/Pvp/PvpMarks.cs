using System;
using System.Collections.Generic;
using System.Globalization;
using System.Numerics;
using System.Text;

namespace KeitaToolbox;

[Serializable]
public sealed class PvpAlert
{
    public bool Speak;
    public bool Send;
    public string Text = "";
    public string Command = "";
    public int Cooldown = 8;
    internal bool Enabled => Speak || Send;
    internal void Normalize()
    {
        Text ??= "";
        Command ??= "";
        Cooldown = Math.Clamp(Cooldown, 1, 120);
    }

    internal static string Format(string template, int count, float distance, string job)
        => template.Replace("{count}", count.ToString(CultureInfo.InvariantCulture))
            .Replace("{distance}", distance.ToString("0", CultureInfo.InvariantCulture)).Replace("{job}", job).Trim();

    internal static bool ValidCommand(string command) => command.Length > 1 && command[0] == '/' &&
        !command.AsSpan().ContainsAny('\r', '\n', '\0') && Encoding.UTF8.GetByteCount(command) <= 500;
}

[Serializable]
public sealed class PvpMarkSettings
{
    public bool Chiten;
    public bool Incoming;
    public bool Wounded;
    public float ApproachSpeed = 1.5f;
    public float RearSpeed = 5;
    public int RearCount = 4;
    public int RearRange = 30;
    public PvpAlert Dancer = new() { Text = "舞者接近，{distance}米" };
    public PvpAlert Knight = new() { Text = "黑骑接近，{distance}米" };
    public PvpAlert Rear = new() { Text = "身后有{count}人快速接近" };
    public bool Cluster;
    public int ClusterSlot = 16;
    public int ClusterRange = 30;
    public float ClusterRadius = 5;
    public float MaxHeight = 3;
    public int Minimum = 2;
    public bool SelectCluster = true;
    public bool Feedback = true;
    public bool LocalOnly;
    public bool AllowOverwritePartyMarks;
    internal bool Active => Chiten || Incoming || Wounded || Dancer.Enabled || Knight.Enabled || Rear.Enabled;

    internal void Normalize()
    {
        Dancer ??= new();
        Knight ??= new();
        Rear ??= new();
        Dancer.Normalize();
        Knight.Normalize();
        Rear.Normalize();
        RearRange = Math.Clamp(RearRange, 5, 100);
        RearCount = Math.Clamp(RearCount, 1, 48);
        ApproachSpeed = PvpSettings.Clamp(ApproachSpeed, 0.5f, 12, 1.5f);
        RearSpeed = PvpSettings.Clamp(RearSpeed, 1, 20, 5);
        ClusterSlot = Math.Clamp(ClusterSlot, 0, 16);
        ClusterRange = Math.Clamp(ClusterRange, 1, PvpMarks.ReleaseRange);
        ClusterRadius = PvpSettings.Clamp(ClusterRadius, 1, 20, 5);
        MaxHeight = PvpSettings.Clamp(MaxHeight, 0, 30, 3);
        Minimum = Math.Clamp(Minimum, 1, 48);
    }
}

internal struct PvpAlertGroup
{
    internal int Count;
    internal float Distance;
    internal void Include(float distance)
    {
        if (Count++ == 0 || distance < Distance) Distance = distance;
    }
}

internal sealed class PvpAlertGate
{
    private long nextAllowed;
    private long lastSeen = long.MinValue;
    private bool reported;

    internal bool Trigger(long now, int count, int minimum, int cooldown)
    {
        if (lastSeen != long.MinValue && now - lastSeen >= 1000) reported = false;
        if (count < minimum) return false;
        lastSeen = now;
        if (reported || now < nextAllowed) return false;
        nextAllowed = now + cooldown * 1000L;
        reported = true;
        return true;
    }

    internal void Reset()
    {
        lastSeen = long.MinValue;
        nextAllowed = 0;
        reported = false;
    }
}

internal sealed class PvpMarks
{
    internal const int ApplyRange = 30;
    internal const int ReleaseRange = 40;
    private const int ZantetsukenWindowMs = 5000;
    internal static readonly string[] Commands =
    [
        "attack1", "attack2", "attack3", "attack4", "attack5", "bind1", "bind2", "bind3", "stop1", "stop2",
        "square", "circle", "cross", "triangle", "attack6", "attack7", "attack8",
    ];
    internal static readonly string[] Names =
    [
        "攻击1", "攻击2", "攻击3", "攻击4", "攻击5", "止步1", "止步2", "止步3", "禁止1", "禁止2",
        "方块", "圆圈", "十字", "三角", "攻击6", "攻击7", "攻击8",
    ];
    internal readonly uint[] Desired = new uint[17];
    internal PvpAlertGroup Dancers, Knights, Rear;
    private readonly List<PvpUnit> samurai = new(8), incoming = new(8), wounded = new(24);

    internal void Plan(PvpUnit self, IReadOnlyList<PvpUnit> players, PvpMarkSettings options,
        ReadOnlySpan<uint> actual, ReadOnlySpan<uint> owned, uint clusterTarget = 0, Vector2 cameraForward = default,
        IReadOnlyDictionary<uint, long>? lastSamuraiLb = null, long now = 0)
    {
        Dancers = Knights = Rear = default;
        samurai.Clear();
        incoming.Clear();
        wounded.Clear();
        Array.Clear(Desired);
        var allowOverwrite = options.AllowOverwritePartyMarks;
        uint attack3 = 0, attack4 = 0;
        foreach (var unit in players)
        {
            if (!unit.Player || !unit.Enemy || !unit.Available || unit.Id == self.Id) continue;
            var distance = unit.SpatialDistance;
            if (distance <= options.RearRange && unit.Approach >= options.RearSpeed &&
                Vector2.Dot(cameraForward, unit.Xz - self.Xz) < 0)
                Rear.Include(distance);
            if (!float.IsFinite(distance) || distance > ReleaseRange) continue;
            var approach = distance <= ApplyRange && unit.Job is 38 or 32 && unit.Approach >= options.ApproachSpeed;
            if (approach)
            {
                if (unit.Job == 38) Dancers.Include(distance);
                else Knights.Include(distance);
            }
            if (!allowOverwrite && HasForeignMark(unit.Id, actual, owned)) continue;
            if (unit.Id == clusterTarget)
            {
                if (CanUse(options.ClusterSlot, actual, owned, allowOverwrite))
                    Desired[options.ClusterSlot] = clusterTarget;
                continue;
            }
            if (options.Chiten && unit.Job == 34)
            {
                // A confirmed release can precede Chiten's removal and the sign acknowledgement.
                var released = lastSamuraiLb != null && lastSamuraiLb.TryGetValue(unit.Id, out var at) &&
                    now - at is >= 0 and < ZantetsukenWindowMs;
                if (released && actual[8] == unit.Id) { attack3 = unit.Id; continue; }
                if (released && actual[9] == unit.Id) { attack4 = unit.Id; continue; }
                if (unit.Chiten)
                {
                    if (!released && distance <= ApplyRange) samurai.Add(unit);
                    continue;
                }
                if (owned[2] == unit.Id || owned[3] == unit.Id) continue;
            }
            if (distance > ApplyRange) continue;
            if (options.Incoming && approach) incoming.Add(unit);
            if (options.Wounded && unit.Job != 0 && !PvpJobs.Tank(unit.Job) && unit.Hp * 2L < unit.MaxHp)
                wounded.Add(unit);
        }
        Assign(attack3, [2, 3], actual, owned, allowOverwrite);
        Assign(attack4, [3, 2], actual, owned, allowOverwrite);

        static int ByDistance(PvpUnit a, PvpUnit b) => a.SpatialDistance.CompareTo(b.SpatialDistance) is var order &&
            order != 0 ? order : a.Id.CompareTo(b.Id);
        samurai.Sort(ByDistance);
        incoming.Sort(ByDistance);
        Fill(samurai, [8, 9], actual, owned, allowOverwrite);
        Fill(incoming, [5, 6, 7], actual, owned, allowOverwrite);
        for (var i = wounded.Count - 1; i >= 0; i--)
            if (Desired.AsSpan().Contains(wounded[i].Id)) wounded.RemoveAt(i);
        wounded.Sort(static (a, b) => a.Percent.CompareTo(b.Percent) is var order && order != 0
            ? order : a.Id.CompareTo(b.Id));
        Fill(wounded, [4, 14, 15, 16], actual, owned, allowOverwrite);
    }

    internal static bool CanUse(int slot, ReadOnlySpan<uint> actual, ReadOnlySpan<uint> owned, bool allowOverwrite)
        => allowOverwrite || actual[slot] == 0 || actual[slot] == owned[slot];

    private static bool HasForeignMark(uint id, ReadOnlySpan<uint> actual, ReadOnlySpan<uint> owned)
    {
        for (var i = 0; i < actual.Length; i++)
            if (actual[i] == id && owned[i] != id) return true;
        return false;
    }

    private void Assign(uint id, ReadOnlySpan<int> slots, ReadOnlySpan<uint> actual, ReadOnlySpan<uint> owned,
        bool allowOverwrite)
    {
        if (id == 0) return;
        var chosen = -1;
        var best = int.MaxValue;
        foreach (var slot in slots)
        {
            if (Desired[slot] != 0 || !CanUse(slot, actual, owned, allowOverwrite)) continue;
            var cost = actual[slot] == 0 ? 0 : actual[slot] == owned[slot] ? 1 : 2;
            if (cost >= best) continue;
            chosen = slot;
            best = cost;
        }
        if (chosen >= 0) Desired[chosen] = id;
    }

    internal static void UpdateLocal(Span<uint> current, ReadOnlySpan<uint> desired,
        IReadOnlyDictionary<uint, PvpUnit> units)
    {
        for (var i = 0; i < current.Length; i++)
        {
            var id = current[i];
            if (desired[i] != 0 || id != 0 && (desired.Contains(id) || ShouldClear(units, id)))
                current[i] = desired[i];
        }
    }

    internal static bool BeyondRange(float distance) => float.IsFinite(distance) && distance > ReleaseRange;

    internal static bool ShouldClear(IReadOnlyDictionary<uint, PvpUnit> units, uint id)
        => units.TryGetValue(id, out var unit) && unit.Player &&
           (unit.Dead || unit.Enemy && BeyondRange(unit.SpatialDistance));

    private void Fill(List<PvpUnit> candidates, ReadOnlySpan<int> slots, ReadOnlySpan<uint> actual,
        ReadOnlySpan<uint> owned, bool allowOverwrite)
    {
        var available = 0;
        foreach (var slot in slots)
            if (Desired[slot] == 0 && CanUse(slot, actual, owned, allowOverwrite)) available++;
        var limit = Math.Min(available, candidates.Count);
        // Keep slot numbers stable when the order changes within the selected group.
        for (var i = 0; i < limit; i++)
            foreach (var slot in slots)
                if (Desired[slot] == 0 && actual[slot] == candidates[i].Id)
                {
                    Desired[slot] = candidates[i].Id;
                    break;
                }
        for (var i = 0; i < limit; i++)
            if (!Desired.AsSpan().Contains(candidates[i].Id))
                Assign(candidates[i].Id, slots, actual, owned, allowOverwrite);
    }
}

// A request is not ownership. Only clear a slot after observing the matching game update.
internal sealed class PvpMarkLedger
{
    internal readonly uint[] Owned = new uint[17];
    private readonly long[] timestamps = new long[17];
    private readonly long[] retryAfter = new long[17];
    private readonly uint[] pending = new uint[17];
    private readonly uint[] previous = new uint[17];
    private readonly long[] deadline = new long[17];

    internal void Observe(ReadOnlySpan<uint> actual, ReadOnlySpan<long> times, long now)
    {
        for (var i = 0; i < Owned.Length; i++)
        {
            if (Owned[i] != 0 && (Owned[i] != actual[i] || timestamps[i] != times[i]))
            {
                if (Owned[i] == actual[i] || now >= retryAfter[i]) retryAfter[i] = now + 3000;
                Owned[i] = 0;
            }
            if (pending[i] == 0) continue;
            if (actual[i] == pending[i] && now <= deadline[i])
            {
                Owned[i] = pending[i];
                timestamps[i] = times[i];
                pending[i] = 0;
                retryAfter[i] = 0;
            }
            // An overwritten sign can remain visible until the server confirms the replacement.
            else if (now > deadline[i] || actual[i] != 0 && actual[i] != previous[i])
            {
                pending[i] = 0;
                retryAfter[i] = now + 3000;
            }
        }
    }

    internal void Sent(int slot, uint id, long now, uint previousTarget = 0)
    {
        previous[slot] = previousTarget;
        pending[slot] = id;
        deadline[slot] = now + 1500;
        retryAfter[slot] = now + (id == 0 ? 900 : 1500);
    }

    internal bool HasWork => Array.Exists(Owned, static id => id != 0) || Array.Exists(pending, static id => id != 0);

    internal void Defer(int slot, long now) => retryAfter[slot] = now + 1500;

    internal static int StopSource(int slot, uint target, ReadOnlySpan<uint> actual)
    {
        if (target == 0 || slot is not (2 or 3)) return -1;
        return actual[8] == target ? 8 : actual[9] == target ? 9 : -1;
    }

    internal int Next(ReadOnlySpan<uint> actual, ReadOnlySpan<uint> desired, long now,
        IReadOnlyDictionary<uint, PvpUnit> units, bool allowOverwrite = false)
    {
        // Convert an existing sign before reusing either slot or clearing another target.
        for (var i = 2; i <= 3; i++)
            if (StopSource(i, desired[i], actual) >= 0 && CanChange(i, actual, desired, now, units, allowOverwrite)) return i;
        ReadOnlySpan<int> order = [8, 9, 5, 6, 7, 4, 14, 15, 16, 0, 1, 2, 3, 10, 11, 12, 13];
        foreach (var i in order)
            if (CanChange(i, actual, desired, now, units, allowOverwrite)) return i;
        return -1;
    }

    private bool CanChange(int i, ReadOnlySpan<uint> actual, ReadOnlySpan<uint> desired, long now,
        IReadOnlyDictionary<uint, PvpUnit> units, bool allowOverwrite)
    {
        if (now < retryAfter[i] || pending[i] != 0 || actual[i] == desired[i]) return false;
        if (actual[i] != 0 && pending.AsSpan().Contains(actual[i])) return false;
        if (desired[i] == 0) return actual[i] == Owned[i] && PvpMarks.ShouldClear(units, actual[i]);
        if (!PvpMarks.CanUse(i, actual, Owned, allowOverwrite) || pending.AsSpan().Contains(desired[i])) return false;
        var other = actual.IndexOf(desired[i]);
        return other < 0 || PvpMarks.CanUse(other, actual, Owned, allowOverwrite) &&
            pending[other] == 0 && now >= retryAfter[other];
    }

    internal void Reset()
    {
        Array.Clear(Owned);
        Array.Clear(pending);
        Array.Clear(previous);
        Array.Clear(retryAfter);
        Array.Clear(deadline);
        Array.Clear(timestamps);
    }
}
