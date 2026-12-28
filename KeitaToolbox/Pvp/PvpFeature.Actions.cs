using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using Dalamud.Game.ClientState.Objects.Types;
using FFXIVClientStructs.FFXIV.Client.Game;
using FFXIVClientStructs.FFXIV.Client.Game.UI;
using FFXIVClientStructs.FFXIV.Client.UI;
using FFXIVClientStructs.FFXIV.Common.Component.BGCollision;
using NativeObject = FFXIVClientStructs.FFXIV.Client.Game.Object.GameObject;
using SheetAction = Lumina.Excel.Sheets.Action;

namespace KeitaToolbox;

internal sealed unsafe partial class PvpFeature
{
    private readonly Dictionary<uint, PvpShape> shapes = [];
    private readonly Dictionary<uint, string> actionNames = [];
    private readonly Dictionary<uint, List<uint>> lbSlots = [];
    private readonly Dictionary<uint, uint> adjusted = [];
    private readonly List<uint> resolved = new(8);
    private readonly PvpRequests requests = new();
    private readonly Queue<(long Time, uint Id, string Reason)> history = [];
    private readonly List<(long Until, uint Target)> watched = [];
    private long restoreAt, guardUntil, lastActionAt, lastDenial;
    private uint restoreFrom, restoreTo, lastAction;
    private int sessionFires, sessionDefeats, sessionAffected;
    private float gauge;
    private readonly PvpGaugeTimer gaugeTimer = new();
    private (long Time, uint Action, uint Target, int Hits, float Gauge)? submittedLb;
    private uint pendingArea;
    private Vector3? testPoint;
    private long areaDeadline;

    private string Name(uint id)
    {
        if (id == 0) return "—";
        if (actionNames.TryGetValue(id, out var name)) return name;
        if (!Plugin.Data.GetExcelSheet<SheetAction>().TryGetRow(id, out var row)) return $"#{id}";
        return actionNames[id] = row.Name.ToString();
    }

    private PvpShape Shape(uint id)
    {
        if (shapes.TryGetValue(id, out var known)) return known;
        if (id == 0 || !Plugin.Data.GetExcelSheet<SheetAction>().TryGetRow(id, out var a) || !a.IsPvP ||
            a.ActionCategory.RowId is not (2 or 3 or 4 or 15) || a.CastType == 0) return default;
        return shapes[id] = new PvpShape(id, a.CastType, MathF.Max(0, a.Range), a.EffectRange, a.XAxisModifier,
            a.TargetArea, a.CanTargetHostile, a.CanTargetParty, a.ActionCategory.RowId is 2 or 3, a.Cast100ms > 0,
            a.CanTargetSelf, a.ActionCategory.RowId == 15);
    }

    private void LoadLimits()
    {
        if (lbSlots.Count > 0) return;
        var rows = Plugin.Data.GetExcelSheet<SheetAction>().Where(a => a.IsPvP).ToList();
        var follow = rows.Where(a => a.ActionCombo.RowId != 0).ToLookup(a => a.ActionCombo.RowId, a => a.RowId);
        foreach (var a in rows)
        {
            if (a.ActionCategory.RowId != 15 || !PvpJobs.All.Contains(a.ClassJob.RowId)) continue;
            if (!lbSlots.TryGetValue(a.ClassJob.RowId, out var ids)) lbSlots[a.ClassJob.RowId] = ids = [];
            ids.Add(a.RowId);
        }
        foreach (var ids in lbSlots.Values)
            for (var i = 0; i < ids.Count; i++)
                foreach (var id in follow[ids[i]])
                    if (!ids.Contains(id)) ids.Add(id);
    }

    private List<uint> LimitActions()
    {
        LoadLimits();
        resolved.Clear();
        if (!lbSlots.TryGetValue(job, out var slots)) return resolved;
        foreach (var id in slots)
        {
            var actual = Adjusted(id);
            if (actual == 0 || resolved.Contains(actual) || Shape(actual).Id == 0) continue;
            // A transformed LB slot may now hold a regular combo action.
            if (!Plugin.Data.GetExcelSheet<SheetAction>().TryGetRow(actual, out var row) || row.ActionCategory.RowId != 15)
                continue;
            if (actual != id || job == 27 && Config.Limit.PreferPhoenix && actual == 29678)
                resolved.Insert(0, actual);
            else resolved.Add(actual);
        }
        return resolved;
    }

    private uint Adjusted(uint action)
    {
        if (adjusted.TryGetValue(action, out var value)) return value;
        var manager = ActionManager.Instance();
        return adjusted[action] = manager == null ? 0 : manager->GetAdjustedActionId(action);
    }

