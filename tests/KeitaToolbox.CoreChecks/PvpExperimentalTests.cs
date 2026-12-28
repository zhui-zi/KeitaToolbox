using System.Buffers.Binary;
using System.Numerics;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Newtonsoft.Json;

namespace KeitaToolbox.CoreChecks;

[TestClass]
public sealed class PvpExperimentalTests
{
    [TestMethod]
    public void ExperimentalSettingsDefaultOffAndNormalizeBounds()
    {
        var s = new PvpSettings();
        var e = s.Experimental;
        Assert.IsFalse(e.Active);
        Assert.IsFalse(e.Dancer.Enabled);
        Assert.AreEqual(0.1f, e.Dancer.TargetDistanceMeters);
        Assert.AreEqual(1.1f, e.DragoonMultiplier);
        Assert.AreEqual(1.1f, e.SpeedFactor);
        Assert.IsFalse(e.Dash.Enabled);
        CollectionAssert.AreEquivalent(new uint[] { 29551, 41507, 24403, 7419 }, e.Dash.Actions.ToArray());
        Assert.IsTrue(e.Dash.IgnoreBeaconWalls);
        Assert.IsTrue(e.Dash.UnlockUsability);
        Assert.AreEqual(0f, e.Hitbox.HitboxAdjust);
        Assert.IsFalse(e.Hitbox.OnlyInPvP);
        Assert.IsFalse(e.Hitbox.OnlyEnemies);
        Assert.IsTrue(e.Packet.CaptureRealPackets);
        Assert.IsTrue(e.Packet.UseCurrentTarget);
        Assert.AreEqual(0u, e.Packet.PacketLengthOverride);
        Assert.AreEqual(0, e.Packet.Blacklist.Count);
        Assert.IsFalse(e.ZoneCapture.AllTerritories);

        e.Dancer.TargetDistanceMeters = float.NaN;
        e.DragoonMultiplier = float.PositiveInfinity;
        e.SpeedFactor = 99;
        e.Dash.Actions.Add(0);
        e.Hitbox.HitboxAdjust = 8;
        e.Packet.PacketLengthOverride = 5000;
        e.Packet.Blacklist.Add(0);
        e.Packet.Blacklist.Add(29415);
        s.Normalize();
        Assert.AreEqual(0.1f, e.Dancer.TargetDistanceMeters);
        Assert.AreEqual(1.1f, e.DragoonMultiplier);
        Assert.AreEqual(3f, e.SpeedFactor);
        Assert.IsFalse(e.Dash.Actions.Contains(0));
        Assert.AreEqual(5f, e.Hitbox.HitboxAdjust);
        Assert.AreEqual(1024u, e.Packet.PacketLengthOverride);
        Assert.IsFalse(e.Packet.Blacklist.Contains(0));
        Assert.IsTrue(e.Packet.Blacklist.Contains(29415));
        Assert.IsFalse(e.Active);
        e.Packet.Enabled = true;
        Assert.IsTrue(e.Active);
    }

    [TestMethod]
    public void ExperimentalSettingsRoundTripAndMissingSectionMigratesToDefaults()
    {
        var old = JsonConvert.DeserializeObject<PvpSettings>("{}");
        Assert.IsNotNull(old);
        Assert.IsFalse(old.Experimental.Dancer.Enabled);
        Assert.AreEqual(29551u, old.Experimental.Dash.Actions.First());

        var p = new PvpSettings();
        p.Experimental.SpeedEnabled = true;
        p.Experimental.SpeedFactor = 1.75f;
        p.Experimental.Dash.Enabled = true;
        p.Experimental.Dash.Actions.Clear();
        p.Experimental.Dash.Actions.Add(41507);
        p.Experimental.Hitbox.Enabled = true;
        p.Experimental.Hitbox.HitboxAdjust = 1.25f;
        p.Experimental.Packet.Blacklist.Add(29097);
        p.Experimental.ZoneCapture.Enabled = true;
        var profile = new PvpProfile(p, new MachinistTriggerSettings());
        var loaded = PvpProfile.Parse(profile.ToJson()).Pvp;
        Assert.IsTrue(loaded.Paused);
        Assert.IsTrue(loaded.Experimental.Active);
        Assert.IsTrue(loaded.Experimental.SpeedEnabled);
        Assert.AreEqual(1.75f, loaded.Experimental.SpeedFactor);
        Assert.IsTrue(loaded.Experimental.Dash.Enabled);
        Assert.AreEqual(1, loaded.Experimental.Dash.Actions.Count);
        Assert.IsTrue(loaded.Experimental.Dash.Actions.Contains(41507));
        Assert.AreEqual(1.25f, loaded.Experimental.Hitbox.HitboxAdjust);
        Assert.IsTrue(loaded.Experimental.Packet.Blacklist.Contains(29097));
        Assert.IsTrue(loaded.Experimental.ZoneCapture.Enabled);
    }

