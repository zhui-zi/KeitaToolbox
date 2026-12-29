using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;

namespace KeitaToolbox;

public enum PvpLbMode { Offensive, Defensive, Utility }
public enum PvpLbSource { Preset, User }
public enum PvpThreshold { Percent, Absolute }

[Serializable]
public sealed class PvpLbRule
{
    public PvpLbMode Mode;
    public PvpLbSource Source;
    public PvpThreshold EnemyHpMode;
    public float EnemyHpPercent = 30;
    public int EnemyHpAbsolute = 7000;
    public int MinEnemiesInAoe = 1;
    public float AllyHpPercent = 50;
    public int AllyCountNear = 2;
    public float AllyRadiusYalms = 15;
    public int EnemyCountNear = 1;
    public float EnemyRadiusYalms = 20;

    internal PvpLbRule Copy() => (PvpLbRule)MemberwiseClone();

    internal bool Below(PvpUnit unit) => EnemyHpMode == PvpThreshold.Absolute
        ? unit.EffectiveHp < EnemyHpAbsolute : unit.EffectivePercent < EnemyHpPercent;

    internal void Normalize()
    {
        if (!Enum.IsDefined(Mode)) Mode = PvpLbMode.Offensive;
        if (!Enum.IsDefined(EnemyHpMode)) EnemyHpMode = PvpThreshold.Percent;
        EnemyHpPercent = PvpSettings.Clamp(EnemyHpPercent, 1, 100, 30);
        EnemyHpAbsolute = Math.Clamp(EnemyHpAbsolute, 1, 250000);
        MinEnemiesInAoe = Math.Clamp(MinEnemiesInAoe, 1, 48);
        AllyHpPercent = PvpSettings.Clamp(AllyHpPercent, 1, 100, 50);
        AllyCountNear = Math.Clamp(AllyCountNear, 0, 24);
        EnemyCountNear = Math.Clamp(EnemyCountNear, 0, 48);
        AllyRadiusYalms = PvpSettings.Clamp(AllyRadiusYalms, 1, 60, 15);
        EnemyRadiusYalms = PvpSettings.Clamp(EnemyRadiusYalms, 1, 60, 20);
    }
}

[Serializable]
public sealed class PvpLbSettings
{
    public bool Enabled, Sound, Chat, Hud, Locked, AcceptPresets;
    public bool AutoTarget = true, SkipDoomed = true, SkipGuard = true, SkipImmune = true;
    public float Range = 30;
    public int SoundId = 7, PresetVersion = 2;
    public PvpDuty Duties = PvpDuty.All;
    public PvpLbRule Global = new();
    [Newtonsoft.Json.JsonProperty(ObjectCreationHandling = Newtonsoft.Json.ObjectCreationHandling.Replace)]
    public Dictionary<uint, PvpLbRule> Rules = Presets();
    public HashSet<uint> ExcludedJobs = [];
    public List<string> Blocklist = [];
    public int Uses, Defeated, Affected;
    public bool OptimizeKnight, OptimizeWarrior, ManualOptimization;
    public int KnightMode = 2, WarriorMode = 2, Minimum = 2;
    public bool PreferPhoenix;

    internal PvpLbRule For(uint job) => Rules.GetValueOrDefault(job) ?? Global;
    internal bool Allowed(PvpDuty duty, uint job) => Enabled && (Duties & duty) != 0 && !ExcludedJobs.Contains(job);
    internal uint DirectionAction(uint job) => job switch
    {
        21 when OptimizeWarrior => 29083,
        32 when OptimizeKnight => 29097,
        _ => 0,
    };

    internal static Dictionary<uint, PvpLbRule> Presets()
    {
        static PvpLbRule Attack(int hp) => new() { EnemyHpMode = PvpThreshold.Absolute, EnemyHpAbsolute = hp };
        static PvpLbRule Protect(int percent, int allyRange, int count, int range) => new()
        {
            Mode = PvpLbMode.Defensive, AllyHpPercent = percent, AllyRadiusYalms = allyRange,
            EnemyCountNear = count, EnemyRadiusYalms = range,
        };
        static PvpLbRule Support(int allies, int range, int allyRange = 20) => new()
        {
            Mode = PvpLbMode.Utility, AllyCountNear = allies, AllyRadiusYalms = allyRange,
            EnemyCountNear = 2, EnemyRadiusYalms = range,
        };
        return new()
        {
            [31] = Attack(33500), [34] = Attack(20000), [32] = Attack(18000), [20] = Attack(18000),
            [27] = Attack(16500), [22] = Attack(16000), [24] = Attack(15000), [41] = Attack(12500),
            [30] = new() { EnemyHpPercent = 48 },
            [19] = Protect(60, 15, 2, 15), [40] = Protect(65, 12, 2, 15), [42] = Protect(70, 15, 2, 15),
            [28] = Protect(70, 20, 1, 25), [35] = Protect(70, 15, 2, 20),
            [33] = Support(2, 20), [23] = Support(2, 25, 25), [21] = Support(1, 12),
            [37] = Support(1, 8), [25] = Support(1, 20), [38] = Support(1, 12), [39] = Support(1, 10),
        };
    }

