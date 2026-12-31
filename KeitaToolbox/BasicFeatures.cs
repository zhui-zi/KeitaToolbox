using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.Linq;
using System.Reflection;
using System.Runtime.InteropServices;
using Dalamud.Bindings.ImGui;
using Dalamud.Game.Addon.Lifecycle;
using Dalamud.Game.Addon.Lifecycle.AddonArgTypes;
using Dalamud.Game.Chat;
using Dalamud.Game.ClientState.Conditions;
using Dalamud.Game.DutyState;
using Dalamud.Game.Gui.PartyFinder.Types;
using Dalamud.Game.Text;
using Dalamud.Game.Text.SeStringHandling;
using Dalamud.Plugin;
using Dalamud.Plugin.Services;
using FFXIVClientStructs.FFXIV.Client.UI;
using FFXIVClientStructs.FFXIV.Component.GUI;
using Lumina.Excel.Sheets;

namespace KeitaToolbox;

internal sealed unsafe class BasicFeatures : IDisposable
{
    private const long ImeCleanupIntervalMs = 100;
    private const long PluginSwitchReconcileIntervalMs = 1_000;
    private const long BmrCleanupPollIntervalMs = 100;
    private const long BmrCleanupRetryIntervalMs = 1_000;
    private const uint OccultSouthTerritory = 1252;
    private const uint OccultNorthTerritory = 1346;
    private const uint NiCompositionStr = 0x0015;
    private const uint CpsCancel = 0x0004;

    private static readonly Dictionary<string, bool> dutySelectedOnly = [];
    private readonly Dictionary<MapRule, MapRuleEditorState> mapRuleEditors = [];
    private readonly Dictionary<string, bool> pluginSwitcherOriginalStates =
        new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, IExposedPlugin> aeAssistSwitchTargets =
        new(StringComparer.OrdinalIgnoreCase);
    private readonly BocchiBmrCleanupPolicy bocchiBmrCleanupPolicy = new();
    private readonly RecruitmentAnnouncement recruitment = new();
    private string commenceSearch = string.Empty;
    private string partyFinderInput = string.Empty;
    private string pvpDisablePluginSearch = string.Empty;
    private string pvpEnablePluginSearch = string.Empty;
    private uint lastJobId;
    private long nextImeCleanupAt;
    private long nextPluginSwitchReconcileAt;
    private long nextBmrCleanupPollAt;
    private long nextBmrCleanupAttemptAt;
    private nint gameWindow;
    private bool? lastInPvp;
    private MapRule? appliedMapRule;

    internal bool AeAssistStartupBlocked { get; private set; }

    public BasicFeatures()
    {
        gameWindow = ResolveGameWindow();
        Plugin.Chat.LogMessage += OnLogMessage;
        Plugin.Chat.ChatMessage += OnChatMessage;
        Plugin.ClientState.Logout += OnLogout;
        Plugin.DutyState.DutyCompleted += OnDutyCompleted;
        Plugin.Framework.Update += OnUpdate;
        Plugin.AddonLifecycle.RegisterListener(
            AddonEvent.PostSetup,
            "ContentsFinderConfirm",
            OnContentsFinderConfirm);
        Plugin.AddonLifecycle.RegisterListener(
            AddonEvent.PreDraw,
            "ContentsFinderConfirm",
            OnContentsFinderConfirm);
        Plugin.PartyFinder.ReceiveListing += OnReceiveListing;
    }

    public void Dispose()
    {
        RestorePluginSwitching();
        Plugin.PartyFinder.ReceiveListing -= OnReceiveListing;
        Plugin.AddonLifecycle.UnregisterListener(OnContentsFinderConfirm);
        Plugin.Framework.Update -= OnUpdate;
        Plugin.DutyState.DutyCompleted -= OnDutyCompleted;
        Plugin.ClientState.Logout -= OnLogout;
        Plugin.Chat.ChatMessage -= OnChatMessage;
        Plugin.Chat.LogMessage -= OnLogMessage;
    }

    private void OnLogout(int type, int code) => recruitment.Clear();

    private void OnLogMessage(ILogMessage message)
    {
        if (!Plugin.Config.Features.AnnounceRecruitmentOnClear)
            return;

        var id = message.LogMessageId;
        var now = Environment.TickCount64;
        if (id != RecruitmentAnnouncement.CommentLogId)
        {
            recruitment.OnLogMessage(id, now);
            return;
        }

        // Leave the rendered fallback available if the queued parameters are incomplete.
        if (message.TryGetIntParameter(0, out var present) && present == 0)
            recruitment.OnLogMessage(id, now);
        else if (message.TryGetStringParameter(1, out var value) && !value.IsEmpty)
            recruitment.OnLogMessage(id, now, SeString.Parse(value.Data.Span).TextValue);
        else
            recruitment.Clear();
    }

    private void OnChatMessage(IHandleableChatMessage message)
    {
        if (!Plugin.Config.Features.AnnounceRecruitmentOnClear)
            return;

        if (message.LogKind == XivChatType.SystemMessage)
            recruitment.OnSystemMessage(message.Message.TextValue, Environment.TickCount64);
        else if (message.LogKind == XivChatType.Echo)
            recruitment.OnEcho(message.Message.TextValue, Environment.TickCount64);
    }

    private void OnDutyCompleted(IDutyStateEventArgs _)
    {
        if (!Plugin.Config.Features.AnnounceRecruitmentOnClear)
            return;

        var (echoLines, toast) = recruitment.Complete(Plugin.Config.Duty.RecruitmentOutput);
        foreach (var line in echoLines)
        {
            Plugin.Chat.Print(new XivChatEntry
            {
                Type = XivChatType.Echo,
                Message = $"[招募] {line}",
            });
        }
        if (toast != null)
            Plugin.Toasts.ShowNormal($"[招募] {toast}");
    }