    [TestMethod]
    public void SpeedSelectionUsesHighestActiveMultiplier()
    {
        Assert.AreEqual(1f, PvpExperimentalPolicy.SelectSpeedMultiplier(false, 2, false, true, true, 2));
        Assert.AreEqual(1.3f, PvpExperimentalPolicy.SelectSpeedMultiplier(true, 1.3f, false, false, false, 2));
        Assert.AreEqual(1.8f, PvpExperimentalPolicy.SelectSpeedMultiplier(false, 3, true, true, true, 1.8f));
        Assert.AreEqual(1f, PvpExperimentalPolicy.SelectSpeedMultiplier(false, 3, true, false, true, 1.8f));
        Assert.AreEqual(1f, PvpExperimentalPolicy.SelectSpeedMultiplier(false, 3, true, true, false, 1.8f));
        Assert.AreEqual(1.8f, PvpExperimentalPolicy.SelectSpeedMultiplier(true, 1.3f, true, true, true, 1.8f));
        Assert.AreEqual(1.1f, PvpExperimentalPolicy.SelectSpeedMultiplier(true, float.NaN, true, true, true, 0.2f));
    }

    [TestMethod]
    public void HitboxRulesMatchOriginalHelperResults()
    {
        Assert.AreEqual(0f, PvpHitboxRules.NormalizeAdjust(-1));
        Assert.AreEqual(5f, PvpHitboxRules.NormalizeAdjust(99));
        Assert.AreEqual(0f, PvpHitboxRules.NormalizeAdjust(float.NaN));
        Assert.AreEqual(0f, PvpHitboxRules.NormalizeAdjust(float.PositiveInfinity));
        Assert.IsTrue(PvpHitboxRules.IsScopeEligible(false, false, false, null));
        Assert.IsFalse(PvpHitboxRules.IsScopeEligible(true, false, false, null));
        Assert.IsFalse(PvpHitboxRules.IsScopeEligible(false, false, true, false));
        Assert.IsFalse(PvpHitboxRules.IsScopeEligible(false, false, true, null));
        Assert.IsTrue(PvpHitboxRules.IsScopeEligible(false, false, true, true));
        Assert.IsTrue(PvpHitboxRules.ShouldApply(true, 100, 100, 1));
        Assert.IsFalse(PvpHitboxRules.ShouldApply(false, 100, 100, 1));
        Assert.IsFalse(PvpHitboxRules.ShouldApply(true, 100, 200, 1));
        Assert.IsFalse(PvpHitboxRules.ShouldApply(true, 100, 100, 0));
        Assert.IsFalse(PvpHitboxRules.ShouldApply(true, 0, 0, 1));
        Assert.AreEqual(1.5f, PvpHitboxRules.ComputeRadius(0.5f, true, 100, 100, 1));
        Assert.AreEqual(5.5f, PvpHitboxRules.ComputeRadius(0.5f, true, 100, 100, 99));
        Assert.AreEqual(0.5f, PvpHitboxRules.ComputeRadius(0.5f, false, 100, 100, 1));
        Assert.AreEqual(0.5f, PvpHitboxRules.ComputeRadius(0.5f, true, 100, 200, 1));
        Assert.AreEqual(0f, PvpHitboxRules.ComputeRadius(-1f, true, 100, 100, 1));
        Assert.AreEqual(-0.9f, PvpHitboxRules.ComputeRadius(-1f, true, 100, 100, 0.1f));
        Assert.AreEqual(-1f, PvpHitboxRules.ComputeRadius(-1f, false, 100, 100, 1));
        Assert.AreEqual(0.5f, PvpHitboxRules.ComputeRadius(0.5f, true, 100, 100, float.NaN));
    }