    private static int Charges(uint id)
    {
        var manager = ActionManager.Instance();
        return manager == null ? 0 : (int)manager->GetCurrentCharges(id);
    }

    private static float Remaining(uint id)
    {
        var manager = ActionManager.Instance();
        if (manager == null || !manager->IsRecastTimerActive(ActionType.Action, id)) return 0;
        return MathF.Max(0, manager->GetRecastTime(ActionType.Action, id) - manager->GetRecastTimeElapsed(ActionType.Action, id));
    }

    private static bool Line(Vector3 start, Vector3 end)
    {
        var delta = end - start;
        var length = delta.Length();
        return length < 0.15f || !BGCollisionModule.RaycastMaterialFilter(start + Vector3.UnitY * 1.4f,
            delta / length, out _, length - 0.1f);
    }

    private bool Visible(PvpUnit e)
    {
        var from = combat.Self.Position;
        if (sight.TryGetValue(e.Id, out var entry) && entry.Until > combat.Now &&
            Vector3.DistanceSquared(entry.From, from) <= 4 && Vector3.DistanceSquared(entry.To, e.Position) <= 4)
            return entry.Visible;
        var visible = Line(from, e.Position);
        sight[e.Id] = (from, e.Position, combat.Now + 175, visible);
        return visible;
    }

    private static Vector3? Floor(Vector3 point)
        => BGCollisionModule.RaycastMaterialFilter(point + Vector3.UnitY * 2, -Vector3.UnitY, out var hit, 12)
            ? hit.Point : null;

    private bool IsAllowedAction(uint id)
    {
        if (Shape(id).Id == 0 || !Plugin.Data.GetExcelSheet<SheetAction>().TryGetRow(id, out var row)) return false;
        return row.ClassJob.RowId == job || id is 29054 or 29055 or 29056 or 29057 or 29711 ||
               id is >= 43243 and <= 43257 && combat.Self.Has(id - 43243 + 4483) ||
               id == 43291 && combat.Self.Has(4516);
    }

    private bool GroundReady(uint id)
    {
        var manager = ActionManager.Instance();
        return actionable && manager != null && IsAllowedAction(id) &&
            manager->GetActionStatus(ActionType.Action, id, 0xE0000000) == 0;
    }

    private bool CanUse(PvpIntent intent) => CanUse(intent, manualAim: false);

    private bool CanUse(PvpIntent intent, bool manualAim)
    {
        var manager = ActionManager.Instance();
        if (!actionable || manager == null || !intent.Target.Available || !IsAllowedAction(intent.Action)) return false;
        var id = intent.Action;
        if (!manualAim && IsExperimentalPacketActionInFlight(id, combat.Now)) return false;
        var shape = Shape(id);
        if (id == submittedLb?.Action || (shape.Limit || intent.Limit) &&
            (submittedLb != null || experimentalPacketGate.IsLimitInFlight(combat.Now))) return false;
        if (PvpRotation.RequiresSwap(id) && Adjusted(PvpRotation.Button(id)) != id) return false;
        if (id == 29054 && combat.Self.Guard || id == 29057 && combat.Self.Has(1342)) return false;
        if (intent.Reason == "职业循环" && Plugin.Data.GetExcelSheet<SheetAction>().TryGetRow(id, out var row) &&
            row.ActionCombo.RowId != 0 && row.ActionCombo.RowId != combat.Combo &&
            !(id is 29417 or 29419 && combat.Combo == 29418) && id != 39167 &&
            Adjusted(PvpRotation.Button(id)) != id) return false;
        if (id == 29066 && !intent.Target.CanCover(character)) return false;
        var point = intent.Point;
        if (shape.Ground)
        {
            if (!point.HasValue || !float.IsFinite(point.Value.LengthSquared())) return false;
            var offset = new Vector2(point.Value.X, point.Value.Z) - combat.Self.Xz;
            if (offset.LengthSquared() > (shape.Range + 0.1f) * (shape.Range + 0.1f)) return false;
            if (intent.Reason == "职业循环" && !Line(combat.Self.Position, point.Value)) return false;
            return manager->GetActionStatus(ActionType.Action, id, 0xE0000000) == 0;
        }
        if (point != null) return false;
        var target = shape.Hostile || shape.Friendly ? intent.Target : combat.Self;
        if (shape.Hostile && !shape.Friendly && !target.Enemy || !shape.Hostile && target.Enemy) return false;
        var obj = Plugin.ObjectTable.SearchById(target.Id);
        if (obj is not IBattleChara { Address: not 0, IsDead: false, IsTargetable: true } actor ||
            actor.CurrentHp == 0 || actor.EntityId != target.Id ||
            !manualAim && (actor.CurrentHp != target.Hp || actor.ShieldPercentage != target.Shield)) return false;
        if (target.Id != character)
        {
            var local = Plugin.ObjectTable.LocalPlayer;
            if (local == null || local.Address == 0 || target.Enemy != IsEnemy(actor) && !training) return false;
            if (!ActionManager.CanUseActionOnTarget(id, (NativeObject*)actor.Address) ||
                CheckNativeRange(id, (NativeObject*)local.Address, (NativeObject*)actor.Address) != 0) return false;
        }
        return manager->GetActionStatus(ActionType.Action, id, actor.GameObjectId) == 0;
    }

