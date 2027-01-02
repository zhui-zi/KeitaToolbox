using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;

namespace KeitaToolbox;

internal sealed record PvpRotation(uint[] Emergency, uint[] Abilities, uint[] Weaponskills, uint[] Healing)
{
    internal IEnumerable<uint> Actions => Emergency.Concat(Abilities).Concat(Weaponskills).Concat(Healing).Distinct();

    internal bool Contains(uint id) => Emergency.AsSpan().Contains(id) || Abilities.AsSpan().Contains(id) ||
        Weaponskills.AsSpan().Contains(id) || Healing.AsSpan().Contains(id);

    internal PvpRotation Sorted(List<uint> order)
    {
        if (order.Count == 0) return this;
        uint[] Sort(uint[] group)
        {
            // A second pass spends a reserved charge only after the normal priorities fail.
            int Rank(int i) => group.AsSpan(0, i).Contains(group[i]) ? int.MaxValue :
                order.IndexOf(group[i]) is var rank && rank >= 0 ? rank : int.MaxValue;
            return Enumerable.Range(0, group.Length).OrderBy(Rank).Select(i => group[i]).ToArray();
        }
        return new(Sort(Emergency), Sort(Abilities), Sort(Weaponskills), Sort(Healing));
    }

    internal static bool Role(uint id) => id is >= 43243 and <= 43257 or 43291;
    internal static bool Moves(uint id) => id is 29079 or 29084 or 29092 or 29123 or 29229 or 29399
        or 29493 or 29494 or 29510 or 29532 or 29667 or 29707 or 39184;

    internal static bool RequiresSwap(uint id) => id is 29246 or 29247 or 29248 or 29254 or 41504 or 41505 or
        29489 or 29492 or 29495 or 41450 or 29503 or 29504 or 29506 or 29508 or 29510 or 29512 or 29514 or
        29707 or 41452 or 29543 or 29544 or 29548 or 29551 or 41456 or 29257 or 29526 or 29527 or 29528 or
        29531 or 41454 or 41455 or 41577 or 41500 or 29665 or 29666 or 29668 or 41482 or 39167 or
        >= 39169 and <= 39182 or 39186 or 29225 or 41499 or 29095 or 29103 or 29104 or
        >= 29107 and <= 29110 or 41442 or 42194 or 41476 or 41478;

    // Keep the default PvP rotations in priority order, including their conditional fallbacks.
    internal static readonly Dictionary<uint, PvpRotation> Jobs = new()
    {
        [19] = new([], [43243, 43245, 41431, 29066],
            [29071, 29072, 29073, 42194, 41430, 29062, 29061, 41428, 41429, 29060, 29059, 29058], []),
        [21] = new([], [41433, 43243, 43245, 29081, 29079, 29080],
            [29077, 41432, 29084, 29736, 29078, 29076, 29075, 29074], []),
        [32] = new([29093], [43243, 43245, 29094, 29092, 29091, 29095],
            [41437, 41436, 41435, 41434, 29087, 29086, 29085], []),
        [37] = new([], [29123, 29128, 43243, 43245, 29110, 29109, 29108, 29107, 41442],
            [29103, 29104, 29102, 41511, 29101, 29100, 29099, 29098], []),
        [24] = new([29227], [43257, 29228, 29229], [29226, 41499, 29223], [43255, 29225, 29224]),
        [28] = new([29716], [43257, 29234, 29236], [29233, 41501, 41500, 29231], [29237, 43255, 29232]),
        [33] = new([29254, 41504, 29247, 41508], [43257, 41503, 41505, 29248, 29246],
            [29253, 29244, 29242], [41504, 29254, 43255, 29243]),
        [40] = new([29264], [43257, 29262], [29260, 41658, 29259, 29258, 29256], [43255]),
        [20] = new([29483, 43246, 43247, 43248], [29481, 29483],
            [29478, 41448, 41509, 41446, 41445, 41444, 29477, 29476, 29475], []),
        [22] = new([43246, 43247, 43248], [29496, 29491, 29492, 29493],
            [29495, 29489, 41450, 29490, 41449, 29488, 29487, 29486], []),
        [30] = new([43246, 43247, 43248], [41451, 29511, 29507],
            [29503, 41452, 29510, 29707, 29504, 29506, 29512, 29505, 29502, 29501, 29500], []),
        [34] = new([43246, 43247, 43248, 29532], [29532, 41577, 29535, 29533, 29536],
            [41455, 41454, 29531, 29530, 29526, 29527, 29528, 29525, 29524, 29523], []),
        [39] = new([41457, 43246, 43247, 43248], [29548, 29549, 29547],
            [29554, 41458, 29544, 29543, 29546, 29545, 41456, 29540, 29539, 29538], []),
        [41] = new([39178, 39177, 39189, 43246, 43247, 43248], [39182, 39181, 39180, 39179, 39176, 39175, 39174],
            [39172, 39171, 39170, 39169, 39173, 39167, 39166, 39168, 39163, 39160, 39158, 39161, 39159, 39157, 39168], []),
        [23] = new([29400, 43250, 43249], [29399, 29395, 43251, 41467],
            [29393, 41464, 29392, 29394, 29393, 29391], []),
        [31] = new([43250, 43249], [29414, 29409, 29412, 43251],
            [41469, 41468, 29405, 29406, 29407, 29408, 29404, 29402], []),
        [38] = new([29431, 43250, 43249], [29428, 43251], [41472, 29421, 29422, 29420, 29417, 29416], [29429]),
        [25] = new([], [43254, 43291, 41510, 41476],
            [43252, 41480, 41481, 29651, 29655, 29658, 29663, 29657, 41473, 41474, 29654, 30897, 29653, 29649], []),
        [27] = new([], [43254, 43291, 41484, 41485, 41483, 29667],
            [43252, 29669, 29671, 29668, 29665, 29666, 29664], []),
        [35] = new([], [43254, 43291, 41493, 41494], [43252, 41495, 41492, 41491, 41490, 41489, 41488, 41487, 41486], []),
        [42] = new([], [43254, 43291, 39205, 39206, 39207, 39208, 39214, 39213],
            [43252, 39216, 39782, 39783, 39199, 39200, 39201, 39202, 39203, 39191], []),
    };