    [TestMethod]
    public void DashRulesSeparateSpecificActionsGlobalBypassAndUsability()
    {
        var d = new PvpDashSettings { Enabled = true, Actions = [29551] };
        Assert.IsTrue(PvpExperimentalPolicy.IsManagedDashAction(29551, false, d));
        Assert.IsFalse(PvpExperimentalPolicy.IsManagedDashAction(41507, true, d));
        Assert.AreEqual(7u, PvpExperimentalPolicy.ResolveRangeAndLos(7, 41507, true, d));
        Assert.AreEqual(0u, PvpExperimentalPolicy.ResolveRangeAndLos(7, 29551, true, d));
        d.EnableAllActions = true;
        Assert.IsTrue(PvpExperimentalPolicy.IsManagedDashAction(41507, true, d));
        Assert.IsFalse(PvpExperimentalPolicy.IsManagedDashAction(41507, false, d));
        Assert.AreEqual(0u, PvpExperimentalPolicy.ResolveRangeAndLos(7, 41507, true, d));
        d.UnlockUsability = false;
        Assert.AreEqual(9L, PvpExperimentalPolicy.ResolveRequirements(9, 41507, true, d));
        Assert.AreEqual(0L, PvpExperimentalPolicy.ResolveRequirements(9, 41507, true, new PvpDashSettings { UnlockUsability = true, Actions = [41507] }));
        d.EnableAllActions = false;
        d.GlobalRangeBypass = true;
        Assert.AreEqual(0u, PvpExperimentalPolicy.ResolveRangeAndLos(7, 12345, false, d));
        d.IgnoreBeaconWalls = true;
        Assert.IsTrue(PvpExperimentalPolicy.BeaconWallsVisible(false, d));
        d.IgnoreBeaconWalls = false;
        Assert.IsFalse(PvpExperimentalPolicy.BeaconWallsVisible(false, d));
        Assert.IsTrue(PvpExperimentalPolicy.BeaconWallsVisible(true, d));
        d.Enabled = false;
        d.IgnoreBeaconWalls = true;
        Assert.IsFalse(PvpExperimentalPolicy.BeaconWallsVisible(false, d));
        Assert.IsTrue(PvpExperimentalPolicy.IsDancerLimitBreak(38, 29432));
        Assert.IsFalse(PvpExperimentalPolicy.IsDancerLimitBreak(38, 29431));
        Assert.IsFalse(PvpExperimentalPolicy.IsDancerLimitBreak(22, 29432));
    }

    [TestMethod]
    public void DancerPulseTracksForwardProgressAndStopsOnOriginalDeadlines()
    {
        var origin = new Vector3(10, 2, 10);
        var forward = new Vector3(0, 0, 1);
        Assert.AreEqual(0.3f, PvpDancerPulseRules.ForwardProgress(origin, forward, new Vector3(10, 8, 10.3f)), 0.0001f);
        Assert.AreEqual(-0.2f, PvpDancerPulseRules.ForwardProgress(origin, forward, new Vector3(10, 2, 9.8f)), 0.0001f);
        Assert.AreEqual(0.5f, PvpDancerPulseRules.HorizontalDistance(origin, new Vector3(10.3f, 99, 10.4f)), 0.0001f);
        Assert.IsNull(PvpDancerPulseRules.StopReason(0.02f, 0.1f, 1000, 1000, 1100));
        Assert.AreEqual("DistanceReached", PvpDancerPulseRules.StopReason(0.09995f, 0.1f, 1000, 1100, 1120));
        Assert.AreEqual("NoProgress", PvpDancerPulseRules.StopReason(0.02f, 0.1f, 1000, 1000, 1250));
        Assert.AreEqual("TimedOut", PvpDancerPulseRules.StopReason(0.02f, 0.1f, 1000, 2950, 3000));
        Assert.AreEqual("InvalidData", PvpDancerPulseRules.StopReason(float.NaN, 0.1f, 1000, 1000, 1100));
        Assert.AreEqual("InvalidData", PvpDancerPulseRules.StopReason(0, 0.1f, 1000, 1200, 1100));
    }