    private void Act()
    {
        var manager = ActionManager.Instance();
        if (manager == null) return;
        adjusted.Clear();
        combat.Combo = manager->Combo.Timer > 0 ? manager->Combo.Action : 0;
        combat.InLimitBreak = submittedLb != null || experimentalPacketGate.IsLimitInFlight(combat.Now) ||
            combat.Now - lastActionAt < 1000 &&
            lastAction is 29537 or 29515 or 29516 or 29485 or 29497 or 39190 or 29553;
        var cfg = Config;
        var teach = cfg.Rotation.Mode == PvpRunMode.Teach;
        requests.First(combat.Now, teach ? PvpRunMode.Teach : combat.Mode);
        if (teach && combat.Mode != PvpRunMode.Teach)
        {
            recommendation = 0;
            machinist?.Suspend("教学已暂停");
            state = "教学已暂停";
            return;
        }
        combat.Selected = combat.SelectTarget();
        var waitForMachinist = MachinistActive && machinist != null && Plugin.Config.MachinistTrigger.AutoTarget;
        if (!waitForMachinist) UpdateHardTarget(teach);
        if (combat.GuardLocked || combat.Now < guardUntil)
        {
            recommendation = 0;
            state = "防御保护中";
            machinist?.Suspend(state);
            return;
        }
        if (combat.Now < nextAction || manager->AnimationLock > 0 || IsExperimentalPacketLocked(combat.Now) ||
            combat.Self.Cast != 0 || manager->ActionQueued || manager->AreaTargetingActionId != 0)
        {
            if (!teach && MachinistActive) machinist?.Update(observeOnly: true);
            if (waitForMachinist && !machinist!.OwnsTarget) UpdateHardTarget(teach);
            return;
        }

        var continued = false;
        PvpIntent? move = !training ? combat.Survive() : null;
        if (move == null && !teach && MachinistActive && machinist?.AwaitingHit == true)
        {
            machinist.Update();
            continued = true;
            if (machinist.Busy)
            {
                state = machinist.Status;
                recommendation = 0;
                return;
            }
        }
        uint? requestId = null;
        if (move == null && requests.Active) move = requests.Next(combat, out requestId);
        if (!training)
        {
            move ??= PendingMirror() ?? RequestedArea() ?? combat.Finish();
            if (move == null && cfg.Limit.Allowed(combat.Duty, job)) move = combat.Limit(LimitActions());
        }
        else if (cfg.Assist.Aoe || cfg.Assist.Sync) move ??= RequestedArea();

        if (move == null && !teach)
        {
            if (!continued) machinist?.Update();
            if (job == 31 && Plugin.Config.MachinistTrigger.Enabled && machinist?.Busy == true)
            {
                state = "机工斩杀处理中";
                recommendation = 0;
                return;
            }
        }
        else if (teach) machinist?.Suspend("教学模式");
        else if (!continued && MachinistActive) machinist?.Update(observeOnly: true);
        if (waitForMachinist && !machinist!.OwnsTarget) UpdateHardTarget(teach);
        move ??= combat.Rotate() ?? (!training ? combat.Sprint() : null);
        if (move is not { } decision)
        {
            if (combat.Now - recommendedAt > 1000) recommendation = 0;
            return;
        }
        recommendation = decision.Action;
        recommendationTarget = decision.Target.Id;
        recommendedAt = combat.Now;
        if (teach)
        {
            state = "教学模式 · 仅提示";
            if (cfg.Rotation.TeachTarget && decision.Target.Enemy && combat.InCombat) Select(decision.Target);
            return;
        }
        Submit(decision, requestId);
    }