    private void OnUpdate(IFramework _)
    {
        UpdateBmraiDistance();
        UpdateBocchiBmrCleanup();
        UpdateImeCleanup();
        UpdatePluginSwitcher();
    }

    private void UpdateBmraiDistance()
    {
        if (!Plugin.Config.Features.AutoBmraiMaxDistance ||
            Plugin.Condition[ConditionFlag.BetweenAreas] ||
            Plugin.Condition[ConditionFlag.BetweenAreas51])
        {
            return;
        }

        var localPlayer = Plugin.ObjectTable.LocalPlayer;
        if (localPlayer == null)
            return;

        var classJob = localPlayer.ClassJob.Value;
        if (classJob.RowId == 0 || classJob.RowId == lastJobId)
            return;

        lastJobId = classJob.RowId;
        var distance = classJob.Role is 1 or 2
            ? Plugin.Config.Bmrai.MeleeDistance
            : classJob.Role is 3 or 4
                ? Plugin.Config.Bmrai.RangedDistance
                : (float?)null;
        if (distance == null)
            return;

        try
        {
            var command = string.Format(
                CultureInfo.InvariantCulture,
                Plugin.Config.Bmrai.CommandFormat,
                distance.Value);
            Plugin.CommandManager.ProcessCommand(command);
        }
        catch (FormatException ex)
        {
            Plugin.Log.Warning(ex, "Invalid bmrai command format.");
        }
    }

    private void UpdateBocchiBmrCleanup()
    {
        var featureEnabled = Plugin.Config.Bmrai.CleanupBocchiAiOnCrescentExit;
        if (!featureEnabled)
        {
            bocchiBmrCleanupPolicy.Update(false, false, false, false, false, null);
            return;
        }

        var now = Environment.TickCount64;
        if (now < nextBmrCleanupPollAt)
            return;
        nextBmrCleanupPollAt = now + BmrCleanupPollIntervalMs;

        if (!BocchiBmrRuntime.TryGetBmrEnabled(out var bmrEnabled))
            return;

        var territory = Plugin.ClientState.TerritoryType;
        var inCrescent = territory is OccultSouthTerritory or OccultNorthTerritory;
        var bocchiEnabled = false;
        var bocchiControlsBmr = false;
        string? bocchiState = null;
        if (inCrescent)
        {
            BocchiBmrRuntime.TryGetBocchiStatus(
                out bocchiEnabled,
                out bocchiControlsBmr,
                out bocchiState);
        }

        var shouldDisable = bocchiBmrCleanupPolicy.Update(
            true,
            inCrescent,
            bmrEnabled,
            bocchiEnabled,
            bocchiControlsBmr,
            bocchiState);
        if (!shouldDisable || now < nextBmrCleanupAttemptAt)
            return;

        nextBmrCleanupAttemptAt = now + BmrCleanupRetryIntervalMs;
        Plugin.CommandManager.ProcessCommand("/bmrai off");
        Plugin.Log.Information("Disabled BMR AI left enabled by BOCCHI after leaving Occult Crescent.");
    }

    private void UpdateImeCleanup()
    {
        if (!Plugin.Config.Features.ImeGarbageFix)
            return;

        var now = Environment.TickCount64;
        if (now < nextImeCleanupAt)
            return;
        nextImeCleanupAt = now + ImeCleanupIntervalMs;

        var module = RaptureAtkModule.Instance();
        if (module == null || module->IsTextInputActive() || ImGui.GetIO().WantTextInput)
            return;

        if (gameWindow == nint.Zero)
            gameWindow = ResolveGameWindow();
        if (gameWindow == nint.Zero)
            return;

        var inputContext = ImmGetContext(gameWindow);
        if (inputContext == nint.Zero)
            return;

        try
        {
            ImmNotifyIME(inputContext, NiCompositionStr, CpsCancel, 0);
        }
        finally
        {
            ImmReleaseContext(gameWindow, inputContext);
        }
    }

    private void OnContentsFinderConfirm(AddonEvent _, AddonArgs args)
    {
        if (!Plugin.Config.Features.AutoCommenceDuty ||
            Plugin.Config.Duty.CommenceWhitelist.Count == 0 ||
            args.Addon.IsNull)
        {
            return;
        }

        var addon = (AtkUnitBase*)args.Addon.Address;
        if (addon->AtkValues == null || addon->AtkValues[7].UInt != 0)
            return;

        var dutyName = addon->AtkValues[1].String.ToString();
        if (string.IsNullOrWhiteSpace(dutyName) || !IsDutyWhitelisted(dutyName))
            return;

        var confirm = (AddonContentsFinderConfirm*)addon;
        if (confirm->CommenceButton != null && confirm->CommenceButton->IsEnabled)
            ClickButton(addon, confirm->CommenceButton);
    }

