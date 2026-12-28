using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using System.Runtime.InteropServices;
using Dalamud.Game.ClientState.Objects.SubKinds;
using Dalamud.Game.ClientState.Objects.Types;
using Dalamud.Hooking;
using FFXIVClientStructs.FFXIV.Client.Game;
using FFXIVClientStructs.FFXIV.Client.Game.Control;
using FFXIVClientStructs.FFXIV.Client.Game.Object;
using OmenTools.Info.Game.Enums;
using OmenTools.Interop.Game;
using OmenTools.Interop.Game.Models;
using OmenTools.OmenService;
using NativeCharacter = FFXIVClientStructs.FFXIV.Client.Game.Character.Character;
using NativeObject = FFXIVClientStructs.FFXIV.Client.Game.Object.GameObject;
using SheetAction = Lumina.Excel.Sheets.Action;

namespace KeitaToolbox;

internal sealed unsafe partial class PvpFeature
{
    private const string CharacterSpeedContainerOffsetSignature = "48 81 C1 ?? ?? ?? ?? F3 0F 10 35";
    private const string BeaconLosCheckSignature = "48 8B C4 48 81 EC ?? ?? ?? ?? 0F 29 70 ?? 0F 57 C0";
    private const string ActionRequirementsSignature =
        "48 89 5C 24 ?? 48 89 6C 24 ?? 48 89 74 24 ?? 57 41 54 41 55 41 56 41 57 48 83 EC ?? 4C 8B 35 ?? ?? ?? ?? 48 8B D9";
    private const string GetRadiusSignature =
        "40 53 48 83 EC ?? 48 8B D9 80 FA 01 75 ?? 48 8B 01 FF 50 10 83 F8 01 75 ??";
    private const string TargetBlockedSignature = "75 ?? B8 ?? ?? ?? ?? EB ?? 41 81 FE";

    private delegate uint ExperimentalActionRangeDelegate(uint actionId, NativeObject* source, NativeObject* target);
    private delegate bool ExperimentalBeaconLosDelegate(nint actionManager, nint beacon, Vector3* playerPosition);
    private delegate long ExperimentalRequirementsDelegate(nint actionManager, uint actionId, nint actionRow);
    private delegate float ExperimentalGetRadiusDelegate(nint gameObject, byte adjust);

    private Hook<ExperimentalActionRangeDelegate>? experimentalRangeHook;
    private Hook<ExperimentalBeaconLosDelegate>? experimentalBeaconHook;
    private Hook<ExperimentalRequirementsDelegate>? experimentalRequirementsHook;
    private MemoryPatch? experimentalTargetBlockedPatch;
    private Hook<ExperimentalGetRadiusDelegate>? experimentalRadiusHook;
    private string experimentalRangeError = "", experimentalBeaconError = "", experimentalRequirementsError = "";
    private string experimentalTargetBlockedError = "", experimentalRadiusError = "", experimentalHideError = "";
    private long nextExperimentalRetry;
    private nint experimentalSpeedOffset;
    private long nextExperimentalSpeedOffsetScan;
    private bool experimentalHideRegistered;
    private int experimentalHideIntercepts;
    private int experimentalFailures;

    private MovementInputController? experimentalDancerMover;
    private bool experimentalDancerMoverUnavailable;
    private long nextExperimentalDancerMoverRetry;
    private bool experimentalDancerPulsing, experimentalDancerHasObservation;
    private uint experimentalDancerActor;
    private Vector3 experimentalDancerOrigin, experimentalDancerForward;
    private long experimentalDancerStartedAt, experimentalDancerLastProgressAt, experimentalDancerElapsedMs;
    private float experimentalDancerFurthest, experimentalDancerTargetDistance;
    private float experimentalDancerMaxForward, experimentalDancerMaxHorizontal;
    private int experimentalDancerStarts;
    private string experimentalDancerStop = "None";

    private bool ExperimentalBlocked => Config.Paused || matchEnded || scanFailures > 0 ||
        Config.PauseWithOtherPlugins && conflicts.Length != 0;

