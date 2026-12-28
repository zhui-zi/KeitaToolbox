using System;
using System.Collections.Generic;
using System.Numerics;
using Dalamud.Game.ClientState.Conditions;
using Dalamud.Game.ClientState.Objects.Enums;
using Dalamud.Game.ClientState.Objects.SubKinds;
using Dalamud.Game.ClientState.Objects.Types;
using FFXIVClientStructs.FFXIV.Client.Game;
using Lumina.Excel.Sheets;
using GameObject = FFXIVClientStructs.FFXIV.Client.Game.Object.GameObject;
using static KeitaToolbox.MachinistTriggerPolicy;
using Action = System.Action;

namespace KeitaToolbox;

internal sealed partial class MachinistTriggerFeature : IDisposable
{
    private readonly Action openSettings;
    private readonly Dictionary<uint, MchObservation> observations = new();
    private readonly List<(IBattleChara Actor, MchTarget Snapshot, MchEffects Effects)> enemies = new(48);
    private readonly List<IBattleChara> casters = new(24);
    private readonly List<IBattleChara> nearby = new();
    private readonly List<uint> expired = new();
    private string statusText = "已暂停";
    internal string Status => statusText;
    private string detailText = "当前没有斩杀计划";
    private MchSkill? nextSkill;
    private uint territory;
    private long nextScan;
    private bool lastScanObservedOnly;
    private long nextPrune;
    private long retryAt;
    private MchRequest? pending;
    private readonly MchImpactTiming timing = new();
    private MchReservation reservation;
    private bool reserved;
    private uint followTarget;
    private long followUntil;
    private MchArena arena;
    internal bool Busy => pending != null || reserved;
    internal bool AwaitingHit => pending != null;
    internal bool OwnsTarget => Plugin.Config.MachinistTrigger.AutoTarget &&
        (Busy || followTarget != 0 && Environment.TickCount64 <= followUntil);
    internal Func<MchSkill, uint, PvpActionResult>? SubmitAction { get; set; }

    internal void ObserveEffect(uint action, uint target, long time)
    {
        if (pending is { } shot) pending = shot.Observe(action, target, time);
    }

    internal void Suspend(string reason)
    {
        if (statusText != reason || Busy || nextSkill != null) Reset(reason);
    }

    private readonly record struct Decision(IBattleChara Target, MchTarget Snapshot, MchPlan Plan);

    internal MachinistTriggerFeature(Action openSettings)
    {
        this.openSettings = openSettings;
        Plugin.PluginInterface.UiBuilder.Draw += DrawPanel;
    }

    public void Dispose()
    {
        Plugin.PluginInterface.UiBuilder.Draw -= DrawPanel;
        Reset("已暂停");
    }

    private void Reset(string reason)
    {
        statusText = reason;
        detailText = "当前没有斩杀计划";
        nextSkill = null;
        pending = null;
        reservation = default;
        reserved = false;
        followTarget = 0;
        retryAt = 0;
        observations.Clear();
        enemies.Clear();
        casters.Clear();
        nearby.Clear();
    }

