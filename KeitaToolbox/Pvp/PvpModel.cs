using System;
using System.Collections.Generic;
using System.Numerics;

namespace KeitaToolbox;

[Flags]
public enum PvpDuty { None = 0, Crystal = 1, Frontline = 2, Wings = 4, Custom = 8, Other = 16, All = 31 }

internal static class PvpJobs
{
    internal static readonly uint[] All = [19, 21, 32, 37, 24, 28, 33, 40, 20, 22, 30, 34, 39, 41, 23, 31, 38, 25, 27, 35, 42];
    internal static bool Tank(uint job) => job is 19 or 21 or 32 or 37;
    internal static bool Healer(uint job) => job is 24 or 28 or 33 or 40;
    internal static bool Melee(uint job) => Tank(job) || job is 20 or 22 or 30 or 34 or 39 or 41;
    internal static string Name(uint job) => job switch
    {
        19 => "骑士", 21 => "战士", 32 => "暗黑骑士", 37 => "绝枪战士",
        24 => "白魔法师", 28 => "学者", 33 => "占星术士", 40 => "贤者",
        20 => "武僧", 22 => "龙骑士", 30 => "忍者", 34 => "武士", 39 => "钐镰客", 41 => "蝰蛇剑士",
        23 => "吟游诗人", 31 => "机工士", 38 => "舞者", 25 => "黑魔法师", 27 => "召唤师",
        35 => "赤魔法师", 42 => "绘灵法师", _ => "未知职业",
    };

    internal static PvpDuty Duty(uint use) => use switch
    {
        18 => PvpDuty.Frontline, 39 => PvpDuty.Wings, 28 => PvpDuty.Crystal,
        37 => PvpDuty.Custom, _ => PvpDuty.Other,
    };
}

internal readonly record struct PvpStatus(uint Id, uint Source, float Seconds, int Stacks = 0, bool Harmful = false);

// Snapshots contain no client pointers and can outlive a framework tick.
internal sealed class PvpUnit
{
    internal uint Id { get; set; }
    internal ushort ObjectIndex { get; set; }
    internal uint Job { get; set; }
    internal uint World { get; set; }
    internal uint Target { get; set; }
    internal uint Cast { get; set; }
    internal uint CastTarget { get; set; }
    internal uint Mp { get; set; }
    internal uint MaxMp { get; set; }
    internal uint Npc { get; set; }
    internal int Hp { get; set; }
    internal int MaxHp { get; set; }
    internal int Shield { get; set; }
    internal int Pressure { get; set; }
    internal int Team { get; set; } = -1;
    internal string Name = string.Empty;
    internal Vector3 Position { get; set; }
    internal float Radius { get; set; }
    internal float Distance { get; set; }
    internal float Height { get; set; }
    internal float SpatialDistance => MathF.Sqrt(Distance * Distance + Height * Height);
    internal float Rotation { get; set; }
    internal float CastTime { get; set; }
    internal float CastTotal { get; set; }
    internal bool Enemy { get; set; }
    internal bool Party { get; set; }
    internal bool Alliance { get; set; }
    internal bool Friend { get; set; }
    internal bool Targetable { get; set; } = true;
    internal bool Dead { get; set; }
    internal bool InView { get; set; } = true;
    internal int MarkSlot { get; set; } = -1;
    internal bool Blocked { get; set; }
    internal bool Sticky { get; set; }
    internal readonly List<PvpStatus> Statuses = new(24);
    internal MchEffects Effects = new();
    internal float Approach { get; set; }
    internal int LossPerSecond { get; set; }
    internal bool Live => !Dead && Id is not (0 or 0xE0000000) && Hp > 0 && MaxHp >= Hp;
    internal bool Available => Live && Targetable;
    internal bool CanCover(uint localId) => Id != localId && !Enemy && Available && Party && SpatialDistance < 10;
    internal bool Player => Npc == 0;
    internal bool Guard => Effects.Guarded;
    internal bool Immune => Effects.Invulnerable || Blocked;
    internal bool Chiten => Job == 34 && Has(1240);
    internal int EffectiveHp => Hp + (int)((long)MaxHp * Shield / 100);
    internal float Percent => MaxHp > 0 ? 100f * Hp / MaxHp : 100;
    internal float EffectivePercent => MaxHp > 0 ? 100f * EffectiveHp / MaxHp : 100;
    internal bool Doomed => LossPerSecond > 0 && EffectiveHp * 1000L < LossPerSecond * 1200L;
    internal Vector2 Xz => new(Position.X, Position.Z);
    internal Vector2 Forward => new(MathF.Sin(Rotation), MathF.Cos(Rotation));

    // Object slots can be reused between combat scans.
    internal Vector3? ScenePosition(uint entityId, Vector3 current) =>
        entityId == Id && float.IsFinite(current.LengthSquared()) ? current : null;

    internal bool Has(uint id, uint source = 0)
    {
        foreach (var status in Statuses)
            if (status.Id == id && (source == 0 || status.Source == source))
                return true;
        return false;
    }

    internal float Remaining(uint id, uint source = 0)
    {
        var remaining = 0f;
        foreach (var status in Statuses)
            if (status.Id == id && (source == 0 || source == status.Source))
                remaining = MathF.Max(remaining, status.Seconds);
        return remaining;
    }