    private void UpdateExperimental(long now)
    {
        var exp = Config.Experimental;
        var blocked = ExperimentalBlocked;
        var player = Plugin.ObjectTable.LocalPlayer;
        var loaded = Plugin.ClientState.IsLoggedIn && Plugin.ClientState.TerritoryType != 0 &&
                     !InTransition && player is { Address: not 0 };
        var alive = loaded && player is { IsDead: false } && player.CurrentHp > 0;
        var gateBlocked = blocked || !loaded || !alive;

        UpdateExperimentalDancer(now, blocked, player, alive);
        if (!loaded || !alive || blocked) StopExperimentalDancer("Canceled", now);

        var job = loaded ? player!.ClassJob.RowId : 0u;
        var hasSkyHigh = false;
        if (loaded && job == 22 && exp.DragoonSpeed && !player!.IsDead && player.Address != 0)
        {
            try
            {
                foreach (var status in player.StatusList)
                    if (status.StatusId == 3180) { hasSkyHigh = true; break; }
            }
            catch (Exception) { }
        }
        if (exp.SpeedEnabled || exp.DragoonSpeed) EnsureExperimentalSpeedOffset(now);
        var factor = PvpExperimentalPolicy.SelectSpeedMultiplier(exp.SpeedEnabled, exp.SpeedFactor,
            exp.DragoonSpeed, job == 22, hasSkyHigh, exp.DragoonMultiplier);
        var speedActive = alive && !blocked && experimentalSpeedOffset != 0 && factor > 1;
        var speedContainer = speedActive ? (nint)player!.Address + experimentalSpeedOffset : 0;
        advancedTools?.SetPvpNativeRequests(speedActive, speedContainer, factor,
            !gateBlocked && (exp.MoveForbiddenBypass || experimentalDancerPulsing), !gateBlocked && exp.NoFall);

        ReconcileExperimentalHooks(now, gateBlocked);
        UpdateExperimentalHideTargetRegistration(now, gateBlocked);
        UpdateExperimentalPacketRuntime(now, gateBlocked);
    }

    private void DisposeExperimental()
    {
        StopExperimentalDancer("Canceled", Environment.TickCount64);
        experimentalDancerMover?.Dispose();
        experimentalDancerMover = null;
        advancedTools?.SetPvpNativeRequests(false, 0, 1, false, false);
        DisposeExperimentalPacketRuntime();
        UnregisterExperimentalHideTarget();
        DisposeExperimentalHook(ref experimentalRadiusHook);
        DisposeExperimentalHook(ref experimentalRangeHook);
        DisposeExperimentalHook(ref experimentalBeaconHook);
        DisposeExperimentalHook(ref experimentalRequirementsHook);
        try { experimentalTargetBlockedPatch?.Dispose(); } catch (Exception) { }
        experimentalTargetBlockedPatch = null;
    }

    private void EnsureExperimentalSpeedOffset(long now)
    {
        if (experimentalSpeedOffset != 0 || now < nextExperimentalSpeedOffsetScan) return;
        nextExperimentalSpeedOffsetScan = now + 30000;
        try
        {
            if (!OmenTools.DService.Instance().SigScanner.TryScanText(CharacterSpeedContainerOffsetSignature, out var address) ||
                address == 0) return;
            var offset = Marshal.ReadInt32(address + 3);
            if (offset is > 0 and < 0x20000) experimentalSpeedOffset = offset;
        }
        catch (Exception ex)
        {
            Plugin.Log.Warning(ex, "PvP speed multiplier offset is unavailable.");
        }
    }

