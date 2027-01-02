using System;
using System.Collections.Generic;
using System.Numerics;
using Dalamud.Game.ClientState.Conditions;
using Dalamud.Game.ClientState.Objects.Enums;
using Dalamud.Game.ClientState.Objects.SubKinds;
using Dalamud.Game.ClientState.Objects.Types;
using Dalamud.Game.DutyState;
using Dalamud.Game.Gui.Dtr;
using FFXIVClientStructs.FFXIV.Client.Game;
using Lumina.Excel.Sheets;
using Action = System.Action;
using NativeCharacter = FFXIVClientStructs.FFXIV.Client.Game.Character.Character;
using NativeObject = FFXIVClientStructs.FFXIV.Client.Game.Object.GameObject;

namespace KeitaToolbox;

internal sealed unsafe partial class PvpFeature : IDisposable
{
    private const string EntryId = "KeitaToolbox.PvP";
    private static PvpSettings Config => Plugin.Config.Pvp;
    private readonly MachinistTriggerFeature? machinist;
    private readonly TreasureForecastFeature? speech;
    private readonly AdvancedToolsFeature? advancedTools;
    private readonly Action open;
    private readonly PvpCombat combat;
    private readonly Dictionary<uint, PvpMotion> motion = [];
    private readonly List<uint> expired = [];
    private readonly List<PvpUnit> pool = new(80);
    private readonly Dictionary<uint, bool> harmful = [];
    private readonly Dictionary<uint, (Vector3 From, Vector3 To, long Until, bool Visible)> sight = [];
    private readonly IDtrBarEntry bar;
    private int used;
    private uint territory, character, job, ownedTarget;
    private long nextScan, nextPrune, nextSelect, nextAction, combatEndedAt;
    private bool active, matchEnded, inPvp, training, actionable, lastCombat, stopped, inCutscene;
    private Vector3 previousPosition;
    private readonly PvpPluginConflicts conflicts = Plugin.PvpPlugins;
    private static PvpAvailability Access => Plugin.PvpAccess;
    private string state = "等待进入 PvP", detail = "";
    private uint recommendation, recommendationTarget;
    private long recommendedAt;
    private int scanFailures;

    internal PvpFeature(MachinistTriggerFeature? machinist, TreasureForecastFeature? speech,
        AdvancedToolsFeature? advancedTools, Action open)
    {
        this.machinist = machinist;
        this.speech = speech;
        this.advancedTools = advancedTools;
        this.open = open;
        combat = new PvpCombat
        {
            Settings = Config, Describe = Shape, Adjust = Adjusted, Charges = Charges, Ready = CanUse,
            Visible = unit => Visible(unit), Cooling = id => Remaining(id) > 0, GroundReady = GroundReady,
        };
        bar = Plugin.DtrBar.Get(EntryId);
        bar.Shown = false;
        bar.OnClick = _ => Cycle();
        Plugin.DutyState.DutyCompleted += Ended;
        Plugin.PluginInterface.UiBuilder.Draw += Draw;
        UpdateIpc();
        if (machinist != null) machinist.SubmitAction = SubmitMachinist;
    }

    public void Dispose()
    {
        if (machinist != null) machinist.SubmitAction = null;
        Plugin.DutyState.DutyCompleted -= Ended;
        Plugin.PluginInterface.UiBuilder.Draw -= Draw;
        foreach (var glyph in jobGlyphs.Values) glyph?.Dispose();
        jobGlyphs.Clear();
        loadingGlyphs.Clear();
        bar.Remove();
        DisposeExperimental();
        ReleaseIpc();
        Reset(true);
        input?.Dispose();
        events?.Dispose();
    }

    private void Ended(IDutyStateEventArgs _)
    {
        if (!inPvp) return;
        matchEnded = true;
        if (Config.Rotation.AutoEnd) stopped = true;
        Reset(false);
    }

    private void Reset(bool zone)
    {
        active = actionable = lastCombat = inCutscene = false;
        motion.Clear();
        sight.Clear();
        combat.Reset();
        ResetEvents();
        ResetActions();
        ResetMarks(zone || matchEnded);
        ResetDisplay(zone);
        ownedTarget = recommendation = recommendationTarget = 0;
        nextScan = nextAction = nextSelect = combatEndedAt = 0;
        if (zone)
        {
            experimentalPacketSequencer.Reset();
            character = job = territory = 0;
            matchEnded = stopped = inPvp = training = false;
        }
    }