    internal bool Apply(Dictionary<uint, PvpLbRule> rules, int version)
    {
        if (rules.Count == 0 || rules.Any(pair => !PvpJobs.All.Contains(pair.Key) || pair.Value == null)) return false;
        foreach (var (job, rule) in rules)
        {
            if (Rules.GetValueOrDefault(job)?.Source == PvpLbSource.User) continue;
            var copy = rule.Copy();
            copy.Normalize();
            copy.Source = PvpLbSource.Preset;
            Rules[job] = copy;
        }
        PresetVersion = version;
        return true;
    }

    internal void Normalize()
    {
        Global ??= new();
        Global.Normalize();
        Rules ??= Presets();
        foreach (var (job, rule) in Rules.ToArray())
            if (rule == null || !PvpJobs.All.Contains(job)) Rules.Remove(job);
            else rule.Normalize();
        Blocklist ??= [];
        Blocklist.RemoveAll(string.IsNullOrWhiteSpace);
        ExcludedJobs ??= [];
        Range = PvpSettings.Clamp(Range, 1, 60, 30);
        SoundId = Math.Clamp(SoundId, 1, 16);
        Duties &= PvpDuty.All;
        Minimum = Math.Clamp(Minimum, 1, 48);
        KnightMode = Math.Clamp(KnightMode, 0, 2);
        WarriorMode = Math.Clamp(WarriorMode, 0, 2);
    }
}

internal readonly record struct PvpShape(uint Id, int Type, float Range, float Radius, float Width,
    bool Ground = false, bool Hostile = true, bool Friendly = false, bool Gcd = false, bool Cast = false,
    bool CanSelf = false, bool Limit = false)
{
    internal bool SelfArea => !Hostile && Range <= 0 && Radius > 0;
    internal bool FromSelf => SelfArea || Ground && Range <= 0 || Type is 3 or 4 or 12 or 13;
    internal bool RequiresStillness => Cast && Id is not (29391 or 29402);
    internal bool Aoe => Radius > 0 && Type != 1;
    internal bool EnemyArea => Aoe && (Hostile || Ground && Id is not (29237 or 29266 or 29267 or 29513) ||
        Id is 29080 or 29097 or 29130 or 29131 or 29253 or 29422 or 29432 or 29469 or 29481 or 29483 or
            29496 or 29498 or 29499 or 29514 or 29526 or 29527 or 29528 or 29553 or 29657 or 29736 or
            41433 or 41438 or 41442 or 41505 or 41511 or 43243 or 43257);
}

internal readonly record struct PvpAim(PvpUnit Target, int Hits, Vector3? Point = null);

internal sealed class PvpGaugeTimer
{
    private readonly Queue<(long At, float Value)> readings = new(16);
    private long lastGain, lastSample;
    private float previous;
    internal bool Available { get; private set; }
    internal bool Measured { get; private set; }
    internal int Seconds { get; private set; }

    internal void Observe(long now, uint job, float value, bool available)
    {
        Available = available && float.IsFinite(value) && value is >= 0 and <= 1;
        Measured = false;
        if (!Available || value < previous || value >= 1 || now < lastSample ||
            now - lastGain > 5000 || value - previous > 0.16f)
        {
            readings.Clear();
            previous = Available ? value : 0;
            lastGain = lastSample = now;
        }
        Seconds = 0;
        if (!Available || value >= 1) return;
        if (value > previous)
        {
            lastGain = now;
            if (readings.Count == 0 || now - lastSample >= 900)
            {
                readings.Enqueue((now, value));
                lastSample = now;
            }
        }
        previous = value;
        while (readings.TryPeek(out var first) && lastGain - first.At > 12000) readings.Dequeue();
        var rate = 1f / PvpLimitBreak.Seconds(job);
        if (readings.TryPeek(out var start) && lastGain - start.At >= 5000)
        {
            var observed = (value - start.Value) * 1000 / (lastGain - start.At);
            if (observed >= rate * 0.25f && observed <= rate * 4)
            {
                rate = observed;
                Measured = true;
            }
        }
        Seconds = Math.Max(1, (int)MathF.Ceiling((1 - value) / rate - 0.0001f));
    }

    internal void Clear() => Observe(0, 0, 0, false);
}

internal static class PvpLimitBreak
{
    internal const int ConfirmationMs = 2500;