    private void UpdateExperimentalDancer(long now, bool blocked, IPlayerCharacter? player, bool alive)
    {
        if (!experimentalDancerPulsing)
        {
            if (experimentalDancerMover is { Enabled: true }) SetExperimentalDancerMover(false);
            return;
        }
        if (blocked || !Config.Experimental.Dancer.Enabled || !alive || player == null ||
            player.Address == 0 || player.EntityId != experimentalDancerActor || player.ClassJob.RowId != 38 ||
            !Plugin.ClientState.IsPvPExcludingDen)
        {
            StopExperimentalDancer("Canceled", now);
            return;
        }
        if (!float.IsFinite(player.Position.X) || !float.IsFinite(player.Position.Y) ||
            !float.IsFinite(player.Position.Z) || !float.IsFinite(player.Rotation) || now < experimentalDancerStartedAt)
        {
            StopExperimentalDancer("InvalidData", now);
            return;
        }
        var forward = PvpDancerPulseRules.ForwardProgress(experimentalDancerOrigin, experimentalDancerForward, player.Position);
        var horizontal = PvpDancerPulseRules.HorizontalDistance(experimentalDancerOrigin, player.Position);
        if (!float.IsFinite(forward) || !float.IsFinite(horizontal))
        {
            StopExperimentalDancer("InvalidData", now);
            return;
        }
        experimentalDancerMaxForward = MathF.Max(experimentalDancerMaxForward, forward);
        experimentalDancerMaxHorizontal = MathF.Max(experimentalDancerMaxHorizontal, horizontal);
        if (forward > experimentalDancerFurthest + 0.001f)
        {
            experimentalDancerFurthest = forward;
            experimentalDancerLastProgressAt = now;
        }
        var stop = PvpDancerPulseRules.StopReason(experimentalDancerFurthest, experimentalDancerTargetDistance,
            experimentalDancerStartedAt, experimentalDancerLastProgressAt, now);
        if (stop != null)
        {
            StopExperimentalDancer(stop, now);
            return;
        }
        if (experimentalDancerMover == null)
        {
            StopExperimentalDancer("Canceled", now);
            return;
        }
        experimentalDancerMover.DesiredPosition = experimentalDancerOrigin +
            experimentalDancerForward * MathF.Max(0.1f, experimentalDancerTargetDistance);
        SetExperimentalDancerMover(true);
    }

    private void ObserveExperimentalAction(uint actionId, ActionType type, long now)
    {
        if (type != ActionType.Action || !PvpExperimentalPolicy.IsDancerLimitBreak(job, actionId) ||
            !Config.Experimental.Dancer.Enabled || ExperimentalBlocked || !inPvp ||
            Plugin.ObjectTable.LocalPlayer is not { Address: not 0, IsDead: false } player ||
            player.CurrentHp <= 0 || !Plugin.ClientState.IsPvPExcludingDen || InTransition) return;
        if (!EnsureExperimentalDancerMover(now))
        {
            experimentalDancerHasObservation = true;
            experimentalDancerStop = "RuntimeUnavailable";
            experimentalDancerMaxForward = experimentalDancerMaxHorizontal = 0;
            experimentalDancerElapsedMs = 0;
            return;
        }
        var position = player.Position;
        var rotation = player.Rotation;
        if (!float.IsFinite(position.X) || !float.IsFinite(position.Y) || !float.IsFinite(position.Z) ||
            !float.IsFinite(rotation))
        {
            experimentalDancerHasObservation = true;
            experimentalDancerStop = "InvalidData";
            return;
        }
        if (experimentalDancerPulsing) StopExperimentalDancer("Canceled", now);
        experimentalDancerHasObservation = true;
        experimentalDancerActor = player.EntityId;
        experimentalDancerOrigin = position;
        experimentalDancerForward = new Vector3(MathF.Sin(rotation), 0, MathF.Cos(rotation));
        experimentalDancerStartedAt = experimentalDancerLastProgressAt = now;
        experimentalDancerElapsedMs = 0;
        experimentalDancerFurthest = 0;
        experimentalDancerMaxForward = experimentalDancerMaxHorizontal = 0;
        experimentalDancerTargetDistance = PvpSettings.Clamp(Config.Experimental.Dancer.TargetDistanceMeters,
            PvpDancerPulseRules.MinimumTargetDistance, PvpDancerPulseRules.MaximumTargetDistance,
            PvpDancerPulseRules.DefaultTargetDistance);
        experimentalDancerStarts++;
        experimentalDancerStop = "None";
        experimentalDancerPulsing = true;
        experimentalDancerMover!.DesiredPosition = experimentalDancerOrigin +
            experimentalDancerForward * MathF.Max(0.1f, experimentalDancerTargetDistance);
        SetExperimentalDancerMover(true);
    }

