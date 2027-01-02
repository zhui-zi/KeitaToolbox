using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;

namespace KeitaToolbox;

internal enum PvpDefenseKind { Shield, Mitigation, Heal }

internal readonly record struct PvpDefense(uint Action, uint Job, int DefaultHp, uint Buff, PvpDefenseKind Kind,
    bool DefaultOn = false)
{
    internal bool Applies(uint job) => Job switch
    {
        0 => true, 1 => PvpJobs.Tank(job), 2 => PvpJobs.Healer(job), _ => job == Job,
    };

    internal bool Enabled(PvpSurvival settings) => settings.Overrides.GetValueOrDefault(Action)?.Enabled ?? DefaultOn;
    internal int Percent(PvpSurvival settings, PvpJobOptions? options = null) =>
        settings.Overrides.GetValueOrDefault(Action)?.Percent ?? (Action == 39211 ? options?.Tempera ?? DefaultHp : DefaultHp);

    internal (bool Enabled, int Percent) Resolve(PvpSurvival settings, PvpJobOptions? options)
    {
        if (Action != 29711 && options != null && options.Defensives.TryGetValue(Action, out var hp))
        {
            if (options.DefenseEnabled.TryGetValue(Action, out var on)) return (on, hp);
            // Legacy per-job settings encoded disabled as a zero threshold.
            return (hp > 0, hp > 0 ? hp : Percent(settings, options));
        }
        return (Enabled(settings), Percent(settings, options));
    }

    internal void Set(PvpSettings settings, uint job, bool enabled, int percent)
    {
        if (Action == 29711)
        {
            settings.Survival.Overrides[Action] = new() { Enabled = enabled, Percent = Math.Clamp(percent, 50, 100) };
            return;
        }
        var options = settings.Rotation.For(job);
        options.Defensives[Action] = Math.Clamp(percent, 0, 100);
        options.DefenseEnabled[Action] = enabled;
    }

    internal bool Reset(PvpSettings settings, uint job)
    {
        var changed = settings.Survival.Overrides.Remove(Action);
        if (!settings.Rotation.Jobs.TryGetValue(job, out var options)) return changed;
        changed |= options.Defensives.Remove(Action);
        changed |= options.DefenseEnabled.Remove(Action);
        if (Action == 39211 && options.Tempera != DefaultHp)
        {
            options.Tempera = DefaultHp;
            changed = true;
        }
        return changed;
    }

    internal static readonly PvpDefense[] All =
    [
        new(29227, 24, 70, 3086, PvpDefenseKind.Shield),
        new(41478, 25, 70, 4316, PvpDefenseKind.Mitigation),
        new(39211, 42, 80, 4114, PvpDefenseKind.Shield),
        new(41496, 35, 60, 4320, PvpDefenseKind.Mitigation),
        new(29670, 27, 70, 3224, PvpDefenseKind.Shield),
        new(29552, 39, 70, 2861, PvpDefenseKind.Shield),
        new(39185, 41, 45, 4096, PvpDefenseKind.Mitigation),
        new(29093, 32, 70, 1308, PvpDefenseKind.Shield),
        new(29067, 19, 70, 3026, PvpDefenseKind.Shield),
        new(29082, 21, 65, 3031, PvpDefenseKind.Shield),
        new(29429, 38, 50, 0, PvpDefenseKind.Heal),
        new(43244, 1, 60, 1978, PvpDefenseKind.Mitigation),
        new(43256, 2, 70, 4481, PvpDefenseKind.Shield),
        new(29711, 0, 60, 0, PvpDefenseKind.Heal),
        new(41443, 37, 30, 4295, PvpDefenseKind.Mitigation, true),
        new(29482, 20, 80, 3171, PvpDefenseKind.Heal, true),
        new(41504, 33, 60, 0, PvpDefenseKind.Heal, true),
        new(29254, 33, 60, 0, PvpDefenseKind.Heal, true),
        new(29508, 30, 50, 0, PvpDefenseKind.Heal, true),
        new(41438, 32, 60, 0, PvpDefenseKind.Heal, true),
    ];

    internal static ReadOnlySpan<uint> Shields(uint job) => job switch
    {
        19 => [29067], 21 => [29082], 32 => [29093], 24 => [29227, 43256],
        28 => [29232, 43256], 33 or 40 => [43256], 39 => [29552], 41 => [39185], 27 => [29670],
        35 => [41496], 42 => [39211], 25 => [29657], _ => [],
    };
}

