using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Numerics;

namespace KeitaToolbox;

public enum PvpGroundMode { Exact, Ground, SourceHeight, CasterHeight, Auto }

[Serializable]
public sealed class PvpAssist
{
    internal const int MemberLimit = 8;
    public bool Aoe, Sync, Host, ManualGate;
    public bool CheckCaster = true, CheckMirror = true, HostGate = true, LimitRange = true, Fallback = true;
    public int Retries = 2, RetryMs = 300;
    public float HeightOffset, MaxHeight = 3;
    public string Source = "";
    public List<string> Members = [];
    public PvpGroundMode Ground = PvpGroundMode.Auto;
    public Dictionary<uint, PvpGroundMode> GroundOverrides = [];
    public Dictionary<uint, uint> Mappings = [];
    [Newtonsoft.Json.JsonProperty(ObjectCreationHandling = Newtonsoft.Json.ObjectCreationHandling.Replace)]
    public HashSet<uint> Actions = [29415];
    public Dictionary<uint, int> AreaActions = [];

    internal bool GateActive => Sync && Host && HostGate && Members.Count != 0 && Actions.Count != 0;

    internal bool HostReady(uint action, uint self, List<PvpUnit> allies, Vector3 point,
        Func<Vector3, Vector3, bool> visible)
    {
        if (!GateActive || !Actions.Contains(action)) return true;
        foreach (var name in Members)
        {
            PvpUnit? match = null;
            foreach (var unit in allies)
            {
                if (unit.Id == self || unit.Enemy || !(unit.Party || unit.Alliance) ||
                    !string.Equals(unit.Name, name, StringComparison.OrdinalIgnoreCase)) continue;
                if (match != null) return false;
                match = unit;
            }
            if (match == null || !match.Available || CheckMirror && !visible(match.Position, point)) return false;
        }
        return true;
    }

    internal void Normalize()
    {
        Source ??= "";
        Members = (Members ?? []).Where(s => !string.IsNullOrWhiteSpace(s))
            .Distinct(StringComparer.OrdinalIgnoreCase).Take(MemberLimit).ToList();
        GroundOverrides ??= [];
        Mappings ??= [];
        Actions ??= [];
        AreaActions ??= [];
        if (!Enum.IsDefined(Ground)) Ground = PvpGroundMode.Auto;
        foreach (var (id, value) in GroundOverrides.ToArray())
            if (!Enum.IsDefined(value)) GroundOverrides.Remove(id);
        foreach (var (id, count) in AreaActions.ToArray()) AreaActions[id] = Math.Clamp(count, 1, 48);
        HeightOffset = PvpSettings.Clamp(HeightOffset, -10, 10, 0);
        MaxHeight = PvpSettings.Clamp(MaxHeight, 0, 30, 3);
        Retries = Math.Clamp(Retries, 0, 5);
        RetryMs = Math.Clamp(RetryMs, 100, 2000);
    }

    internal string Export() => "PVPSYNC1|" + string.Join(",", Actions.Order()) + "|" +
        string.Join(",", Mappings.OrderBy(p => p.Key).Select(p => $"{p.Key}>{p.Value}")) + "|" +
        string.Join(",", GroundOverrides.OrderBy(p => p.Key).Select(p => $"{p.Key}:{(int)p.Value}"));

    internal bool Import(string code, Func<uint, bool> valid)
    {
        if (code.Length > 4096) return false;
        var segments = code.Trim().Split('|');
        if (segments.Length != 4 || segments[0] != "PVPSYNC1") return false;
        HashSet<uint> actions = [];
        Dictionary<uint, uint> mappings = [];
        Dictionary<uint, PvpGroundMode> modes = [];
        for (var i = 1; i < 4; i++)
        {
            if (segments[i].Length == 0) continue;
            foreach (var item in segments[i].Split(','))
            {
                var pair = item.Split(i == 2 ? '>' : ':');
                if (pair.Length != (i == 1 ? 1 : 2) || !uint.TryParse(pair[0], NumberStyles.None,
                        CultureInfo.InvariantCulture, out var id) || id == 0 || !valid(id)) return false;
                if (i == 1) actions.Add(id);
                else if (!uint.TryParse(pair[1], out var value)) return false;
                else if (i == 2 && value > 0 && valid(value)) mappings[id] = value;
                else if (i == 3 && value <= (int)PvpGroundMode.Auto) modes[id] = (PvpGroundMode)value;
                else return false;
            }
        }
        if (actions.Count + mappings.Count + modes.Count is 0 or > 256) return false;
        Actions = actions;
        Mappings = mappings;
        GroundOverrides = modes;
        return true;
    }