    private bool EnsureExperimentalDancerMover(long now)
    {
        if (experimentalDancerMover != null) return true;
        if (experimentalDancerMoverUnavailable || now < nextExperimentalDancerMoverRetry) return false;
        try
        {
            experimentalDancerMover = new MovementInputController { IsAutoMove = true, Precision = 0.001f };
            experimentalDancerMoverUnavailable = false;
            return true;
        }
        catch (Exception ex)
        {
            experimentalDancerMoverUnavailable = true;
            nextExperimentalDancerMoverRetry = now + 30000;
            Plugin.Log.Warning(ex, "Dancer LB movement pulse is unavailable.");
            return false;
        }
    }

    private void SetExperimentalDancerMover(bool enabled)
    {
        try
        {
            if (experimentalDancerMover != null && experimentalDancerMover.Enabled != enabled)
                experimentalDancerMover.Enabled = enabled;
        }
        catch (Exception ex)
        {
            experimentalDancerMoverUnavailable = true;
            experimentalDancerPulsing = false;
            experimentalDancerStop = "RuntimeUnavailable";
            Plugin.Log.Warning(ex, "Dancer LB movement pulse failed to toggle.");
        }
    }

    private void StopExperimentalDancer(string reason, long now)
    {
        if (!experimentalDancerPulsing) return;
        experimentalDancerPulsing = false;
        SetExperimentalDancerMover(false);
        experimentalDancerStop = reason;
        experimentalDancerElapsedMs = Math.Max(0, now - experimentalDancerStartedAt);
    }

    private void ResetExperimentalDancerDiagnostics()
    {
        if (experimentalDancerPulsing) StopExperimentalDancer("Canceled", Environment.TickCount64);
        experimentalDancerHasObservation = false;
        experimentalDancerStop = "None";
        experimentalDancerStarts = 0;
        experimentalDancerElapsedMs = 0;
        experimentalDancerMaxForward = experimentalDancerMaxHorizontal = 0;
    }

    private void ReconcileExperimentalHooks(long now, bool blocked)
    {
        var exp = Config.Experimental;
        var dash = exp.Dash;
        var dashEnabled = dash.Enabled && !blocked;
        var wantRange = dashEnabled && (dash.GlobalRangeBypass || dash.EnableAllActions || dash.Actions.Count > 0);
        var wantBeacon = dashEnabled && dash.IgnoreBeaconWalls && (dash.EnableAllActions || dash.Actions.Count > 0);
        var wantRequirements = dashEnabled && dash.UnlockUsability && (dash.EnableAllActions || dash.Actions.Count > 0);
        var wantRadius = !blocked && exp.Hitbox.Enabled && exp.Hitbox.HitboxAdjust > 0;
        var wantBlockedPatch = !blocked && exp.IgnoreTargetBlocked;
        var retry = now >= nextExperimentalRetry;

        if (wantRange && experimentalRangeHook == null && retry) TryCreateExperimentalRangeHook();
        if (wantBeacon && experimentalBeaconHook == null && retry) TryCreateExperimentalBeaconHook();
        if (wantRequirements && experimentalRequirementsHook == null && retry) TryCreateExperimentalRequirementsHook();
        if (wantRadius && experimentalRadiusHook == null && retry) TryCreateExperimentalRadiusHook();
        if (wantBlockedPatch && experimentalTargetBlockedPatch == null && retry) TryCreateExperimentalTargetPatch();
        if (retry) nextExperimentalRetry = now + 30000;

        SetExperimentalHookEnabled(experimentalRangeHook, wantRange);
        SetExperimentalHookEnabled(experimentalBeaconHook, wantBeacon);
        SetExperimentalHookEnabled(experimentalRequirementsHook, wantRequirements);
        SetExperimentalHookEnabled(experimentalRadiusHook, wantRadius);
        try
        {
            if (experimentalTargetBlockedPatch is { IsValid: true } patch)
            {
                if (wantBlockedPatch && !patch.IsEnabled) patch.Enable();
                else if (!wantBlockedPatch && patch.IsEnabled) patch.Disable();
            }
        }
        catch (Exception ex)
        {
            Plugin.Log.Warning(ex, "Target-blocked patch failed to toggle.");
            experimentalTargetBlockedError = ex.GetType().Name;
        }
    }