internal sealed partial class PvpCombat
{
    internal readonly List<PvpUnit> Enemies = new(48), Allies = new(24);
    internal readonly Dictionary<uint, PvpUnit> Units = new(72);
    internal readonly PvpThreats Threats = new();
    internal readonly Dictionary<uint, long> LastSamuraiLb = [];
    internal readonly Dictionary<uint, int> Incoming = [];
    internal PvpSettings Settings = new();
    internal PvpUnit Self = new();
    internal MchArena Arena { get; set; }
    internal PvpDuty Duty { get; set; }
    internal PvpRunMode Mode;
    internal uint Current { get; set; }
    internal uint PreviousAction { get; set; }
    internal uint Combo { get; set; }
    internal long Now { get; set; }
    internal long AliveSince { get; set; }
    internal bool Moving { get; set; }
    internal bool InCombat { get; set; }
    internal bool MchOwnsLb { get; set; }
    internal bool MchOwnsEagle { get; set; }
    internal bool InLimitBreak { get; set; }
    internal Func<uint, PvpShape> Describe = _ => default;
    internal Func<uint, uint> Adjust = id => id;
    internal Func<uint, int> Charges = _ => 0;
    internal Func<PvpIntent, bool> Ready = _ => false;
    internal Func<PvpUnit, bool> Visible = _ => true;
    internal Func<uint, bool> Cooling = _ => false;
    internal Func<uint, bool> GroundReady = _ => true;
    internal PvpUnit? Selected;
    private readonly PvpNinjaDelay ninjaDelay = new();
    private readonly Dictionary<uint, long> reacted = [];
    private const int SmiteWindowMs = 500;
    private long defensiveAt;
    private long? smiteFrom, lastZantetsuken, chainRequestAt, lastSmite;
    private uint chainTarget, shieldSource;
    private bool shieldUsed;

    internal void ClearFrame()
    {
        Enemies.Clear();
        Allies.Clear();
        Units.Clear();
        Incoming.Clear();
        Selected = null;
    }

    internal void ClearLife()
    {
        WaitingForNinja = false;
        Threats.Reset();
        ninjaDelay.Clear();
        reacted.Clear();
        defensiveAt = AliveSince = 0;
        smiteFrom = lastZantetsuken = chainRequestAt = lastSmite = null;
        shieldUsed = false;
        PreviousAction = chainTarget = shieldSource = 0;
    }

    internal void Reset()
    {
        ClearLife();
        ClearFrame();
        LastSamuraiLb.Clear();
        Mode = PvpRunMode.Off;
        Self = new();
    }

    internal void ObserveZantetsuken(PvpEvent hit)
    {
        // Delayed damage repeats the action ID with a zero source sequence.
        if (hit is { Primary: true, Action: 29537 } && hit.SourceSequence != 0 &&
            Units.TryGetValue(hit.Caster, out var caster) && caster.Player && caster.Enemy && caster.Job == 34)
            LastSamuraiLb[hit.Caster] = hit.Time;
    }

    internal void ObserveOwn(PvpEvent hit)
    {
        if (!hit.Primary || hit.Caster != Self.Id) return;
        PreviousAction = hit.Action;
        if (hit.Action == 43248)
        {
            lastSmite = hit.Time;
            smiteFrom = null;
            return;
        }
        if (hit.Action != 29537 || Self.Job != 34 || !Settings.Finish.ChainSmite ||
            hit.Time - lastZantetsuken < 2000) return;
        lastZantetsuken = hit.Time;
        var ourCast = hit.Time - chainRequestAt is >= 0 and <= PvpLimitBreak.ConfirmationMs;
        if (ourCast && lastSmite >= chainRequestAt || Now - hit.Time >= SmiteWindowMs) return;
        if (!ourCast) chainTarget = hit.Target;
        smiteFrom = ourCast ? Math.Max(smiteFrom ?? 0, hit.Time) : hit.Time;
    }