    internal Vector3? MirrorPoint(PvpShape destination, PvpShape source, Vector3 self, Vector3? point, PvpUnit? target)
    {
        if (destination.Range <= 0) return self;
        if (source.Ground && point.HasValue) return point;
        return Fallback && target is { Available: true } ? target.Position : null;
    }

    internal Vector3? Placement(Vector3 caster, Vector3 source, Vector3 point, uint id, float range,
        Func<Vector3, Vector3?> floor)
    {
        var mode = GroundOverrides.GetValueOrDefault(id, Ground);
        if (LimitRange && range > 0)
        {
            var delta = new Vector2(point.X - caster.X, point.Z - caster.Z);
            if (delta.LengthSquared() > range * range)
            {
                delta = Vector2.Normalize(delta) * MathF.Max(0, range - 0.1f);
                point.X = caster.X + delta.X;
                point.Z = caster.Z + delta.Y;
            }
        }
        switch (mode)
        {
            case PvpGroundMode.SourceHeight: point.Y = source.Y; break;
            case PvpGroundMode.CasterHeight: point.Y = caster.Y; break;
            case PvpGroundMode.Auto:
            case PvpGroundMode.Ground:
                var ground = floor(point);
                if (ground.HasValue) point = ground.Value;
                else if (mode == PvpGroundMode.Ground) return null;
                break;
        }
        point.Y += HeightOffset;
        return float.IsFinite(point.LengthSquared()) && MathF.Abs(point.Y - caster.Y) <= MaxHeight ? point : null;
    }
}

internal static class PvpAoe
{
    internal static PvpAim? Solve(PvpUnit self, IReadOnlyList<PvpUnit> enemies, PvpShape shape,
        int minimum, float maxHeight, Func<PvpUnit, bool>? valid = null, Func<PvpAim, bool>? reachable = null)
    {
        PvpAim? best = null;
        var distance = float.MaxValue;
        var reach = shape.Range > 0 ? shape.Range : shape.Radius;
        var candidates = new List<PvpUnit>(enemies.Count);
        var limit = reach + shape.Radius + self.Radius;
        foreach (var unit in enemies)
            if (unit.Enemy && unit.Available && unit.Distance <= limit + unit.Radius &&
                (valid == null || valid(unit))) candidates.Add(unit);
        if (candidates.Count < minimum) return null;
        void Evaluate(PvpUnit primary, Vector2 point)
        {
            var aim = point - self.Xz;
            if (shape.Ground && (shape.Range <= 0 ? aim.LengthSquared() > 0.001f :
                    aim.LengthSquared() > shape.Range * shape.Range + 0.001f)) return;
            var hits = 0;
            var origin = shape.FromSelf ? self.Xz : point;
            var height = shape.FromSelf ? self.Height : primary.Height;
            foreach (var unit in candidates)
                if (MathF.Abs(unit.Height - height) <= maxHeight &&
                    PvpGeometry.Hits(aim, unit.Xz - origin, shape.Type, shape.Radius + 0.001f, shape.Width, shape.Id == 29097)) hits++;
            var displacement = aim.LengthSquared();
            if (hits < minimum || best is { } old && (old.Hits > hits || old.Hits == hits &&
                (old.Target.EffectiveHp < primary.EffectiveHp ||
                    old.Target.EffectiveHp == primary.EffectiveHp && distance <= displacement))) return;
            var plan = new PvpAim(primary, hits, shape.Ground
                ? shape.Range <= 0 ? self.Position : new Vector3(point.X, primary.Position.Y, point.Y) : null);
            if (reachable != null && !reachable(plan)) return;
            best = plan;
            distance = displacement;
        }

        void Intersections(PvpUnit a, Vector2 b, float otherRadius)
        {
            var diff = b - a.Xz;
            var length = diff.Length();
            var r = shape.Radius;
            if (length < 0.001f || length > r + otherRadius || length < MathF.Abs(r - otherRadius)) return;
            var t = (r * r - otherRadius * otherRadius + length * length) / (2 * length);
            var axis = diff / length;
            var mid = a.Xz + t * axis;
            var h = MathF.Sqrt(MathF.Max(0, r * r - t * t));
            var side = new Vector2(-axis.Y, axis.X) * h;
            Evaluate(a, mid + side);
            Evaluate(a, mid - side);
        }

        for (var i = 0; i < candidates.Count; i++)
        {
            var a = candidates[i];
            if (shape.Ground && shape.Range == 0)
            {
                Evaluate(a, self.Xz);
                break;
            }
            if (a.Distance <= reach + (shape.Ground ? 0 : a.Radius + self.Radius)) Evaluate(a, a.Xz);
            if (!shape.Ground || a.Distance > reach + shape.Radius) continue;
            Intersections(a, self.Xz, reach);
            for (var j = i + 1; j < candidates.Count; j++)
                Intersections(a, candidates[j].Xz, shape.Radius);
        }
        return best;
    }
}