    private static bool InTransition => !Plugin.ClientState.IsLoggedIn || Plugin.ClientState.IsGPosing ||
        Plugin.Condition[ConditionFlag.BetweenAreas] || Plugin.Condition[ConditionFlag.BetweenAreas51] ||
        Plugin.Condition[ConditionFlag.LoggingOut];

    private static bool Occupied => Plugin.Condition[ConditionFlag.Mounted] ||
        Plugin.Condition[ConditionFlag.Occupied] || Plugin.Condition[ConditionFlag.OccupiedInCutSceneEvent] ||
        Plugin.Condition[ConditionFlag.WatchingCutscene] || Plugin.Condition[ConditionFlag.WatchingCutscene78] ||
        Plugin.Condition[ConditionFlag.RidingPillion] || Plugin.Condition[ConditionFlag.InFlight];

    internal bool IsPaused => Config.IsPaused(conflicts.HasConflict);
    internal bool IsRunning => active && actionable && !IsPaused;
    private bool AllowsAutomation => Access.AllowsAutomation(Config, conflicts.HasConflict);
    private bool MachinistActive => !Access.Restricted && job == 31 && Plugin.Config.MachinistTrigger.Enabled;
    private bool NeedCombat => !Access.Restricted && (requests.Active || MachinistActive || Config.Targets.Enabled ||
        Config.Finish.Active || Config.Limit.Enabled || ManualAim || Config.Survival.Active || Config.Assist.Sync ||
        Config.Assist.Aoe || Config.Rotation.Mode != PvpRunMode.Off);

    internal void OnAvailabilityChanged()
    {
        // Drop pending actions without discarding ownership of signs and shared fields.
        actionable = false;
        bar.Shown = false;
        nextScan = nextSelect = nextAction = noticeUntil = combatEndedAt = 0;
        lastCombat = false;
        ownedTarget = recommendation = recommendationTarget = lastNativeFocus = 0;
        if (clusterTarget != 0 && local[Config.Marks.ClusterSlot] == clusterTarget)
            local[Config.Marks.ClusterSlot] = 0;
        clusterTarget = 0;
        clusterUntil = 0;
        combat.ClearLife();
        combat.Mode = PvpRunMode.Off;
        ResetActions();
        ResetEvents();
        machinist?.Suspend("已暂停");
        scrollToTop = true;
    }

    internal void Update()
    {
        try
        {
            Tick(Environment.TickCount64);
            scanFailures = 0;
        }
        catch (Exception ex)
        {
            if (scanFailures++ == 0)
            {
                Plugin.Log.Error(ex, "PvP update failed.");
                runLog.Record(PvpLevel.Error, "更新", ex.GetType().Name);
            }
            state = "本轮检查失败，已停止出手";
            actionable = false;
            nextScan = Environment.TickCount64 + 1000;
        }
        try
        {
            UpdateExperimental(Environment.TickCount64);
            experimentalFailures = 0;
        }
        catch (Exception ex)
        {
            if (experimentalFailures++ == 0)
            {
                Plugin.Log.Error(ex, "PvP experimental module update failed.");
                runLog.Record(PvpLevel.Error, "实验模块", ex.GetType().Name);
            }
            var now = Environment.TickCount64;
            SuspendExperimentalPacketRuntime(now);
            StopExperimentalDancer("Canceled", now);
            advancedTools?.ClearPvpNativeRequests();
        }
    }