    internal void Update(bool observeOnly = false)
    {
        var settings = Plugin.Config.MachinistTrigger;
        if (!settings.Enabled)
        {
            if (statusText != "已暂停")
                Reset("已暂停");
            return;
        }

        var now = Environment.TickCount64;
        if (now < nextScan && (observeOnly || !lastScanObservedOnly))
            return;
        lastScanObservedOnly = observeOnly;
        nextScan = now + (settings.FastScan ? 0 : 50);
        var client = Plugin.ClientState;
        if (!client.IsLoggedIn || client.IsGPosing || Plugin.Condition[ConditionFlag.BetweenAreas] ||
            Plugin.Condition[ConditionFlag.BetweenAreas51] || Plugin.Condition[ConditionFlag.LoggingOut] ||
            Plugin.ObjectTable.LocalPlayer is not { Address: not 0 } player || player.ClassJob.RowId != 31)
        {
            Suspend("等待切换为机工士");
            return;
        }
        if (client.TerritoryType != 250 && !client.IsPvPExcludingDen)
        {
            Suspend("等待进入 PvP · 狼狱停船场可选中木人练习");
            return;
        }
        if (territory != client.TerritoryType)
        {
            Reset("正在寻找斩杀机会");
            var zone = client.TerritoryType;
            if (zone == 250) arena = MchArena.Training;
            else
            {
                if (!Plugin.Data.GetExcelSheet<TerritoryType>().TryGetRow(zone, out var row))
                {
                    Suspend("等待区域数据");
                    return;
                }
                arena = row.TerritoryIntendedUse.RowId switch
                {
                    18 => MchArena.Frontline,
                    39 => MchArena.RivalWings,
                    _ => MchArena.Crystal,
                };
            }
            territory = zone;
        }

        if (player.IsDead || !player.IsTargetable || player.CurrentHp == 0 || player.StatusList.Address == 0 ||
            Plugin.Condition[ConditionFlag.Mounted] || Plugin.Condition[ConditionFlag.Occupied] ||
            Plugin.Condition[ConditionFlag.WatchingCutscene] || Plugin.Condition[ConditionFlag.OccupiedInCutSceneEvent])
        {
            Reset("等待自身可行动");
            return;
        }
        var self = ReadEffects(player);
        if (self.Guarded)
        {
            Reset("防御中");
            return;
        }
        try
        {
            Scan(player, self, settings, now, observeOnly);
        }
        finally
        {
            enemies.Clear();
            casters.Clear();
            nearby.Clear();
        }
    }

    private void ObserveEnemy(IBattleChara actor, in MchEffects self, long now, ref bool hold)
    {
        var effects = ReadEffects(actor);
        var id = actor.EntityId;
        var snapshot = new MchTarget((int)actor.CurrentHp, (int)actor.MaxHp, actor.ShieldPercentage,
            actor.ClassJob.RowId, arena, self.Against(id) * effects.Taken, effects.BattleHigh, effects.Guarded,
            effects.Invulnerable || effects.Mesotes && !self.HasPain,
            false, self.AnalysisMs, Bonuses: self.WithTarget(effects));
        if (!observations.TryGetValue(id, out var history))
            observations[id] = history = new MchObservation();
        var ownHit = false;
        if (pending is { } request && request.Target == id)
        {
            hold = request.Waiting(snapshot, now);
            if (!hold)
            {
                timing.Record(request, snapshot, now);
                ownHit = request.Skill != MchSkill.Analysis &&
                    (snapshot.Hp < request.Hp || snapshot.ShieldPercent < request.Shield);
            }
        }
        snapshot = history.Observe(snapshot, now, ownHit);
        enemies.Add((actor, snapshot, effects));
    }

