using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using Dalamud.Hooking;
using FFXIVClientStructs.FFXIV.Client.Game.Character;
using FFXIVClientStructs.FFXIV.Client.Game.Object;

namespace KeitaToolbox;

internal sealed unsafe partial class PvpFeature
{
    private readonly ConcurrentQueue<PvpEvent> incoming = new();
    private readonly Dictionary<(uint Actor, uint Action), long> observedSkills = [];
    private readonly Dictionary<uint, (uint Action, float Elapsed)> castSeen = [];
    private readonly Queue<PvpEvent> mirrors = new(4);
    private Hook<ActionEffectHandler.Delegates.Receive>? events;
    private long retryHookAt, nextMirror;
    private int mirrorAttempts, eventErrors;
    private bool eventError;
    private uint sourceId;

    private void OnEffect(uint casterEntityId, Character* casterPtr, Vector3* targetPos, ActionEffectHandler.Header* header,
        ActionEffectHandler.TargetEffects* effects, GameObjectId* targetIds)
    {
        var original = events!.OriginalDisposeSafe;
        try
        {
            if (header != null && header->ActionType == 1 && header->NumTargets <= 32 &&
                header->ActionId != 0 && incoming.Count < 256)
            {
                var now = Environment.TickCount64;
                var action = header->ActionId;
                var target = header->AnimationTargetId.ObjectId;
                if (target is 0 or 0xE0000000 && targetIds != null && header->NumTargets != 0) target = targetIds[0].ObjectId;
                Vector3? point = targetPos != null && float.IsFinite(targetPos->LengthSquared()) ? *targetPos : null;
                incoming.Enqueue(new(casterEntityId, target, action, now, point, Sequence: header->GlobalSequence,
                    SourceSequence: header->SourceSequence));
                if (targetIds != null && effects != null && casterEntityId != character)
                {
                    for (var i = 0; i < header->NumTargets; i++)
                    {
                        if (targetIds[i].ObjectId != character) continue;
                        if (target != character)
                            incoming.Enqueue(new(casterEntityId, character, action, now, point, Primary: false));
                        foreach (var effect in effects[i].Effects)
                            if (effect.Type == 14 && (effect.Param4 & 0x80) == 0 && effect.Value != 0)
                                incoming.Enqueue(new(casterEntityId, character, action, now, point, effect.Value,
                                    header->GlobalSequence, false));
                        break;
                    }
                }
            }
        }
        catch (Exception)
        {
            System.Threading.Interlocked.Increment(ref eventErrors);
        }
        original(casterEntityId, casterPtr, targetPos, header, effects, targetIds);
    }

    private void EnableEvents()
    {
        if (events is { IsEnabled: true } || combat.Now < retryHookAt) return;
        try
        {
            var address = (nint)ActionEffectHandler.MemberFunctionPointers.Receive;
            if (address == 0) throw new InvalidOperationException("Action effects unavailable.");
            events ??= Plugin.Interop.HookFromAddress<ActionEffectHandler.Delegates.Receive>(address, OnEffect);
            events.Enable();
            eventError = false;
        }
        catch (Exception ex)
        {
            DisableEvents();
            if (!eventError) Plugin.Log.Warning(ex, "PvP action observation unavailable.");
            eventError = true;
            runLog.Record(PvpLevel.Warning, "战斗", "无法观测技能生效事件");
            retryHookAt = combat.Now + 30000;
        }
    }

    private void DisableEvents()
    {
        if (events is { IsEnabled: true }) events.Disable();
        incoming.Clear();
    }

    private void ResetEvents()
    {
        DisableInput();
        DisableEvents();
        mirrors.Clear();
        castSeen.Clear();
        observedSkills.Clear();
        nextMirror = 0;
        mirrorAttempts = 0;
        eventErrors = 0;
    }

