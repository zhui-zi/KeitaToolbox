using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;

namespace KeitaToolbox;

internal static class PvpSelection
{
    internal static bool DefaultCandidate(PvpUnit e, PvpTargetSettings cfg, bool ignoreImmunity = false,
        bool pierceGuard = false)
        => e.Enemy && e.Available && (ignoreImmunity || (!cfg.ExcludeProtected || !e.Immune) &&
            (pierceGuard || !cfg.SkipGuard || !e.Guard)) &&
            (!cfg.FilterStop || e.MarkSlot is not (8 or 9)) && (!cfg.IgnoreOneHp || e.Hp != 1) &&
            (!cfg.ScreenOnly || e.InView) && !cfg.ExcludedNames.Contains(e.Name, StringComparer.OrdinalIgnoreCase) &&
            (!cfg.AvoidChiten || !e.Chiten) && (e.Player || e.Npc == 541 ||
                cfg.IceA && e.Npc is >= 4822 and <= 4825 || cfg.IceB && e.Npc is >= 4826 and <= 4845);

    internal static PvpUnit? Best(IReadOnlyList<PvpUnit> enemies, PvpTargetSettings cfg, uint current, float range,
        bool filterHp, bool ignoreImmunity = false, Func<PvpUnit, bool>? filter = null, PvpUnit? viewer = null,
        bool pierceGuard = false, Func<PvpUnit, bool>? reachable = null)
    {
        PvpUnit? best = null;
        var priority = int.MaxValue;
        var bestScore = float.MaxValue;
        foreach (var e in enemies)
        {
            if (e.Distance > range || !DefaultCandidate(e, cfg, ignoreImmunity, pierceGuard) ||
                viewer != null && cfg.Cone < 360 && Vector2.Dot(viewer.Forward, e.Xz - viewer.Xz) <
                    e.Distance * MathF.Cos(cfg.Cone * MathF.PI / 360) - 0.001f ||
                filterHp && cfg.LowOnly && e.Player && e.Percent >= cfg.Hp ||
                filter != null && !filter(e)) continue;
            var attack = e.MarkSlot switch { >= 0 and <= 4 => e.MarkSlot, 14 or 15 or 16 => e.MarkSlot - 9, _ => -1 };
            var rank = e.Npc is >= 4822 and <= 4825 ? 0 : e.Npc >= 4826 ? 1 :
                cfg.AttackMark && attack >= 0 ? 2 + attack : cfg.Sticky && e.Sticky && e.Id == current ? 10 : 11;
            var score = Score(e, cfg.Order);
            if (rank < priority || rank == priority && (score < bestScore ||
                score == bestScore && (best == null || e.Id == current || best.Id != current && e.Id < best.Id)))
            {
                // Only ask the client about candidates that can beat the best reachable one.
                if (reachable != null && !reachable(e)) continue;
                priority = rank;
                best = e;
                bestScore = score;
            }
        }
        return best;
    }

    internal static float Score(PvpUnit e, PvpOrder order) => order switch
    {
        PvpOrder.Largest => -e.Radius,
        PvpOrder.Smallest => e.Radius,
        PvpOrder.MostHp => -e.Hp,
        PvpOrder.LeastHp => e.Hp,
        PvpOrder.MostPercent => -e.Percent,
        PvpOrder.LeastPercent => e.Percent,
        PvpOrder.MostMax => -e.MaxHp,
        PvpOrder.LeastMax => e.MaxHp,
        PvpOrder.Near => e.Distance,
        PvpOrder.Far => -e.Distance,
        PvpOrder.Healer => e.Distance + (PvpJobs.Healer(e.Job) ? 0 : 1000),
        PvpOrder.Tank => e.Distance + (PvpJobs.Tank(e.Job) ? 0 : 1000),
        PvpOrder.Damage => e.Distance + (PvpJobs.Tank(e.Job) || PvpJobs.Healer(e.Job) ? 1000 : 0),
        PvpOrder.Pressure => e.Percent - e.Pressure * 101,
        _ => e.Hp,
    };