    internal static bool IgnoresGuard(uint id) => id is 43248 or 43251 or 29405 or 29490 or 29503 or 41457
        or 41430 or 41458 or 41488 or 41489 or 41490 or 29716 or >= 39174 and <= 39182;

    internal static bool Burst(uint id) => id is 43243 or 43246 or 43247 or 43249 or 43250 or 43252 or
        41494 or 29409 or 41469 or 29549 or 29546 or 29481 or 29491 or 29236 or 29253 or 29511 or 39189;

    internal static uint Button(uint id) => id switch
    {
        29059 or 29060 => 29058, 41428 or 41429 => 29061, 29072 or 29073 => 29071, 42194 => 41431,
        29075 or 29076 or 29078 => 29074, 29077 => 29081, 41432 => 29084, 29736 => 29082, 41433 => 29083,
        29086 or 29087 => 29085, 41434 or 41435 or 41436 => 29087, 29095 => 29094,
        29099 or 29100 or 29101 => 29098, 29103 or 29104 => 29102, 29107 or 29108 or 29109 or 29110 or 41442 => 29106,
        29225 => 29224, 41499 => 29223, 41500 => 29231, 29246 or 29247 or 29248 => 29245,
        29254 => 29253, 41504 or 41505 => 41503, 29257 => 29256, 29263 => 29262,
        29476 or 29477 or 41444 or 41445 or 41446 or 29478 => 29475,
        29483 => 29482, 29487 or 29488 or 29489 or 41449 or 41450 => 29486, 29492 => 29491, 29495 => 29494,
        29501 or 29502 or 29503 or 29510 or 29707 or 41452 => 29500, 29504 => 41451, 29506 => 29505,
        29508 => 29507, 29512 => 29511, 29514 => 29513, 29516 => 29515,
        29524 or 29525 or 29526 or 29527 or 29528 => 29523, 29531 => 29530, 41454 or 41455 => 29536, 41577 => 29533,
        29539 or 29540 or 29543 or 29544 or 41456 => 29538, 29548 => 29547, 29551 => 29550,
        41457 => 29549, 29554 or 41458 => 29553, 39186 => 39185,
        39158 or 39159 or 39160 or 39161 or 39163 => 39157,
        >= 39169 and <= 39172 => 39157, 39167 or 39173 => 39166, >= 39174 and <= 39182 => 39183,
        29392 => 29391, 29394 => 29393, 29406 or 29407 or 29408 => 29405, 41468 => 29402,
        29417 or 29418 or 29419 or 29420 or 41472 => 29416,
        29650 or 29651 or 30896 or 41473 => 29649, 29654 or 29655 or 30897 or 41474 => 29653,
        41476 or 41478 => 41475, 29665 or 29666 or 41482 => 29664, 29668 => 29667,
        41487 => 41486, 41489 or 41490 or 41491 => 41488, 41495 => 41494,
        >= 39192 and <= 39196 => 39191, >= 39200 and <= 39203 => 39204,
        >= 39205 and <= 39208 => 39209, 39214 => 39213, 39783 => 39782,
        _ => id,
    };
}