    private void TryCreateExperimentalRangeHook()
    {
        try
        {
            var address = (nint)ActionManager.MemberFunctionPointers.GetActionInRangeOrLoS;
            if (address == 0) throw new InvalidOperationException("Action range address unavailable.");
            experimentalRangeHook = Plugin.Interop.HookFromAddress<ExperimentalActionRangeDelegate>(address, OnExperimentalRangeAndLos);
            experimentalRangeError = "";
        }
        catch (Exception ex)
        {
            experimentalRangeError = ex.GetType().Name;
            Plugin.Log.Warning(ex, "Unlimited dash range hook is unavailable.");
        }
    }

    private void TryCreateExperimentalBeaconHook()
    {
        try
        {
            experimentalBeaconHook = Plugin.Interop.HookFromSignature<ExperimentalBeaconLosDelegate>(BeaconLosCheckSignature, OnExperimentalBeaconLos);
            experimentalBeaconError = "";
        }
        catch (Exception ex)
        {
            experimentalBeaconError = ex.GetType().Name;
            Plugin.Log.Warning(ex, "Dash beacon LOS hook is unavailable.");
        }
    }

    private void TryCreateExperimentalRequirementsHook()
    {
        try
        {
            experimentalRequirementsHook = Plugin.Interop.HookFromSignature<ExperimentalRequirementsDelegate>(ActionRequirementsSignature, OnExperimentalRequirements);
            experimentalRequirementsError = "";
        }
        catch (Exception ex)
        {
            experimentalRequirementsError = ex.GetType().Name;
            Plugin.Log.Warning(ex, "Dash usability hook is unavailable.");
        }
    }

    private void TryCreateExperimentalRadiusHook()
    {
        try
        {
            experimentalRadiusHook = Plugin.Interop.HookFromSignature<ExperimentalGetRadiusDelegate>(GetRadiusSignature, OnExperimentalGetRadius);
            experimentalRadiusError = "";
        }
        catch (Exception ex)
        {
            experimentalRadiusError = ex.GetType().Name;
            Plugin.Log.Warning(ex, "Target hitbox radius hook is unavailable.");
        }
    }

    private void TryCreateExperimentalTargetPatch()
    {
        try
        {
            var patch = new MemoryPatch(TargetBlockedSignature, new byte?[] { 0xEB, null });
            if (!patch.IsValid)
            {
                patch.Dispose();
                experimentalTargetBlockedError = "SignatureNotFound";
                return;
            }
            experimentalTargetBlockedPatch = patch;
            experimentalTargetBlockedError = "";
        }
        catch (Exception ex)
        {
            experimentalTargetBlockedError = ex.GetType().Name;
            Plugin.Log.Warning(ex, "Target-blocked patch is unavailable.");
        }
    }

    private static void SetExperimentalHookEnabled<T>(Hook<T>? hook, bool enabled) where T : Delegate
    {
        if (hook == null) return;
        try
        {
            if (enabled && !hook.IsEnabled) hook.Enable();
            else if (!enabled && hook.IsEnabled) hook.Disable();
        }
        catch (Exception ex)
        {
            Plugin.Log.Warning(ex, "PvP experimental hook failed to toggle.");
        }
    }

    private static void DisposeExperimentalHook<T>(ref Hook<T>? hook) where T : Delegate
    {
        try { hook?.Dispose(); } catch (Exception) { }
        hook = null;
    }

    private bool ExperimentalAffectsPosition(uint actionId)
    {
        try
        {
            return Plugin.Data.GetExcelSheet<SheetAction>().TryGetRow(actionId, out var row) && row.AffectsPosition;
        }
        catch (Exception) { return false; }
    }

    private uint OnExperimentalRangeAndLos(uint actionId, NativeObject* source, NativeObject* target)
    {
        var original = experimentalRangeHook!.Original(actionId, source, target);
        try
        {
            var dash = Config.Experimental.Dash;
            if (!dash.Enabled || ExperimentalBlocked) return original;
            return PvpExperimentalPolicy.ResolveRangeAndLos(original, actionId, ExperimentalAffectsPosition(actionId), dash);
        }
        catch (Exception) { return original; }
    }