    private void Tick(long now)
    {
        var cfg = Config;
        var r = cfg.Rotation;
        var restricted = Access.Restricted;
        if (InTransition || Plugin.ObjectTable.LocalPlayer is not { Address: not 0 } player)
        {
            if (territory != 0) Reset(true);
            bar.Shown = false;
            state = "等待角色加载";
            machinist?.Suspend(state);
            return;
        }
        var zone = Plugin.ClientState.TerritoryType;
        var changed = territory != zone || character != player.EntityId;
        if (changed)
        {
            Reset(true);
            machinist?.Suspend("正在切换区域");
            territory = zone;
            character = player.EntityId;
            job = player.ClassJob.RowId;
            stopped = !r.AutoStart && r.Mode != PvpRunMode.Off;
            previousPosition = player.Position;
            if (Plugin.ClientState.IsPvPExcludingDen) runLog.Record(PvpLevel.Info, "对局", $"进入区域 {zone} · {PvpJobs.Name(job)}");
        }
        inPvp = Plugin.ClientState.IsPvPExcludingDen;
        training = territory == 250;
        if (job != player.ClassJob.RowId)
        {
            job = player.ClassJob.RowId;
            machinist?.Suspend("正在切换职业");
            if (r.StopOnJob && inPvp) stopped = true;
            combat.Reset();
            ResetActions();
            ResetEvents();
            ownedTarget = recommendation = 0;
        }
        var watching = Plugin.Condition[ConditionFlag.WatchingCutscene] || Plugin.Condition[ConditionFlag.WatchingCutscene78];
        if (r.StopCutscene && inPvp && watching && !inCutscene)
            stopped = true;
        inCutscene = watching;
        var pause = IsPaused;
        bar.Shown = !restricted && r.ShowBar && (inPvp || training);
        if (bar.Shown) bar.Text = pause ? "PvP · 暂停" : "PvP · " + RotationStatus;
        if (matchEnded || pause || !inPvp && !training && !Access.NeedsOutside(cfg.Display))
        {
            state = matchEnded ? "对局已结束" : cfg.Paused ? "已全部暂停" : pause ? "检测到其他战斗插件，已暂停" : "等待进入 PvP";
            if (active)
            {
                if (pause && inPvp && !matchEnded) CleanupMarks(now);
                else Reset(false);
            }
            if (restricted || pause || matchEnded) machinist?.Suspend(state);
            else machinist?.Update();
            return;
        }

        var scan = markLedger.HasWork || fields.HasWork || Access.NeedsScan(cfg,
            NeedCombat || submittedLb != null || experimentalPacketGate.HasPending || restoreAt != 0);
        if (!scan)
        {
            if (active) Reset(false);
            state = restricted && cfg.Experimental.Active ? "实验模块已启用" : "未启用 PvP 辅助";
            if (!restricted) machinist?.Update();
            return;
        }
        if (now < nextScan) return;
        nextScan = now + (!restricted && cfg.FastScan || MachinistActive && Plugin.Config.MachinistTrigger.FastScan
            ? 0 : NeedCombat ? 33 : 100);
        active = true;
        combat.Now = now;
        combat.Settings = cfg;
        combat.Duty = Plugin.Data.GetExcelSheet<TerritoryType>().TryGetRow(zone, out var row)
            ? PvpJobs.Duty(row.TerritoryIntendedUse.RowId) : PvpDuty.Other;
        combat.Arena = training ? MchArena.Training : combat.Duty switch
        {
            PvpDuty.Frontline => MchArena.Frontline, PvpDuty.Wings => MchArena.RivalWings, _ => MchArena.Crystal,
        };

        var alive = player.CurrentHp > 0 && !player.IsDead && player.StatusList.Address != 0;
        actionable = alive && player.IsTargetable && (inPvp || training) && !Occupied;
        combat.Moving = Vector3.DistanceSquared(previousPosition, player.Position) > 0.0001f;
        previousPosition = player.Position;
        if (!restricted) UpdateCombatState(alive, watching, now);
        Scan(player);
        UpdateEvents();
        experimentalPacketGate.Expire(now);
        UpdateInput();
        if (!restricted)
        {
            ObserveLb();
            UpdateFocus();
        }
        if (inPvp && !watching)
        {
            UpdateMarks(alive && !matchEnded);
            UpdateFields(now, !restricted && alive && !matchEnded);
        }
        if (now >= nextPrune)
        {
            nextPrune = now + 5000;
            expired.Clear();
            foreach (var (id, data) in motion)
                if (now - data.LastSeen > 5000) expired.Add(id);
            foreach (var id in expired) { motion.Remove(id); sight.Remove(id); }
            PruneEvents();
        }

        if (restricted)
        {
            state = !inPvp ? "仅显示雷达" : !alive ? "等待复活" : "运行中";
            return;
        }
        if (!actionable || training && combat.Enemies.Count == 0)
        {
            requests.Clear();
            state = training && combat.Enemies.Count == 0 ? "请选中狼狱停船场木人" : !alive ? "等待复活" :
                inPvp ? "等待角色可行动" : "仅显示雷达与焦点";
            recommendation = 0;
            combat.Threats.Reset();
            machinist?.Suspend(state);
            return;
        }

        state = training ? "木人练习" : "运行中";
        if (!NeedCombat)
        {
            recommendation = 0;
            machinist?.Update();
            return;
        }
        Act();
    }