    internal static PvpAim? Samurai(PvpUnit self, IReadOnlyList<PvpUnit> enemies, PvpFinishers cfg,
        Func<PvpUnit, bool> ready)
    {
        bool ValidCenter(PvpUnit e) => e.Player && e.Available && e.Enemy && (!cfg.ExcludeProtected || !e.Immune);
        bool Marked(PvpUnit e) => e.Has(3202, self.Id) && e.EffectiveHp <= e.MaxHp;
        bool Hittable(PvpUnit e) => e.Player && e.Available && e.Enemy && !e.Immune && Marked(e);
        if (cfg.Samurai == PvpSamurai.Multi)
        {
            // Center selection may be permissive, but protected enemies never count toward the minimum.
            var (center, hits) = PvpGeometry.Cluster(enemies, cfg.SamuraiRange + self.Radius, cfg.Radius, 5,
                cfg.Minimum, Hittable, allowUnmarked: true,
                center: e => ValidCenter(e) && (cfg.UnmarkedCenter || Marked(e)) && ready(e), includeTargetRadius: true);
            return center == null ? null : new PvpAim(center, hits);
        }
        if (cfg.Samurai != PvpSamurai.Single) return null;
        PvpUnit? best = null;
        foreach (var e in enemies)
            if (ValidCenter(e) && Marked(e) && e.Distance <= cfg.SamuraiRange + self.Radius + e.Radius && ready(e) &&
                (best == null || e.Remaining(3202, self.Id) < best.Remaining(3202, self.Id) ||
                 e.Remaining(3202, self.Id) == best.Remaining(3202, self.Id) && e.Distance < best.Distance))
                best = e;
        if (best == null) return null;
        var count = 0;
        foreach (var e in enemies)
            if (MathF.Abs(e.Height - best.Height) <= 5 &&
                Vector2.DistanceSquared(e.Xz, best.Xz) <= cfg.Radius * cfg.Radius && Hittable(e)) count++;
        return new PvpAim(best, count);
    }

    internal static bool CanNinja(PvpUnit e, PvpFinishers cfg, uint current)
        => e.Available && e.Player && e.Enemy && (!cfg.CurrentOnly || current == e.Id) &&
           e.Distance <= cfg.NinjaRange && (!cfg.ExcludeProtected || !e.Immune) &&
           e.Hp * 2L < e.MaxHp && e.Percent <= cfg.NinjaHp && e.Percent >= cfg.NinjaFloor;

    internal static int SmitePower(float percent)
        => (int)MathF.Round(18000 - Math.Clamp(percent - 25, 0, 75) * 160);

    internal static bool CanFinish(PvpUnit self, PvpUnit e, uint action, PvpFinishers cfg, MchArena arena,
        int incomingDamage = 0)
    {
        if (!e.Available || !e.Enemy || !e.Player || cfg.ExcludeProtected && e.Immune) return false;
        var smite = action == 43248;
        var eagle = action == 43251;
        if (e.Distance > (smite ? cfg.SmiteRange : Math.Min(cfg.RangedRange, eagle ? 40 : 50)) ||
            action == 29415 && e.Guard) return false;
        if (smite && !cfg.PredictSmite) return cfg.SmitePercentage
            ? e.Percent <= cfg.SmitePercent : e.Hp <= cfg.SmiteHp;
        if (eagle && !cfg.PredictEagle) return e.Hp <= cfg.EagleHp;
        if (action == 29415 && !cfg.PredictMarksman) return e.Hp <= cfg.MarksmanHp;

        var impact = smite ? 650 : MachinistTriggerPolicy.ImpactMs((MchSkill)action);
        var power = smite ? SmitePower(e.Percent) : eagle ? 12000 : 40000;
        var mult = MachinistTriggerPolicy.JobModifier(arena, e.Job) * self.Effects.Against(e.Id) *
            e.Effects.Taken * self.Effects.WithTarget(e.Effects).At(impact);
        var damage = (int)(mult * power);
        var credit = 0;
        if (smite && cfg.Allied)
        {
            var expected = Math.Max(incomingDamage, (int)((long)e.LossPerSecond * Math.Min(cfg.AlliedMs, impact) / 1000));
            if (expected >= e.EffectiveHp) return false;
            credit = expected * cfg.AlliedPercent / 100;
        }
        var regen = MachinistTriggerPolicy.Regen(e.Effects.BattleHigh, impact);
        return damage + credit >= e.EffectiveHp + regen;
    }
}

