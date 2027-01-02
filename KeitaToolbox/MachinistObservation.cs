using System;
using System.Collections.Generic;

namespace KeitaToolbox;

internal struct MchBonuses
{
    internal int Bravery, Embolden, March, Fantasia, Expedience, ChainSaw, Rampage;

    internal readonly decimal At(int impactMs)
    {
        var multiplier = 1m;
        if (Bravery > impactMs) multiplier *= 1.25m;
        if (Embolden > impactMs) multiplier *= 1.08m;
        if (March > impactMs) multiplier *= 1.05m;
        if (Fantasia > impactMs) multiplier *= 1.10m;
        if (Expedience > impactMs) multiplier *= 1.10m;
        if (ChainSaw > impactMs) multiplier *= 1.20m;
        if (Rampage > impactMs) multiplier *= 1.25m;
        return multiplier;
    }
}

internal struct MchEffects()
{
    internal MchBonuses Bonuses;
    internal decimal Dealt = 1;
    internal decimal Taken = 1;
    internal int BattleHigh;
    internal bool Guarded;
    internal bool Chiten;
    internal bool Invulnerable;
    internal bool Mesotes;
    internal bool HasPain;
    internal bool EagleEye;
    internal MchSkill Tool;
    internal int AnalysisMs;
    internal int OverheatMs;
    private HashSet<uint>? roarSources, duelSources;

    internal readonly decimal Against(uint id) =>
        Dealt * (roarSources?.Contains(id) == true ? 0.5m : 1m) * (duelSources?.Contains(id) == true ? 0.85m : 1m);

    internal readonly MchBonuses WithTarget(in MchEffects target) => Bonuses with
    {
        ChainSaw = target.Bonuses.ChainSaw,
        Rampage = target.Bonuses.Rampage,
    };

    internal void Add(uint id, int remainingMs, int stacks, uint source, MchArena arena)
    {
        // A newly applied Overheat can report its 5 s duration (up to 10 s when extended) with a negative sign.
        if (id == 3149 && remainingMs is >= -10000 and <= -5000) remainingMs = -remainingMs;
        remainingMs = Math.Max(0, remainingMs);
        if (id is 3139 or 3145 && remainingMs == 0) remainingMs = int.MaxValue;
        switch (id)
        {
            case 394 or 895 or 1301 or 1302 or 2413 or 3039 or 3180 or 4352: Invulnerable = true; break;
            case 3119: Mesotes = true; break;
            case 3120: HasPain = true; break;
            case 3054 or 3673: Guarded = true; break;
            case 1240: Chiten = true; break;
            case 4491: EagleEye = true; break;
            case 3149: OverheatMs = Math.Max(OverheatMs, remainingMs); break;
            case >= 3150 and <= 3153: Tool = (MchSkill)((uint)MchSkill.Drill + id - 3150); break;
            case 3158: AnalysisMs = Math.Max(AnalysisMs, remainingMs); break;
            case 3179 when source != 0: (roarSources ??= []).Add(source); break;
            case 3242 when source != 0: (duelSources ??= []).Add(source); break;
            case 4479: Bonuses.Bravery = Math.Max(Bonuses.Bravery, remainingMs); break;
            case 2282: Bonuses.Embolden = Math.Max(Bonuses.Embolden, remainingMs); break;
            case 3139: Bonuses.March = Math.Max(Bonuses.March, remainingMs); break;
            case 3145: Bonuses.Fantasia = Math.Max(Bonuses.Fantasia, remainingMs); break;
            case 3093: Bonuses.Expedience = Math.Max(Bonuses.Expedience, remainingMs); break;
            case 3154: Bonuses.ChainSaw = Math.Max(Bonuses.ChainSaw, remainingMs); break;
            case 4476: Bonuses.Rampage = Math.Max(Bonuses.Rampage, remainingMs); break;
            case >= 2131 and <= 2135 when arena == MchArena.Frontline:
                BattleHigh = (int)id - 2130;
                Dealt *= 1 + BattleHigh / 10m;
                break;
            case 1465 when arena == MchArena.RivalWings: Dealt *= 1 + Math.Clamp(stacks, 0, 20) * 0.02m; break;
            case 1730 when arena == MchArena.RivalWings: Dealt *= 1.4m; break;
        }

        Dealt *= id switch
        {
            4480 or 4333 => 0.67m,
            3256 => 0.9m,
            3106 => 1 - Math.Clamp(stacks, 1, 3) * 0.1m,
            _ => 1,
        };
        Taken *= id switch
        {
            1978 or 4096 or 4320 => 0.5m,
            3210 or 1240 => 0.67m,
            2178 or 3052 or 3162 or 4117 or 4479 or 3224 => 0.75m,
            3037 or 4316 or 2052 => 0.8m,
            3188 or 4304 or 5531 => 0.85m,
            1452 or 3088 or 1415 or 4295 => 0.9m,
            2282 => 0.92m,
            _ => 1,
        };
    }
}