    internal void Committed(PvpIntent move) => Committed(move.Snapshot(Now), Now);

    internal void Committed(PvpActionSnapshot move, long readyAt)
    {
        PreviousAction = move.Action;
        if (move.Action is not (29400 or 29227) || move.Target == Self.Id)
            Threats.Confirm(move.Action);
        if (move.Action == 29537 && Settings.Finish.ChainSmite)
        {
            chainRequestAt = move.Time;
            chainTarget = move.Target;
            smiteFrom = lastSmite >= move.Time ? null : Math.Max(move.Time, readyAt);
        }
        if (move.Action == 43248) { smiteFrom = null; lastSmite = move.Time; }
        if (move.Action is 29515 or 29516) ninjaDelay.Clear();
        if (move.Defense) defensiveAt = move.Time + Settings.Rotation.DefenceInterval;
        if (move.Reason == "崩破护盾") shieldUsed = true;
        if (move.Reason == "减益反制") reacted[move.Target] = move.Time + Settings.Survival.Reapply * 1000L;
    }

    internal PvpUnit? SelectTarget(Func<PvpUnit, bool>? reachable = null, bool allowGuard = true)
    {
        var cfg = Settings.Targets;
        if (Mode == PvpRunMode.Manual)
            return Units.GetValueOrDefault(Current) is { Available: true, Enemy: true } e ? e : null;
        var radius = cfg.Enabled ? cfg.Range : PvpJobs.Melee(Self.Job) ? 20 : 25;
        var ignore = Settings.Rotation.IgnoreImmune.Contains(Self.Job);
        var best = PvpSelection.Best(Enemies, cfg, Current, radius, cfg.Enabled, ignore,
            cfg.LineOfSight ? Visible : null, Self, reachable: reachable);
        if (best != null || cfg.Enabled || Mode == PvpRunMode.Off || !allowGuard) return best;
        return PvpSelection.Best(Enemies, cfg, Current, radius, false, ignore,
            cfg.LineOfSight ? Visible : null, Self, true, reachable);
    }

    internal bool GuardLocked => Settings.Survival.LockGuard && Self.Guard;
    internal bool ActionLocked => GuardLocked || Self.Has(4096) || Self.Has(3162);
    internal bool HoldGcd => Arena != MchArena.Training && Settings.Survival is { HoldGcd: true, Recuperate: true } s &&
        Self.EffectivePercent < 50 && Threats.NeedHeal(Self, s, Now);

    private PvpIntent? Check(PvpIntent move) => Ready(move) ? move : null;

    internal PvpIntent? Survive()
    {
        var s = Settings.Survival;
        if (GuardLocked) return null;
        if (Threats.NeedPurify(Self, s, Now, out var canPrevent))
        {
            var controlled = Self.HasAny(s.PurifyStatuses);
            var cleanse = Self.Job switch
            {
                23 when controlled => 29400u,
                24 when controlled => 29227u,
                34 when !controlled && canPrevent && Adjust(29536) == 29536 => 29536u,
                _ => 0u,
            };
            if (Mode != PvpRunMode.Off && cleanse != 0)
            {
                if (!Settings.Rotation.Disabled.Contains(cleanse) &&
                    Settings.Rotation.Jobs.GetValueOrDefault(Self.Job)?.DisabledSkills.Contains(cleanse) != true &&
                    Check(new(cleanse, Self, "职业净化")) is { } clear)
                    return clear;
            }
            if (Check(new(29056, Self, "净化")) is { } purify) return purify;
        }
        if (s.Guardian && Self.Job == 19 && Protect(s) is { } protect) return protect;
        if (s.Shields && Shield(s) is { } shield) return shield;
        if (s.Defensives && Self.Job == 37 && Defense(s, true) is { } heart) return heart;
        if (s.Guard && Threats.NeedGuard(Self, Enemies, s, Now) && Check(new(29054, Self, "防御")) is { } guard)
            return guard;
        if (s.Recuperate && Threats.NeedHeal(Self, s, Now) && Check(new(29711, Self, "自愈")) is { } heal)
            return heal;
        if (s.Defensives && Defense(s, false) is { } personal) return personal;
        if (s.Elixir && !Moving && Now - AliveSince > 5000 && (Self.Percent <= s.ElixirHp ||
            s.ElixirMp > 0 && Self.MaxMp > 0 && Self.Mp * 100L <= Self.MaxMp * (long)s.ElixirMp) &&
            (Self.Has(1301) || !Enemies.Exists(e => e.Available && e.Distance <= 25)) &&
            Check(new(29055, Self, "军用圣灵药")) is { } elixir) return elixir;
        if (s.Counter && Self.Job == 25)
            foreach (var e in Enemies)
            {
                if (!e.Player || !e.Available || e.Immune || s.SkipGuarded && e.Guard ||
                    reacted.GetValueOrDefault(e.Id) > Now || e.Distance > s.CounterRange ||
                    !s.CounterJobs.Contains(e.Job) && !e.HasAny(s.CounterStatuses)) continue;
                foreach (var id in s.Responses)
                    if (Check(new(id, e, "减益反制")) is { } counter) return counter;
            }
        return null;
    }