internal sealed class PvpNinjaDelay
{
    private long readyAt;
    private uint target;

    internal bool Ready(PvpUnit? candidate, long now, int delay)
    {
        var id = candidate?.Id ?? 0;
        if (target != id)
        {
            target = id;
            readyAt = now + delay;
        }
        return target != 0 && now >= readyAt;
    }

    internal void Clear() => target = 0;
}

internal readonly record struct PvpIntent(uint Action, PvpUnit Target, string Reason, Vector3? Point = null,
    bool Select = false, bool Restore = false, bool Limit = false, int Hits = 0, bool Defense = false,
    bool Mirror = false)
{
    // Unit instances are reused on the next scan.
    internal PvpActionSnapshot Snapshot(long time, bool limit = false) =>
        new(Action, Target.Id, Reason, time, Defense, Limit || limit, Math.Max(Hits, Target.Enemy ? 1 : 0));
}

internal readonly record struct PvpActionSnapshot(uint Action, uint Target, string Reason, long Time,
    bool Defense, bool Limit, int Hits);

internal enum PvpActionResult { Rejected, Pending, Accepted }

internal readonly record struct PvpEvent(uint Caster, uint Target, uint Action, long Time, Vector3? Point = null,
    uint Status = 0, uint Sequence = 0, bool Primary = true, ushort? SourceSequence = null);

// Pending effects may be reported before the status itself reaches the object table.
internal sealed class PvpThreats
{
    private long guardAt, guardUntil, purifyAt, purifyUntil, healUntil;
    private readonly Dictionary<(uint Status, uint Source), long> controls = [];
    private readonly List<(uint Status, uint Source)> expired = [];
    private enum PurifyTrigger { Status, Area, Action }
    private PurifyTrigger purifyTrigger;
    private PvpEvent purifyEvent;
    private uint dragoon;
    private long dragoonAt;

    internal void Observe(PvpEvent hit, PvpSurvival cfg, bool targetsSelf, bool nearby)
    {
        if (!targetsSelf && !nearby) return;
        if (targetsSelf && cfg.HealOnNinja && hit.Action is 29515 or 29516)
            healUntil = hit.Time + 1000;
        if (targetsSelf && cfg.GuardActions.Contains(hit.Action) && hit.Time >= guardUntil)
        {
            guardAt = hit.Time + cfg.GuardDelay;
            guardUntil = guardAt + 1000;
        }
        if (!cfg.Purify)
        {
            purifyUntil = 0;
            return;
        }
        var status = targetsSelf && cfg.PrePurify && hit.Status != 0 && cfg.PurifyStatuses.Contains(hit.Status);
        if (hit.Time < purifyUntil && TriggerEnabled(cfg))
        {
            // The action arrives before its status effects. Keep the original delay for the same hit.
            if (status && purifyTrigger == PurifyTrigger.Action && hit.Caster == purifyEvent.Caster &&
                hit.Action == purifyEvent.Action && hit.Time == purifyEvent.Time && hit.Sequence == purifyEvent.Sequence)
            {
                purifyTrigger = PurifyTrigger.Status;
                purifyEvent = hit;
            }
            return;
        }
        purifyUntil = 0;
        var area = cfg.AoePurify && nearby && cfg.AreaActions.Contains(hit.Action);
        var special = targetsSelf && FastPurify(cfg, hit.Action);
        if (!area && !special && !status) return;
        purifyEvent = hit;
        purifyTrigger = area ? PurifyTrigger.Area : status ? PurifyTrigger.Status : PurifyTrigger.Action;
        purifyAt = hit.Time + (area ? Delay(cfg.AoeMinMs, cfg.AoeMaxMs) :
            special ? cfg.SpecialDelay : Delay(cfg.PurifyMin, cfg.PurifyMax));
        purifyUntil = purifyAt + 800;
    }

