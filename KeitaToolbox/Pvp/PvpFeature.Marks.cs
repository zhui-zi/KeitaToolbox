using System;
using System.Collections.Generic;
using System.Numerics;
using Dalamud.Game.ClientState.Objects.SubKinds;
using FFXIVClientStructs.FFXIV.Client.Game.UI;

namespace KeitaToolbox;

internal sealed unsafe partial class PvpFeature
{
    private readonly PvpMarks marks = new();
    private readonly PvpMarkLedger markLedger = new();
    private readonly uint[] actual = new uint[17], local = new uint[17], emptyMarks = new uint[17];
    private readonly long[] markerTimes = new long[17];
    private readonly PvpAlertGate dancerAlert = new(), knightAlert = new(), rearAlert = new();
    private readonly List<string> spoken = new(3);
    private readonly HashSet<string> commands = new(StringComparer.Ordinal);
    private uint clusterTarget;
    private long clusterUntil, nextMark, cleanupUntil;
    private string markStatus = "";
    private readonly PvpFields fields = new();
    private readonly Vector3?[] fieldPositions = new Vector3?[8];

    private void UpdateFields(long now, bool allow)
    {
        var d = Config.Display;
        var enabled = allow && d.Custom && d.FieldsMode != PvpFieldMode.Disabled && d.Rules.Count != 0;
        if (!enabled && !fields.HasWork) { fields.Stop(); return; }
        var controller = MarkingController.Instance();
        if (controller == null) return;
        for (var i = 0; i < 8; i++)
        {
            var field = controller->FieldMarkers[i];
            fieldPositions[i] = field.Active ? field.Position : null;
        }
        fields.Observe(fieldPositions, now);
        var share = enabled && d.FieldsMode == PvpFieldMode.Shared;
        if (enabled) fields.Plan(combat.Units.Values, d.Rules, fieldPositions, character, share);
        else fields.Stop();
        if (!fields.HasWork && !share || now < nextMark || InTransition || matchEnded ||
            !Plugin.ClientState.IsPvPExcludingDen || fields.Next(fieldPositions, now, share) is not { } change) return;
        if (change.Position is { } position) controller->PlaceFieldMarker((uint)change.Slot, &position);
        else controller->ClearFieldMarker((uint)change.Slot);
        fields.Sent(change, now, d.FieldInterval);
        nextMark = now + 350;
    }

    private bool ReadMarks(long now)
    {
        var controller = MarkingController.Instance();
        if (controller == null) return false;
        for (var i = 0; i < actual.Length; i++)
        {
            var id = controller->Markers[i].ObjectId;
            actual[i] = id == 0xE0000000 ? 0 : id;
            markerTimes[i] = controller->MarkerTimes[i];
        }
        markLedger.Observe(actual, markerTimes, now);
        return true;
    }

    private void UpdateMarks(bool alive)
    {
        var options = Config.Marks;
        var now = combat.Now;
        cleanupUntil = 0;
        if (!options.Cluster || now >= clusterUntil ||
            !combat.Units.TryGetValue(clusterTarget, out var unit) || !unit.Enemy || !unit.Available)
            clusterTarget = 0;
        if (!options.Active && clusterTarget == 0 && !markLedger.HasWork)
        {
            Array.Clear(local);
            return;
        }
        var readable = ReadMarks(now);
        if (!alive)
        {
            Array.Clear(local);
            if (readable) ApplyMarks(emptyMarks, now);
            return;
        }
        if (options.LocalOnly) marks.Plan(combat.Self, combat.Enemies, options, local, local, clusterTarget);
        else marks.Plan(combat.Self, combat.Enemies, options, actual, markLedger.Owned, clusterTarget);
        if (options.LocalOnly) marks.Desired.CopyTo(local, 0);
        else Array.Clear(local);
        if (readable) ApplyMarks(options.LocalOnly ? emptyMarks : marks.Desired, now);
        spoken.Clear();
        commands.Clear();
        Notify(options.Dancer, dancerAlert, marks.Dancers, "舞者", 1);
        Notify(options.Knight, knightAlert, marks.Knights, "黑骑", 1);
        Notify(options.Rear, rearAlert, marks.Rear, "敌人", options.RearCount);
        if (spoken.Count > 0) speech?.SpeakAlert(string.Join("，", spoken));
    }