internal sealed partial class PvpCombat
{
    private static readonly PvpJobOptions DefaultJobOptions = new();
    private uint sortedJob;
    private uint[]? lastOrder;
    private PvpRotation? sorted;
    internal bool WaitingForNinja { get; private set; }

    private PvpRotation InPriorityOrder(PvpRotation rotation, PvpJobOptions options)
    {
        if (options.Priority.Count == 0) return rotation;
        if (sorted == null || sortedJob != Self.Job || !options.Priority.SequenceEqual(lastOrder!))
        {
            sortedJob = Self.Job;
            lastOrder = options.Priority.ToArray();
            sorted = rotation.Sorted(options.Priority);
        }
        return sorted;
    }

    internal PvpIntent? Rotate()
    {
        if (Mode == PvpRunMode.Off || WaitingForNinja || ActionLocked ||
            !PvpRotation.Jobs.TryGetValue(Self.Job, out var job)) return null;
        var options = Settings.Rotation.Jobs.GetValueOrDefault(Self.Job) ?? DefaultJobOptions;
        if (options.Disabled || Settings.Rotation.OnlyCombat && !InCombat) return null;
        job = InPriorityOrder(job, options);
        var ally = WoundedAlly(options);
        var target = Selected;
        if (target == null || !target.Available || !target.Enemy)
        {
            if (!InCombat) return null;
            var emergency = Self.Job switch
            {
                23 or 24 => Stage(job.Emergency, true, false, 0, Self, ally, options, true),
                19 when ally != null => Stage(job.Abilities, false, false, 0, Self, ally, options, true),
                _ => null,
            };
            return emergency ?? (ally != null ? Stage(job.Healing, false, true, 0, Self, ally, options) : null);
        }
        if (Self.Job == 30 && Self.Has(1316))
        {
            if (Settings.Rotation.Disabled.Contains(29503) || options.DisabledSkills.Contains(29503) || Adjust(29500) != 29503)
                return null;
            var strike = new PvpIntent(29503, target, "隐遁追击");
            if (Mode == PvpRunMode.Auto) return HoldGcd ? null : AutoHit(strike, Describe(29503));
            return target.Chiten && Settings.Targets.AvoidChiten ? null : Check(strike);
        }

        var gcd = HoldGcd ? null : Stage(job.Weaponskills, false, false, 0, target, ally, options);
        return Stage(job.Emergency, true, false, gcd?.Action ?? 0, target, ally, options)
            ?? (ally != null ? Stage(job.Healing, false, true, 0, target, ally, options) : null)
            ?? Stage(job.Abilities, false, false, gcd?.Action ?? 0, target, ally, options)
            ?? gcd;
    }

    private PvpUnit? WoundedAlly(PvpJobOptions options)
    {
        PvpUnit? best = null;
        if (Self.Job == 19)
        {
            if (!options.Guardian && !(options.HallowedGuardian && Self.Has(1302))) return null;
            foreach (var a in Allies)
                if (a.CanCover(Self.Id) && !a.Immune && (best == null || a.Percent < best.Percent)) best = a;
            return best;
        }
        foreach (var a in Allies)
            if (a.Available && (a.Id == Self.Id || a.Party && Settings.Rotation.HealAllies && options.HealAllies) &&
                a.Distance <= 30 && a.Percent < Settings.Rotation.HealPercent &&
                (best == null || a.Percent < best.Percent)) best = a;
        return best;
    }

