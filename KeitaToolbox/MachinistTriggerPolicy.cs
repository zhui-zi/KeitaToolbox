using System;
using System.Collections.Generic;

namespace KeitaToolbox;

public enum MchSkill : uint
{
    EagleEye = 43251,
    Drill = 29405,
    Bioblaster = 29406,
    AirAnchor = 29407,
    ChainSaw = 29408,
    Scattergun = 29404,
    FullMetal = 41469,
    BlazingShot = 41468,
    BlastCharge = 29402,
    Analysis = 29414,
    Marksman = 29415,
}

[Serializable]
public sealed class MachinistTriggerSettings
{
    public bool Enabled { get; set; }
    public bool ShowPanel { get; set; }
    public bool AutoTarget { get; set; }
    public bool PredictAllies { get; set; } = true;
    public bool FastScan { get; set; }
    public bool ShowLogs { get; set; }
    public bool SaveLogs { get; set; }
    public int MaxAttacks { get; set; } = 2;
    public int Margin { get; set; }
    public int CreditPercent { get; set; } = 70;
    public float HorizonSeconds { get; set; } = 2.5f;
    public float AlliedHorizonSeconds { get; set; } = 1.5f;
    public HashSet<MchSkill> DisabledSkills { get; set; } = new();

    internal bool Sanitize()
    {
        var changed = DisabledSkills == null;
        DisabledSkills ??= new();
        var old = (MaxAttacks, Margin, CreditPercent, HorizonSeconds, AlliedHorizonSeconds);
        MaxAttacks = Math.Clamp(MaxAttacks, 1, 3);
        Margin = Math.Clamp(Margin, 0, 10000);
        CreditPercent = Math.Clamp(CreditPercent, 0, 100);
        HorizonSeconds = float.IsFinite(HorizonSeconds) ? Math.Clamp(HorizonSeconds, 0.5f, 5) : 2.5f;
        AlliedHorizonSeconds = float.IsFinite(AlliedHorizonSeconds) ? Math.Clamp(AlliedHorizonSeconds, 0.1f, 3) : 1.5f;
        return changed || old != (MaxAttacks, Margin, CreditPercent, HorizonSeconds, AlliedHorizonSeconds);
    }
}

internal enum MchArena { Training, Crystal, Frontline, RivalWings }

internal readonly record struct MchCandidate(
    MchSkill Skill, int ReadyMs = 0, int ExpiresMs = int.MaxValue, float Range = float.MaxValue, int Impact = 0);

internal readonly record struct MchIncoming(int ImpactMs, int Damage);

internal readonly record struct MchTarget(
    int Hp, int MaxHp, int ShieldPercent, uint Job, MchArena Arena,
    decimal Multiplier = 1, int BattleHigh = 0, bool Guarded = false, bool Invulnerable = false,
    bool Isolated = false, int AnalysisMs = 0, int LossPerSecond = 0,
    bool LbStable = false, int RecentHeal = 0, MchBonuses Bonuses = default)
{
    internal int Shield => ShieldPercent == 0 ? 0 : (MaxHp * (ShieldPercent + 1) + 99) / 100;
    internal bool Ranged => Job is 23 or 24 or 25 or 27 or 28 or 31 or 33 or 35 or 38 or 40 or 42;
}

internal readonly record struct MchPlan(
    MchSkill First, MchSkill? Second, MchSkill? Third, int Count, int AnalysisBefore,
    int WaitMs, int HitMs, int Damage, int Required, int Regen, int AlliedCredit, bool Ranged)
{
    internal MchSkill Next => AnalysisBefore == 1 ? MchSkill.Analysis : First;
    internal bool IsLimitBreak => First == MchSkill.Marksman;

    internal bool BetterThan(MchPlan other, bool follow = false, bool otherFollow = false)
    {
        if (IsLimitBreak != other.IsLimitBreak)
            return !IsLimitBreak;
        if (IsLimitBreak && Ranged != other.Ranged)
            return Ranged;
        if ((WaitMs == 0) != (other.WaitMs == 0))
            return WaitMs == 0;
        if (follow != otherFollow)
            return follow;
        if (HitMs != other.HitMs)
            return HitMs < other.HitMs;
        if (Count != other.Count)
            return Count < other.Count;
        if (First != other.First && (First == MchSkill.EagleEye || other.First == MchSkill.EagleEye))
            return First == MchSkill.EagleEye;
        return Damage - Required > other.Damage - other.Required;
    }
}