    private unsafe void Scan(IPlayerCharacter player, in MchEffects self, MachinistTriggerSettings settings, long now,
        bool observeOnly)
    {
        var manager = ActionManager.Instance();
        if (manager == null)
        {
            Reset("等待动作管理器");
            return;
        }
        var hold = pending is { Skill: MchSkill.Analysis } analysis &&
            self.AnalysisMs <= 0 && now - analysis.Sent < 1600;
        if (arena == MchArena.Training)
        {
            if (Plugin.Targets.Target is not IBattleNpc { Address: not 0, NameId: 541 } dummy || !IsLive(dummy))
            {
                Reset("请选中木人");
                return;
            }
            ObserveEnemy(dummy, self, now, ref hold);
        }
        else
        {
            foreach (var actor in Plugin.ObjectTable.PlayerObjects)
            {
                if (actor is not IPlayerCharacter || !IsLive(actor) || actor.EntityId == player.EntityId ||
                    Vector3.DistanceSquared(actor.Position, player.Position) > 55 * 55)
                    continue;
                if (IsEnemy(actor))
                    ObserveEnemy(actor, self, now, ref hold);
                else if (actor.IsCasting && (actor.StatusFlags & (StatusFlags.PartyMember | StatusFlags.AllianceMember)) != 0)
                    casters.Add(actor);
            }
        }
        Prune(now);
        if (now > followUntil) followTarget = 0;
        if (hold)
        {
            statusText = pending?.Skill == MchSkill.Analysis ? "等待分析生效" : "等待目标血量更新";
            return;
        }
        pending = null;
        reserved = false;
        nextSkill = null;
        if (observeOnly) return;

        Span<MchCandidate> available = stackalloc MchCandidate[SkillOrder.Length];
        var count = GetAvailable(manager, player, self, settings, available);
        var checkedNearby = false;
        Span<MchCandidate> usable = stackalloc MchCandidate[SkillOrder.Length];
        Span<MchIncoming> incoming = stackalloc MchIncoming[24];
        Decision? best = null;
        foreach (var (actor, observed, effects) in enemies)
        {
            if (observed.Invulnerable || count == 0 ||
                Plugin.Config.Pvp.Targets.AvoidChiten && observed.Job == 34 && effects.Chiten)
                continue;
            var id = actor.EntityId;
            var snapshot = observed;
            var used = 0;
            var distance = Vector3.Distance(player.Position, actor.Position) - player.HitboxRadius - actor.HitboxRadius;
            foreach (var candidate in available[..count])
            {
                if (candidate.Skill != MchSkill.Analysis && distance > candidate.Range + 1)
                    continue;
                if (candidate.Skill != MchSkill.Analysis &&
                    !CanTarget(manager, player, actor, candidate.Skill, false))
                    continue;
                if (candidate.Skill == MchSkill.Scattergun)
                {
                    if (!checkedNearby)
                    {
                        FindNearbyTargets(player);
                        checkedNearby = true;
                    }
                    snapshot = snapshot with { Isolated = IsSingleTarget(player, actor) };
                }
                usable[used++] = candidate;
            }
            if (used == 0 || used == 1 && usable[0].Skill == MchSkill.Analysis)
                continue;
            var castCount = ReadIncoming(actor, effects, incoming);
            var plan = Select(settings, snapshot, usable[..used], incoming[..castCount]);
            if (plan is not { } valid)
                continue;
            if (best == null || valid.BetterThan(best.Value.Plan, id == followTarget, best.Value.Target.EntityId == followTarget))
                best = new Decision(actor, snapshot, valid);
        }

        if (best is not { } decision)
        {
            statusText = "正在寻找斩杀机会";
            detailText = enemies.Count == 0 ? "射程内没有敌方目标" : "暂无能在命中窗口内击倒目标的组合";
            if (count == 0 || count == 1 && available[0].Skill == MchSkill.Analysis)
            {
                var enabled = false;
                foreach (var skill in SkillOrder)
                    enabled |= skill != MchSkill.Analysis && !settings.DisabledSkills.Contains(skill);
                statusText = enabled ? "等待技能就绪" : "未启用攻击技能";
            }
            return;
        }

        var target = decision.Target;
        var next = decision.Plan.Next;
        nextSkill = next;
        Describe(decision);
        if (!IsValidTarget(target))
            return;
        reserved = reservation.Reserve(now, decision.Plan.WaitMs);
        if (settings.AutoTarget && (reserved || decision.Plan.WaitMs == 0) && arena != MchArena.Training &&
            Plugin.Targets.Target?.EntityId != target.EntityId)
            Plugin.Targets.Target = target;
        if (now < retryAt || decision.Plan.WaitMs > 0 || player.IsCasting || manager->AnimationLock > 0 ||
            manager->ActionQueued || manager->AreaTargetingActionId != 0 || Plugin.Condition[ConditionFlag.Casting])
        {
            statusText = "等待技能就绪";
            return;
        }

        var targetId = next == MchSkill.Analysis ? player.GameObjectId : target.GameObjectId;
        if (!settings.Enabled || settings.DisabledSkills.Contains(next) ||
            !IsValidTarget(target) || target.CurrentHp != decision.Snapshot.Hp ||
            target.ShieldPercentage != decision.Snapshot.ShieldPercent ||
            manager->GetAdjustedActionId(BaseId(next)) != (uint)next ||
            (next == MchSkill.Analysis
                ? manager->GetActionStatus(ActionType.Action, (uint)next, targetId) != 0
                : !CanTarget(manager, player, target, next, true)))
        {
            statusText = "等待重新核对目标与技能";
            return;
        }

        var result = SubmitAction?.Invoke(next, target.EntityId) ??
            (manager->UseAction(ActionType.Action, (uint)next, targetId) ? PvpActionResult.Accepted : PvpActionResult.Rejected);
        retryAt = now + 100;
        if (result != PvpActionResult.Rejected)
        {
            pending = new(target.EntityId, next, now, decision.Snapshot.Hp, decision.Snapshot.ShieldPercent, timing.Estimate(next));
            reservation = default;
            followTarget = next == MchSkill.Analysis || decision.Plan.Count > 1 ? target.EntityId : 0;
            followUntil = now + decision.Plan.HitMs + 450;
        }
        statusText = result switch
        {
            PvpActionResult.Accepted => $"已提交{SkillName(next)}",
            PvpActionResult.Pending => $"等待{SkillName(next)}生效",
            _ => "技能未受理，等待复核",
        };
        Record(settings, decision, result);
    }