    private PvpIntent? Shield(PvpSurvival s)
    {
        var source = Self.Statuses.Find(status => status.Id == 3202).Source;
        if (source != shieldSource)
        {
            shieldUsed = false;
            shieldSource = source;
        }
        if (source == 0 || shieldUsed || Self.EffectiveHp > Self.MaxHp || Self.Has(1301) || Self.Has(1302)) return null;
        foreach (var id in PvpDefense.Shields(Self.Job))
            if (!s.DisabledShields.Contains(id) && Check(new(id, Self, "崩破护盾", Defense: true)) is { } move)
                return move;
        return null;
    }

    private PvpIntent? Protect(PvpSurvival s)
    {
        PvpUnit? best = null;
        foreach (var ally in Allies)
        {
            if (!ally.CanCover(Self.Id) || ally.Immune ||
                ally.EffectiveHp > ally.MaxHp || s.ListedOnly && !s.Protected.Contains(ally.Name, StringComparer.OrdinalIgnoreCase))
                continue;
            foreach (var status in ally.Statuses)
            {
                if (status.Id != 3202 || !Units.TryGetValue(status.Source, out var sam) || sam.Job != 34 ||
                    !sam.Enemy || !sam.Live || Vector3.Distance(sam.Position, ally.Position) > s.SamuraiRange ||
                    s.TrackGauge && LastSamuraiLb.TryGetValue(sam.Id, out var last) && Now - last < 60000) continue;
                if ((best == null || ally.Percent < best.Percent) && Ready(new(29066, ally, "崩破卫护"))) best = ally;
            }
        }
        return best == null ? null : new PvpIntent(29066, best, "崩破卫护");
    }

    private PvpIntent? Defense(PvpSurvival s, bool heart)
    {
        if (Now < defensiveAt || Self.Has(1302) || Self.Has(3039) || Self.Has(1316)) return null;
        var options = Settings.Rotation.Jobs.GetValueOrDefault(Self.Job);
        foreach (var row in PvpDefense.All)
        {
            var (enabled, percent) = row.Resolve(s, options);
            if (heart != (row.Action == 41443) || row.Action == 29711 || !row.Applies(Self.Job) ||
                !enabled || (heart || row.Action == 39211 ? Self.Percent > percent : Self.Percent >= percent) ||
                row.Action == 29429 && Self.Has(3162) || row.Action == 29482 && !InCombat ||
                row.Action == 41438 && !Enemies.Exists(e => e.Available && e.Distance <= 6)) continue;
            var active = false;
            foreach (var other in PvpDefense.All)
                if (other.Applies(Self.Job) && other.Kind == row.Kind && other.Buff != 0 && other.Resolve(s, options).Enabled &&
                    Self.Has(other.Buff, other.Action is 41443 or 29093 or 29227 ? Self.Id : 0))
                {
                    active = true;
                    break;
                }
            if (active) continue;
            if (Check(new(row.Action, Self, "职业减伤与回复", Defense: true)) is { } move) return move;
        }
        return null;
    }

    internal PvpIntent? Sprint() => Settings.Survival.Sprint && !Self.Has(1342) &&
        (!InCombat || Settings.Survival.SprintWithoutTarget && Current == 0) && !ActionLocked
            ? Check(new(29057, Self, "冲刺")) : null;