    [TestMethod]
    public void ActionPacketBuilderMatchesExpectedWireFields()
    {
        var bytes = new byte[PvpPacketRules.MaximumLengthOverride];
        var target = 0x0123456789ABCDEFUL;
        PvpPacketRules.BuildActionPacket(bytes, 0x0123, 29402, target, 0f, false, default, 0x3344, 0);
        Assert.AreEqual(0x0123, BinaryPrimitives.ReadInt32LittleEndian(bytes.AsSpan(0)));
        Assert.AreEqual(48u, BinaryPrimitives.ReadUInt32LittleEndian(bytes.AsSpan(8)));
        Assert.AreEqual(29402u, BinaryPrimitives.ReadUInt32LittleEndian(bytes.AsSpan(32)));
        Assert.AreEqual(0, bytes[36]);
        Assert.AreEqual(1, bytes[37]);
        Assert.AreEqual(0x3344, BinaryPrimitives.ReadUInt16LittleEndian(bytes.AsSpan(38)));
        Assert.AreEqual(PvpPacketRules.EncodeRotation(0f), BinaryPrimitives.ReadUInt16LittleEndian(bytes.AsSpan(40)));
        Assert.AreEqual(PvpPacketRules.EncodeRotation(0f), BinaryPrimitives.ReadUInt16LittleEndian(bytes.AsSpan(42)));
        Assert.AreEqual(target, BinaryPrimitives.ReadUInt64LittleEndian(bytes.AsSpan(48)));
        Assert.AreEqual(0u, BinaryPrimitives.ReadUInt32LittleEndian(bytes.AsSpan(0x80)));

        PvpPacketRules.BuildActionPacket(bytes, 0x0456, 29402, 0, MathF.PI / 2, false, default, 0, 0);
        Assert.AreEqual(PvpPacketRules.NoTargetId, BinaryPrimitives.ReadUInt64LittleEndian(bytes.AsSpan(48)));

        var point = new Vector3(1.25f, 2.5f, -3.75f);
        PvpPacketRules.BuildActionPacket(bytes, 0x0789, 29404, 999, 0f, true, point, 1, 80);
        Assert.AreEqual(80u, BinaryPrimitives.ReadUInt32LittleEndian(bytes.AsSpan(8)));
        Assert.AreEqual(PvpPacketRules.EncodeRotation(0f), BinaryPrimitives.ReadUInt16LittleEndian(bytes.AsSpan(40)));
        Assert.AreEqual(0, BinaryPrimitives.ReadUInt16LittleEndian(bytes.AsSpan(42)));
        Assert.AreEqual(point.X, BinaryPrimitives.ReadSingleLittleEndian(bytes.AsSpan(44)));
        Assert.AreEqual(point.Y, BinaryPrimitives.ReadSingleLittleEndian(bytes.AsSpan(48)));
        Assert.AreEqual(point.Z, BinaryPrimitives.ReadSingleLittleEndian(bytes.AsSpan(52)));
        Assert.AreEqual(1024u, PvpPacketRules.ResolveDeclaredLength(5000));
    }