    internal bool HasAny(IEnumerable<uint> ids)
    {
        foreach (var id in ids)
            if (Has(id)) return true;
        return false;
    }
}

internal sealed class PvpMotion
{
    private Vector2 origin, viewer;
    private long sampled, lastHpSample;
    private readonly Queue<(long At, int Hp)> hp = new(10);
    private float speed;
    private bool initialized;
    internal long LastSeen { get; private set; }
    internal uint Job { get; private set; }

    internal void Observe(PvpUnit unit, Vector2 self, long now)
    {
        var reset = !initialized || now - LastSeen > 600 || Job != unit.Job || !unit.Live;
        Job = unit.Job;
        LastSeen = now;
        initialized = unit.Live;
        var dt = now - sampled;
        if (reset || dt >= 250)
        {
            var old = origin - viewer;
            var displacement = unit.Xz - origin;
            var distance = old.Length();
            var closing = distance - Vector2.Distance(unit.Xz, self);
            // Require the enemy's own velocity towards us as well as a closing gap.
            var toward = distance > 0.01f ? -Vector2.Dot(displacement, old / distance) : 0;
            speed = reset || dt <= 0 || dt > 600 || displacement.LengthSquared() > 35 * 35
                ? 0 : MathF.Max(0, MathF.Min(toward, closing) * 1000 / dt);
            origin = unit.Xz;
            viewer = self;
            sampled = now;
        }
        unit.Approach = speed;
        if (reset || now < lastHpSample) hp.Clear();
        while (hp.TryPeek(out var sample) && now - sample.At > 1000) hp.Dequeue();
        if (hp.TryPeek(out var first) && unit.Hp > first.Hp) hp.Clear();
        if (hp.Count == 0 || now - lastHpSample >= 125)
        {
            hp.Enqueue((now, unit.Hp));
            lastHpSample = now;
        }
        var start = hp.Peek();
        var elapsed = now - start.At;
        unit.LossPerSecond = elapsed >= 250 ? (int)((start.Hp - unit.Hp) * 1000L / elapsed) : 0;
    }
}

internal static class PvpGeometry
{
    internal static Vector2 CameraForward(in Matrix4x4 viewProjection)
    {
        // Clip W grows along the camera's forward axis. Ignore pitch and translation.
        var forward = new Vector2(viewProjection.M14, viewProjection.M34);
        var length = forward.LengthSquared();
        return float.IsFinite(length) && length > 0.000001f ? Vector2.Normalize(forward) : Vector2.Zero;
    }

    internal static Vector2 EdgeDirection(Vector4 clip, Vector2 viewport)
    {
        // Normalization cancels the absolute perspective divisor, even on the camera plane.
        var delta = new Vector2(clip.X, clip.W < 0 ? MathF.Max(-clip.Y, -clip.W) : -clip.Y) * viewport;
        var length = delta.LengthSquared();
        return float.IsFinite(length) && length > 0.000001f ? Vector2.Normalize(delta) : Vector2.Zero;
    }

    internal static bool Hits(Vector2 aim, Vector2 offset, int shape, float reach, float width = 0, bool bothWays = false)
    {
        if (shape == 11)
        {
            var axis = aim.LengthSquared() > 0.001f ? Vector2.Normalize(aim) : Vector2.UnitY;
            var length = MathF.Abs(Vector2.Dot(axis, offset));
            var across = MathF.Abs(axis.X * offset.Y - axis.Y * offset.X);
            return MathF.Max(length, across) <= reach && MathF.Min(length, across) <= width / 2;
        }
        if (shape is not (3 or 4 or 12 or 13)) return offset.LengthSquared() <= reach * reach;
        if (aim.LengthSquared() < 0.001f) return offset.LengthSquared() < 0.001f;
        var direction = Vector2.Normalize(aim);
        var along = Vector2.Dot(direction, offset);
        if (shape is 4 or 12)
            return (bothWays || along >= 0) && MathF.Abs(along) <= reach &&
                MathF.Abs(direction.X * offset.Y - direction.Y * offset.X) <= width / 2;
        return offset.LengthSquared() <= reach * reach && along >= offset.Length() * 0.5f;
    }

    internal static (PvpUnit? Target, int Count) Cluster(IReadOnlyList<PvpUnit> enemies, float range,
        float radius, float height, int minimum, Func<PvpUnit, bool>? eligible = null, bool allowUnmarked = false,
        Func<PvpUnit, bool>? center = null, bool includeTargetRadius = false)
    {
        PvpUnit? best = null;
        var count = 0;
        foreach (var candidate in enemies)
        {
            if (!candidate.Available || !candidate.Enemy || candidate.Distance > range + (includeTargetRadius ? candidate.Radius : 0) ||
                MathF.Abs(candidate.Height) > height ||
                center != null && !center(candidate) || !allowUnmarked && eligible != null && !eligible(candidate)) continue;
            var hits = 0;
            foreach (var other in enemies)
                if (other.Enemy && other.Available && MathF.Abs(candidate.Height - other.Height) <= height &&
                    Vector2.DistanceSquared(candidate.Xz, other.Xz) <= radius * radius && (eligible == null || eligible(other)))
                    hits++;
            if (hits >= minimum && (best == null || hits > count ||
                hits == count && candidate.EffectiveHp < best.EffectiveHp))
            {
                best = candidate;
                count = hits;
            }
        }
        return (best, count);
    }
}