    internal PvpIntent? Finish()
    {
        WaitingForNinja = false;
        var f = Settings.Finish;
        if (ActionLocked) return null;
        if (Self.Job == 34 && f.ChainSmite && smiteFrom is { } start && Now - start is >= 0 and < SmiteWindowMs &&
            Units.TryGetValue(chainTarget, out var chained) && chained.Available &&
            chained.Enemy && !chained.Immune && chained.Distance <= 10 &&
            Check(new(43248, chained, "斩铁剑追击")) is { } follow) return follow;
        if (Self.Job == 34 && f.Samurai != PvpSamurai.Off)
        {
            var aim = PvpSelection.Samurai(Self, Enemies, f, e => Ready(new(29537, e, "斩铁剑")));
            if (aim is { } plan)
                return new(29537, plan.Target, "斩铁剑", Select: f.SelectSamurai, Limit: true, Hits: plan.Hits);
        }
        if (Self.Job == 30 && f.Ninja)
        {
            var id = Self.Has(3192) || Adjust(29515) == 29516 ? 29516u : 29515u;
            var best = Lowest(id, e => PvpSelection.CanNinja(e, f, Current));
            if (ninjaDelay.Ready(best, Now, f.Delay))
                return new(id, best!, "星遁天诛", Select: f.SelectNinja, Limit: true, Hits: 1);
            if (best != null)
            {
                WaitingForNinja = true;
                return null;
            }
        }
        else ninjaDelay.Clear();
        if (Self.Job == 39 && f.Reaper && Self.Has(4309) && Lowest(41458, e =>
                e.Distance <= f.ReaperRange && e.Percent <= f.ReaperHp && e.Percent < 25 &&
                (!f.ExcludeProtected || !e.Immune)) is { } perfectio) return new(41458, perfectio, "完人");
        if (f.Smite && Self.Has(4488) && (!f.PauseDuringLb || !InLimitBreak) &&
            Lowest(43248, e => PvpSelection.CanFinish(Self, e, 43248, f, Arena, Incoming.GetValueOrDefault(e.Id))) is { } smite)
            return new(43248, smite, "猛击");
        if (f.Eagle && Self.Job is 23 or 31 or 38 && Self.Has(4491) &&
            Lowest(43251, e => PvpSelection.CanFinish(Self, e, 43251, f, Arena)) is { } eagle)
            return new(43251, eagle, "锐眼追击");
        if (Self.Job == 31 && f.Marksman &&
            Lowest(29415, e => PvpSelection.CanFinish(Self, e, 29415, f, Arena)) is { } marksman)
            return new(29415, marksman, "魔弹射手", Limit: true, Hits: 1);
        return null;
    }

    private PvpUnit? Lowest(uint action, Func<PvpUnit, bool> filter)
    {
        PvpUnit? best = null;
        foreach (var e in Enemies)
            if (e.Player && e.Enemy && e.Available && (best == null || e.Percent < best.Percent) && filter(e) &&
                Ready(new(action, e, "斩杀"))) best = e;
        return best;
    }

    internal PvpIntent? Limit(IEnumerable<uint> actions)
    {
        var cfg = Settings.Limit;
        var f = Settings.Finish;
        if (ActionLocked || !cfg.Allowed(Duty, Self.Job) || Self.Job == 30 && f.Ninja ||
            Self.Job == 34 && f.Samurai != PvpSamurai.Off || Self.Job == 31 && (f.Marksman || MchOwnsLb)) return null;
        foreach (var id in actions)
        {
            var shape = Describe(id);
            if (shape.Id == 0 || shape.Ground && !GroundReady(id)) continue;
            var aim = PvpLimitBreak.Decide(Self, Enemies, Allies, shape, cfg, Current,
                e => Ready(new(id, e, "极限技", shape.Ground ? shape.Range <= 0 ? Self.Position : e.Position : null)));
            if (aim is { } plan && Check(new(id, plan.Target, "极限技", plan.Point, plan.Target.Enemy, true,
                    true, plan.Hits)) is { } move) return move;
        }
        return null;
    }
}