    [TestMethod]
    public void PacketParsingEvaluationRotationAndZoneLineAreBounded()
    {
        var bytes = new byte[80];
        PvpPacketRules.BuildActionPacket(bytes, 0x0123, 29402, 0x1122334455667788, 0.25f, false, default, 7, 0);
        var sample = PvpPacketRules.ParseSample(bytes, false, 0x0123);
        Assert.IsFalse(sample.IsLocation);
        Assert.AreEqual("UseAction", sample.Kind);
        Assert.AreEqual(0x0123, sample.Opcode);
        Assert.AreEqual(48u, sample.LengthField);
        Assert.AreEqual(29402u, sample.DwordAt0x20);
        Assert.AreEqual(7, sample.WordAt0x26);
        Assert.AreEqual(0x1122334455667788UL, sample.QwordAt0x30);
        Assert.AreEqual(112, sample.Hex.Length);

        Assert.AreEqual(0, PvpPacketRules.NextSequence(65535));
        Assert.AreEqual(42, PvpPacketRules.NextSequence(41));
        Assert.AreEqual(0.75f, PvpPacketRules.ResolveRotation(new(0, 0, 0), 0.75f, 1, null));
        Assert.AreEqual(0.75f, PvpPacketRules.ResolveRotation(new(0, 0, 0), 0.75f, PvpPacketRules.NoTargetId, new(1, 0, 1)));
        Assert.AreEqual(MathF.PI / 2, PvpPacketRules.ResolveRotation(Vector3.Zero, 0.75f, PvpPacketRules.NoTargetId, new(3, 0, 0), isLocation: true), 0.0001f);
        Assert.AreEqual(0f, PvpPacketRules.ResolveRotation(Vector3.Zero, 0.75f, 0, new(0, 0, 3), isLocation: true), 0.0001f);
        Assert.AreEqual(0f, PvpPacketRules.ResolveRotation(Vector3.Zero, 9, 1, new(0, 0, 3)), 0.0001f);
        Assert.AreEqual(MathF.PI / 2, PvpPacketRules.ResolveRotation(Vector3.Zero, 9, 1, new(3, 0, 0)), 0.0001f);
        Assert.AreEqual(9f, PvpPacketRules.ResolveRotation(Vector3.Zero, 9, 1, new(0, 0, 0)));

        Assert.AreEqual(PvpPacketState.Disabled, PvpPacketRules.Evaluate(false, false, false, true, 0, false));
        Assert.AreEqual(PvpPacketState.InvalidAction, PvpPacketRules.Evaluate(true, true, false, false, 1, true));
        Assert.AreEqual(PvpPacketState.Blacklisted, PvpPacketRules.Evaluate(true, true, true, true, 1, true));
        Assert.AreEqual(PvpPacketState.NotInGame, PvpPacketRules.Evaluate(true, false, true, false, 1, true));
        Assert.AreEqual(PvpPacketState.OpcodeMissing, PvpPacketRules.Evaluate(true, true, true, false, 0, true));
        Assert.AreEqual(PvpPacketState.NetworkUnready, PvpPacketRules.Evaluate(true, true, true, false, 1, false));
        Assert.AreEqual(PvpPacketState.Ready, PvpPacketRules.Evaluate(true, true, true, false, 1, true));

        Assert.AreEqual(32, PvpPacketRules.ResolveZoneDumpLength(0));
        Assert.AreEqual(32, PvpPacketRules.ResolveZoneDumpLength(24));
        Assert.AreEqual(48, PvpPacketRules.ResolveZoneDumpLength(48));
        Assert.AreEqual(64, PvpPacketRules.ResolveZoneDumpLength(64));
        Assert.AreEqual(64, PvpPacketRules.ResolveZoneDumpLength(512));

        var raw = Enumerable.Range(0, 80).Select(i => (byte)i).ToArray();
        Assert.AreEqual((ushort)0x0100, PvpPacketRules.ReadZoneOpcode(raw));
        var stamp = new DateTime(2026, 12, 28, 13, 14, 15, 678);
        var line = PvpPacketRules.FormatZoneLine(stamp, 1359, 0x1234, raw, 0xA, 0xB, true);
        var parts = line.Split('|');
        Assert.AreEqual(5, parts.Length);
        Assert.AreEqual("2026-12-28 13:14:15.678", parts[0]);
        Assert.AreEqual("1359", parts[1]);
        Assert.AreEqual("0x1234", parts[2]);
        Assert.AreEqual("0x0000000A,0x0000000B,True", parts[3]);
        Assert.AreEqual(128, parts[4].Length);
    }

    [TestMethod]
    public void PacketHistoryKeepsLatestRealAndSyntheticSamplesSeparately()
    {
        var h = new PvpPacketHistory();
        var empty = h.Snapshot();
        Assert.IsNull(empty.Real);
        Assert.IsNull(empty.Synthetic);
        var raw = new byte[56];
        var real = PvpPacketRules.ParseSample(raw, false, 10);
        var synthetic = PvpPacketRules.ParseSample(raw, true, 20);
        h.RecordReal(real);
        h.RecordReal(real);
        h.RecordSynthetic(synthetic);
        var snapshot = h.Snapshot();
        Assert.AreEqual(2, snapshot.RealCount);
        Assert.AreEqual(1, snapshot.SyntheticCount);
        Assert.AreEqual(10, snapshot.Real!.Value.Opcode);
        Assert.AreEqual(20, snapshot.Synthetic!.Value.Opcode);
        Assert.IsTrue(snapshot.Synthetic.Value.IsLocation);
        h.Reset();
        empty = h.Snapshot();
        Assert.AreEqual(0, empty.RealCount);
        Assert.AreEqual(0, empty.SyntheticCount);
        Assert.IsNull(empty.Real);
    }

