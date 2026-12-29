using System.Numerics;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Newtonsoft.Json;
using static KeitaToolbox.CoreChecks.PvpTestData;

namespace KeitaToolbox.CoreChecks;

[TestClass]
public sealed class PvpIntegrationTests
{
    [TestMethod]
    public void LimitBreakNeedsAnOwnEffectAndOnlyCountsOncePerRequest()
    {
        var move = new PvpIntent(29415, Actor(2), "魔弹射手", Limit: true).Snapshot(1000);
        PvpActionSnapshot? pending = move;
        var hit = new PvpEvent(1, 2, 29415, 1146, SourceSequence: 42);
        foreach (var unrelated in new[] { hit with { Caster = 3 }, hit with { Target = 4 },
                     hit with { Action = 29402 }, hit with { Primary = false },
                     hit with { Time = 999 }, hit with { Time = 3501 } })
        {
            Assert.IsNull(PvpLimitBreak.Confirm(ref pending, 1, unrelated));
            Assert.AreEqual(move, pending);
        }
        Assert.AreEqual(move, PvpLimitBreak.Confirm(ref pending, 1, hit));
        Assert.IsNull(PvpLimitBreak.Confirm(ref pending, 1, hit with { Time = 2480, SourceSequence = 0 }));
        Assert.IsNull(pending);
    }

    [TestMethod]
    public void FailedRequestsDoNotBorrowALaterLimitBreakEffect()
    {
        var move = new PvpIntent(29415, Actor(2), "魔弹射手", Limit: true);
        var confirmed = 0;
        var hit = new PvpEvent(1, 2, 29415, 39761);
        foreach (var time in new[] { 11002, 11509, 12020, 14891, 39583 })
        {
            PvpActionSnapshot? pending = move.Snapshot(time);
            if (PvpLimitBreak.Confirm(ref pending, 1, hit) != null) confirmed++;
        }
        Assert.AreEqual(1, confirmed);
        PvpActionSnapshot? area = new PvpIntent(29097, Actor(2), "夜昏", Limit: true, Hits: 3).Snapshot(40000);
        var result = PvpLimitBreak.Confirm(ref area, 1, new PvpEvent(1, 1, 29097, 40100));
        Assert.AreEqual(3, result?.Hits);
    }

    [TestMethod]
    public void GaugeEstimateAdaptsToChargeRateAndResetsOnLossOrUnavailableData()
    {
        var timer = new PvpGaugeTimer();
        timer.Observe(10000, 34, 0.25f, true);
        Assert.IsFalse(timer.Measured);
        Assert.AreEqual(90, timer.Seconds);
        timer.Observe(13000, 34, 0.3f, true);
        timer.Observe(16000, 34, 0.35f, true);
        timer.Observe(19000, 34, 0.4f, true);
        Assert.IsTrue(timer.Measured);
        Assert.AreEqual(36, timer.Seconds);
        timer.Observe(19500, 34, 0.4f, true);
        Assert.AreEqual(36, timer.Seconds);
        timer.Observe(20000, 34, 0.8f, true);
        Assert.IsFalse(timer.Measured);
        Assert.AreEqual(24, timer.Seconds);
        timer.Observe(21000, 34, 1, true);
        Assert.AreEqual(0, timer.Seconds);
        timer.Observe(22000, 34, 0, true);
        Assert.AreEqual(120, timer.Seconds);
        Assert.IsFalse(timer.Measured);
        timer.Observe(23000, 34, 0, false);
        Assert.IsFalse(timer.Available);
        Assert.AreEqual(0, timer.Seconds);
    }

    [TestMethod]
    public void SynchronizationGateOnlyChecksListedSkillsAndUniquePartyMembers()
    {
        var friend = Actor(3, 31, enemy: false);
        var b = Battle(31, friend);
        var a = b.Settings.Assist;
        a.Sync = a.Host = a.HostGate = true;
        var blocked = false;
        bool Ready(uint id) => a.HostReady(id, b.Self.Id, b.Allies, Vector3.Zero, (_, _) => !blocked);
        Assert.IsFalse(a.ManualGate);
        Assert.IsTrue(Ready(29415));
        a.Members.Add(friend.Name);
        Assert.IsTrue(Ready(29405));
        Assert.IsFalse(Ready(29415));
        friend.Party = true;
        Assert.IsTrue(Ready(29415));
        blocked = true;
        Assert.IsFalse(Ready(29415));
        a.CheckMirror = false;
        Assert.IsTrue(Ready(29415));
        friend.Targetable = false;
        Assert.IsFalse(Ready(29415));
        friend.Targetable = true;
        var other = Actor(4, 31, enemy: false);
        other.Name = friend.Name;
        other.Alliance = true;
        b.Allies.Add(other);
        Assert.IsFalse(Ready(29415));
        a.HostGate = false;
        Assert.IsTrue(Ready(29415));
    }