    private void UpdateEvents()
    {
        var cfg = Config;
        var s = cfg.Survival;
        var sync = cfg.Assist;
        var watchPackets = (inPvp || training) && (experimentalPacketGate.HasPending ||
            NeedCombat && cfg.Experimental.Packet is { Enabled: true, UseForAutomation: true });
        var watchCombat = inPvp && (cfg.Marks.Chiten || !Access.Restricted && (submittedLb != null || s.Guard ||
            s.Recuperate || s.Purify || s.Guardian || sync.Sync || MachinistActive || cfg.Display.Monitor ||
            cfg.Display.Dancer || cfg.Limit.Enabled || cfg.Finish.Active || sync.Aoe ||
            combat.Mode != PvpRunMode.Off || cfg.Rotation.ShowTimeline));
        if (!watchCombat && !watchPackets)
        {
            if (events is { IsEnabled: true } || !incoming.IsEmpty || castSeen.Count != 0 || mirrors.Count != 0) ResetEvents();
            return;
        }

        EnableEvents();
        if (Access.Restricted)
        {
            // Samurai signs still need confirmed releases, not combat reactions or skill mirroring.
            while (incoming.TryDequeue(out var effect))
                if (combat.Now - effect.Time <= 2000) combat.ObserveZantetsuken(effect);
            return;
        }
        if (!sync.Sync || sync.Host || !actionable || combat.Mode == PvpRunMode.Teach)
        {
            mirrors.Clear();
            mirrorAttempts = 0;
        }

        if (watchCombat && (s.Guard || s.Purify || s.Recuperate))
        {
            foreach (var e in combat.Enemies)
            {
                if (!e.Live || e.Cast == 0) { castSeen.Remove(e.Id); continue; }
                if (e.CastTotal - e.CastTime > 0.35f) continue;
                if (castSeen.TryGetValue(e.Id, out var cast) && cast.Action == e.Cast && e.CastTime >= cast.Elapsed) continue;
                castSeen[e.Id] = (e.Cast, e.CastTime);
                combat.Threats.Observe(new(e.Id, e.CastTarget, e.Cast, combat.Now), s, e.CastTarget == character,
                    e.Distance <= s.AoeRange + e.Radius);
            }
        }

        while (incoming.TryDequeue(out var hit))
        {
            if (combat.Now - hit.Time > 2000) continue;
            if (hit.Caster == character)
            {
                if (!hit.Primary) continue;
                var matched = experimentalPacketGate.TryConfirm(hit, out var confirmed);
                if (matched) RecordAcceptedAction(confirmed, experimentalPacketGate.AnimationLockUntil);
                else if (!watchCombat || experimentalPacketGate.IsActionInFlight(hit.Action, hit.Time)) continue;
                if (MachinistActive) machinist?.ObserveEffect(hit.Action, hit.Target, hit.Time);
                ConfirmLimit(hit);
                if (Shape(hit.Action).Id == 0) continue;
                runLog.Record(PvpLevel.Trace, "战斗", $"{Name(hit.Action)} ({hit.Action}) 已生效");
                combat.ObserveOwn(hit);
                if (!matched && cfg.Rotation.ShowTimeline && (lastAction != hit.Action || hit.Time - lastActionAt > 1000))
                {
                    history.Enqueue((hit.Time, hit.Action, "已生效"));
                    while (history.Count > 12) history.Dequeue();
                }
                continue;
            }
            if (!watchCombat || !combat.Units.TryGetValue(hit.Caster, out var actor) || !actor.Player) continue;
            if (actor.Enemy)
            {
                if (hit.Primary)
                {
                    combat.ObserveZantetsuken(hit);
                    if (cfg.Display.Cooldowns.ContainsKey(hit.Action) || hit.Action == 29432)
                        observedSkills[(actor.Id, hit.Action)] = hit.Time;
                }
                if (hit.Time + 1000 < combat.Now) continue;
                var nearby = false;
                if (s.AoePurify && s.AreaActions.Contains(hit.Action))
                {
                    var shape = Shape(hit.Action);
                    var center = shape.Ground && shape.Range > 0 && hit.Point.HasValue ? hit.Point.Value : actor.Position;
                    nearby = Vector3.Distance(center, combat.Self.Position) <= s.AoeRange + combat.Self.Radius;
                }
                combat.Threats.Observe(hit, s, hit.Target == character, nearby);
                continue;
            }
            if (!hit.Primary || !sync.Sync || sync.Host || !actionable || combat.Mode == PvpRunMode.Teach ||
                !IsSource(actor) || !sync.Actions.Contains(hit.Action) || mirrors.Count >= 4) continue;
            if (mirrors.Any(e => e.Caster == hit.Caster && e.Action == hit.Action &&
                (hit.Sequence != 0 && hit.Sequence == e.Sequence || hit.Time - e.Time < 100))) continue;
            mirrors.Enqueue(hit);
        }
    }

    private bool IsSource(PvpUnit actor)
    {
        if (actor.Id == character || actor.Enemy || !actor.Player || !actor.Live || !(actor.Party || actor.Alliance))
            return false;
        var name = Config.Assist.Source.Trim();
        if (name.Length == 0 || !string.Equals(actor.Name, name, StringComparison.OrdinalIgnoreCase)) return false;
        if (sourceId != 0 && combat.Units.TryGetValue(sourceId, out var chosen) && chosen.Name == name)
            return actor.Id == sourceId;
        return !combat.Allies.Any(x => x.Id != actor.Id && (x.Party || x.Alliance) &&
            string.Equals(x.Name, name, StringComparison.OrdinalIgnoreCase));
    }