    private void UpdateCombatState(bool alive, bool watching, long now)
    {
        var cfg = Config;
        var r = cfg.Rotation;
        if (alive && combat.AliveSince == 0) combat.AliveSince = now;
        if (!alive && combat.AliveSince != 0)
        {
            if (r.StopOnDeath) stopped = true;
            combat.ClearLife();
            ResetActions();
            ownedTarget = 0;
        }
        if (!alive) combat.AliveSince = 0;
        combat.InCombat = Plugin.Condition[ConditionFlag.InCombat];
        if (alive && !lastCombat && combat.InCombat && r.StartOnCombat && !watching) stopped = false;
        if (lastCombat && !combat.InCombat) combatEndedAt = now;
        if (combat.InCombat) combatEndedAt = 0;
        if (r.StopAfter && combatEndedAt > 0 && now - combatEndedAt >= r.StopSeconds * 1000L)
        {
            stopped = true;
            combatEndedAt = 0;
        }
        lastCombat = combat.InCombat;
        combat.Mode = r.EffectiveMode(job, combat.Duty, training, combat.InCombat, stopped);
        var mch = Plugin.Config.MachinistTrigger;
        var planning = MachinistActive && machinist != null && r.Mode != PvpRunMode.Teach;
        combat.MchOwnsLb = planning && cfg.Finish.UseInMachinistPlan(MchSkill.Marksman, mch, training);
        combat.MchOwnsEagle = planning && cfg.Finish.UseInMachinistPlan(MchSkill.EagleEye, mch, training);
        if (restoreAt != 0 && !watching) RestoreTarget();
    }

    private void Scan(IPlayerCharacter player)
    {
        used = 0;
        combat.ClearFrame();
        combat.Self = Read(player, player, 0, false);
        combat.Allies.Add(combat.Self);
        var filterMarks = !Access.Restricted && inPvp && (Config.Targets.AttackMark || Config.Targets.FilterStop);
        if (filterMarks) ReadMarks(combat.Now);
        if (training)
        {
            if (Plugin.Targets.Target is IBattleNpc { NameId: 541, IsTargetable: true, IsDead: false, Address: not 0 } dummy)
                combat.Enemies.Add(Read(dummy, player, 541, true));
        }
        else
        {
            foreach (var item in Plugin.ObjectTable.PlayerObjects)
            {
                if (item is not IPlayerCharacter other || other.Address == 0 || other.EntityId == player.EntityId ||
                    other.EntityId is 0 or 0xE0000000 || other.StatusList.Address == 0) continue;
                var unit = Read(other, player, 0, inPvp && IsEnemy(other));
                if (unit.Enemy) combat.Enemies.Add(unit);
                else combat.Allies.Add(unit);
            }
            if (!Access.Restricted && territory == 554 && (Config.Targets.IceA || Config.Targets.IceB))
                foreach (var actor in Plugin.ObjectTable)
                    if (actor is IBattleNpc { NameId: >= 4822 and <= 4845, IsTargetable: true, IsDead: false, Address: not 0 } ice &&
                        IsEnemy(ice)) combat.Enemies.Add(Read(ice, player, ice.NameId, true));
        }

        combat.Current = Plugin.Targets.Target?.EntityId ?? 0;
        if (combat.Current != ownedTarget) ownedTarget = 0;
        if (Access.Restricted) return;
        foreach (var friend in combat.Allies)
        {
            if (!friend.Live || friend.Id == character) continue;
            if (combat.Units.TryGetValue(friend.Target, out var e) && e.Enemy) e.Pressure++;
            if (friend.Cast != 0 && combat.Units.TryGetValue(friend.CastTarget, out var focus) && focus.Enemy &&
                !focus.Guard && (friend.CastTotal - friend.CastTime) * 1000 + 550 <= Config.Finish.AlliedMs)
            {
                var potency = MachinistTriggerFeature.IncomingPotency(friend.Cast);
                var damage = (int)(potency * friend.Effects.Against(focus.Id) * focus.Effects.Taken *
                    MachinistTriggerPolicy.JobModifier(combat.Arena, focus.Job));
                combat.Incoming[focus.Id] = combat.Incoming.GetValueOrDefault(focus.Id) + damage;
            }
        }
    }