    [TestMethod]
    public void ManualDirectionIsOptInAndUsesLiveActionIds()
    {
        var l = new PvpLbSettings();
        Assert.IsFalse(l.ManualOptimization);
        Assert.AreEqual(0u, l.DirectionAction(21));
        Assert.AreEqual(0u, l.DirectionAction(32));
        l.OptimizeKnight = true;
        Assert.AreEqual(29097u, l.DirectionAction(32));
        Assert.AreEqual(0u, l.DirectionAction(21));
        l.OptimizeWarrior = true;
        Assert.AreEqual(29083u, l.DirectionAction(21));
        Assert.AreEqual(0u, l.DirectionAction(34));
        var b = Battle(21, Actor(2, z: 6), Actor(3, z: 7), Actor(4, z: -4));
        var shape = new PvpShape(29083, 3, 12, 12, 0);
        var result = PvpLimitBreak.Decide(b.Self, b.Enemies, b.Allies, shape, l, 4, explicitDirection: true);
        Assert.AreEqual(2, result?.Hits);
        l.WarriorMode = 0;
        Assert.IsNull(PvpLimitBreak.Decide(b.Self, b.Enemies, b.Allies, shape, l, 4, explicitDirection: true));
        l.WarriorMode = 1;
        b.Self.Rotation = MathF.PI;
        Assert.IsNull(PvpLimitBreak.Decide(b.Self, b.Enemies, b.Allies, shape, l, 2, explicitDirection: true));
    }

    [TestMethod]
    public void LegacyBooleanPercentAndSeparateAbsoluteValuesAreMigrated()
    {
        var old = """
        {
          "$type":"KeitaToolbox.PvpSettings, KeitaToolbox",
          "Enabled":true,
          "Finish":{"$type":"KeitaToolbox.PvpFinishSettings, KeitaToolbox",
            "Smite":true,"SmitePercent":false,"SmiteHp":27,"SmiteAbsolute":12340,"Samurai":true,"Multi":true},
          "Survival":{"GuardActions":[29415],"Guard":true,"Cover":true,"CoverNames":"One, Two","Recover":true},
          "Limits":{},
          "Limit":{"Jobs":{"31":{"Style":1,"Percent":false,"Absolute":31800},"19":{"Style":2,"AllyHp":55}},
            "Edited":[31]},
          "Rotation":{"Enabled":true,"Mode":2,"Aoe":true,"Jobs":{"34":{"CleanseAlly":true,"DashEngage":true,
            "MinTargets":{"29530":3},"DisabledSkills":[29532]}}},
          "Radar":{"EnemyColor":4283585781,"PartyColor":4294954584,"Mini":true,"Opacity":40,"Focus":true},
          "Targets":{"ExcludedNames":"Test,Example"},
          "Marks":{"Rear":{"Mode":1,"Text":"{count}"},"Samurai":true,"Share":false},
          "Sync":{"Map":{"29415":29415},"OffsetCm":120,"Followers":"One;Two"}
        }
        """;
        var c = JsonConvert.DeserializeObject<PvpSettings>(old)!;
        Assert.AreEqual(2, c.Schema);
        Assert.IsFalse(c.Finish.SmitePercentage);
        Assert.AreEqual(27, c.Finish.SmitePercent);
        Assert.AreEqual(12340, c.Finish.SmiteHp);
        Assert.AreEqual(PvpSamurai.Multi, c.Finish.Samurai);
        Assert.IsTrue(c.Survival.Guardian && c.Survival.Recuperate && c.Survival.ListedOnly);
        Assert.AreEqual(2, c.Survival.Protected.Count);
        Assert.IsTrue(c.Display.Mini.Enabled && c.Display.Focus);
        Assert.AreEqual(0.4f, c.Display.Occluded, 0.001f);
        Assert.AreEqual(PvpRunMode.Manual, c.Rotation.Mode);
        Assert.AreEqual(PvpAoeMode.Full, c.Rotation.Aoe);
        Assert.IsTrue(c.Rotation.For(34).Dash);
        Assert.AreEqual(3, c.Rotation.For(34).MinTargets[29530]);
        Assert.AreEqual(PvpLbSource.User, c.Limit.For(31).Source);
        Assert.AreEqual(31800, c.Limit.For(31).EnemyHpAbsolute);
        Assert.AreEqual(PvpLbMode.Defensive, c.Limit.For(19).Mode);
        Assert.IsTrue(c.Marks.Chiten && c.Marks.LocalOnly && c.Marks.Rear.Speak);
        Assert.AreEqual(1.2f, c.Assist.HeightOffset);
        Assert.AreEqual(2, c.Assist.Members.Count);
        Assert.IsTrue(c.Assist.Actions.SetEquals([29415u]));
        Assert.AreEqual(2, c.Targets.ExcludedNames.Count);
        var second = JsonConvert.DeserializeObject<PvpSettings>(JsonConvert.SerializeObject(c))!;
        Assert.AreEqual(c.Finish.SmitePercent, second.Finish.SmitePercent);
        Assert.AreEqual(c.Limit.For(31).EnemyHpAbsolute, second.Limit.For(31).EnemyHpAbsolute);
    }

