using System;
using System.Collections.Generic;
using Dalamud.Game.ClientState.Objects.SubKinds;
using Dalamud.Hooking;
using FFXIVClientStructs.FFXIV.Client.Game;

namespace KeitaToolbox;

internal sealed unsafe partial class PvpFeature
{
    private Hook<ActionManager.Delegates.UseAction>? input;
    private bool submitting, inputError;
    private long retryInputAt, nextHostMessage;
    private bool ManualAim => inPvp && Config.Limit.ManualOptimization && Config.Limit.DirectionAction(job) != 0;

    private void UpdateInput()
    {
        var a = Config.Assist;
        var dancer = Config.Experimental.Dancer.Enabled && job == 38;
        var manual = ManualAim || a.ManualGate && a.GateActive;
        if (!inPvp || !actionable || Config.Rotation.Mode == PvpRunMode.Teach && !dancer || !(manual || dancer))
        {
            DisableInput();
            return;
        }
        if (input is { IsEnabled: true } || combat.Now < retryInputAt) return;
        try
        {
            var address = (nint)ActionManager.MemberFunctionPointers.UseAction;
            if (address == 0) throw new InvalidOperationException("Action input unavailable.");
            input ??= Plugin.Interop.HookFromAddress<ActionManager.Delegates.UseAction>(address, OnUseAction);
            input.Enable();
            inputError = false;
        }
        catch (Exception ex)
        {
            DisableInput();
            if (!inputError) Plugin.Log.Warning(ex, "Manual PvP assistance unavailable.");
            inputError = true;
            retryInputAt = combat.Now + 30000;
        }
    }

    private void DisableInput()
    {
        if (input is { IsEnabled: true }) input.Disable();
    }

    private bool OnUseAction(ActionManager* manager, ActionType type, uint id, ulong targetId, uint extra,
        ActionManager.UseActionMode mode, uint combo, bool* area)
    {
        var original = input!.OriginalDisposeSafe;
        try
        {
            if (!submitting && type == ActionType.Action && id != 0 &&
                mode is ActionManager.UseActionMode.None or ActionManager.UseActionMode.Macro &&
                Plugin.Framework.IsInFrameworkUpdateThread && !Plugin.Framework.IsFrameworkUnloading &&
                Config.Rotation.Mode != PvpRunMode.Teach &&
                (ManualAim && Config.Limit.DirectionAction(job) == id ||
                 Config.Assist.ManualGate && Config.Assist.GateActive && Config.Assist.Actions.Contains(id)) &&
                CanAssistInput(manager))
            {
                if (!PrepareInput(manager, id, ref targetId))
                {
                    if (area != null) *area = false;
                    return false;
                }
            }
        }
        catch (Exception ex)
        {
            if (!inputError) Plugin.Log.Warning(ex, "PvP input left unchanged.");
            inputError = true;
        }
        var accepted = original(manager, type, id, targetId, extra, mode, combo, area);
        ObserveAcceptedAction(accepted, id, type, Environment.TickCount64);
        return accepted;
    }

    private bool CanAssistInput(ActionManager* manager)
        => active && actionable && !matchEnded && !Config.Paused && cleanupUntil == 0 &&
           !(Config.PauseWithOtherPlugins && conflicts.Length != 0) && Config.Rotation.Mode != PvpRunMode.Teach &&
           Environment.TickCount64 - combat.Now is >= 0 and <= 200 && !InTransition && !Occupied &&
           Plugin.ClientState.IsPvPExcludingDen && Plugin.ClientState.TerritoryType == territory &&
           manager != null && manager == ActionManager.Instance() &&
           Plugin.ObjectTable.LocalPlayer is { IsDead: false, IsTargetable: true } me &&
           me.EntityId == character && me.ClassJob.RowId == job;

    private bool PrepareInput(ActionManager* manager, uint id, ref ulong targetId)
    {
        var shape = Shape(id);
        if (shape.Id == 0 || shape.Ground || !IsAllowedAction(id)) return true;
        var selected = Plugin.Targets.Target?.EntityId ?? 0;
        var current = targetId is 0 or 0xE0000000 ? selected : (uint)targetId;
        PvpUnit? aim = null;
        if (ManualAim && Config.Limit.DirectionAction(job) == id && !combat.ActionLocked &&
            !manager->ActionQueued && manager->AnimationLock <= 0 && manager->AreaTargetingActionId == 0)
        {
            var best = PvpLimitBreak.Decide(combat.Self, combat.Enemies, combat.Allies, shape, Config.Limit,
                shape.Hostile ? current : selected, e => CanUse(new(id, e, "手动选向", Limit: true), manualAim: true), true);
            if (best is { } plan && Plugin.ObjectTable.SearchById(plan.Target.Id) is
                IPlayerCharacter { Address: not 0, IsDead: false, IsTargetable: true, CurrentHp: > 0 } actor &&
                IsEnemy(actor)) aim = plan.Target;
        }

        var assist = Config.Assist;
        if (assist.ManualGate && assist.GateActive && assist.Actions.Contains(id))
        {
            var target = aim ?? (shape.Hostile || shape.Friendly ? combat.Units.GetValueOrDefault(current) : combat.Self);
            if (target != null && !assist.HostReady(id, character, combat.Allies, target.Position, Line))
            {
                if (combat.Now >= nextHostMessage)
                {
                    nextHostMessage = combat.Now + 1000;
                    detail = $"等待同步队友 · {Name(id)}";
                    runLog.Record(PvpLevel.Info, "队友同步", detail);
                    Plugin.Toasts.ShowNormal(detail);
                }
                return false;
            }
        }
        if (aim == null) return true;
        if (id == 29083) targetId = aim.Id;
        else if (id == 29097)
        {
            var point = aim.Position;
            manager->AutoFaceTargetPosition(&point, aim.Id);
        }
        return true;
    }
}