internal static class MachinistTriggerPolicy
{
    internal const int AnalysisDelayMs = 760;

    internal static bool IsTool(MchSkill skill) => skill is
        MchSkill.Drill or MchSkill.Bioblaster or MchSkill.AirAnchor or MchSkill.ChainSaw;

    internal static decimal JobModifier(MchArena arena, uint job) => arena switch
    {
        MchArena.Frontline => job switch
        {
            19 or 30 or 35 => 0.55m,
            21 or 22 or 39 => 0.50m,
            32 => 0.60m,
            37 or 20 or 34 or 41 => 0.45m,
            23 or 31 or 25 or 27 or 42 or 28 => 0.70m,
            38 or 40 => 0.65m,
            24 or 33 => 0.75m,
            _ => 0,
        },
        MchArena.RivalWings => job is 19 or 21 or 32 or 37 or 20 or 22 or 30 or 34 or 39 or 41 ? 0.8m : 0.9m,
        _ => 1,
    };

    // Estimated request-to-HP delays include cast time and the server HP update.
    internal static int ImpactMs(MchSkill skill) => skill switch
    {
        MchSkill.EagleEye or MchSkill.Bioblaster => 760,
        MchSkill.Drill => 1210,
        MchSkill.AirAnchor => 1250,
        MchSkill.ChainSaw => 990,
        MchSkill.Scattergun => 1070,
        MchSkill.FullMetal => 1120,
        MchSkill.BlazingShot => 940,
        MchSkill.BlastCharge => 2040,
        MchSkill.Marksman => 1430,
        _ => 0,
    };

    internal static int Potency(MchSkill skill, bool analyzed, bool isolated) => skill switch
    {
        MchSkill.EagleEye or MchSkill.ChainSaw => 12000,
        MchSkill.Drill => analyzed ? 20000 : 10000,
        MchSkill.Bioblaster => analyzed ? 6000 : 4000,
        MchSkill.AirAnchor => analyzed ? 12000 : 8000,
        MchSkill.Scattergun => isolated ? 20000 : 10000,
        MchSkill.FullMetal => 15000,
        MchSkill.BlazingShot => 8000,
        MchSkill.BlastCharge => 6000,
        MchSkill.Marksman => 40000,
        _ => 0,
    };

    internal static int Regen(int battleHigh, int hitMs) =>
        (1110 + 111 * Math.Clamp(battleHigh, 0, 5)) * ((hitMs + 2999) / 3000);

    internal static MchPlan? Select(MachinistTriggerSettings settings, in MchTarget target,
        ReadOnlySpan<MchCandidate> skills, ReadOnlySpan<MchIncoming> incoming = default)
    {
        if (!settings.Enabled || target.Invulnerable || target.Hp <= 0 || target.Hp > target.MaxHp ||
            target.MaxHp > 10_000_000 || target.ShieldPercent is < 0 or > 100 ||
            target.Multiplier is <= 0 or > 10 || JobModifier(target.Arena, target.Job) == 0)
            return null;

        var analysisReady = -1;
        if (!settings.DisabledSkills.Contains(MchSkill.Analysis) && target.AnalysisMs <= 0)
            foreach (var skill in skills)
                if (skill.Skill == MchSkill.Analysis)
                    analysisReady = skill.ReadyMs;

        MchPlan? best = null;
        Explore(settings, target, skills, incoming, analysisReady, default, 0, 0, ref best);
        return best;
    }