internal sealed class MchObservation
{
    private readonly Queue<(long Time, int Loss)> losses = new();
    private MchTarget previous;
    private long stableSince;
    private long lastLoss;
    private readonly Queue<(long Until, int Amount)> heals = new();

    internal long LastSeen { get; private set; }

    internal MchTarget Observe(in MchTarget target, long now, bool ownHit)
    {
        var drop = previous.Hp - target.Hp;
        var fresh = previous.MaxHp != target.MaxHp || previous.Job != target.Job || now - LastSeen > 500;
        var protectionChanged = previous.Guarded != target.Guarded ||
            previous.Invulnerable != target.Invulnerable || previous.Multiplier != target.Multiplier ||
            previous.ShieldPercent != target.ShieldPercent;
        if (fresh || protectionChanged || drop < 0 || ownHit)
        {
            losses.Clear();
            stableSince = now;
            if (fresh) heals.Clear();
            else if (drop < 0) heals.Enqueue((now + 1500, -drop));
        }
        else if (drop > 0)
        {
            if (now - lastLoss > 550)
                losses.Clear();
            lastLoss = now;
            if (drop >= target.MaxHp / 5)
                stableSince = now;
            losses.Enqueue((now, drop));
        }

        while (losses.TryPeek(out var first) && now - first.Time > 1200)
            losses.Dequeue();
        var rate = 0;
        if (now - lastLoss > 550)
            losses.Clear();
        if (losses.Count >= 2)
        {
            var total = 0;
            foreach (var loss in losses)
                total += loss.Loss;
            rate = (int)(total * 1000L / Math.Max(800, now - losses.Peek().Time));
        }
        while (heals.TryPeek(out var heal) && now >= heal.Until) heals.Dequeue();
        var recentHeal = 0;
        foreach (var item in heals) recentHeal = Math.Max(recentHeal, item.Amount);
        previous = target;
        LastSeen = now;
        return target with
        {
            LossPerSecond = rate,
            LbStable = now - stableSince >= 400,
            RecentHeal = recentHeal,
        };
    }
}

internal readonly record struct MchRequest(uint Target, MchSkill Skill, long Sent, int Hp, int Shield, int Impact,
    long Confirmed = 0)
{
    internal MchRequest Observe(uint action, uint target, long time) =>
        Confirmed == 0 && action == (uint)Skill && time >= Sent && time - Sent <= 10000 &&
        (Skill == MchSkill.Analysis || target == Target) ? this with { Confirmed = time } : this;

    internal bool Waiting(in MchTarget current, long now)
    {
        var elapsed = now - Sent;
        if (Skill == MchSkill.Analysis) return current.AnalysisMs <= 0 && elapsed < 1600;
        var changed = current.Hp < Hp || current.ShieldPercent < Shield;
        var deadline = Math.Max(Impact + 450, Math.Min(Impact + 900, Confirmed - Sent + 450));
        return elapsed < Impact - 180 || !changed && elapsed < deadline;
    }
}

internal sealed class MchImpactTiming
{
    private readonly Dictionary<MchSkill, Queue<int>> samples = [];
    private readonly Dictionary<MchSkill, int> estimates = [];

    internal int Estimate(MchSkill skill) => estimates.GetValueOrDefault(skill, MachinistTriggerPolicy.ImpactMs(skill));

    internal void Record(in MchRequest request, in MchTarget observed, long now)
    {
        if (request.Skill == MchSkill.Analysis || request.Confirmed == 0 || request.Confirmed > now ||
            observed.Hp >= request.Hp && observed.ShieldPercent >= request.Shield) return;
        // Reject changes outside the expected impact window, including unrelated early damage.
        var elapsed = now - request.Sent;
        var baseline = MachinistTriggerPolicy.ImpactMs(request.Skill);
        if (elapsed < baseline - 180 || elapsed > baseline + 450) return;
        if (!samples.TryGetValue(request.Skill, out var times)) samples[request.Skill] = times = new(32);
        if (times.Count == 32) times.Dequeue();
        times.Enqueue((int)elapsed);
        if (times.Count < 3) return;
        var sorted = times.ToArray();
        Array.Sort(sorted);
        estimates[request.Skill] = sorted[sorted.Length / 2];
    }
}

internal struct MchReservation
{
    private long until, seen;

    internal bool Reserve(long now, int waitMs)
    {
        if (waitMs > 1200) return false;
        if (until == 0 || now - seen >= 700) until = now + 1200;
        seen = now;
        return now < until;
    }
}