    private void Prune(long now)
    {
        if (now < nextPrune)
            return;
        nextPrune = now + 2000;
        expired.Clear();
        foreach (var (id, history) in observations)
            if (now - history.LastSeen > 2000)
                expired.Add(id);
        foreach (var id in expired)
            observations.Remove(id);
    }

    private static bool IsLive(IBattleChara actor) => actor.Address != 0 && actor.IsTargetable && !actor.IsDead &&
        actor.CurrentHp > 0 && actor.MaxHp >= actor.CurrentHp && actor.StatusList.Address != 0;

    private void FindNearbyTargets(IPlayerCharacter player)
    {
        foreach (var obj in Plugin.ObjectTable)
        {
            if (obj is not IBattleChara actor || !IsLive(actor) || actor.EntityId == player.EntityId ||
                Vector3.Distance(player.Position, actor.Position) > 12 + actor.HitboxRadius + player.HitboxRadius ||
                !IsEnemy(actor))
                continue;
            nearby.Add(actor);
        }
    }

    private bool IsSingleTarget(IPlayerCharacter player, IBattleChara target)
    {
        // Count the full forward half-plane to avoid assuming a narrow cone at its edges.
        var origin = player.Position;
        var aim = target.Position - origin;
        aim.Y = 0;
        var length = aim.Length();
        foreach (var other in nearby)
            if (other.EntityId != target.EntityId &&
                Vector3.Dot(aim, other.Position - origin) >= -other.HitboxRadius * length)
                return false;
        return length > 0;
    }

    private static unsafe bool IsEnemy(IBattleChara actor) =>
        (actor.StatusFlags & (StatusFlags.PartyMember | StatusFlags.AllianceMember)) == 0 &&
        ActionManager.CanUseActionOnTarget((uint)MchSkill.BlastCharge, (GameObject*)actor.Address);

    private bool IsValidTarget(IBattleChara actor) => IsLive(actor) && (arena == MchArena.Training
        ? actor is IBattleNpc { NameId: 541 } && Plugin.Targets.Target?.GameObjectId == actor.GameObjectId
        : actor is IPlayerCharacter && Plugin.ClientState.IsPvPExcludingDen && IsEnemy(actor));

    private MchEffects ReadEffects(IBattleChara actor)
    {
        var effects = new MchEffects();
        foreach (var status in actor.StatusList)
            effects.Add(status.StatusId, (int)(status.RemainingTime * 1000), status.Param & 0xff, status.SourceId, arena);
        return effects;
    }

    private static uint BaseId(MchSkill skill) => IsTool(skill)
        ? (uint)MchSkill.Drill
        : (uint)(skill == MchSkill.BlazingShot ? MchSkill.BlastCharge : skill);