    private void UpdateHardTarget(bool teach)
    {
        var cfg = Config;
        if (cfg.Targets.Enabled && cfg.Targets.HardTarget && cfg.Rotation.Mode != PvpRunMode.Manual && !teach &&
            combat.Now >= nextSelect && restoreAt == 0 && !training)
        {
            nextSelect = combat.Now + cfg.Targets.Interval;
            if (combat.Selected != null)
                Select(combat.Selected);
            else if (ownedTarget != 0 && combat.Units.TryGetValue(ownedTarget, out var prior) &&
                cfg.Targets.AvoidChiten && prior.Chiten && Plugin.Targets.Target?.EntityId == ownedTarget)
            {
                Plugin.Targets.Target = null;
                ownedTarget = 0;
            }
        }
    }

    private void Select(PvpUnit target)
    {
        if (training || !target.Available || !target.Enemy || Plugin.Targets.Target?.EntityId == target.Id) return;
        if (Plugin.ObjectTable.SearchById(target.Id) is not IBattleChara { Address: not 0, IsTargetable: true } obj ||
            obj.IsDead || !IsEnemy(obj)) return;
        Plugin.Targets.Target = obj;
        ownedTarget = target.Id;
    }

    private PvpActionResult SubmitMachinist(MchSkill skill, uint victim)
    {
        if (job != 31 || !Config.Finish.UseInMachinistPlan(skill, Plugin.Config.MachinistTrigger, training) ||
            !combat.Units.TryGetValue(victim, out var target) || !target.Available || !target.Enemy) return PvpActionResult.Rejected;
        var self = skill == MchSkill.Analysis;
        return Submit(new((uint)skill, self ? combat.Self : target, "机工连招",
            Limit: skill == MchSkill.Marksman && !training, Hits: self ? 0 : 1));
    }

    private PvpActionResult Submit(PvpIntent move, uint? requestId = null)
    {
        var manager = ActionManager.Instance();
        if (manager == null || !actionable || matchEnded || Config.Rotation.Mode == PvpRunMode.Teach ||
            InTransition || Occupied || Plugin.ClientState.TerritoryType != territory ||
            Plugin.ObjectTable.LocalPlayer is not { IsDead: false, IsTargetable: true } me ||
            me.EntityId != character || me.ClassJob.RowId != job || Config.Paused ||
            !(Plugin.ClientState.IsPvPExcludingDen || training && combat.Enemies.Count == 1 &&
                Plugin.Targets.Target?.EntityId == combat.Enemies[0].Id &&
                (move.Target.Id == character || move.Target.Id == combat.Enemies[0].Id)) ||
            !CanUse(move) || !HostReady(move) || manager->AnimationLock > 0 || IsExperimentalPacketLocked(combat.Now) ||
            manager->ActionQueued || manager->AreaTargetingActionId != 0) return PvpActionResult.Rejected;
        if (move.Select && move.Target.Enemy)
        {
            var old = Plugin.Targets.Target?.EntityId ?? 0;
            if (move.Restore && old != move.Target.Id)
            {
                if (restoreAt == 0) restoreTo = old;
                restoreFrom = move.Target.Id;
                restoreAt = combat.Now + 700;
            }
            Select(move.Target);
        }
        var shape = Shape(move.Action);
        if (move.Action == 29097 && move.Target.Enemy && (Config.Limit.OptimizeKnight || pendingArea == move.Action))
        {
            var position = move.Target.Position;
            manager->AutoFaceTargetPosition(&position, move.Target.Id);
        }
        var id = shape.Hostile || shape.Friendly ? move.Target.Id : character;
        var snapshot = move.Snapshot(combat.Now, shape.Limit);
        PvpActionResult result;
        submitting = true;
        try
        {
            if (AwaitExperimentalEffect(snapshot, id, move.Point)) result = PvpActionResult.Pending;
            else
            {
                var accepted = move.Point is { } point
                    ? manager->UseActionLocation(ActionType.Action, move.Action, 0xE0000000, &point)
                    : manager->UseAction(ActionType.Action, move.Action, id);
                result = accepted ? PvpActionResult.Accepted : PvpActionResult.Rejected;
            }
        }
        finally { submitting = false; }
        nextAction = combat.Now + (result == PvpActionResult.Rejected ? 80 : 150);
        if (move.Mirror) MirrorResult(result != PvpActionResult.Rejected);
        if (result == PvpActionResult.Rejected)
        {
            if (combat.Now >= lastDenial + 2000)
            {
                lastDenial = combat.Now;
                detail = $"未受理 · {Name(move.Action)}";
                runLog.Record(PvpLevel.Warning, move.Reason, $"{Name(move.Action)} ({move.Action}) 未受理");
                if (Config.Log) Plugin.Log.Debug("PvP action {ActionId} rejected ({Reason}).", move.Action, move.Reason);
            }
            return result;
        }
        // Consume one-shot requests once, even if delivery is still unknown.
        if (requestId.HasValue) requests.Complete(requestId.Value);
        if (requests.Active) requests.Complete(move.Action);
        if (move.Action == pendingArea) pendingArea = 0;
        if (result == PvpActionResult.Pending)
        {
            detail = $"尚未确认生效 · {Name(move.Action)}";
            runLog.Record(PvpLevel.Debug, move.Reason, $"{Name(move.Action)} ({move.Action}) 等待生效");
        }
        else RecordAcceptedAction(snapshot, combat.Now);
        return result;
    }