    [TestMethod]
    public void LegacyMasterOffNeverEnablesUnattendedCombat()
    {
        var c = JsonConvert.DeserializeObject<PvpSettings>("""
        {"Enabled":false,"Rotation":{"Enabled":true,"Mode":1,"Aoe":false,"Defensives":true},
         "Targets":{"Enabled":true},"Survival":{"Recover":true,"Shield":true,"Counter":true},
         "Marks":{"Samurai":true,"DarkKnight":{"Mode":3}},"Limit":{"Enabled":true},
         "Finish":{"SmitePercent":true,"SmiteHp":25,"SmiteAbsolute":10000,"Samurai":true,"Smite":true},
         "Sync":{"Enabled":true},"Radar":{"World":true,"Mini":true,"Dancer":true}}
        """)!;
        Assert.IsFalse(c.Finish.Active || c.Limit.Enabled || c.Assist.Sync || c.Display.Active ||
            c.Marks.Active || c.Survival.Active || c.Targets.Enabled);
        Assert.AreEqual(PvpRunMode.Off, c.Rotation.Mode);
        Assert.AreEqual(PvpAoeMode.Off, c.Rotation.Aoe);
    }

    [TestMethod]
    public void LimitRulesUseEffectiveHpStrictlyAndBlockDoomedAndExcludedEnemies()
    {
        var first = Actor(2, hp: 9400);
        var second = Actor(3, hp: 5100);
        var battle = Battle(31, first, second);
        var l = battle.Settings.Limit;
        l.Enabled = true;
        l.For(31).EnemyHpAbsolute = 10000;
        first.Shield = 1;
        second.LossPerSecond = 5000;
        Assert.IsNull(battle.Limit([29415]));
        first.Hp--;
        Assert.AreSame(first, battle.Limit([29415])?.Target);
        l.Blocklist.Add(first.Name.ToUpperInvariant());
        Assert.IsNull(battle.Limit([29415]));
        l.SkipDoomed = false;
        Assert.AreSame(second, battle.Limit([29415])?.Target);
        l.ExcludedJobs.Add(31);
        Assert.IsNull(battle.Limit([29415]));
        l.ExcludedJobs.Clear();
        l.Duties = PvpDuty.Frontline;
        Assert.IsNull(battle.Limit([29415]));
        battle.Duty = PvpDuty.Frontline;
        l.AutoTarget = false;
        battle.Current = 2;
        Assert.IsNull(battle.Limit([29415]));
        battle.Current = 3;
        Assert.AreSame(second, battle.Limit([29415])?.Target);
    }

    [TestMethod]
    public void LimitPresetsDoNotReplaceUserRulesOrApplyMixedInvalidInput()
    {
        var l = new PvpLbSettings();
        var custom = l.For(31);
        custom.Source = PvpLbSource.User;
        custom.EnemyHpAbsolute = 5000;
        Assert.IsFalse(l.Apply(new() { [31] = new(), [999] = new() }, 42));
        Assert.AreEqual(2, l.PresetVersion);
        var update = new PvpLbRule { MinEnemiesInAoe = 4 };
        Assert.IsTrue(l.Apply(new() { [31] = new(), [34] = update }, 3));
        Assert.AreSame(custom, l.For(31));
        Assert.AreEqual(5000, l.For(31).EnemyHpAbsolute);
        Assert.AreEqual(4, l.For(34).MinEnemiesInAoe);
        Assert.AreEqual(3, l.PresetVersion);
        update.MinEnemiesInAoe = 10;
        Assert.AreEqual(4, l.For(34).MinEnemiesInAoe);
    }

