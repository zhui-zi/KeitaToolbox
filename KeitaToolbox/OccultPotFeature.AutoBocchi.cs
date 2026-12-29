using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using Dalamud.Game.ClientState.Conditions;
using OmenTools;
using OmenTools.Info.Game;
using OmenTools.OmenService;
using static OmenTools.Global.Globals;

namespace KeitaToolbox;

internal sealed partial class OccultPotFeature
{
    internal bool AutoDigEnabled => config.EnableAutoDig;

    internal int GetActiveFeatureCount()
    {
        var count = 0;
        if (config.DisplayMode != PotDisplayMode.None)
            count++;
        if (config.EnableArchivist)
            count++;
        if (config.EnableAutoDig)
            count++;
        if (config.EnableCofferHunt)
            count++;
        if (config.EnableAutoRevive)
            count++;
        if (config.AutoAcceptRaise)
            count++;
        if (config.EnableAutoCurrencyExchange)
            count++;
        if (config.AutoSwitchToNinjaDuringPotFate)
            count++;
        if (config.KeepBmrAiDisabledDuringPotFate)
            count++;
        if (config.EnableAutoDiscardOnEntry || config.EnableBocchiIllegalOnEntry)
            count++;
        return count;
    }

    private const string AutoBocchiScheduleGroup = "OccultAutoBocchiOnEntry";
    private const int AutoBocchiInitialDelayMs = 8_000;
    private const int AutoBocchiRetryDelayMs = 1_000;
    private const int AutoBocchiMaxAttempts = 60;

    private void StopBocchiAtBaseAetheryte()
    {
        if (!InOccultMapZone || cofferHuntActive || standbyDeathReturning || crossingDC ||
            undergroundTestActive || emergencyReturnRecovering || currencyExchangeBocchiSuppressed)
            return;

        var camp = InSouthHorn ? CrescentAetheryte.ExpeditionBaseCamp : CrescentAetheryte.NorthHornBaseCamp;
        if (!TryGetAethernetInteractionPosition(camp, out var crystal) ||
            !InAethernetInteractionRange(crystal) || !PlayerReady())
            return;

        var condition = DService.Instance().Condition;
        if (condition[ConditionFlag.InCombat] || condition[ConditionFlag.BetweenAreas51])
            return;

        // BOCCHI can delay CE departure before it stops the previous approach.
        try
        {
            var running = Plugin.PluginInterface.GetIpcSubscriber<bool>("vnavmesh.Path.IsRunning");
            if (!running.HasFunction || !running.InvokeFunc() || InForkedTower)
                return;

            var path = Plugin.PluginInterface.GetIpcSubscriber<List<Vector3>>("vnavmesh.Path.ListWaypoints");
            if (!path.HasFunction || !OccultAutoBocchiPolicy.IsBaseAetheryteRoute(crystal, path.InvokeFunc()) ||
                GetLifestreamActiveCustomAetheryte() == 0 || !BocchiAutomator.IsPathfindingToCriticalEncounter())
                return;
        }
        catch
        {
            return;
        }

        VnavStop();
    }

    private static partial class BocchiAutomator
    {
        private static object? GetActivity(object bocchi)
        {
            var module = ResolveModule(bocchi, "BOCCHI.Modules.Automator.AutomatorModule");
            var automator = module == null ? null : GetMember(module, "automator") ?? GetMember(module, "Automator");
            return automator == null ? null : GetMember(automator, "Activity");
        }

        public static bool IsPathfindingToCriticalEncounter() =>
            ResolvePlugin() is { } bocchi && GetActivity(bocchi) is { } activity &&
            activity.GetType().FullName == "BOCCHI.Modules.Automator.CriticalEncounter" &&
            GetMember(activity, "state")?.ToString() == "Pathfinding";
    }

    private void ScheduleAutoBocchiIllegalOnEntry(uint territoryID)
    {
        Plugin.Scheduler.Cancel(AutoBocchiScheduleGroup);
        if (!OccultAutoBocchiPolicy.ShouldSchedule(config.EnableBocchiIllegalOnEntry, territoryID))
            return;

        Plugin.Scheduler.Schedule(
            AutoBocchiScheduleGroup,
            AutoBocchiInitialDelayMs,
            () => TryEnableBocchiIllegalOnEntry(territoryID, 0));
    }

    private void TryEnableBocchiIllegalOnEntry(uint territoryID, int attempt)
    {
        if (!OccultAutoBocchiPolicy.ShouldSchedule(config.EnableBocchiIllegalOnEntry, territoryID) ||
            CurrentTerritory != territoryID)
            return;

        var bocchiLoaded = Plugin.PluginInterface.InstalledPlugins.Any(plugin =>
            plugin.InternalName.Equals("BOCCHI", StringComparison.OrdinalIgnoreCase) &&
            plugin.IsLoaded);
        var playerAvailable = DService.Instance().ObjectTable.LocalPlayer is { IsDead: false };
        var condition = DService.Instance().Condition;
        var betweenAreas = condition[ConditionFlag.BetweenAreas] || condition[ConditionFlag.BetweenAreas51];

        var command = OccultAutoBocchiPolicy.BuildCommand(
            config.EnableBocchiIllegalOnEntry,
            territoryID,
            bocchiLoaded,
            playerAvailable,
            betweenAreas);
        if (command == null)
        {
            if (attempt + 1 >= AutoBocchiMaxAttempts)
            {
                DService.Instance().Log.Warning(
                    "[KeitaToolbox.MagicPot] BOCCHI illegal mode was not enabled because the game or plugin was not ready");
                return;
            }

            Plugin.Scheduler.Schedule(
                AutoBocchiScheduleGroup,
                AutoBocchiRetryDelayMs,
                () => TryEnableBocchiIllegalOnEntry(territoryID, attempt + 1));
            return;
        }

        SendCommand(command);
        DService.Instance().Log.Information(
            "[KeitaToolbox.MagicPot] BOCCHI illegal mode enabled on Crescent entry");
    }
}