    private static unsafe bool CanTarget(ActionManager* manager, IBattleChara player, IBattleChara actor,
        MchSkill skill, bool checkCooldown)
    {
        var id = (uint)skill;
        var target = (GameObject*)actor.Address;
        return ActionManager.CanUseActionOnTarget(id, target) &&
               PvpFeature.CheckNativeRange(id, (GameObject*)player.Address, target) == 0 &&
               manager->GetActionStatus(ActionType.Action, id, actor.GameObjectId, checkCooldown, checkCooldown) == 0;
    }

    private unsafe int GetAvailable(ActionManager* manager, IPlayerCharacter player,
        in MchEffects self, MachinistTriggerSettings settings, Span<MchCandidate> output)
    {
        var count = 0;
        foreach (var skill in SkillOrder)
        {
            if (!Plugin.Config.Pvp.Finish.UseInMachinistPlan(skill, settings, arena == MchArena.Training) ||
                IsTool(skill) && self.Tool != skill ||
                skill == MchSkill.EagleEye && !self.EagleEye ||
                skill == MchSkill.BlazingShot && self.OverheatMs <= 100 ||
                skill == MchSkill.BlastCharge && self.OverheatMs > 0 ||
                manager->GetAdjustedActionId(BaseId(skill)) != (uint)skill)
                continue;
            var id = (uint)skill;
            if (skill == MchSkill.Analysis && (self.AnalysisMs > 0 ||
                manager->GetActionStatus(ActionType.Action, id, player.GameObjectId, false, false) != 0))
                continue;
            var ready = CooldownMs(manager, id, skill == MchSkill.Analysis || IsTool(skill));
            if (ready > settings.HorizonSeconds * 1000)
                continue;
            var range = ActionManager.GetActionRange(id);
            output[count++] = new MchCandidate(skill, ready,
                skill == MchSkill.BlazingShot ? self.OverheatMs - 100 : int.MaxValue,
                range > 0 ? range : float.MaxValue, timing.Estimate(skill));
        }
        return count;
    }

    private static unsafe int CooldownMs(ActionManager* manager, uint id, bool charged)
    {
        static int Remaining(ActionManager* manager, int group, bool charged)
        {
            if (group is < 0 or >= 80)
                return 0;
            var timer = manager->GetRecastGroupDetail(group);
            if (timer == null || !timer->IsActive)
                return 0;
            var duration = charged ? timer->Total / 2 : timer->Total;
            return Math.Max(0, (int)Math.Ceiling((duration - timer->Elapsed) * 1000));
        }

        var group = manager->GetRecastGroup((int)ActionType.Action, id);
        var shared = manager->GetAdditionalRecastGroup(ActionType.Action, id);
        var own = charged && manager->GetCurrentCharges(id) > 0 ? 0 : Remaining(manager, group, charged);
        return Math.Max(own, Remaining(manager, shared, false));
    }

    private int ReadIncoming(IBattleChara target, in MchEffects effects, Span<MchIncoming> output)
    {
        if (effects.Guarded)
            return 0;
        var count = 0;
        foreach (var ally in casters)
        {
            if (ally.CastTargetObjectId != target.GameObjectId || ally.TotalCastTime <= ally.CurrentCastTime)
                continue;
            var potency = IncomingPotency(ally.CastActionId);
            if (potency == 0)
                continue;
            var delay = (int)((ally.TotalCastTime - ally.CurrentCastTime) * 1000) + 550;
            var damage = (int)(potency * effects.Taken * JobModifier(arena, target.ClassJob.RowId) *
                               (arena == MchArena.Frontline ? 0.85m : 1m));
            output[count++] = new MchIncoming(delay, damage);
            if (count == output.Length)
                break;
        }
        return count;
    }

    internal static int IncomingPotency(uint action) => action switch
    {
        29223 or 29231 or 29242 or 29391 or 29402 or 29664 or 41486 => 6000,
        29649 => 6750,
        29650 => 11250,
        29651 => 15000,
        41473 => 13500,
        41480 => 20000,
        _ => 0,
    };
}