    private void PruneEvents()
    {
        foreach (var pair in observedSkills.Where(p => combat.Now - p.Value > 600000 || !combat.Units.ContainsKey(p.Key.Actor)).ToArray())
            observedSkills.Remove(pair.Key);
        foreach (var id in castSeen.Keys.Where(k => !combat.Units.ContainsKey(k)).ToArray()) castSeen.Remove(id);
        foreach (var key in combat.LastSamuraiLb.Where(p => combat.Now - p.Value > 120000).Select(p => p.Key).ToArray())
            combat.LastSamuraiLb.Remove(key);
    }

    private PvpIntent? PendingMirror()
    {
        var opt = Config.Assist;
        if (!opt.Sync || opt.Host || mirrors.Count == 0 || combat.Now < nextMirror) return null;
        var entry = mirrors.Peek();
        if (combat.Now - entry.Time > 1800 + opt.Retries * opt.RetryMs || !opt.Actions.Contains(entry.Action) ||
            !combat.Units.TryGetValue(entry.Caster, out var source) || !IsSource(source))
        {
            MirrorResult(true);
            return null;
        }
        var id = opt.Mappings.GetValueOrDefault(entry.Action, entry.Action);
        var shape = Shape(id);
        if (shape.Id == 0 || !IsAllowedAction(id)) { MirrorResult(true); return null; }
        var target = combat.Units.GetValueOrDefault(entry.Target);
        Vector3? point = null;
        if (shape.Ground)
        {
            var basis = opt.MirrorPoint(shape, Shape(entry.Action), combat.Self.Position, entry.Point, target);
            if (basis != null)
                point = opt.Placement(combat.Self.Position, source.Position, basis.Value, id, shape.Range, Floor);
            if (point == null) { MirrorResult(false); return null; }
            target = combat.Self;
        }
        else if (!shape.Hostile && !shape.Friendly) target = combat.Self;
        if (target == null || !target.Available || target.Enemy && Config.Targets.AvoidChiten && target.Chiten ||
            opt.CheckCaster && !Line(source.Position, point ?? target.Position) ||
            opt.CheckMirror && !Line(combat.Self.Position, point ?? target.Position))
        {
            MirrorResult(false);
            return null;
        }
        var move = new PvpIntent(id, target, "队友同步", point, Mirror: true);
        if (CanUse(move)) return move;
        MirrorResult(false);
        return null;
    }

    private void MirrorResult(bool accepted)
    {
        var opt = Config.Assist;
        if (mirrors.Count == 0) return;
        if (accepted || ++mirrorAttempts > opt.Retries)
        {
            mirrors.Dequeue();
            mirrorAttempts = 0;
            nextMirror = 0;
        }
        else nextMirror = combat.Now + opt.RetryMs;
    }

    private bool HostReady(PvpIntent move)
        => Config.Assist.HostReady(move.Action, character, combat.Allies, move.Point ?? move.Target.Position, Line);

    private PvpIntent? RequestedArea()
    {
        var opt = Config.Assist;
        if (pendingArea == 0) return null;
        if (testPoint.HasValue)
        {
            if (!opt.Sync || combat.Now > areaDeadline) { pendingArea = 0; return null; }
            var test = new PvpIntent(pendingArea, training && combat.Enemies.Count > 0 ? combat.Enemies[0] : combat.Self,
                "地面自测", testPoint);
            return (!opt.CheckCaster || Line(combat.Self.Position, testPoint.Value)) && CanUse(test) ? test : null;
        }
        if (combat.Now > areaDeadline || !opt.Aoe || !opt.AreaActions.TryGetValue(pendingArea, out var minimum))
        {
            pendingArea = 0;
            return null;
        }
        var shape = Shape(pendingArea);
        if (shape.Ground && !GroundReady(pendingArea)) return null;
        var result = PvpAoe.Solve(combat.Self, combat.Enemies, shape, minimum, opt.MaxHeight,
            u => !u.Immune && (!Config.Targets.AvoidChiten || !u.Chiten) && (!opt.CheckCaster || Visible(u)));
        if (result is not { } aim) return null;
        var point = aim.Point;
        if (point != null)
        {
            point = opt.Placement(combat.Self.Position, combat.Self.Position, point.Value, pendingArea, shape.Range, Floor);
            if (point == null || opt.CheckCaster && !Line(combat.Self.Position, point.Value)) return null;
        }
        var move = new PvpIntent(pendingArea, aim.Target, "群攻选点", point, Hits: aim.Hits);
        return CanUse(move) ? move : null;
    }
}
