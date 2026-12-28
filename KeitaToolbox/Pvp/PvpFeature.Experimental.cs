using System;
using System.Collections.Concurrent;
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
    private const string TargetBlockedSignature = "75 ?? B8 32 02 00 00 EB ?? 41 81 FE";

    private delegate uint ExperimentalActionRangeDelegate(uint actionId, NativeObject* source, NativeObject* target);
    [return: MarshalAs(UnmanagedType.U1)]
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
    private PvpRetry experimentalRangeRetry, experimentalBeaconRetry, experimentalRequirementsRetry;
    private PvpRetry experimentalRadiusRetry, experimentalTargetBlockedRetry;
    private nint experimentalSpeedOffset;
    private long nextExperimentalSpeedOffsetScan;
    private PvpObservationSubscription? experimentalHideTarget;
    private readonly ConcurrentDictionary<uint, bool> experimentalAffectsPosition = [];
    private int experimentalHideIntercepts;
    private int experimentalFailures;

    private MovementInputController? experimentalDancerMover;
    private bool experimentalDancerMoverUnavailable;
    private PvpRetry dancerRetry;
    private volatile bool experimentalDisposed;
    private bool observationError;
    [ThreadStatic] private static bool checkingNativeRange;
    [ThreadStatic] private static bool checkingRadius;
    private bool experimentalDancerPulsing, experimentalDancerHasObservation;
    private uint experimentalDancerActor;
    private Vector3 experimentalDancerOrigin, experimentalDancerForward;
    private long experimentalDancerStartedAt, experimentalDancerLastProgressAt, experimentalDancerElapsedMs;
    private float experimentalDancerFurthest, experimentalDancerTargetDistance;
    private float experimentalDancerMaxForward, experimentalDancerMaxHorizontal;
    private int experimentalDancerStarts;
    private string experimentalDancerStop = "None";

    private bool ExperimentalBlocked => experimentalDisposed || Config.Paused || matchEnded ||
        scanFailures > 0 || experimentalFailures > 0 ||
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

        var sessionBlocked = blocked || !loaded;
        ReconcileExperimentalHooks(now, sessionBlocked, alive);
        UpdateExperimentalHideTargetRegistration(now, sessionBlocked);
        UpdateExperimentalPacketRuntime(now, sessionBlocked, alive);
    }

    private void DisposeExperimental()
    {
        experimentalDisposed = true;
        StopExperimentalDancer("Canceled", Environment.TickCount64);
        ReleaseExperimentalDancerMover();
        advancedTools?.SetPvpNativeRequests(false, 0, 1, false, false);
        DisposeExperimentalPacketRuntime();
        UnregisterExperimentalHideTarget();
        DisposeExperimentalHook(experimentalRadiusHook);
        DisposeExperimentalHook(experimentalRangeHook);
        DisposeExperimentalHook(experimentalBeaconHook);
        DisposeExperimentalHook(experimentalRequirementsHook);
        try { experimentalTargetBlockedPatch?.Dispose(); }
        catch (Exception ex) { Plugin.Log.Warning(ex, "PvP native patch failed to detach."); }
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
            if (experimentalDancerMover != null) SetExperimentalDancerMover(false, now);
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
        SetExperimentalDancerMover(true, now);
    }

    private void ObserveAcceptedAction(bool accepted, uint actionId, ActionType type, long now)
    {
        if (experimentalDisposed) return;
        var canObserve = false;
        try
        {
            canObserve = PvpRuntimeSafety.CanObserve(accepted, submitting, Plugin.Framework.IsInFrameworkUpdateThread,
                Plugin.Framework.IsFrameworkUnloading);
            if (!canObserve) return;
            ObserveExperimentalAction(actionId, type, now);
            observationError = false;
        }
        catch (Exception ex)
        {
            if (canObserve) StopExperimentalDancer("Canceled", now);
            if (!observationError) Plugin.Log.Warning(ex, "PvP action observation failed.");
            observationError = true;
        }
    }

    private void ObserveExperimentalAction(uint actionId, ActionType type, long now)
    {
        if (type != ActionType.Action || !PvpExperimentalPolicy.IsDancerLimitBreak(job, actionId) ||
            !Config.Experimental.Dancer.Enabled || ExperimentalBlocked || !inPvp ||
            Plugin.ObjectTable.LocalPlayer is not { Address: not 0, IsDead: false } player ||
            player.CurrentHp <= 0 || !Plugin.ClientState.IsPvPExcludingDen || InTransition) return;
        if (experimentalDancerPulsing) StopExperimentalDancer("Canceled", now);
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
        experimentalDancerStop = "None";
        experimentalDancerPulsing = true;
        SetExperimentalDancerMover(true, now);
        if (experimentalDancerPulsing) experimentalDancerStarts++;
    }

    private bool EnsureExperimentalDancerMover(long now)
    {
        if (experimentalDancerMover != null) return true;
        if (!dancerRetry.Due(now)) return false;
        try
        {
            experimentalDancerMover = new MovementInputController();
            experimentalDancerMover.IsAutoMove = true;
            experimentalDancerMover.Precision = 0.001f;
            experimentalDancerMoverUnavailable = false;
            dancerRetry.Reset();
            return true;
        }
        catch (Exception ex)
        {
            FailExperimentalDancerMover(ex, now);
            return false;
        }
    }

    private void SetExperimentalDancerMover(bool enabled, long now)
    {
        if (experimentalDancerMover == null) return;
        try
        {
            if (enabled)
                experimentalDancerMover.DesiredPosition = experimentalDancerOrigin +
                    experimentalDancerForward * MathF.Max(0.1f, experimentalDancerTargetDistance);
            if (experimentalDancerMover.Enabled != enabled) experimentalDancerMover.Enabled = enabled;
        }
        catch (Exception ex) { FailExperimentalDancerMover(ex, now); }
    }

    private void FailExperimentalDancerMover(Exception ex, long now)
    {
        experimentalDancerMoverUnavailable = true;
        experimentalDancerPulsing = false;
        experimentalDancerStop = "RuntimeUnavailable";
        dancerRetry.Failed(now);
        ReleaseExperimentalDancerMover();
        Plugin.Log.Warning(ex, "Dancer LB movement stopped after a controller error.");
    }

    private void ReleaseExperimentalDancerMover()
    {
        var controller = experimentalDancerMover;
        experimentalDancerMover = null;
        try { controller?.Dispose(); }
        catch (Exception ex) { Plugin.Log.Warning(ex, "Dancer LB movement controller failed to detach."); }
    }

    private void StopExperimentalDancer(string reason, long now)
    {
        if (!experimentalDancerPulsing) return;
        experimentalDancerPulsing = false;
        experimentalDancerStop = reason;
        experimentalDancerElapsedMs = Math.Max(0, now - experimentalDancerStartedAt);
        SetExperimentalDancerMover(false, now);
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

    private void ReconcileExperimentalHooks(long now, bool sessionBlocked, bool alive)
    {
        var exp = Config.Experimental;
        var blocked = sessionBlocked || !alive;
        var dash = exp.Dash;
        var dashEnabled = dash.Enabled && !blocked;
        var wantRange = dashEnabled && (dash.GlobalRangeBypass || dash.EnableAllActions || dash.Actions.Count > 0);
        var wantBeacon = dashEnabled && dash.IgnoreBeaconWalls && (dash.EnableAllActions || dash.Actions.Count > 0);
        var wantRequirements = dashEnabled && dash.UnlockUsability && (dash.EnableAllActions || dash.Actions.Count > 0);
        var wantRadius = !blocked && exp.Hitbox.Enabled && exp.Hitbox.HitboxAdjust > 0;
        var wantBlockedPatch = !sessionBlocked && exp.IgnoreTargetBlocked;

        if (wantRange && experimentalRangeHook == null && experimentalRangeRetry.Due(now)) TryCreateExperimentalRangeHook(now);
        if (wantBeacon && experimentalBeaconHook == null && experimentalBeaconRetry.Due(now)) TryCreateExperimentalBeaconHook(now);
        if (wantRequirements && experimentalRequirementsHook == null && experimentalRequirementsRetry.Due(now)) TryCreateExperimentalRequirementsHook(now);
        if (wantRadius && experimentalRadiusHook == null && experimentalRadiusRetry.Due(now)) TryCreateExperimentalRadiusHook(now);
        if (wantBlockedPatch && experimentalTargetBlockedPatch == null && experimentalTargetBlockedRetry.Due(now)) TryCreateExperimentalTargetPatch(now);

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

    private void TryCreateExperimentalRangeHook(long now)
    {
        try
        {
            var address = (nint)ActionManager.MemberFunctionPointers.GetActionInRangeOrLoS;
            if (address == 0) throw new InvalidOperationException("Action range address unavailable.");
            experimentalRangeHook = Plugin.Interop.HookFromAddress<ExperimentalActionRangeDelegate>(address, OnExperimentalRangeAndLos);
            experimentalRangeError = "";
            experimentalRangeRetry.Reset();
        }
        catch (Exception ex)
        {
            experimentalRangeError = ex.GetType().Name;
            experimentalRangeRetry.Failed(now);
            Plugin.Log.Warning(ex, "Unlimited dash range hook is unavailable.");
        }
    }

    // Reject ambiguous or non-code matches. Do not substitute a different address.
    private static nint RequireUniqueTextMatch(string signature, nint? expected = null)
    {
        var scanner = OmenTools.DService.Instance().SigScanner;
        var matches = scanner.ScanAllText(signature, default).Take(2).ToArray();
        var start = checked(scanner.Module.BaseAddress + (nint)scanner.TextSectionOffset);
        if (!PvpRuntimeSafety.UniqueTextMatch(matches, start, scanner.TextSectionSize, signature.Split(' ').Length) ||
            expected.HasValue && matches[0] != expected.Value)
            throw new InvalidOperationException("Missing, ambiguous or inconsistent native code signature.");
        return matches[0];
    }

    private void TryCreateExperimentalBeaconHook(long now)
    {
        try
        {
            var address = RequireUniqueTextMatch(BeaconLosCheckSignature);
            experimentalBeaconHook = Plugin.Interop.HookFromAddress<ExperimentalBeaconLosDelegate>(address, OnExperimentalBeaconLos);
            experimentalBeaconError = "";
            experimentalBeaconRetry.Reset();
        }
        catch (Exception ex)
        {
            experimentalBeaconError = ex.GetType().Name;
            experimentalBeaconRetry.Failed(now);
            Plugin.Log.Warning(ex, "Dash beacon LOS hook is unavailable.");
        }
    }

    private void TryCreateExperimentalRequirementsHook(long now)
    {
        try
        {
            experimentalRequirementsHook = Plugin.Interop.HookFromSignature<ExperimentalRequirementsDelegate>(ActionRequirementsSignature, OnExperimentalRequirements);
            experimentalRequirementsError = "";
            experimentalRequirementsRetry.Reset();
        }
        catch (Exception ex)
        {
            experimentalRequirementsError = ex.GetType().Name;
            experimentalRequirementsRetry.Failed(now);
            Plugin.Log.Warning(ex, "Dash usability hook is unavailable.");
        }
    }

    private void TryCreateExperimentalRadiusHook(long now)
    {
        try
        {
            experimentalRadiusHook = Plugin.Interop.HookFromSignature<ExperimentalGetRadiusDelegate>(GetRadiusSignature, OnExperimentalGetRadius);
            experimentalRadiusError = "";
            experimentalRadiusRetry.Reset();
        }
        catch (Exception ex)
        {
            experimentalRadiusError = ex.GetType().Name;
            experimentalRadiusRetry.Failed(now);
            Plugin.Log.Warning(ex, "Target hitbox radius hook is unavailable.");
        }
    }

    private void TryCreateExperimentalTargetPatch(long now)
    {
        try
        {
            var address = RequireUniqueTextMatch(TargetBlockedSignature);
            var patch = new MemoryPatch(address, new byte?[] { 0xEB, null });
            if (!patch.IsValid)
            {
                patch.Dispose();
                throw new InvalidOperationException("Target-blocked patch address unavailable.");
            }
            experimentalTargetBlockedPatch = patch;
            experimentalTargetBlockedError = "";
            experimentalTargetBlockedRetry.Reset();
        }
        catch (Exception ex)
        {
            experimentalTargetBlockedError = ex.GetType().Name;
            experimentalTargetBlockedRetry.Failed(now);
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

    // In-flight detours still need the original delegate while the hook is being released.
    private static void DisposeExperimentalHook<T>(Hook<T>? hook) where T : Delegate
    {
        try { hook?.Dispose(); }
        catch (Exception ex) { Plugin.Log.Warning(ex, "PvP experimental hook failed to detach."); }
    }

    internal static uint CheckNativeRange(uint actionId, NativeObject* source, NativeObject* target)
    {
        var previous = checkingNativeRange;
        checkingNativeRange = true;
        try { return ActionManager.GetActionInRangeOrLoS(actionId, source, target); }
        finally { checkingNativeRange = previous; }
    }

    private bool ExperimentalAffectsPosition(uint actionId)
    {
        if (experimentalAffectsPosition.TryGetValue(actionId, out var cached)) return cached;
        try
        {
            var value = Plugin.Data.GetExcelSheet<SheetAction>().TryGetRow(actionId, out var row) && row.AffectsPosition;
            experimentalAffectsPosition[actionId] = value;
            return value;
        }
        catch (Exception) { return false; }
    }

    private uint OnExperimentalRangeAndLos(uint actionId, NativeObject* source, NativeObject* target)
    {
        var original = experimentalRangeHook!.OriginalDisposeSafe(actionId, source, target);
        try
        {
            var dash = Config.Experimental.Dash;
            if (checkingNativeRange || !dash.Enabled || ExperimentalBlocked ||
                !Plugin.Framework.IsInFrameworkUpdateThread || Plugin.Framework.IsFrameworkUnloading) return original;
            var inspect = dash.EnableAllActions && !dash.GlobalRangeBypass;
            return PvpExperimentalPolicy.ResolveRangeAndLos(original, actionId, inspect && ExperimentalAffectsPosition(actionId), dash);
        }
        catch (Exception) { return original; }
    }

    private bool OnExperimentalBeaconLos(nint actionManager, nint beacon, Vector3* playerPosition)
    {
        var original = experimentalBeaconHook!.OriginalDisposeSafe(actionManager, beacon, playerPosition);
        try
        {
            var dash = Config.Experimental.Dash;
            if (checkingNativeRange || !dash.Enabled || ExperimentalBlocked) return original;
            return PvpExperimentalPolicy.BeaconWallsVisible(original, dash);
        }
        catch (Exception) { return original; }
    }

    private long OnExperimentalRequirements(nint actionManager, uint actionId, nint actionRow)
    {
        var original = experimentalRequirementsHook!.OriginalDisposeSafe(actionManager, actionId, actionRow);
        try
        {
            var dash = Config.Experimental.Dash;
            if (checkingNativeRange || !dash.Enabled || ExperimentalBlocked ||
                !Plugin.Framework.IsInFrameworkUpdateThread || Plugin.Framework.IsFrameworkUnloading) return original;
            var inspect = dash.EnableAllActions && dash.UnlockUsability;
            return PvpExperimentalPolicy.ResolveRequirements(original, actionId, inspect && ExperimentalAffectsPosition(actionId), dash);
        }
        catch (Exception) { return original; }
    }

    private float OnExperimentalGetRadius(nint gameObject, byte adjust)
    {
        var original = experimentalRadiusHook!.OriginalDisposeSafe(gameObject, adjust);
        try
        {
            var cfg = Config.Experimental.Hitbox;
            if (checkingNativeRange || checkingRadius || gameObject == 0 || !cfg.Enabled || cfg.HitboxAdjust <= 0 || ExperimentalBlocked ||
                !Plugin.Framework.IsInFrameworkUpdateThread || Plugin.Framework.IsFrameworkUnloading) return original;
            var system = TargetSystem.Instance();
            if (system == null || (nint)system->Target != gameObject) return original;
            var targetAddress = (nint)system->Target;
            bool? opponent = null;
            if (cfg.OnlyEnemies)
            {
                checkingRadius = true;
                try
                {
                    if (Plugin.Targets.Target is not IBattleChara actor || actor.Address != gameObject) return original;
                    opponent = IsEnemy(actor);
                }
                finally { checkingRadius = false; }
            }
            var gate = PvpHitboxRules.IsScopeEligible(cfg.OnlyInPvP, Plugin.ClientState.IsPvP, cfg.OnlyEnemies, opponent);
            return PvpHitboxRules.ComputeRadius(original, gate, gameObject, targetAddress, cfg.HitboxAdjust);
        }
        catch (Exception) { return original; }
    }

    private static PvpObservationSubscription ObserveExecuteCommand(ExecuteCommandManager.PreExecuteCommandDelegate handler) =>
        new(() => ExecuteCommandManager.Instance().RegPre(handler), () => ExecuteCommandManager.Instance().Unreg(handler));

    private void UpdateExperimentalHideTargetRegistration(long now, bool blocked)
    {
        var want = !blocked && Config.Experimental.HideEnemyTarget;
        if (want) experimentalHideTarget ??= ObserveExecuteCommand(OnExperimentalExecuteCommand);
        if (experimentalHideTarget?.Set(want, now) is { } error)
        {
            experimentalHideError = error.GetType().Name;
            Plugin.Log.Warning(error, "Hide enemy target hook is unavailable.");
        }
        else if (experimentalHideTarget is { Active: true } || !want)
        {
            experimentalHideError = "";
        }
    }

    private void UnregisterExperimentalHideTarget()
    {
        if (experimentalHideTarget?.Set(false, Environment.TickCount64, force: true) is { } error)
            Plugin.Log.Warning(error, "Hide enemy target hook failed to detach.");
    }

    private void OnExperimentalExecuteCommand(ref bool isPrevented, ref ExecuteCommandFlag command,
        ref uint param1, ref uint param2, ref uint param3, ref uint param4)
    {
        try
        {
            if (isPrevented || experimentalHideTarget is not { Active: true } || command != ExecuteCommandFlag.Target ||
                !Plugin.Framework.IsInFrameworkUpdateThread || Plugin.Framework.IsFrameworkUnloading ||
                !Config.Experimental.HideEnemyTarget ||
                ExperimentalBlocked || !Plugin.ClientState.IsPvP || param1 is 0 or 0xE0000000 ||
                Plugin.ObjectTable.LocalPlayer is not IPlayerCharacter { Address: not 0 } local ||
                Plugin.ObjectTable.SearchById(param1) is not IPlayerCharacter { Address: not 0 } target ||
                target.EntityId != param1 || !IsEnemy(target)) return;
            var system = TargetSystem.Instance();
            if (system == null) return;
            var previous = system->Target;
            var localChara = (NativeCharacter*)local.Address;
            var serverTarget = localChara->TargetId.Id;
            if (serverTarget is not (0 or 0xE0000000))
                ExecuteCommandManager.Instance().ExecuteCommand(ExecuteCommandFlag.Target, 0xE0000000);
            if (previous != null && (nint)previous != target.Address) system->PreviousTarget = previous;
            system->Target = (NativeObject*)target.Address;
            system->TargetObjectId = target.GameObjectId;
            localChara->SetTargetId(default);
            isPrevented = true;
            experimentalHideIntercepts++;
        }
        catch (Exception ex)
        {
            Plugin.Log.Warning(ex, "Hide enemy target failed; the game target command was left unchanged.");
        }
    }
}