    [TestMethod]
    public void PacketSequencerAdvancesMonotonicallyAcrossStaleGameStateAndWrapAround()
    {
        var sequencer = new PvpPacketSequencer();
        ushort Attempt(ushort lastUsed) => sequencer.Dispatch(lastUsed, value => value, _ => { }).Sequence;
        Assert.AreEqual((ushort)11, Attempt(10));
        Assert.AreEqual((ushort)12, Attempt(10));
        Assert.AreEqual((ushort)13, Attempt(12));
        Assert.AreEqual((ushort)21, Attempt(20));
        sequencer.Reset();
        Assert.AreEqual((ushort)0, Attempt(65535));
        Assert.AreEqual((ushort)1, Attempt(65535));
        Assert.AreEqual((ushort)2, Attempt(0));
    }

    [TestMethod]
    public void PreparationFailureAllowsFallbackButAnInvokedSenderMayHaveDelivered()
    {
        var sequencer = new PvpPacketSequencer();
        var gate = new PvpPacketSubmitGate();
        var move = new PvpIntent(29711, PvpTestData.Actor(1), "test").Snapshot(1000);
        var sends = 0;
        var failed = sequencer.Dispatch<ushort>(10, _ => throw new InvalidOperationException(), _ => sends++);
        Assert.IsInstanceOfType<InvalidOperationException>(failed.Error);
        Assert.AreEqual(PvpPacketState.NetworkUnready, failed.State);
        Assert.IsFalse(failed.Invoked);
        Assert.IsFalse(gate.TrackAttempt(failed, move));
        Assert.AreEqual(0, sends);

        var uncertain = sequencer.Dispatch(10, value => value, _ =>
        {
            sends++;
            throw new IOException();
        });
        Assert.IsInstanceOfType<IOException>(uncertain.Error);
        Assert.AreEqual((ushort)11, uncertain.Sequence);
        Assert.IsTrue(gate.TrackAttempt(uncertain, move));
        Assert.IsTrue(gate.IsActionInFlight(move.Action, 1000));
        Assert.IsFalse(gate.IsAnimationLocked(1000));
        Assert.AreEqual(1, sends);

        var silent = sequencer.Dispatch(10, value => value, _ => sends++);
        Assert.IsNull(silent.Error);
        Assert.AreEqual((ushort)12, silent.Sequence);
        Assert.AreEqual(PvpPacketState.Unconfirmed, silent.State);
        Assert.AreEqual(2, sends);
    }

    [TestMethod]
    public void OnlyUnconfirmedCallsReserveTheActionWithoutAssumingAcceptance()
    {
        var gate = new PvpPacketSubmitGate();
        var move = new PvpIntent(29711, PvpTestData.Actor(1), "test").Snapshot(1000);
        foreach (var state in Enum.GetValues<PvpPacketState>())
        {
            if (state == PvpPacketState.Unconfirmed) continue;
            Assert.IsFalse(gate.TrackAttempt(new(state, 10), move));
            Assert.IsFalse(gate.HasPending);
            Assert.IsFalse(gate.IsAnimationLocked(1000));
        }
        Assert.IsTrue(gate.TrackAttempt(new(PvpPacketState.Unconfirmed, 10), move));
        Assert.IsFalse(gate.IsAnimationLocked(1000));
        Assert.IsTrue(gate.IsActionInFlight(29711, 1999));
        Assert.IsFalse(gate.IsActionInFlight(29402, 1100));
        Assert.IsFalse(gate.IsActionInFlight(29711, 2000));
        Assert.IsFalse(gate.TryConfirm(new(1, 1, 29711, 2000, SourceSequence: 10), out _));
        gate.Expire(2000);
        Assert.IsFalse(gate.HasPending);
        Assert.AreEqual(0L, gate.AnimationLockUntil);
    }

    [TestMethod]
    public void ADelayedEffectCannotAcknowledgeARetryOfTheSameAction()
    {
        var gate = new PvpPacketSubmitGate();
        var move = new PvpIntent(29711, PvpTestData.Actor(1), "test");
        gate.TrackAttempt(new(PvpPacketState.Unconfirmed, 41), move.Snapshot(1000));
        gate.Expire(2000);
        gate.TrackAttempt(new(PvpPacketState.Unconfirmed, 42), move.Snapshot(2000));
        var late = new PvpEvent(1, 1, 29711, 2100, Sequence: 42, SourceSequence: 41);
        Assert.IsFalse(gate.TryConfirm(late, out _));
        Assert.IsFalse(gate.TryConfirm(late with { SourceSequence = null }, out _));
        Assert.IsFalse(gate.TryConfirm(late with { SourceSequence = 42, Time = 1999 }, out _));
        Assert.IsFalse(gate.TryConfirm(late with { SourceSequence = 42, Primary = false }, out _));
        Assert.IsFalse(gate.TryConfirm(late with { SourceSequence = 42, Action = 29054 }, out _));
        Assert.IsFalse(gate.IsAnimationLocked(2100));
        Assert.IsTrue(gate.IsActionInFlight(29711, 2600));
        Assert.IsTrue(gate.IsActionInFlight(29711, 2999));
        Assert.IsFalse(gate.IsActionInFlight(29711, 3000));
    }

