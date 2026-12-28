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
        ClusterRange = Math.Clamp(ClusterRange, 1, 60);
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
        ReadOnlySpan<uint> actual, ReadOnlySpan<uint> owned, uint clusterTarget = 0)
    {
        Dancers = Knights = Rear = default;
        samurai.Clear();
        incoming.Clear();
        wounded.Clear();
        Array.Clear(Desired);
        var forward = self.Forward;
        foreach (var unit in players)
        {
            if (!unit.Player || !unit.Enemy || !unit.Available || unit.Id == self.Id) continue;
            var distance = unit.SpatialDistance;
            if (distance <= options.RearRange && unit.Approach >= options.RearSpeed &&
                Vector2.Dot(forward, unit.Xz - self.Xz) < 0)
                Rear.Include(distance);
            if (distance > 30) continue;
            var approach = unit.Job is 38 or 32 && unit.Approach >= options.ApproachSpeed;
            if (approach)
            {
                if (unit.Job == 38) Dancers.Include(distance);
                else Knights.Include(distance);
            }
            if (unit.Id == clusterTarget || HasForeignMark(unit.Id, actual, owned)) continue;
            if (options.Chiten && unit.Chiten)
            {
                samurai.Add(unit);
                continue;
            }
            if (options.Incoming && approach) incoming.Add(unit);
            if (options.Wounded && unit.Job != 0 && !PvpJobs.Tank(unit.Job) && unit.Hp * 2L < unit.MaxHp)
                wounded.Add(unit);
        }
        if (clusterTarget != 0 && !HasForeignMark(clusterTarget, actual, owned) &&
            Free(options.ClusterSlot, actual, owned))
            Desired[options.ClusterSlot] = clusterTarget;

        static int ByDistance(PvpUnit a, PvpUnit b) => a.SpatialDistance.CompareTo(b.SpatialDistance) is var order &&
            order != 0 ? order : a.Id.CompareTo(b.Id);
        samurai.Sort(ByDistance);
        incoming.Sort(ByDistance);
        Fill(samurai, [8, 9], actual, owned);
        Fill(incoming, [5, 6, 7], actual, owned);
        for (var i = wounded.Count - 1; i >= 0; i--)
            if (Desired.AsSpan().Contains(wounded[i].Id)) wounded.RemoveAt(i);
        wounded.Sort(static (a, b) => a.Percent.CompareTo(b.Percent) is var order && order != 0
            ? order : a.Id.CompareTo(b.Id));
        Fill(wounded, [4, 14, 15, 16], actual, owned);
    }

    private static bool Free(int slot, ReadOnlySpan<uint> actual, ReadOnlySpan<uint> owned)
        => actual[slot] == 0 || actual[slot] == owned[slot];

    private static bool HasForeignMark(uint id, ReadOnlySpan<uint> actual, ReadOnlySpan<uint> owned)
    {
        for (var i = 0; i < actual.Length; i++)
            if (actual[i] == id && owned[i] != id) return true;
        return false;
    }

    private void Fill(List<PvpUnit> candidates, ReadOnlySpan<int> slots, ReadOnlySpan<uint> actual, ReadOnlySpan<uint> owned)
    {
        var available = 0;
        foreach (var slot in slots)
            if (Desired[slot] == 0 && Free(slot, actual, owned)) available++;
        var limit = Math.Min(available, candidates.Count);
        // Keep slot numbers stable when the order changes within the selected group.
        for (var i = 0; i < limit; i++)
            foreach (var slot in slots)
                if (Desired[slot] == 0 && owned[slot] == candidates[i].Id && Free(slot, actual, owned))
                {
                    Desired[slot] = candidates[i].Id;
                    break;
                }
        for (var i = 0; i < limit; i++)
        {
            if (Desired.AsSpan().Contains(candidates[i].Id)) continue;
            foreach (var slot in slots)
                if (Desired[slot] == 0 && Free(slot, actual, owned))
                {
                    Desired[slot] = candidates[i].Id;
                    break;
                }
        }
    }
}

// A request is not ownership. Only clear a slot after observing the matching game update.
internal sealed class PvpMarkLedger
{
    internal readonly uint[] Owned = new uint[17];
    private readonly long[] timestamps = new long[17];
    private readonly long[] retryAfter = new long[17];
    private readonly uint[] pending = new uint[17];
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
            else if (now > deadline[i] || actual[i] != 0 && actual[i] != Owned[i])
            {
                pending[i] = 0;
                retryAfter[i] = now + 3000;
            }
        }
    }

    internal void Sent(int slot, uint id, long now)
    {
        pending[slot] = id;
        deadline[slot] = now + 1500;
        retryAfter[slot] = now + (id == 0 ? 900 : 1500);
    }

    internal bool HasWork => Array.Exists(Owned, static id => id != 0) || Array.Exists(pending, static id => id != 0);

    internal void Defer(int slot, long now) => retryAfter[slot] = now + 1500;

    internal int Next(ReadOnlySpan<uint> actual, ReadOnlySpan<uint> desired, long now)
    {
        ReadOnlySpan<int> order = [8, 9, 5, 6, 7, 4, 14, 15, 16, 0, 1, 2, 3, 10, 11, 12, 13];
        foreach (var i in order)
        {
            if (now < retryAfter[i] || pending[i] != 0 || actual[i] == desired[i]) continue;
            if (actual[i] != 0 && actual[i] != Owned[i]) continue;
            if (desired[i] != 0 && pending.AsSpan().Contains(desired[i])) continue;
            if (desired[i] != 0 && actual.Contains(desired[i]))
            {
                var other = actual.IndexOf(desired[i]);
                if (Owned[other] == desired[i] && pending[other] == 0 && now >= retryAfter[other])
                    return other;
                continue;
            }
            return i;
        }
        return -1;
    }

    internal void Reset()
    {
        Array.Clear(Owned);
        Array.Clear(pending);
        Array.Clear(retryAfter);
        Array.Clear(deadline);
        Array.Clear(timestamps);
    }
}