    private void RecordAcceptedAction(PvpActionSnapshot move, long readyAt)
    {
        ObserveAcceptedAction(true, move.Action, ActionType.Action, combat.Now);
        if (move.Action == 29054) guardUntil = move.Time + 1000;
        if (!training && move.Limit)
            submittedLb = (move.Time, move.Action, move.Target, move.Hits, gauge);
        combat.Committed(move, readyAt);
        detail = $"已提交 {Name(move.Action)} · {move.Reason}";
        runLog.Record(PvpLevel.Debug, move.Reason, $"{Name(move.Action)} ({move.Action}) 已提交");
        if (move.Time >= lastActionAt)
        {
            lastActionAt = move.Time;
            lastAction = move.Action;
        }
        history.Enqueue((combat.Now, move.Action, move.Reason));
        while (history.Count > 32) history.Dequeue();
        if (Config.Log) Plugin.Log.Information("PvP request accepted: {ActionId} ({Reason}).", move.Action, move.Reason);
    }

    private void RestoreTarget()
    {
        if (restoreAt == 0 || combat.Now < restoreAt) return;
        restoreAt = 0;
        if (Plugin.Targets.Target?.EntityId != restoreFrom) return;
        Plugin.Targets.Target = restoreTo != 0 && Plugin.ObjectTable.SearchById(restoreTo) is
            { IsDead: false, IsTargetable: true } target ? target : null;
        ownedTarget = 0;
    }

    private void ObserveLb()
    {
        var lb = LimitBreakController.Instance();
        var valid = lb != null && lb->IsPvP && lb->BarUnits != 0;
        gauge = valid ? Math.Clamp(lb->CurrentUnits / (float)(lb->BarUnits * Math.Max(1, (int)lb->BarCount)), 0, 1) : 0;
        gaugeTimer.Observe(combat.Now, job, gauge, valid);
        if (submittedLb is { } sent)
        {
            if (combat.Now - sent.Time > PvpLimitBreak.ConfirmationMs)
            {
                runLog.Record(PvpLevel.Warning, "极限技", $"{Name(sent.Action)} 未确认生效，未计入统计");
                submittedLb = null;
            }
            else if (valid && gauge + 0.05f < sent.Gauge || Remaining(sent.Action) > 0) ConfirmLimit(sent.Action);
        }
        for (var i = watched.Count - 1; i >= 0; i--)
        {
            var (until, target) = watched[i];
            if (combat.Now > until) watched.RemoveAt(i);
            else if (Plugin.ObjectTable.SearchById(target) is IBattleChara actor && (actor.IsDead || actor.CurrentHp == 0))
            {
                sessionDefeats++;
                Config.Limit.Defeated++;
                runLog.Record(PvpLevel.Info, "极限技", "主目标在技能释放后 5 秒内倒地");
                watched.RemoveAt(i);
                Plugin.Config.Save();
            }
        }
    }

    private void ConfirmLimit(uint action)
    {
        if (submittedLb is not { } sent || sent.Action != action) return;
        submittedLb = null;
        var lb = Config.Limit;
        sessionFires++;
        lb.Uses++;
        sessionAffected += sent.Hits;
        lb.Affected += sent.Hits;
        runLog.Record(PvpLevel.Info, "极限技", $"{Name(action)} 已生效，预计覆盖 {sent.Hits} 名敌人");
        if (sent.Hits > 0 && sent.Target != character) watched.Add((sent.Time + 5000, sent.Target));
        if (lb.Chat) Plugin.Chat.Print($"[Keita PvP] 已释放 {Name(action)}，预计覆盖 {sent.Hits} 名敌人。");
        if (lb.Sound) UIGlobals.PlayChatSoundEffect((uint)lb.SoundId);
        Plugin.Config.Save();
    }

    private void ResetActions()
    {
        adjusted.Clear();
        watched.Clear();
        history.Clear();
        requests.Clear();
        restoreAt = guardUntil = lastActionAt = 0;
        lastAction = pendingArea = 0;
        testPoint = null;
        submittedLb = null;
        gauge = 0;
        gaugeTimer.Clear();
        experimentalPacketGate.Reset();
        detail = "";
    }
}