    private static bool IsDutyWhitelisted(string dutyName)
    {
        var sheet = Plugin.Data.GetExcelSheet<ContentFinderCondition>();
        if (sheet == null)
            return false;

        foreach (var id in Plugin.Config.Duty.CommenceWhitelist)
        {
            if (!sheet.TryGetRow(id, out var row))
                continue;

            if (string.Equals(
                    row.Name.ToString().Trim(),
                    dutyName.Trim(),
                    StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
        }

        return false;
    }

    private void OnReceiveListing(IPartyFinderListing listing, IPartyFinderListingEventArgs args)
    {
        if (!Plugin.Config.Features.PartyFinderDutyFilter ||
            Plugin.Config.PartyFinder.BlockedKeywords.Count == 0 ||
            listing.RawDuty == 0)
        {
            return;
        }

        var sheet = Plugin.Data.GetExcelSheet<ContentFinderCondition>();
        if (sheet == null || !sheet.TryGetRow(listing.RawDuty, out var row))
            return;

        var name = row.Name.ToString();
        if (Plugin.Config.PartyFinder.BlockedKeywords.Any(
                keyword => !string.IsNullOrWhiteSpace(keyword) &&
                           name.Contains(keyword, StringComparison.OrdinalIgnoreCase)))
        {
            args.Visible = false;
        }
    }

    private void UpdatePluginSwitcher()
    {
        if (!Plugin.Config.Features.PvpPluginSwitcher)
        {
            RestorePluginSwitching();
            return;
        }

        var inPvp = Plugin.ClientState.IsPvP;
        var contextChanged = false;
        if (lastInPvp != inPvp)
        {
            lastInPvp = inPvp;
            contextChanged = true;
        }

        var territory = Plugin.ClientState.TerritoryType;
        var rule = Plugin.Config.PluginSwitcher.MapRules.FirstOrDefault(
            item => ParseList(item.Territories)
                .Any(value => uint.TryParse(value, out var id) && id == territory));
        var ruleChanged = !ReferenceEquals(rule, appliedMapRule);
        if (!ruleChanged && !contextChanged && !inPvp && pluginSwitcherOriginalStates.Count == 0)
            return;

        appliedMapRule = rule;
        ReconcilePluginSwitching(ruleChanged || contextChanged);
    }

    private void RestorePluginSwitching()
    {
        var contextChanged = appliedMapRule != null || lastInPvp.HasValue;
        appliedMapRule = null;
        lastInPvp = null;
        if (contextChanged || pluginSwitcherOriginalStates.Count > 0)
            ReconcilePluginSwitching(contextChanged);
    }

    private void ReconcilePluginSwitching(bool force)
    {
        var now = Environment.TickCount64;
        if (!force && now < nextPluginSwitchReconcileAt)
            return;
        nextPluginSwitchReconcileAt = now + PluginSwitchReconcileIntervalMs;

        var rules = new List<PluginSwitchRule>();
        if (lastInPvp == true)
            rules.Add(GetPvpRule());

        if (appliedMapRule != null)
        {
            rules.Add(new PluginSwitchRule(
                appliedMapRule.Disable,
                appliedMapRule.Enable));
        }

        var desiredStates = PluginSwitchingPolicy.BuildDesiredStates(rules);
        var changes = PluginSwitchingPolicy.PlanChanges(
            pluginSwitcherOriginalStates,
            desiredStates,
            GetSwitchState);
        foreach (var name in aeAssistSwitchTargets.Keys.ToArray())
        {
            if (!pluginSwitcherOriginalStates.ContainsKey(name))
                aeAssistSwitchTargets.Remove(name);
        }

        AeAssistStartupBlocked = aeAssistSwitchTargets.Keys.Any(name =>
            !desiredStates.TryGetValue(name, out var enabled) || !enabled);
        foreach (var change in changes)
        {
            if (!aeAssistSwitchTargets.TryGetValue(change.InternalName, out var target))
            {
                SetPluginState(change.InternalName, change.Enabled);
                continue;
            }

            try
            {
                AeAssistPluginControl.TrySetEnabled(target, change.Enabled, temporary: true);
            }
            catch (Exception ex)
            {
                Plugin.Log.Warning(ex, "Could not switch {PluginName}.", change.InternalName);
            }
        }
    }

    private PluginSwitchRule GetPvpRule() => AeAssistPolicy.ResolvePvpRule(
        new PluginSwitchRule(Plugin.Config.PluginSwitcher.DisableInPvp, Plugin.Config.PluginSwitcher.EnableInPvp),
        Plugin.PluginInterface.InstalledPlugins,
        pluginSwitcherOriginalStates);

    private bool? GetSwitchState(string internalName)
    {
        if (!AeAssistPolicy.Matches(internalName))
            return GetPluginState(internalName);

        // Keep the selected installation through the temporary unload and restore.
        if (aeAssistSwitchTargets.TryGetValue(internalName, out var target))
        {
            if (Plugin.PluginInterface.InstalledPlugins.Any(item => ReferenceEquals(item.Manifest, target.Manifest)))
                return target.IsLoaded;

            pluginSwitcherOriginalStates.Remove(internalName);
            aeAssistSwitchTargets.Remove(internalName);
            return null;
        }

        target = AeAssistPolicy.SelectPlugin(Plugin.PluginInterface.InstalledPlugins, internalName);
        if (target == null)
            return null;
        aeAssistSwitchTargets.Add(internalName, target);
        return target.IsLoaded;
    }

    private static bool? GetPluginState(string internalName)
    {
        var plugin = Plugin.PluginInterface.InstalledPlugins.FirstOrDefault(
            item => item.InternalName.Equals(internalName, StringComparison.OrdinalIgnoreCase));
        return plugin?.IsLoaded;
    }

    private static void SetPluginState(string internalName, bool enabled)
    {
        if (enabled)
            EnablePlugin(internalName);
        else
            DisablePlugin(internalName);
    }

    private static void EnablePlugin(string internalName)
    {
        var plugin = Plugin.PluginInterface.InstalledPlugins.FirstOrDefault(
            item => item.InternalName.Equals(internalName, StringComparison.OrdinalIgnoreCase));
        if (plugin == null || plugin.IsLoaded)
            return;

        Plugin.CommandManager.ProcessCommand($"/xlenableplugin {plugin.InternalName}");
    }

    private static void DisablePlugin(string internalName)
    {
        if (internalName.Equals(
                Plugin.PluginInterface.InternalName,
                StringComparison.OrdinalIgnoreCase))
        {
            Plugin.Log.Warning("Ignored a rule that attempted to disable Keita Toolbox itself.");
            return;
        }

        var plugin = Plugin.PluginInterface.InstalledPlugins.FirstOrDefault(
            item => item.InternalName.Equals(internalName, StringComparison.OrdinalIgnoreCase));
        if (plugin == null || !plugin.IsLoaded)
            return;

        Plugin.CommandManager.ProcessCommand($"/xldisableplugin {plugin.InternalName}");
    }

    public void DrawAnnouncementSettings()
    {
        using var card = PluginUi.BeginFeatureCard(
            "duty.announcement",
            "通关招募回显",
            "通关后在聊天栏或游戏浮窗显示招募留言",
            enabled: Plugin.Config.Features.AnnounceRecruitmentOnClear);
        if (!card.IsOpen)
            return;

        if (Plugin.DrawFeatureToggle(
                "招募信息回显",
                Plugin.Config.Features.AnnounceRecruitmentOnClear,
                value => Plugin.Config.Features.AnnounceRecruitmentOnClear = value))
            recruitment.Clear();

        var settings = Plugin.Config.Duty;
        ImGui.SetNextItemWidth(PluginUi.StandardFieldWidth);
        if (ImGui.BeginCombo("回显方式", RecruitmentOutputLabel(settings.RecruitmentOutput)))
        {
            foreach (var output in Enum.GetValues<RecruitmentOutput>())
            {
                if (!ImGui.Selectable(RecruitmentOutputLabel(output), settings.RecruitmentOutput == output))
                    continue;
                settings.RecruitmentOutput = output;
                Plugin.Config.Save();
            }
            ImGui.EndCombo();
        }
        Plugin.DrawHelp("加入招募队伍时记录自由留言，通关后仅自己可见。");
    }

    private static string RecruitmentOutputLabel(RecruitmentOutput output) => output switch
    {
        RecruitmentOutput.Toast => "游戏浮窗（Toast）",
        RecruitmentOutput.EchoAndToast => "聊天栏和游戏浮窗",
        _ => "聊天栏（/echo）",
    };

    public void DrawBmraiSettings()
    {
        var anyEnabled = Plugin.Config.Features.AutoBmraiMaxDistance ||
                         Plugin.Config.Bmrai.CleanupBocchiAiOnCrescentExit;
        using var card = PluginUi.BeginFeatureCard(
            "int.bmrai",
            "BossMod Reborn 联动",
            "职业距离调整与离岛清理 BOCCHI AI",
            enabled: anyEnabled,
            defaultOpen: true);
        if (!card.IsOpen)
            return;

        Plugin.DrawFeatureToggle(
            "离岛时清理 BOCCHI 遗留 AI",
            Plugin.Config.Bmrai.CleanupBocchiAiOnCrescentExit,
            value => Plugin.Config.Bmrai.CleanupBocchiAiOnCrescentExit = value);
        Plugin.DrawHelp(
            "仅在观察到 BOCCHI 于新月岛内开启 BMR AI 后，离开南征或北征区域时将其关闭；进入活动前已开启的 BMR AI 不受影响。");

        Plugin.DrawFeatureToggle(
            "自动设置 bmrai 距离",
            Plugin.Config.Features.AutoBmraiMaxDistance,
            value =>
            {
                Plugin.Config.Features.AutoBmraiMaxDistance = value;
                lastJobId = 0;
            });

        var scale = PluginUi.Scale;
        ImGui.SetNextItemWidth(160f * scale);
        var melee = Plugin.Config.Bmrai.MeleeDistance;
        if (ImGui.InputFloat("防护 / 近战距离", ref melee, 0.1f, 1f, "%.1f"))
        {
            Plugin.Config.Bmrai.MeleeDistance = Math.Max(0, melee);
            Plugin.Config.Save();
            lastJobId = 0;
        }

        ImGui.SetNextItemWidth(160f * scale);
        var ranged = Plugin.Config.Bmrai.RangedDistance;
        if (ImGui.InputFloat("治疗 / 远程距离", ref ranged, 0.1f, 1f, "%.1f"))
        {
            Plugin.Config.Bmrai.RangedDistance = Math.Max(0, ranged);
            Plugin.Config.Save();
            lastJobId = 0;
        }

        ImGui.SetNextItemWidth(280f * scale);
        var format = Plugin.Config.Bmrai.CommandFormat;
        if (ImGui.InputText("命令格式", ref format, 256))
        {
            Plugin.Config.Bmrai.CommandFormat = format;
            Plugin.Config.Save();
            lastJobId = 0;
        }
        Plugin.DrawHelp("使用 {0} 作为距离占位符。");
    }

    private static class BocchiBmrRuntime
    {
        public static bool TryGetBmrEnabled(out bool enabled)
        {
            enabled = false;
            try
            {
                if (GetPluginState("BossModReborn") != true)
                    return false;

                foreach (var assembly in AppDomain.CurrentDomain.GetAssemblies())
                {
                    if (assembly.GetName().Name != "BossModReborn")
                        continue;

                    var managerType = assembly.GetType("BossMod.AI.AIManager");
                    const BindingFlags staticFlags = BindingFlags.Public |
                                                     BindingFlags.NonPublic |
                                                     BindingFlags.Static;
                    var manager = managerType?.GetField("Instance", staticFlags)?.GetValue(null);
                    if (manager == null)
                        return false;

                    const BindingFlags instanceFlags = BindingFlags.Public |
                                                       BindingFlags.NonPublic |
                                                       BindingFlags.Instance;
                    enabled = manager.GetType().GetField("Beh", instanceFlags)?.GetValue(manager) != null;
                    return true;
                }
            }
            catch
            {
            }

            return false;
        }

        public static bool TryGetBocchiStatus(
            out bool enabled,
            out bool controlsBmr,
            out string? state)
        {
            enabled = false;
            controlsBmr = false;
            state = null;

            try
            {
                var bocchi = ResolvePlugin();
                var pluginConfig = bocchi == null ? null : GetMember(bocchi, "Config");
                var automatorConfig = pluginConfig == null
                    ? null
                    : GetMember(pluginConfig, "AutomatorConfig");
                if (bocchi == null || automatorConfig == null)
                    return false;

                enabled = GetMember(automatorConfig, "Enabled") is true;
                var shouldToggle = GetMember(automatorConfig, "ShouldToggleAiProvider") is true ||
                                   GetMember(automatorConfig, "ToggleAiProvider") is true;
                var provider = GetMember(automatorConfig, "AiProvider");
                controlsBmr = shouldToggle && provider != null &&
                              (provider.ToString() == "BMR" || Convert.ToInt32(provider) == 1);

                var automator = ResolveService(bocchi, "BOCCHI.Automator.Services.IAutomator");
                state = automator == null ? null : GetMember(automator, "CurrentState")?.ToString();
                if (!string.IsNullOrEmpty(state))
                    return true;

                var module = ResolveModule(bocchi, "BOCCHI.Modules.Automator.AutomatorModule");
                var activityOwner = module == null
                    ? null
                    : GetMember(module, "automator") ?? GetMember(module, "Automator");
                var activity = activityOwner == null ? null : GetMember(activityOwner, "Activity");
                state = activity == null ? null : GetMember(activity, "state")?.ToString();
                return true;
            }
            catch
            {
                enabled = false;
                controlsBmr = false;
                state = null;
                return false;
            }
        }

        private static object? ResolveService(object bocchi, string serviceTypeName)
        {
            var serviceProvider = GetMember(bocchi, "services") as IServiceProvider;
            if (serviceProvider == null)
                return null;

            foreach (var assembly in AppDomain.CurrentDomain.GetAssemblies())
            {
                var serviceType = assembly.GetType(serviceTypeName);
                if (serviceType != null)
                    return serviceProvider.GetService(serviceType);
            }

            return null;
        }

        private static object? ResolveModule(object bocchi, string moduleTypeName)
        {
            var moduleType = bocchi.GetType().Assembly.GetType(moduleTypeName);
            var modules = GetMember(bocchi, "Modules");
            if (moduleType == null || modules == null)
                return null;

            const BindingFlags flags = BindingFlags.Public |
                                       BindingFlags.NonPublic |
                                       BindingFlags.Instance;
            var getModule = modules.GetType().GetMethods(flags).FirstOrDefault(method =>
                method.Name == "GetModule" &&
                method.IsGenericMethodDefinition &&
                method.GetGenericArguments().Length == 1 &&
                method.GetParameters().Length == 0);
            return getModule?.MakeGenericMethod(moduleType).Invoke(modules, null);
        }

        private static object? ResolvePlugin()
        {
            var dalamud = AppDomain.CurrentDomain.GetAssemblies()
                .FirstOrDefault(assembly => assembly.GetName().Name == "Dalamud");
            var serviceType = dalamud?.GetType("Dalamud.Service`1");
            var pluginManagerType = dalamud?.GetType("Dalamud.Plugin.Internal.PluginManager");
            if (serviceType == null || pluginManagerType == null)
                return null;

            var pluginManager = serviceType.MakeGenericType(pluginManagerType)
                .GetMethod("Get")?
                .Invoke(null, null);
            if (pluginManager?.GetType().GetProperty("InstalledPlugins")?.GetValue(pluginManager)
                is not System.Collections.IEnumerable installed)
            {
                return null;
            }

            foreach (var loadedPlugin in installed)
            {
                if (loadedPlugin == null)
                    continue;

                var pluginType = loadedPlugin.GetType().Name == "LocalDevPlugin"
                    ? loadedPlugin.GetType().BaseType
                    : loadedPlugin.GetType();
                if (pluginType?.GetProperty("InternalName")?.GetValue(loadedPlugin) as string != "BOCCHI")
                    continue;

                return GetMember(loadedPlugin, "instance") ?? GetMember(loadedPlugin, "Instance");
            }

            return null;
        }

        private static object? GetMember(object instance, string name)
        {
            var type = instance.GetType();
            const BindingFlags flags = BindingFlags.Public |
                                       BindingFlags.NonPublic |
                                       BindingFlags.Instance;
            while (type != null)
            {
                if (type.GetProperty(name, flags) is { } property)
                    return property.GetValue(instance);
                if (type.GetField(name, flags) is { } field)
                    return field.GetValue(instance);
                type = type.BaseType;
            }

            return null;
        }
    }

    public void DrawImeSettings()
    {
        using var card = PluginUi.BeginFeatureCard(
            "sys.ime",
            "中文输入法残留清理",
            "非输入状态自动清理组字残留",
            enabled: Plugin.Config.Features.ImeGarbageFix,
            defaultOpen: true);
        if (!card.IsOpen)
            return;

        Plugin.DrawFeatureToggle(
            "输入法残留清理",
            Plugin.Config.Features.ImeGarbageFix,
            value => Plugin.Config.Features.ImeGarbageFix = value);
        Plugin.DrawHelp(
            "仅在游戏和插件界面均未接收文字输入时，清除 Windows 输入法残留的组字内容。");
    }

    public void DrawCommenceSettings()
    {
        var count = Plugin.Config.Duty.CommenceWhitelist.Count;
        using var card = PluginUi.BeginFeatureCard(
            "duty.commence",
            "自动开始任务",
            "按白名单自动确认匹配进入副本",
            enabled: Plugin.Config.Features.AutoCommenceDuty,
            badgeText: Plugin.Config.Features.AutoCommenceDuty && count > 0 ? $"已启用 · {count} 项" : null,
            badgeTone: Plugin.Config.Features.AutoCommenceDuty ? StatusTone.Success : StatusTone.Neutral,
            defaultOpen: true);
        if (!card.IsOpen)
            return;

        Plugin.DrawFeatureToggle(
            "自动开始任务",
            Plugin.Config.Features.AutoCommenceDuty,
            value => Plugin.Config.Features.AutoCommenceDuty = value);
        DrawDutySelector(
            "CommenceDutySelector",
            "仅自动确认已勾选的任务。",
            ref commenceSearch,
            Plugin.Config.Duty.CommenceWhitelist);
    }

    public void DrawPartyFinderSettings()
    {
        var keywordCount = Plugin.Config.PartyFinder.BlockedKeywords.Count;
        using var card = PluginUi.BeginFeatureCard(
            "party.pf_filter",
            "招募板任务过滤",
            "按关键词隐藏不需要的招募条目",
            enabled: Plugin.Config.Features.PartyFinderDutyFilter,
            badgeText: Plugin.Config.Features.PartyFinderDutyFilter && keywordCount > 0 ? $"已启用 · {keywordCount} 词" : null,
            badgeTone: Plugin.Config.Features.PartyFinderDutyFilter ? StatusTone.Success : StatusTone.Neutral);
        if (!card.IsOpen)
            return;

        Plugin.DrawFeatureToggle(
            "招募板任务过滤",
            Plugin.Config.Features.PartyFinderDutyFilter,
            value => Plugin.Config.Features.PartyFinderDutyFilter = value);

        ImGui.SetNextItemWidth(260f * PluginUi.Scale);
        ImGui.InputTextWithHint("##PfBlockedKeyword", "输入需要屏蔽的关键词…", ref partyFinderInput, 128);
        ImGui.SameLine();
        if (ImGui.Button("添加") && !string.IsNullOrWhiteSpace(partyFinderInput))
        {
            var keyword = partyFinderInput.Trim();
            if (!Plugin.Config.PartyFinder.BlockedKeywords.Contains(
                    keyword,
                    StringComparer.OrdinalIgnoreCase))
            {
                Plugin.Config.PartyFinder.BlockedKeywords.Add(keyword);
                Plugin.Config.Save();
            }
            partyFinderInput = string.Empty;
        }

        for (var index = 0; index < Plugin.Config.PartyFinder.BlockedKeywords.Count; index++)
        {
            ImGui.PushID(index);
            if (ImGui.SmallButton("移除"))
            {
                Plugin.Config.PartyFinder.BlockedKeywords.RemoveAt(index);
                Plugin.Config.Save();
                ImGui.PopID();
                break;
            }
            ImGui.SameLine();
            ImGui.TextUnformatted(Plugin.Config.PartyFinder.BlockedKeywords[index]);
            ImGui.PopID();
        }
        Plugin.DrawHelp("任务名称包含任一已设置关键词时隐藏该招募。");
    }

    public void DrawPluginSwitcherSettings()
    {
        var ruleCount = Plugin.Config.PluginSwitcher.MapRules.Count;
        using var card = PluginUi.BeginFeatureCard(
            "int.plugin_switcher",
            "PvP 与地图插件切换",
            "按区域自动启停指定插件",
            enabled: Plugin.Config.Features.PvpPluginSwitcher,
            badgeText: Plugin.Config.Features.PvpPluginSwitcher && ruleCount > 0 ? $"已启用 · {ruleCount} 规则" : null,
            badgeTone: Plugin.Config.Features.PvpPluginSwitcher ? StatusTone.Success : StatusTone.Neutral,
            defaultOpen: true);
        if (!card.IsOpen)
            return;

        Plugin.DrawFeatureToggle(
            "插件自动切换",
            Plugin.Config.Features.PvpPluginSwitcher,
            value => Plugin.Config.Features.PvpPluginSwitcher = value);

        PluginUi.DrawSectionHeader("PvP 区域规则");
        var pvpRule = GetPvpRule();
        DrawPluginSelector(
            "PvpDisablePlugins",
            "进入 PvP 时禁用",
            pvpRule.DisableList,
            value => Plugin.Config.PluginSwitcher.DisableInPvp = value,
            ref pvpDisablePluginSearch);
        DrawPluginSelector(
            "PvpEnablePlugins",
            "进入 PvP 时启用",
            pvpRule.EnableList,
            value => Plugin.Config.PluginSwitcher.EnableInPvp = value,
            ref pvpEnablePluginSearch);

        PluginUi.DrawSectionHeader($"自定义地图规则（{ruleCount}）");
        for (var index = 0; index < Plugin.Config.PluginSwitcher.MapRules.Count; index++)
        {
            var rule = Plugin.Config.PluginSwitcher.MapRules[index];
            if (!mapRuleEditors.TryGetValue(rule, out var editor))
            {
                editor = new MapRuleEditorState();
                mapRuleEditors[rule] = editor;
            }

            ImGui.PushID(index);
            ImGui.TextUnformatted($"地图规则 {index + 1}");
            ImGui.SameLine();
            if (ImGui.SmallButton("移除规则"))
            {
                mapRuleEditors.Remove(rule);
                Plugin.Config.PluginSwitcher.MapRules.RemoveAt(index);
                Plugin.Config.Save();
                ImGui.PopID();
                break;
            }

            ImGui.SameLine();
            if (ImGui.SmallButton($"添加当前地图（{Plugin.ClientState.TerritoryType}）"))
            {
                var ids = ParseList(rule.Territories);
                var current = Plugin.ClientState.TerritoryType.ToString();
                if (!ids.Contains(current))
                {
                    ids.Add(current);
                    rule.Territories = string.Join(", ", ids);
                    Plugin.Config.Save();
                }
            }

            DrawTerritorySelector(
                "Territories",
                "生效地图",
                rule.Territories,
                value => rule.Territories = value,
                ref editor.TerritorySearch);
            DrawPluginSelector(
                "DisablePlugins",
                "进入时禁用",
                rule.Disable,
                value => rule.Disable = value,
                ref editor.DisablePluginSearch);
            DrawPluginSelector(
                "EnablePlugins",
                "进入时启用",
                rule.Enable,
                value => rule.Enable = value,
                ref editor.EnablePluginSearch);
            ImGui.Separator();
            ImGui.PopID();
        }

        if (ImGui.Button("添加地图规则"))
        {
            Plugin.Config.PluginSwitcher.MapRules.Add(new MapRule());
            Plugin.Config.Save();
        }

        Plugin.DrawHelp(
            $"直接从列表勾选插件和地图；列表中没有的项目可在“手动编辑”中填写。离开规则后恢复插件原始状态，规则冲突时禁用优先。当前地图：{Plugin.ClientState.TerritoryType}；PvP：{Plugin.ClientState.IsPvP}。");
    }

    private static void DrawPluginSelector(
        string id,
        string label,
        string value,
        Action<string> setter,
        ref string search)
    {
        var scale = PluginUi.Scale;
        var selected = ParseList(value);
        if (!ImGui.BeginCombo($"{label}##{id}", $"已选择 {selected.Count} 项"))
            return;

        ImGui.SetNextItemWidth(320f * scale);
        ImGui.InputTextWithHint($"##SearchPlugin{id}", "搜索插件名称或内部 ID…", ref search, 128);

        if (ImGui.BeginChild(
                $"PluginSelector##{id}",
                new System.Numerics.Vector2(0, 170f * scale),
                true))
        {
            var normalizedSearch = search.Trim();
            var listedAeAssist = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var plugin in Plugin.PluginInterface.InstalledPlugins
                         .Where(item => !item.InternalName.Equals(
                             Plugin.PluginInterface.InternalName,
                             StringComparison.OrdinalIgnoreCase))
                         .OrderBy(item => item.Name, StringComparer.OrdinalIgnoreCase))
            {
                if (AeAssistPolicy.Matches(plugin.InternalName) && !listedAeAssist.Add(plugin.InternalName))
                    continue;

                if (!string.IsNullOrWhiteSpace(normalizedSearch) &&
                    !plugin.Name.Contains(normalizedSearch, StringComparison.OrdinalIgnoreCase) &&
                    !plugin.InternalName.Contains(normalizedSearch, StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }

                var enabled = selected.Contains(
                    plugin.InternalName,
                    StringComparer.OrdinalIgnoreCase);
                if (!ImGui.Checkbox(
                        $"{plugin.Name} ({plugin.InternalName})##{id}-{plugin.InternalName}",
                        ref enabled))
                {
                    continue;
                }

                if (enabled)
                    selected.Add(plugin.InternalName);
                else
                    selected.RemoveAll(item => item.Equals(
                        plugin.InternalName,
                        StringComparison.OrdinalIgnoreCase));
                setter(string.Join(", ", selected));
                Plugin.Config.Save();
            }
        }
        ImGui.EndChild();

        if (ImGui.TreeNode($"手动编辑内部名称##{id}"))
        {
            ImGui.SetNextItemWidth(400f * scale);
            var buffer = value;
            if (ImGui.InputText($"英文逗号分隔##{id}", ref buffer, 2048))
            {
                setter(buffer);
                Plugin.Config.Save();
            }
            ImGui.TreePop();
        }
        ImGui.EndCombo();
    }

    private static void DrawTerritorySelector(
        string id,
        string label,
        string value,
        Action<string> setter,
        ref string search)
    {
        var scale = PluginUi.Scale;
        var selected = ParseList(value)
            .Where(item => uint.TryParse(item, out _))
            .Select(uint.Parse)
            .ToHashSet();
        if (!ImGui.BeginCombo($"{label}##{id}", $"已选择 {selected.Count} 项"))
            return;

        ImGui.SetNextItemWidth(320f * scale);
        ImGui.InputTextWithHint($"##SearchTerritory{id}", "搜索地图名称或 ID…", ref search, 128);

        var sheet = Plugin.Data.GetExcelSheet<TerritoryType>();
        if (sheet != null)
        {
            if (ImGui.BeginChild(
                    $"TerritorySelector##{id}",
                    new System.Numerics.Vector2(440f * scale, 240f * scale),
                    true))
            {
                var normalizedSearch = search.Trim();
                foreach (var row in sheet)
                {
                    var name = GetTerritoryName(row);
                    if (string.IsNullOrWhiteSpace(name) ||
                        (!string.IsNullOrWhiteSpace(normalizedSearch) &&
                         !name.Contains(normalizedSearch, StringComparison.OrdinalIgnoreCase) &&
                         !row.RowId.ToString().Contains(normalizedSearch, StringComparison.OrdinalIgnoreCase)))
                    {
                        continue;
                    }

                    var enabled = selected.Contains(row.RowId);
                    if (!ImGui.Checkbox($"{name} ({row.RowId})##{id}-{row.RowId}", ref enabled))
                        continue;

                    if (enabled)
                        selected.Add(row.RowId);
                    else
                        selected.Remove(row.RowId);
                    setter(string.Join(", ", selected.Order()));
                    Plugin.Config.Save();
                }
            }
            ImGui.EndChild();
        }

        if (ImGui.TreeNode($"手动编辑地图 ID##{id}"))
        {
            ImGui.SetNextItemWidth(400f * scale);
            var buffer = value;
            if (ImGui.InputText($"英文逗号分隔##{id}", ref buffer, 2048))
            {
                setter(buffer);
                Plugin.Config.Save();
            }
            ImGui.TreePop();
        }
        ImGui.EndCombo();
    }

    internal static void DrawDutySelector(
        string id,
        string help,
        ref string search,
        HashSet<uint> selected)
    {
        var scale = PluginUi.Scale;
        ImGui.SetNextItemWidth(260f * scale);
        ImGui.InputTextWithHint($"##SearchDuty{id}", "搜索任务名称、分类或 ID…", ref search, 128);
        ImGui.SameLine();
        var selectedOnly = dutySelectedOnly.GetValueOrDefault(id);
        if (ImGui.Checkbox($"仅显示已选（{selected.Count}）##{id}", ref selectedOnly))
            dutySelectedOnly[id] = selectedOnly;

        var sheet = Plugin.Data.GetExcelSheet<ContentFinderCondition>();
        if (sheet == null)
            return;

        if (ImGui.BeginChild(
                id,
                new System.Numerics.Vector2(-PluginUi.CurrentRightInset, 230f * scale),
                true))
        {
            var normalizedSearch = search.Trim();
            foreach (var row in sheet)
            {
                var name = row.Name.ToString();
                var category = row.ContentType.RowId == 0
                    ? string.Empty
                    : row.ContentType.Value.Name.ToString();
                if (string.IsNullOrWhiteSpace(name) ||
                    (selectedOnly && !selected.Contains(row.RowId)) ||
                    (!string.IsNullOrWhiteSpace(normalizedSearch) &&
                     !name.Contains(normalizedSearch, StringComparison.OrdinalIgnoreCase) &&
                     !category.Contains(normalizedSearch, StringComparison.OrdinalIgnoreCase) &&
                     !row.RowId.ToString().Contains(normalizedSearch, StringComparison.OrdinalIgnoreCase)))
                {
                    continue;
                }

                var enabled = selected.Contains(row.RowId);
                var prefix = string.IsNullOrWhiteSpace(category) ? string.Empty : $"[{category}] ";
                if (!ImGui.Checkbox($"{prefix}{name} ({row.RowId})##{id}-{row.RowId}", ref enabled))
                    continue;

                if (enabled)
                    selected.Add(row.RowId);
                else
                    selected.Remove(row.RowId);
                Plugin.Config.Save();
            }
        }
        ImGui.EndChild();
        Plugin.DrawHelp(help);
    }

    internal static string GetTerritoryLabel(uint territoryId)
    {
        var sheet = Plugin.Data.GetExcelSheet<TerritoryType>();
        if (sheet == null || !sheet.TryGetRow(territoryId, out var row))
            return territoryId == 0 ? "请选择地图" : $"未知地图 ({territoryId})";

        var name = GetTerritoryName(row);
        return string.IsNullOrWhiteSpace(name)
            ? $"未知地图 ({territoryId})"
            : $"{name} ({territoryId})";
    }

    internal static string GetTerritoryName(TerritoryType row)
    {
        if (row.PlaceName.RowId != 0)
        {
            var name = row.PlaceName.Value.Name.ToString();
            if (!string.IsNullOrWhiteSpace(name))
                return name;
        }

        if (row.ContentFinderCondition.RowId != 0)
            return row.ContentFinderCondition.Value.Name.ToString();
        return string.Empty;
    }

    private sealed class MapRuleEditorState
    {
        public string TerritorySearch = string.Empty;
        public string DisablePluginSearch = string.Empty;
        public string EnablePluginSearch = string.Empty;
    }

    private static List<string> ParseList(string value) => PluginSwitchingPolicy.ParseList(value);

    private static void ClickButton(AtkUnitBase* addon, AtkComponentButton* button)
    {
        if (addon == null || button == null || button->OwnerNode == null)
            return;

        var ownerNode = button->OwnerNode;
        var atkEvent = ownerNode->AtkResNode.AtkEventManager.Event;
        if (atkEvent == null)
            return;

        addon->ReceiveEvent(
            atkEvent->State.EventType,
            (int)atkEvent->Param,
            atkEvent);
    }

    private static nint ResolveGameWindow()
    {
        var handle = Process.GetCurrentProcess().MainWindowHandle;
        return handle != nint.Zero ? handle : FindWindow("FFXIVGAME", null);
    }

    [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern nint FindWindow(string? lpClassName, string? lpWindowName);

    [DllImport("imm32.dll")]
    private static extern nint ImmGetContext(nint hWnd);

    [DllImport("imm32.dll")]
    private static extern bool ImmReleaseContext(nint hWnd, nint hImc);

    [DllImport("imm32.dll")]
    private static extern bool ImmNotifyIME(nint hImc, uint action, uint index, uint value);
}