    private PvpIntent? Stage(uint[] actions, bool emergency, bool healing, uint next, PvpUnit target,
        PvpUnit? injured, PvpJobOptions options, bool supportOnly = false)
    {
        var cfg = Settings.Rotation;
        PvpIntent? deferredShot = null;
        for (var i = 0; i < actions.Length; i++)
        {
            var row = actions[i];
            if (deferredShot != null && row is not (>= 29405 and <= 29408)) continue;
            var id = row;
            if (supportOnly && id is not (29066 or 29227 or 29400)) continue;
            var shortRangeOnly = PvpRotation.Moves(id) && !(cfg.Movement || options.AllowMovement || id == 29532 && options.Dash);
            if (cfg.Disabled.Contains(id) || options.DisabledSkills.Contains(id) || !cfg.Burst && PvpRotation.Burst(id) ||
                PvpRotation.Role(id) && (!cfg.RoleActions || !options.RoleActions) ||
                shortRangeOnly && id == 29399 ||
                PvpRotation.RequiresSwap(id) && Adjust(PvpRotation.Button(id)) != id) continue;
            var fallback = id is 39168 or 29393 && actions.AsSpan(0, i).Contains(id);
            if (!Condition(id, fallback, next, emergency, healing, target, injured, options)) continue;
            var actual = Adjust(id);
            if (actual != id)
            {
                // Some buttons are replacement chains with no separate priority row.
                if (actual == 0 || PvpRotation.Jobs[Self.Job].Contains(actual) || cfg.Disabled.Contains(actual) ||
                    options.DisabledSkills.Contains(actual) ||
                    PvpRotation.Button(actual) != id && !(id == 41464 && actual is 41465 or 41466 or 41964)) continue;
                id = actual;
            }
            var shape = Describe(id);
            if (shape.Id == 0 || shape.Gcd && HoldGcd || !shape.Gcd && !cfg.Abilities || shape.RequiresStillness && Moving ||
                shape.Ground && !GroundReady(id)) continue;
            var support = healing || id is 29093 or 29227 or 29400 or 29247 or 29066 or 29264 or 29431;
            var destination = shape.Hostile || shape.Ground && !support ? target : Self;
            if (id == 29066 || healing && (shape.Friendly || shape.Ground) || id == 29247)
            {
                if (injured == null || id == 29066 && !injured.CanCover(Self.Id)) continue;
                destination = injured;
            }
            if (id is 29227 or 29400)
            {
                var cleansable = Allies.Find(a => (a.Id == Self.Id ? !Settings.Survival.Purify : a.Party && options.Esuna) &&
                    a.Available && a.Distance <= 30 && !PvpThreats.ImmuneToControl(a) && a.HasAny(Settings.Survival.PurifyStatuses));
                if (cleansable == null) continue;
                destination = cleansable;
            }
            if (id is 29431 or 29264)
            {
                var partner = Partner(id == 29264);
                if (partner == null) continue;
                destination = partner;
            }

            var autoAim = Mode == PvpRunMode.Auto && shape.Hostile && !support && !shape.Ground;
            if (!autoAim && (shortRangeOnly && target.Distance > 5 || shape.Hostile && !support && !Attackable(target, id)))
                continue;
            var hostileArea = !support && shape.EnemyArea && !(id == 29483 && emergency);
            if (hostileArea && (cfg.Aoe == PvpAoeMode.Off || cfg.Aoe == PvpAoeMode.Cleave && !shape.Hostile)) continue;
            var minimum = hostileArea ? options.MinTargets.GetValueOrDefault(id, cfg.AoeCounts.GetValueOrDefault(id, 1)) : 0;
            var optimize = hostileArea && Mode != PvpRunMode.Manual && (shape.Ground || minimum > 1);
            Vector3? ground = shape.Ground ? shape.Range == 0 ? Self.Position : destination.Position : null;
            if (optimize)
            {
                var aim = PvpAoe.Solve(Self, Enemies, shape, minimum, 5, e => Attackable(e, id) && Visible(e),
                    plan => (!shortRangeOnly || plan.Target.Distance <= 5) &&
                        Ready(new(id, shape.Hostile ? plan.Target : destination, "职业循环", plan.Point)));
                if (aim == null) continue;
                if (shape.Hostile) destination = aim.Value.Target;
                ground = aim.Value.Point;
            }
            else if (!autoAim && hostileArea && !HitsEnough(shape, target, minimum)) continue;

            var move = new PvpIntent(id, destination, "职业循环", ground, Mode == PvpRunMode.Auto && destination.Enemy);
            var usable = autoAim && !optimize
                ? AutoHit(move, shape, shortRangeOnly, minimum,
                    e => Condition(row, fallback, next, emergency, healing, e, injured, options))
                : Check(move);
            if (usable == null) continue;

            // Analysis only defers a usable shot to a tool that passes the same rotation checks.
            if (id == 41468 && Self.Has(3158)) deferredShot = usable;
            else return usable;
        }
        return deferredShot;
    }

    private bool Attackable(PvpUnit e, uint id) => (!e.Guard || PvpRotation.IgnoresGuard(id)) &&
        (!e.Immune || Settings.Rotation.IgnoreImmune.Contains(Self.Job)) && (!Settings.Targets.AvoidChiten || !e.Chiten);