    internal bool NeedGuard(PvpUnit self, IReadOnlyList<PvpUnit> enemies, PvpSurvival cfg, long now)
    {
        if (self.Guard || self.Has(1302) || self.Has(3021) || self.Has(1303) || self.Has(3039)) return false;
        if (self.Percent <= cfg.GuardHp || now >= guardAt && now < guardUntil) return true;
        uint airborne = 0;
        foreach (var e in enemies)
            if (e.Enemy && e.Live && cfg.GuardDragoon && e.Job == 22 && e.Has(3180) && e.Distance <= cfg.DragoonRange)
            {
                airborne = e.Id;
                break;
            }
        if (airborne != dragoon)
        {
            dragoon = airborne;
            dragoonAt = now + cfg.GuardDelay;
        }
        return dragoon != 0 && now >= dragoonAt;
    }

    private static int Delay(int min, int max)
    {
        min = Math.Clamp(min, 0, 5000);
        return Random.Shared.Next(min, Math.Clamp(max, min, 5000) + 1);
    }

    internal static bool ImmuneToControl(PvpUnit unit) =>
        unit.Guard || unit.Has(3248) || unit.Has(1303) || unit.Has(1320) || unit.Has(4096);

    private static bool FastPurify(PvpSurvival cfg, uint action) =>
        cfg.PurifyActions.Contains(action) && (action != 29081 || cfg.FastBlota) && (action != 41509 || cfg.FastReply);

    private bool TriggerEnabled(PvpSurvival cfg) => purifyTrigger switch
    {
        PurifyTrigger.Area => cfg.AoePurify && cfg.AreaActions.Contains(purifyEvent.Action),
        PurifyTrigger.Status => cfg.PrePurify && cfg.PurifyStatuses.Contains(purifyEvent.Status),
        _ => FastPurify(cfg, purifyEvent.Action),
    };

    internal bool NeedPurify(PvpUnit self, PvpSurvival cfg, long now, out bool canPrevent)
    {
        canPrevent = false;
        if (controls.Count > 0)
        {
            expired.Clear();
            foreach (var key in controls.Keys)
                if (!cfg.PurifyStatuses.Contains(key.Status) || !self.Has(key.Status, key.Source)) expired.Add(key);
            foreach (var key in expired) controls.Remove(key);
        }
        if (!cfg.Purify)
        {
            // Cancel predictions without forgetting cleanses for statuses that are still present.
            purifyUntil = 0;
            return false;
        }
        if (ImmuneToControl(self))
        {
            controls.Clear();
            purifyUntil = 0;
            return false;
        }

        if (now >= purifyUntil || !TriggerEnabled(cfg)) purifyUntil = 0;
        var needed = now >= purifyAt && now < purifyUntil;
        canPrevent = needed && purifyTrigger != PurifyTrigger.Action;
        foreach (var s in self.Statuses)
        {
            if (!cfg.PurifyStatuses.Contains(s.Id)) continue;
            var key = (s.Id, s.Source);
            if (!controls.TryGetValue(key, out var at))
                controls[key] = at = now + Delay(cfg.PurifyMin, cfg.PurifyMax);
            if (now >= at && now - at < 1500) needed = true;
        }
        return needed;
    }

    internal bool NeedHeal(PvpUnit self, PvpSurvival cfg, long now)
    {
        if (self.Mp < 2000 || self.Hp >= self.MaxHp || self.Guard && cfg.SkipHealGuard ||
            cfg.SkipHealWalking && self.Remaining(3039) * 1000 > cfg.HealAdvance) return false;
        if (cfg.HealOnNinja && now < healUntil) return true;
        if (cfg.HealByLoss)
        {
            if (self.MaxHp - self.Hp < cfg.MissingHp) return false;
            return !cfg.Defensives || !cfg.Overrides.TryGetValue(29711, out var rule) || !rule.Enabled ||
                   self.Percent < rule.Percent;
        }
        return self.Percent <= cfg.HealHp;
    }

    internal void Confirm(uint action)
    {
        if (action == 29054) guardUntil = 0;
        if (action == 29711) healUntil = 0;
        if (action is 29056 or 29400 or 29227 or 29536)
        {
            purifyUntil = 0;
            foreach (var key in controls.Keys) controls[key] = long.MaxValue;
        }
    }

    internal void Reset()
    {
        guardAt = guardUntil = purifyAt = purifyUntil = healUntil = dragoonAt = 0;
        controls.Clear();
        dragoon = 0;
        purifyTrigger = default;
        purifyEvent = default;
    }
}