    private void Notify(PvpAlert options, PvpAlertGate gate, PvpAlertGroup group, string jobName, int minimum)
    {
        if (!options.Enabled) { gate.Reset(); return; }
        if (!gate.Trigger(combat.Now, group.Count, minimum, options.Cooldown)) return;
        if (options.Speak && !string.IsNullOrWhiteSpace(options.Text))
            spoken.Add(PvpAlert.Format(options.Text, group.Count, group.Distance, jobName)
                .Replace('\r', ' ').Replace('\n', ' '));
        if (!options.Send) return;
        var command = PvpAlert.Format(options.Command, group.Count, group.Distance, jobName);
        if (PvpAlert.ValidCommand(command) && commands.Add(command)) TreasureForecastFeature.SendGameChatCommand(command);
    }

    private void ApplyMarks(uint[] desired, long now)
    {
        if (now < nextMark || !Plugin.ClientState.IsPvPExcludingDen || InTransition || matchEnded) return;
        var slot = markLedger.Next(actual, desired, now);
        if (slot < 0) return;
        var id = desired[slot];
        if (id != 0 && actual.AsSpan().Contains(id)) id = 0;
        var target = id == 0 ? actual[slot] : id;
        if (Plugin.ObjectTable.SearchById(target) is not IPlayerCharacter { Address: not 0 } actor ||
            !actor.IsTargetable || id != 0 && (actor.IsDead || !IsEnemy(actor)))
        {
            markLedger.Defer(slot, now);
            return;
        }
        nextMark = now + 350;
        var old = Plugin.Targets.Target;
        var changed = old?.EntityId != target;
        try
        {
            if (changed) Plugin.Targets.Target = actor;
            if (Plugin.Targets.Target?.EntityId != target) return;
            var operation = id == 0 ? "off" : PvpMarks.Commands[slot];
            if (TreasureForecastFeature.SendGameChatCommand($"/mk {operation} <t>", nativeOnly: true))
            {
                markLedger.Sent(slot, id, now);
                markStatus = id == 0 ? $"申请清除{PvpMarks.Names[slot]}" : $"申请标记{PvpMarks.Names[slot]}";
            }
            else markLedger.Defer(slot, now);
        }
        finally
        {
            if (changed && Plugin.Targets.Target?.EntityId == target)
                Plugin.Targets.Target = old;
        }
    }

    private void RequestCluster()
    {
        var opt = Config.Marks;
        if (!opt.Cluster || !active || !inPvp || !actionable || Config.Paused)
        {
            Print("请先开启集火标记，并在 PvP 对局中使用。");
            return;
        }
        var result = PvpGeometry.Cluster(combat.Enemies, opt.ClusterRange, opt.ClusterRadius, opt.MaxHeight,
            opt.Minimum, static u => u.Player);
        if (result.Target == null)
        {
            if (opt.Feedback) Print("没有达到集火人数的敌群。");
            return;
        }
        clusterTarget = result.Target.Id;
        clusterUntil = combat.Now + 10000;
        if (opt.SelectCluster) Select(result.Target);
        if (opt.Feedback) Print($"集火中心附近有 {result.Count} 人。已设为优先标记，保留 10 秒。");
    }

    private void CleanupMarks(long now)
    {
        actionable = false;
        if (cleanupUntil == 0)
        {
            cleanupUntil = now + 6500;
            ResetEvents();
            Array.Clear(local);
        }
        if (now < cleanupUntil && markLedger.HasWork && ReadMarks(now))
            ApplyMarks(emptyMarks, now);
        if (now < cleanupUntil && fields.HasWork) UpdateFields(now, false);
        if (!markLedger.HasWork && !fields.HasWork || now >= cleanupUntil) Reset(false);
    }

    private void ResetMarks()
    {
        markLedger.Reset();
        fields.Reset();
        Array.Clear(actual);
        Array.Clear(local);
        Array.Clear(marks.Desired);
        dancerAlert.Reset();
        knightAlert.Reset();
        rearAlert.Reset();
        clusterTarget = 0;
        clusterUntil = nextMark = cleanupUntil = 0;
        markStatus = "";
    }
}