    private PvpIntent? AutoHit(PvpIntent move, PvpShape shape, bool shortRangeOnly = false, int minimum = 0,
        Func<PvpUnit, bool>? condition = null)
    {
        bool CanHit(PvpUnit e) => (!shortRangeOnly || e.Distance <= 5) &&
            (shape.Range <= 0 || e.Distance <= shape.Range + Self.Radius + e.Radius) && Attackable(e, move.Action) &&
            (minimum == 0 || HitsEnough(shape, e, minimum)) && Ready(move with { Target = e });

        if (shape.Id == 0) return null;
        if ((!Settings.Targets.LineOfSight || Visible(move.Target)) && CanHit(move.Target)) return move;
        if (Enemies.Count < 2 || Cooling(move.Action) && Charges(move.Action) == 0) return null;
        var other = SelectTarget(e => e.Id != move.Target.Id && (condition == null || condition(e)) && CanHit(e),
            PvpRotation.IgnoresGuard(move.Action));
        return other == null ? null : move with { Target = other };
    }

    private bool HitsEnough(PvpShape shape, PvpUnit target, int minimum)
    {
        var hits = 0;
        var origin = shape.FromSelf ? Self : target;
        foreach (var e in Enemies)
            if (e.Available && e.Enemy && MathF.Abs(e.Height - origin.Height) <= 5 && Attackable(e, shape.Id) &&
                PvpGeometry.Hits(target.Xz - Self.Xz, e.Xz - origin.Xz, shape.Type,
                    shape.Radius, shape.Width) && Visible(e) && ++hits >= minimum) return true;
        return false;
    }

    private PvpUnit? Partner(bool kardia)
    {
        PvpUnit? partner = null;
        var best = float.MaxValue;
        foreach (var a in Allies)
        {
            if (!a.Party || !a.Available || a.Id == Self.Id || a.Distance > 30 || a.Has(kardia ? 2872u : 2027u)) continue;
            var priority = kardia ? PvpJobs.Tank(a.Job) : !PvpJobs.Healer(a.Job) && !PvpJobs.Tank(a.Job);
            var score = a.Distance + (priority ? 0 : 100);
            if (score >= best) continue;
            best = score;
            partner = a;
        }
        return partner ?? (kardia ? Self : null);
    }