    [TestMethod]
    public void DefensiveAndSupportLimitsCheckEachRadiusAndSelf()
    {
        var a = Actor(2, hp: 20000, z: 10, enemy: false);
        var b = Battle(19, a, Actor(3, z: 8), Actor(4, z: 14));
        b.Settings.Limit.Enabled = true;
        b.Describe = id => new(id, 2, 0, 10, 0, Hostile: false);
        Assert.IsNull(b.Limit([29069]));
        b.Self.Hp = 20000;
        Assert.AreSame(b.Self, b.Limit([29069])?.Target);
        a.Shield = 30;
        Assert.IsNull(b.Limit([29069]));
        b.Settings.Limit.For(19).Mode = PvpLbMode.Utility;
        Assert.IsNotNull(b.Limit([29069]));
        a.Distance = 16;
        Assert.IsNull(b.Limit([29069]));
    }

    [TestMethod]
    public void RectanglesRespectDirectionWidthAndBidirectionalEventide()
    {
        var aim = Vector2.UnitY;
        Assert.IsFalse(PvpGeometry.Hits(aim, -aim, 4, 30, 6));
        Assert.IsTrue(PvpGeometry.Hits(aim, -aim, 4, 30, 6, true));
        Assert.IsTrue(PvpGeometry.Hits(aim, new(3, 10), 4, 30, 6));
        Assert.IsFalse(PvpGeometry.Hits(aim, new(3.1f, 10), 4, 30, 6));
        Assert.IsFalse(PvpGeometry.Hits(aim, new(0, 31), 4, 30, 6));
        Assert.IsTrue(PvpGeometry.Hits(aim, new(2, 2), 3, 12));
        Assert.IsFalse(PvpGeometry.Hits(aim, new(3, 1), 3, 12));
    }

    [TestMethod]
    public void OptimizedEventideCountsBothSidesAndHonorsMinimum()
    {
        var b = Battle(32, Actor(2, hp: 4000, z: 8), Actor(3, z: -12), Actor(4, z: 10), Actor(5, z: 0, x: 8));
        var l = b.Settings.Limit;
        l.Enabled = l.OptimizeKnight = true;
        l.Minimum = 3;
        b.Describe = id => new(id, 4, 0, 30, 6, Hostile: false);
        Assert.AreEqual(3, b.Limit([29097])?.Hits);
        l.Minimum = 4;
        Assert.IsNull(b.Limit([29097]));
    }

    [TestMethod]
    public void GroundSolverUsesIntersectionWithinRangeAndRejectsOtherFloors()
    {
        var a = Actor(2, z: 9, x: -4);
        var b = Actor(3, z: 9, x: 4);
        var battle = Battle(31, a, b);
        var shape = new PvpShape(29412, 7, 10, 5, 0, Ground: true, Hostile: false);
        PvpAim? Get() => PvpAoe.Solve(battle.Self, battle.Enemies, shape, 2, 3);
        var aim = Get();
        Assert.IsNotNull(aim?.Point);
        Assert.IsTrue(aim.Value.Point.Value.Length() <= 10.001f);
        Assert.IsTrue(Vector3.Distance(aim.Value.Point.Value, a.Position) <= 5.001f);
        Assert.IsTrue(Vector3.Distance(aim.Value.Point.Value, b.Position) <= 5.001f);
        a.Height = 3.5f;
        Assert.IsNull(Get());
        Assert.IsNull(PvpAoe.Solve(battle.Self, battle.Enemies, shape, 2, 5, u => u.Id == 3));
    }

    [TestMethod]
    public void SynchronizerPlacementAndMalformedCodesDoNotMutateOriginal()
    {
        var a = new PvpAssist { Mappings = { [29415] = 29412 }, GroundOverrides = { [29412] = PvpGroundMode.SourceHeight } };
        var key = a.Export();
        var copy = new PvpAssist();
        Assert.IsTrue(copy.Import(key, _ => true));
        Assert.AreEqual(key, copy.Export());
        Assert.IsFalse(copy.Import("PVPSYNC1|29415|29415>0|", _ => true));
        Assert.IsFalse(copy.Import("PVPSYNC1|29415||29415:55", _ => true));
        Assert.IsFalse(copy.Import(key, x => x != 29412));
        Assert.AreEqual(key, copy.Export());
        var p = copy.Placement(Vector3.Zero, Vector3.UnitY, new(0, 10, 30), 29412, 25, _ => Vector3.Zero);
        Assert.IsNotNull(p);
        Assert.AreEqual(1f, p.Value.Y);
        Assert.IsTrue(p.Value.Z < 25);
        copy.Ground = PvpGroundMode.Ground;
        Assert.IsNull(copy.Placement(Vector3.Zero, Vector3.Zero, Vector3.Zero, 43252, 10, _ => null));
        copy.Ground = PvpGroundMode.Exact;
        Assert.IsNull(copy.Placement(Vector3.Zero, Vector3.Zero, new(0, 4, 0), 43252, 10, _ => null));
    }