    private bool OnExperimentalBeaconLos(nint actionManager, nint beacon, Vector3* playerPosition)
    {
        var original = experimentalBeaconHook!.Original(actionManager, beacon, playerPosition);
        try
        {
            var dash = Config.Experimental.Dash;
            if (!dash.Enabled || ExperimentalBlocked) return original;
            return PvpExperimentalPolicy.BeaconWallsVisible(original, dash);
        }
        catch (Exception) { return original; }
    }

    private long OnExperimentalRequirements(nint actionManager, uint actionId, nint actionRow)
    {
        var original = experimentalRequirementsHook!.Original(actionManager, actionId, actionRow);
        try
        {
            var dash = Config.Experimental.Dash;
            if (!dash.Enabled || ExperimentalBlocked) return original;
            return PvpExperimentalPolicy.ResolveRequirements(original, actionId, ExperimentalAffectsPosition(actionId), dash);
        }
        catch (Exception) { return original; }
    }

    private float OnExperimentalGetRadius(nint gameObject, byte adjust)
    {
        var original = experimentalRadiusHook!.Original(gameObject, adjust);
        try
        {
            var cfg = Config.Experimental.Hitbox;
            if (!cfg.Enabled || ExperimentalBlocked) return original;
            var target = Plugin.Targets.Target;
            var targetAddress = (nint)(target?.Address ?? 0);
            bool? opponent = target is IBattleChara actor ? IsEnemy(actor) : null;
            var gate = PvpHitboxRules.IsScopeEligible(cfg.OnlyInPvP, Plugin.ClientState.IsPvP, cfg.OnlyEnemies, opponent);
            return PvpHitboxRules.ComputeRadius(original, gate, gameObject, targetAddress, cfg.HitboxAdjust);
        }
        catch (Exception) { return original; }
    }

    private void UpdateExperimentalHideTargetRegistration(long now, bool blocked)
    {
        var want = !blocked && Config.Experimental.HideEnemyTarget;
        if (want && !experimentalHideRegistered && now >= nextExperimentalRetry)
        {
            try
            {
                experimentalHideRegistered = ExecuteCommandManager.Instance().RegPre(OnExperimentalExecuteCommand);
                if (experimentalHideRegistered) experimentalHideError = "";
            }
            catch (Exception ex)
            {
                experimentalHideError = ex.GetType().Name;
                Plugin.Log.Warning(ex, "Hide enemy target hook is unavailable.");
            }
        }
        if (!want) UnregisterExperimentalHideTarget();
    }

    private void UnregisterExperimentalHideTarget()
    {
        if (!experimentalHideRegistered) return;
        try { ExecuteCommandManager.Instance().Unreg(OnExperimentalExecuteCommand); } catch (Exception) { }
        experimentalHideRegistered = false;
    }

    private void OnExperimentalExecuteCommand(ref bool isPrevented, ref ExecuteCommandFlag command,
        ref uint param1, ref uint param2, ref uint param3, ref uint param4)
    {
        try
        {
            if (isPrevented || command != ExecuteCommandFlag.Target || !Config.Experimental.HideEnemyTarget ||
                ExperimentalBlocked || !Plugin.ClientState.IsPvP || param1 is 0 or 0xE0000000 ||
                Plugin.ObjectTable.LocalPlayer is not IPlayerCharacter { Address: not 0 } local ||
                Plugin.ObjectTable.SearchById(param1) is not IPlayerCharacter { Address: not 0 } target ||
                target.EntityId != param1 || !IsEnemy(target)) return;
            var system = TargetSystem.Instance();
            if (system == null) return;
            var previous = system->Target;
            if (previous != null) system->PreviousTarget = previous;
            system->Target = (NativeObject*)target.Address;
            system->TargetObjectId = target.GameObjectId;
            ((NativeCharacter*)local.Address)->SetTargetId(default);
            isPrevented = true;
            experimentalHideIntercepts++;
        }
        catch (Exception ex)
        {
            Plugin.Log.Warning(ex, "Hide enemy target failed; the game target command was left unchanged.");
        }
    }
}