    private static bool IsEnemy(IBattleChara actor) =>
        (actor.StatusFlags & (StatusFlags.PartyMember | StatusFlags.AllianceMember)) == 0 &&
        (ActionManager.ClassifyTarget((NativeCharacter*)actor.Address) == ActionManager.TargetCategory.Enemy ||
         actor.IsTargetable && ActionManager.CanUseActionOnTarget(29402, (NativeObject*)actor.Address));

    private PvpUnit Read(IBattleChara actor, IPlayerCharacter player, uint npc, bool enemy)
    {
        if (used == pool.Count) pool.Add(new());
        var unit = pool[used++];
        unit.Id = actor.EntityId;
        unit.ObjectIndex = actor.ObjectIndex;
        unit.Job = actor.ClassJob.RowId;
        unit.World = actor is IPlayerCharacter pc ? pc.HomeWorld.RowId : 0;
        unit.Npc = npc;
        unit.Name = actor.Name.TextValue;
        unit.Enemy = enemy;
        unit.MarkSlot = !Access.Restricted && enemy && (Config.Targets.AttackMark || Config.Targets.FilterStop)
            ? Array.IndexOf(actual, unit.Id) : -1;
        if (unit.MarkSlot < 0 && enemy && Config.Marks.LocalOnly) unit.MarkSlot = Array.IndexOf(local, unit.Id);
        unit.InView = Access.Restricted || !enemy || !Config.Targets.ScreenOnly || Project(actor.Position + Vector3.UnitY, out _);
        unit.Party = (actor.StatusFlags & StatusFlags.PartyMember) != 0;
        unit.Alliance = (actor.StatusFlags & StatusFlags.AllianceMember) != 0;
        unit.Friend = (actor.StatusFlags & StatusFlags.Friend) != 0;
        unit.Team = ((NativeCharacter*)actor.Address)->Battalion;
        unit.Position = actor.Position;
        unit.Radius = actor.HitboxRadius;
        unit.Rotation = actor.Rotation;
        unit.Height = actor.Position.Y - player.Position.Y;
        unit.Distance = Vector2.Distance(unit.Xz, new Vector2(player.Position.X, player.Position.Z));
        unit.Dead = actor.IsDead;
        unit.Hp = unit.Dead ? 0 : (int)actor.CurrentHp;
        unit.MaxHp = (int)actor.MaxHp;
        unit.Mp = actor.CurrentMp;
        unit.MaxMp = actor.MaxMp;
        unit.Shield = actor.ShieldPercentage;
        unit.Targetable = actor.IsTargetable;
        unit.Target = (uint)actor.TargetObjectId;
        unit.Cast = actor.IsCasting ? actor.CastActionId : 0;
        unit.CastTarget = (uint)actor.CastTargetObjectId;
        unit.CastTime = actor.CurrentCastTime;
        unit.CastTotal = actor.TotalCastTime;
        unit.Pressure = unit.LossPerSecond = 0;
        unit.Approach = 0;
        unit.Blocked = unit.Sticky = false;
        unit.Effects = new();
        unit.Statuses.Clear();
        if (actor.StatusList.Address != 0)
        {
            foreach (var s in actor.StatusList)
            {
                var id = s.StatusId;
                if (id == 0) continue;
                var seconds = s.RemainingTime;
                var stacks = s.Param & 255;
                unit.Effects.Add(id, (int)(seconds * 1000), stacks, s.SourceId, combat.Arena);
                var remaining = id == 3149 ? unit.Effects.OverheatMs / 1000f : MathF.Max(0, seconds);
                var own = s.SourceId == character;
                if (own && !harmful.ContainsKey(id))
                    harmful[id] = Plugin.Data.GetExcelSheet<Lumina.Excel.Sheets.Status>().TryGetRow(id, out var status) && status.StatusCategory == 2;
                var debuff = own && harmful.GetValueOrDefault(id);
                unit.Statuses.Add(new(id, s.SourceId, remaining, stacks, debuff));
                if (debuff && remaining > 0 && remaining <= Config.Targets.StickySeconds) unit.Sticky = true;
            }
        }
        if (enemy)
        {
            unit.Blocked = unit.Effects.Mesotes && !combat.Self.Effects.HasPain;
            if (!motion.TryGetValue(unit.Id, out var tracker)) motion[unit.Id] = tracker = new();
            tracker.Observe(unit, combat.Self.Xz, combat.Now);
        }
        combat.Units[unit.Id] = unit;
        return unit;
    }
}