    [TestMethod]
    public void CorrectSourceSequenceConfirmsOnceAndPreservesTheOriginalTarget()
    {
        var gate = new PvpPacketSubmitGate();
        var target = PvpTestData.Actor(2);
        var move = new PvpIntent(29415, target, "test", Limit: true);
        gate.TrackAttempt(new(PvpPacketState.Unconfirmed, 0), move.Snapshot(1000));
        target.Id = 7;
        var hit = new PvpEvent(1, 2, 29415, 1100, Sequence: 999, SourceSequence: 0);
        Assert.IsFalse(gate.TryConfirm(hit with { SourceSequence = null }, out _));
        Assert.IsTrue(gate.TryConfirm(hit, out var confirmed));
        Assert.AreEqual(2u, confirmed.Target);
        Assert.IsTrue(confirmed.Limit);
        Assert.IsFalse(gate.HasPending);
        Assert.IsFalse(gate.TryConfirm(hit, out _));
        Assert.IsTrue(gate.IsAnimationLocked(1599));
        Assert.IsFalse(gate.IsAnimationLocked(1600));

        gate.TrackAttempt(new(PvpPacketState.Unconfirmed, 1), move.Snapshot(1800));
        gate.Reset();
        Assert.AreEqual(0L, gate.AnimationLockUntil);
        Assert.IsFalse(gate.HasPending);
        Assert.IsFalse(gate.TryConfirm(hit with { SourceSequence = 1, Time = 1900 }, out _));
    }

    [TestMethod]
    public void LimitConfirmationSurvivesNormalExpiryAndCannotShortenANewerLock()
    {
        var gate = new PvpPacketSubmitGate();
        var target = PvpTestData.Actor(2);
        var lb = new PvpIntent(29415, target, "test", Limit: true);
        var other = new PvpIntent(29711, PvpTestData.Actor(1), "test");
        gate.TrackAttempt(new(PvpPacketState.Unconfirmed, 80), lb.Snapshot(1000));
        gate.TrackAttempt(new(PvpPacketState.Unconfirmed, 81), other.Snapshot(1200));
        gate.Expire(2200);
        Assert.IsTrue(gate.IsLimitInFlight(2200));
        Assert.IsFalse(gate.IsActionInFlight(29711, 2200));
        gate.TrackAttempt(new(PvpPacketState.Unconfirmed, 82), other.Snapshot(2250));
        Assert.IsTrue(gate.TryConfirm(new(1, 1, 29711, 2300, SourceSequence: 82), out _));
        Assert.IsTrue(gate.TryConfirm(new(1, 2, 29415, 2430, SourceSequence: 80), out _));
        Assert.IsFalse(gate.IsLimitInFlight(2430));
        Assert.AreEqual(2850L, gate.AnimationLockUntil);
        gate.TrackAttempt(new(PvpPacketState.Unconfirmed, 83), lb.Snapshot(3000));
        Assert.IsTrue(gate.IsLimitInFlight(5499));
        gate.Expire(5500);
        Assert.IsFalse(gate.HasPending);
        Assert.IsFalse(gate.IsLimitInFlight(5500));
    }

    [TestMethod]
    public void ZoneLogDisclosureMatchesTheCaptureRangeAndPayload()
    {
        using var stream = typeof(PvpExperimentalTests).Assembly.GetManifestResourceStream("KeitaToolbox.CoreChecks.README.md");
        Assert.IsNotNull(stream);
        using var reader = new StreamReader(stream);
        var disclosure = reader.ReadToEnd().Split('\n').Single(line => line.Contains("PvP/PacketLogs"));
        StringAssert.Contains(disclosure, $"{PvpPacketRules.ZoneHeaderBytes}–{PvpPacketRules.ZoneDumpBytes} bytes");
        StringAssert.Contains(disclosure, "payload");
        StringAssert.Contains(disclosure, "private");
    }
}
