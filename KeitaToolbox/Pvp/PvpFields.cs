using System;
using System.Collections.Generic;
using System.Numerics;

namespace KeitaToolbox;

public enum PvpFieldMode { Disabled, Local, Shared }

internal readonly record struct PvpFieldChange(int Slot, Vector3? Position);

internal sealed class PvpFields
{
    internal readonly uint[] Targets = new uint[8];
    internal readonly Vector3?[] Desired = new Vector3?[8];
    private readonly Vector3?[] owned = new Vector3?[8];
    private readonly Vector3?[] submitted = new Vector3?[8];
    private readonly long[] sentAt = new long[8], blocked = new long[8];
    private readonly List<PvpUnit> candidates = new(32);
    private long next;
    internal int Overflow { get; private set; }
    internal bool HasWork => Array.Exists(owned, static value => value.HasValue) ||
        Array.Exists(submitted, static value => value.HasValue);

    private static bool Same(Vector3? a, Vector3? b) =>
        a.HasValue && b.HasValue && Vector3.DistanceSquared(a.Value, b.Value) <= 0.01f;

    internal void Observe(Vector3?[] current, long now)
    {
        for (var i = 0; i < 8; i++)
        {
            var matches = Same(current[i], submitted[i]);
            if (matches && now <= sentAt[i] + 1600)
            {
                owned[i] = submitted[i];
                submitted[i] = null;
                blocked[i] = 0;
            }
            if (owned[i].HasValue && !Same(owned[i], current[i]))
            {
                owned[i] = null;
                if (current[i].HasValue) blocked[i] = now + 3000;
            }
            if (!submitted[i].HasValue || now <= sentAt[i] + 1600) continue;
            submitted[i] = null;
            blocked[i] = now + 5000;
        }
    }

    internal void Plan(IEnumerable<PvpUnit> players, List<PvpMarkerRule> rules, Vector3?[] current, uint self, bool shared)
    {
        candidates.Clear();
        Array.Clear(Desired);
        foreach (var actor in players)
        {
            if (!actor.Available || !actor.Player || actor.Id == self || !float.IsFinite(actor.Position.LengthSquared())) continue;
            foreach (var rule in rules)
                if (rule.Matches(actor)) { candidates.Add(actor); break; }
        }
        candidates.Sort(static (a, b) => a.Distance.CompareTo(b.Distance));
        var free = 0;
        for (var i = 0; i < 8; i++)
        {
            if (shared && current[i] != null && !Same(owned[i], current[i])) { Targets[i] = 0; continue; }
            free++;
            var found = false;
            foreach (var candidate in candidates)
                if (candidate.Id == Targets[i])
                {
                    Desired[i] = candidate.Position;
                    found = true;
                    break;
                }
            if (!found) Targets[i] = 0;
        }
        Overflow = Math.Max(0, candidates.Count - free);
        foreach (var actor in candidates)
        {
            if (Targets.AsSpan().Contains(actor.Id)) continue;
            for (var i = 0; i < 8; i++)
            {
                if (Targets[i] != 0 || shared && current[i] != null && !Same(owned[i], current[i])) continue;
                Targets[i] = actor.Id;
                Desired[i] = actor.Position;
                break;
            }
        }
    }

    internal void Stop()
    {
        Array.Clear(Targets);
        Array.Clear(Desired);
        Overflow = 0;
    }

    internal PvpFieldChange? Next(Vector3?[] current, long now, bool share)
    {
        if (now < next) return null;
        for (var step = 0; step < 3; step++)
        {
            for (var i = 0; i < 8; i++)
            {
                if (submitted[i].HasValue || now < blocked[i]) continue;
                var desired = share ? Desired[i] : null;
                if (!current[i].HasValue)
                {
                    if (step == 1 && desired.HasValue) return new(i, desired);
                    continue;
                }
                if (!Same(owned[i], current[i])) continue;
                if (step == 0 && !desired.HasValue) return new(i, null);
                if (step == 2 && desired.HasValue && Vector3.DistanceSquared(current[i]!.Value, desired.Value) > 0.25f)
                    return new(i, desired);
            }
        }
        return null;
    }

    internal void Sent(PvpFieldChange change, long now, int interval)
    {
        next = now + interval;
        submitted[change.Slot] = change.Position;
        sentAt[change.Slot] = now;
        blocked[change.Slot] = now + 1800;
    }

    internal void Reset()
    {
        Stop();
        Array.Clear(owned);
        Array.Clear(submitted);
        Array.Clear(sentAt);
        Array.Clear(blocked);
        candidates.Clear();
        next = 0;
    }
}