    private static void Explore(MachinistTriggerSettings settings, in MchTarget target,
        ReadOnlySpan<MchCandidate> skills, ReadOnlySpan<MchIncoming> incoming,
        int analysisReady, in MchPlan prefix, int gcdReady, int preparationMs, ref MchPlan? best)
    {
        foreach (var action in skills)
        {
            var skill = action.Skill;
            if (skill == MchSkill.Analysis || settings.DisabledSkills.Contains(skill) ||
                target.Guarded && skill is not (MchSkill.EagleEye or MchSkill.Drill) ||
                IsTool(skill) && (IsTool(prefix.First) || prefix.Second is { } second && IsTool(second)) ||
                prefix.Count > 0 && (skill == prefix.First || skill == prefix.Second) && skill != MchSkill.BlazingShot)
                continue;

            var lb = skill == MchSkill.Marksman;
            var training = target.Arena == MchArena.Training;
            if (lb && (prefix.Count > 0 || !training && (!target.LbStable || !target.Ranged && target.Hp * 3 > target.MaxHp)))
                continue;

            var gcd = skill != MchSkill.EagleEye && !lb;
            var start = Math.Max(prefix.HitMs, Math.Max(action.ReadyMs, gcd ? gcdReady : 0));
            var canPrepare = skill == MchSkill.Drill && analysisReady >= 0;
            for (var variant = 0; variant <= (canPrepare ? 1 : 0); variant++)
            {
                var prepare = variant == 1;
                var prepStart = Math.Max(Math.Max(prefix.HitMs, analysisReady), start - AnalysisDelayMs);
                var fire = prepare ? Math.Max(start, prepStart + AnalysisDelayMs) : start;
                var hit = fire + (action.Impact > 0 ? action.Impact : ImpactMs(skill));
                var prep = preparationMs + Math.Min(AnalysisDelayMs, fire - start);
                if (fire >= action.ExpiresMs || hit - prep > settings.HorizonSeconds * 1000 ||
                    skill == MchSkill.BlastCharge && (prefix.First == MchSkill.FullMetal || prefix.Second == MchSkill.FullMetal))
                    continue;

                var analyzed = prepare || target.AnalysisMs > fire + 100;
                var potency = Potency(skill, analyzed, target.Isolated);
                var multiplier = target.Multiplier * JobModifier(target.Arena, target.Job);
                var damage = prefix.Damage + (int)(potency * multiplier * target.Bonuses.At(hit));
                var regen = training ? 0 : Regen(target.BattleHigh, hit);
                var hp = target.Hp + target.Shield;
                long risk = 0;
                if (!training && (settings.PredictAllies || lb))
                {
                    var window = Math.Min(hit, (int)(settings.AlliedHorizonSeconds * 1000));
                    foreach (var cast in incoming)
                        if (cast.ImpactMs <= window)
                            risk += cast.Damage;
                    // Recent losses and ongoing casts can describe the same attackers.
                    risk = Math.Max(risk, (long)target.LossPerSecond * window / 1000);
                    if (risk >= hp - prefix.Damage)
                        continue;
                }
                var credit = lb ? 0 : (int)(risk * settings.CreditPercent / 100);
                var required = hp + regen + settings.Margin - credit + (lb ? target.RecentHeal : 0);
                var plan = new MchPlan(
                    prefix.Count == 0 ? skill : prefix.First,
                    prefix.Count == 1 ? skill : prefix.Second,
                    prefix.Count == 2 ? skill : null,
                    prefix.Count + 1, prepare ? prefix.Count + 1 : prefix.AnalysisBefore,
                    prefix.Count == 0 ? (prepare ? prepStart : fire) : prefix.WaitMs,
                    hit, damage, required, regen, credit, target.Ranged);
                if (damage >= required)
                {
                    if (best == null || plan.BetterThan(best.Value))
                        best = plan;
                    break;
                }
                if (lb || plan.Count >= settings.MaxAttacks || plan.Count >= 3)
                    continue;
                var nextGcd = gcd ? fire + (skill == MchSkill.BlazingShot ? 1500 : 2500) : gcdReady;
                Explore(settings, target, skills, incoming, analysisReady, plan, nextGcd, prep, ref best);
            }
        }
    }
}