    [TestMethod]
    public void FieldMarkersKeepForeignSlotsAllowMovementAndLoseOwnershipWhenMoved()
    {
        var fields = new PvpFields();
        var unit = Actor(2);
        var current = new Vector3?[8];
        current[0] = Vector3.Zero;
        var rules = new List<PvpMarkerRule> { new() { Jobs = [31], Statuses = [3158] } };
        void Plan() => fields.Plan([unit], rules, current, 1, true);
        Plan();
        Assert.IsNull(fields.Next(current, 1000, true));
        unit.Buff(3158);
        Plan();
        var place = fields.Next(current, 1000, true);
        Assert.AreEqual(1, place?.Slot);
        fields.Sent(place!.Value, 1000, 500);
        Assert.IsNull(fields.Next(current, 1200, true));
        current[1] = place.Value.Position;
        fields.Observe(current, 1400);
        unit.Position += Vector3.UnitX * 0.4f;
        Plan();
        Assert.IsNull(fields.Next(current, 1600, true));
        unit.Position += Vector3.UnitX * 0.6f;
        Plan();
        Assert.AreEqual(unit.Position, fields.Next(current, 2000, true)?.Position);
        current[1] += Vector3.UnitX * 4;
        fields.Observe(current, 2100);
        fields.Stop();
        Assert.IsFalse(fields.HasWork);
        Assert.IsNull(fields.Next(current, 2200, false));
    }

    [TestMethod]
    public void FieldMarkerShutdownClearsOnlyConfirmedPlacements()
    {
        var fields = new PvpFields();
        var current = new Vector3?[8];
        var players = Enumerable.Range(2, 10).Select(i => Actor((uint)i, z: i)).ToArray();
        fields.Plan(players, [new()], current, 1, true);
        Assert.AreEqual(2, fields.Overflow);
        var change = fields.Next(current, 2000, true)!.Value;
        fields.Sent(change, 2000, 500);
        fields.Stop();
        Assert.IsNull(fields.Next(current, 2100, false));
        current[change.Slot] = change.Position;
        fields.Observe(current, 2300);
        var clear = fields.Next(current, 2600, false);
        Assert.AreEqual(change.Slot, clear?.Slot);
        Assert.IsNull(clear?.Position);
    }

    [TestMethod]
    public void OnsalOnlyEstimatesKnownCaptureTimeOrRemainingProgress()
    {
        var o = new PvpObjectives();
        o.Observe(888, 60586, 100, 100, "", 1000);
        Assert.IsNull(o.Pending[0]);
        o.Begin();
        o.Observe(888, 60585, 100, 100, "00:20", 2000);
        Assert.AreEqual(20, o.Points.Single().Seconds);
        o.Begin();
        o.Observe(888, 60586, 100, 100, "", 2500);
        Assert.AreEqual(80, o.Pending[0]);
        for (var i = 1; i <= 6; i++)
        {
            o.Begin();
            o.Observe(888, 60586, 100, 100, "", 2500 + 1000 * i);
        }
        Assert.AreEqual(64, o.Pending[0]);
        o.Observe(888, 60596, 200, 100, "50%", 8500);
        Assert.AreEqual(80, o.Pending[2]);
        Assert.AreEqual(2, PvpObjectives.Faction("恒辉队 战略值"));
        Assert.AreEqual(380, PvpObjectives.Score("黑涡团 380/1200"));
        Assert.IsNull(PvpObjectives.Score("01:20"));
        o.Reset();
        Assert.IsNull(o.Pending[2]);
    }

    [TestMethod]
    public void GroundMirrorOnlyAcceptsAnActualGroundPointOrAnExplicitFallback()
    {
        var settings = new PvpAssist();
        var target = Actor(2, x: 12, z: 13);
        var origin = new Vector3(4, 0, 5);
        var action = new PvpShape(29415, 1, 30, 0, 0);
        var ground = new PvpShape(29412, 7, 25, 5, 0, Ground: true, Hostile: false);
        Assert.AreEqual(target.Position, settings.MirrorPoint(ground, action, origin, Vector3.Zero, target));
        settings.Fallback = false;
        Assert.IsNull(settings.MirrorPoint(ground, action, origin, Vector3.Zero, target));
        Assert.AreEqual(Vector3.Zero, settings.MirrorPoint(ground, ground, origin, Vector3.Zero, target));
        Assert.AreEqual(origin, settings.MirrorPoint(ground with { Range = 0 }, action, origin, null, null));
    }
}