    internal static PvpActionSnapshot? Confirm(ref PvpActionSnapshot? pending, uint player, PvpEvent hit)
    {
        // A local recast can start even when the server rejects the action.
        if (pending is not { Limit: true } sent || !hit.Primary || hit.Caster != player ||
            hit.Action != sent.Action || hit.Time - sent.Time is < 0 or > ConfirmationMs ||
            sent.Action == (uint)MchSkill.Marksman && hit.Target != sent.Target) return null;
        pending = null;
        return sent;
    }

    internal static int Seconds(uint job) => job switch
    {
        19 => 135, 34 or 23 or 40 => 120, 32 or 33 or 42 => 105, 20 => 75,
        37 or 24 or 25 or 39 => 60, _ => 90,
    };

    internal static PvpAim? Decide(PvpUnit self, IReadOnlyList<PvpUnit> enemies, IReadOnlyList<PvpUnit> allies,
        PvpShape shape, PvpLbSettings cfg, uint current, Func<PvpUnit, bool>? reachable = null,
        bool explicitDirection = false)
    {
        // Sky High starts the sequence. Its landing action has a ten-yalm radius.
        if (shape.Id == 29497) shape = shape with { Type = 2, Radius = 10, Range = 0, Hostile = false };
        var rule = cfg.For(self.Job);
        var offense = rule.Mode == PvpLbMode.Offensive && !explicitDirection;
        var manual = offense && !cfg.AutoTarget;
        var scan = offense ? cfg.Range : MathF.Max(cfg.Range, MathF.Max(rule.AllyRadiusYalms, rule.EnemyRadiusYalms));
        var piercesGuard = shape.Id is 29083 or 29485 or 29515 or 29516 or 29537;
        bool Hittable(PvpUnit e) => e.Available && e.Enemy && (piercesGuard || !cfg.SkipGuard || !e.Guard) &&
            (!cfg.SkipImmune || !e.Immune);
        bool Eligible(PvpUnit e) => Hittable(e) && (manual || e.Distance <= scan) &&
            (!offense || rule.Below(e)) && (manual || !cfg.SkipDoomed || !e.Doomed) &&
            !cfg.Blocklist.Contains(e.Name, StringComparer.OrdinalIgnoreCase);

        var optimize = cfg.DirectionAction(self.Job) == shape.Id;
        if (!offense && !explicitDirection)
        {
            var foes = 0;
            foreach (var e in enemies)
                if (e.Enemy && e.Available && e.Distance <= rule.EnemyRadiusYalms) foes++;
            if (foes < rule.EnemyCountNear) return null;
            var friends = 0;
            foreach (var a in allies)
                if (!a.Enemy && a.Available && a.Distance <= rule.AllyRadiusYalms &&
                    (rule.Mode == PvpLbMode.Utility || a.EffectivePercent < rule.AllyHpPercent)) friends++;
            if (friends < rule.AllyCountNear) return null;
            if ((!shape.Hostile || shape.CanSelf) && !optimize)
                return new PvpAim(self, 0, shape.Ground ? self.Position : null);
        }

        var maximum = MathF.Min(cfg.Range, shape.SelfArea ? shape.Radius : shape.Range > 0 ? shape.Range : cfg.Range);
        var fixedFacing = shape.Id == 29097 && !optimize;
        var mode = self.Job == 32 ? cfg.KnightMode : cfg.WarriorMode;
        var need = optimize ? cfg.Minimum : shape.Aoe && !manual ? rule.MinEnemiesInAoe : 1;
        PvpUnit? best = null;
        var most = 0;
        foreach (var e in enemies)
        {
            if (manual && e.Id != current || !Eligible(e) || e.Distance > maximum ||
                reachable != null && !reachable(e)) continue;
            if (shape.FromSelf && MathF.Abs(e.Height - self.Height) > 5) continue;
            var aim = fixedFacing ? self.Forward : e.Xz - self.Xz;
            if (fixedFacing && !PvpGeometry.Hits(aim, e.Xz - self.Xz, shape.Type, shape.Radius, shape.Width, true)) continue;
            if (optimize && (mode == 0 && e.Id != current || mode == 1 && Vector2.Dot(aim, self.Forward) < 0))
                continue;
            var hits = 1;
            if (shape.Aoe && (!manual || optimize))
            {
                hits = 0;
                var origin = shape.FromSelf ? self : e;
                foreach (var other in enemies)
                {
                    if (MathF.Abs(other.Height - origin.Height) > 5 ||
                        (optimize ? !Hittable(other) || other.Immune : !Eligible(other))) continue;
                    if (PvpGeometry.Hits(aim, other.Xz - origin.Xz, shape.Type, shape.Radius, shape.Width, shape.Id == 29097))
                        hits++;
                }
            }
            if (hits < need || hits < most || hits == most && best != null && best.EffectiveHp <= e.EffectiveHp) continue;
            best = e;
            most = hits;
        }
        return best == null ? null : new PvpAim(best, most,
            shape.Ground ? shape.Range <= 0 ? self.Position : best.Position : null);
    }
}