    private bool Condition(uint id, bool fallback, uint next, bool emergency, bool heal, PvpUnit e, PvpUnit? ally, PvpJobOptions o)
    {
        bool Has(uint status) => Self.Has(status);
        bool Near(float r) => Enemies.Exists(x => x.Available && x.Distance <= r + x.Radius + Self.Radius);
        bool Ends(uint status, float time = 2.5f) => Self.Remaining(status) is > 0 and var seconds && seconds <= time;
        int Stacks(uint status) => Self.Statuses.Find(x => x.Id == status).Stacks;

        if (id is >= 43243 and <= 43257 && !Has(id + 4483 - 43243)) return false;
        if (id == 43291 && !Has(4516)) return false;
        if (id is 29649 or 29650 or 29653 or 29654 or 30896 or 30897 or 41473 or 41474 && Has(3222)) return false;
        if (Self.Job == 37)
        {
            var roll = Adjust(29106) is 29108 or 29109 or 29110 or 41442;
            if (roll && id is 29102 or 29103 or 29104 or 41511) return false;
            if (id is 29098 or 29099 or 29100 or 29101 && (Adjust(29102) is 29103 or 29104 || Adjust(29106) == 29107))
                return false;
        }
        return id switch
        {
            43246 => Self.Percent < o.Bloodbath,
            43248 => !Settings.Finish.Smite && e.Percent <= o.Smite,
            43249 or 43250 => InCombat,
            43251 => !Settings.Finish.Eagle && !MchOwnsEagle,
            29061 => Has(2015),
            41428 => Has(4281),
            41429 => Has(4282),
            29066 => ally != null && ally.Id != Self.Id && (o.Guardian && ally.Percent <= o.GuardianHp ||
                Has(1302) && o.HallowedGuardian && ally.Percent <= o.HallowedHp),
            29071 => Has(3250),
            29077 => Has(4284),
            29078 => Has(1303),
            29736 => Has(1992),
            41432 => Has(4285),
            41433 => Has(4286),
            29093 => InCombat && Charges(29093) == 2 && !Has(1308),
            29094 => Near(5),
            29091 => !Has(3033) && (Has(3034) || Self.Hp > 12000 && Self.Percent > o.ShadowHp),
            41434 => Has(3033),
            41435 => Has(4288),
            41436 => Has(4289),
            41437 => Has(4290),
            29123 => !Has(3042),
            29128 => e.Percent <= o.ZoneHp,
            29234 => PreviousAction != id && e.Has(3089, Self.Id),
            29716 => e.Guard,
            29233 => Has(3094),
            41501 => Has(4327),
            29254 => Has(3104) && (heal || Ends(3104)),
            41504 => Has(4328) && (heal || Ends(4328)),
            41508 => Has(4332),
            29247 => ally != null,
            29253 => Near(20),
            29264 => !Has(2871),
            29258 => InCombat && !Has(3107) && !e.Has(3108, Self.Id),
            29483 => Has(3171) && (emergency ? o.EarthExpiry && Ends(3171) || Self.Percent <= o.Earth :
                o.EarthAttack && Near(5)),
            29481 => InCombat && Near(6) && !Has(3170),
            29492 => !Has(4302) && (Ends(3177, 2) || Ends(4404, 2) || e.Percent <= 50),
            29493 => o.Jump && Near(5),
            29503 => Has(1316),
            29507 or 29511 => !Has(1317),
            29504 => !Has(3193) && Has(1317),
            29506 => !Has(3194) && Has(1317),
            29510 => !Has(3195) && Has(1317),
            29512 => Ends(1317, 1) && !Has(3196),
            29532 => !Has(3201) && (emergency ? !Near(5) && o.Dash : next is 29523 or 29524 or 29525),
            29533 => Near(5) && !Has(1240),
            29535 => o.MineuchiAny || e.Has(3202, Self.Id),
            // Keep the button available to manual requests. Only Survive may predict incoming control.
            29536 => false,
            29526 or 29527 or 29528 => Has(3201),
            41457 => Ends(4308, 1),
            29543 or 29544 or 29548 => Has(2863),
            29549 => !Has(4308),
            29547 => !Has(2863),
            29554 => Has(2863) && (o.ImmediateCommunio || Stacks(2863) == 1 || Ends(2863)),
            41458 => !Settings.Finish.Reaper && Has(4309) && e.Percent < 25 && e.Percent <= o.Perfectio,
            29546 => Stacks(3204) > 3,
            39189 => Cooling(39168),
            39168 => fallback || Charges(id) > 1,
            29399 or 29395 => !Has(3137),
            29393 => fallback || !Has(3138),
            29392 => Has(3137),
            29394 => Has(3142),
            41467 => Has(4312),
            29431 => !Has(1823) && !Has(2026),
            41472 => Has(3160) && Has(4313),
            29422 => Near(6) && !Has(2048),
            29420 => Has(3160),
            29414 => next is >= 29405 and <= 29408 && !Has(3158),
            29409 => Has(3149),
            41468 => Has(3149) && Adjust(29402) == id,
            >= 29405 and <= 29408 => Has(id - 29405 + 3150) && Adjust(29405) == id,
            29404 => !Has(3149),
            41476 => InCombat,
            41480 => Has(4317) && (Has(3212) || Has(3213) || Has(3381)),
            41481 => Has(4317) && (Has(3214) || Has(3215) || Has(3382)),
            29651 or 29655 => Has(3222),
            29658 => Self.Percent < o.LowHp || Self.Percent > o.HighHp,
            29663 => Has(3223),
            29657 => Near(6),
            41473 => Has(3381),
            41474 => Has(3382),
            29654 => (o.PreferIce || Moving) && Has(3215),
            30897 => (o.PreferIce || Moving) && Has(3214),
            29653 => o.PreferIce || Moving || !Has(3212) && !Has(3213) && !Has(3381),
            41484 => Has(3228),
            41485 => Has(3229),
            41483 => !Has(3229) && !Has(3228) && !Has(4399),
            29667 => !Has(4400),
            41493 => Has(4321),
            41494 => next is 41492 or 41490 or 41491 && !Has(2282),
            41495 => Has(4322),
            41487 => Has(1393),
            41489 or 41490 or 41491 => Combo == id - 1,
            >= 39205 and <= 39208 => (o.FreeBurst || e.Percent <= o.BurstHp) && Has(id - 39205 + 4105),
            39214 => Moving && Has(4102),
            39213 => !Moving && !Has(4102),
            39216 => Has(4118),
            39782 => Has(4103),
            39783 => Has(4104),
            39199 => Has(4102),
            >= 39200 and <= 39203 => Has(id - 39200 + 4124),
            _ => true,
        };
    }
}
