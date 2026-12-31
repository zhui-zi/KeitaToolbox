using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.IO;
using System.Linq;
using System.Numerics;
using System.Threading;
using Dalamud.Configuration;
using Dalamud.Game.Text;
using Dalamud.Plugin;

namespace KeitaToolbox;

[Serializable]
public sealed class Configuration : IPluginConfiguration
{
    public int Version { get; set; } = 7;
    public bool DisclaimerAccepted { get; set; }
    public bool ProtectedFeaturesUnlocked { get; set; }
    public string AnonymousInstallId { get; set; } = string.Empty;
    public long LastUsageUnixSeconds { get; set; }

    public FeatureSwitches Features { get; set; } = new();
    public InterfaceSettings Interface { get; set; } = new();
    public BmraiSettings Bmrai { get; set; } = new();
    public DutySettings Duty { get; set; } = new();
    public AutoInviteSettings AutoInvite { get; set; } = new();
    public TradeSettings Trade { get; set; } = new();
    public PartyFinderSettings PartyFinder { get; set; } = new();
    public PluginSwitcherSettings PluginSwitcher { get; set; } = new();
    public PortraitSettings Portrait { get; set; } = new();
    public AdvancedToolsSettings Advanced { get; set; } = new();
    public CombatUtilitySettings CombatUtilities { get; set; } = new();
    public MachinistTriggerSettings MachinistTrigger { get; set; } = new();
    public PvpSettings Pvp { get; set; } = new();
    public MapGearsetSettings MapGearset { get; set; } = new();
    public OccultPotSettings OccultPot { get; set; } = new();
    public string OccultPotAssistantConfig { get; set; } = string.Empty;
    public AeAssistStartupSettings AeAssistStartup { get; set; } = new();
    public VerificationMonitorSettings VerificationMonitor { get; set; } = new();
    public PartyAliasSettings PartyAlias { get; set; } = new();
    public AdventurerPlateSettings AdventurerPlate { get; set; } = new();
    public FloatingDockSettings FloatingDock { get; set; } = new();
    public WindowBlurSettings WindowBlur { get; set; } = new();
    public TreasureForecastSettings TreasureForecast { get; set; } = new();
    public ItemCollectionSettings ItemCollection { get; set; } = new();

    private const long SaveDebounceMs = 250;
    private const long SaveRetryBaseMs = 500;
    private const long SaveRetryMaxMs = 5000;
    private const int MaxSaveRetryAttempts = 8;
    private const int ImmediateSaveMaxAttempts = 3;

    [NonSerialized]
    private IDalamudPluginInterface? pluginInterface;

    [NonSerialized]
    private Action<Exception>? saveErrorHandler;

    [NonSerialized]
    private Func<long>? tickProvider;

    [NonSerialized]
    private object? saveSync;

    [NonSerialized]
    private bool deferredSaveEnabled;

    [NonSerialized]
    private bool savePending;

    [NonSerialized]
    private int saveGeneration;

    [NonSerialized]
    private long nextSaveTickMs;

    [NonSerialized]
    private int consecutiveSaveFailures;

    private object SaveLock
    {
        get
        {
            var current = saveSync;
            if (current != null)
                return current;

            var created = new object();
            return Interlocked.CompareExchange(ref saveSync, created, null) ?? created;
        }
    }

    public void Initialize(
        IDalamudPluginInterface value,
        Action<Exception>? onSaveError = null,
        Func<long>? clock = null)
    {
        lock (SaveLock)
        {
            pluginInterface = value;
            saveErrorHandler = onSaveError;
            tickProvider = clock;
            deferredSaveEnabled = false;
            savePending = false;
            saveGeneration = 0;
            nextSaveTickMs = 0;
            consecutiveSaveFailures = 0;
        }
    }

    public void EnableDeferredSave()
    {
        lock (SaveLock)
            deferredSaveEnabled = true;
    }

    public void DisableDeferredSave()
    {
        lock (SaveLock)
            deferredSaveEnabled = false;
    }

    public void Save()
    {
        var now = GetTickCountMs();
        bool shouldSaveImmediately;
        lock (SaveLock)
        {
            if (pluginInterface == null)
                return;

            saveGeneration++;
            savePending = true;
            consecutiveSaveFailures = 0;
            nextSaveTickMs = now + SaveDebounceMs;
            shouldSaveImmediately = !deferredSaveEnabled;
        }

        if (shouldSaveImmediately)
            FlushPendingSave(force: true);
    }

    public bool FlushPendingSave(bool force = false)
    {
        var now = GetTickCountMs();
        IDalamudPluginInterface? targetInterface;
        int targetGeneration;
        var attempts = force ? ImmediateSaveMaxAttempts : 1;

        lock (SaveLock)
        {
            if (!savePending || pluginInterface == null)
                return false;

            if (!force && now < nextSaveTickMs)
                return false;

            targetInterface = pluginInterface;
            targetGeneration = saveGeneration;
        }

        Exception? lastException = null;
        for (var attempt = 0; attempt < attempts; attempt++)
        {
            try
            {
                targetInterface.SavePluginConfig(this);
                lock (SaveLock)
                {
                    consecutiveSaveFailures = 0;
                    if (saveGeneration == targetGeneration)
                        savePending = false;
                }

                return true;
            }
            catch (Exception ex)
            {
                lastException = ex;
                if (attempt + 1 < attempts && IsTransientFileError(ex))
                {
                    if (tickProvider == null)
                        Thread.Sleep(25 * (attempt + 1));
                    continue;
                }

                break;
            }
        }

        if (lastException == null)
            return false;

        Action<Exception>? handler;
        bool shouldReport;
        lock (SaveLock)
        {
            consecutiveSaveFailures++;
            shouldReport = force ||
                           consecutiveSaveFailures == 1 ||
                           consecutiveSaveFailures >= MaxSaveRetryAttempts;
            handler = saveErrorHandler;

            if (consecutiveSaveFailures < MaxSaveRetryAttempts)
            {
                savePending = true;
                var backoffMs = Math.Min(
                    SaveRetryMaxMs,
                    SaveRetryBaseMs << Math.Min(consecutiveSaveFailures - 1, 4));
                nextSaveTickMs = now + backoffMs;
            }
            else
            {
                savePending = false;
            }
        }

        if (shouldReport)
            handler?.Invoke(lastException);

        return false;
    }

    private long GetTickCountMs() => tickProvider?.Invoke() ?? Environment.TickCount64;

    private static bool IsTransientFileError(Exception ex) =>
        ex is Win32Exception or IOException or UnauthorizedAccessException;

    public bool Migrate()
    {
        var changed = false;

        Features = Ensure(Features, ref changed);
        Interface = Ensure(Interface, ref changed);
        Bmrai = Ensure(Bmrai, ref changed);
        Duty = Ensure(Duty, ref changed);
        AutoInvite = Ensure(AutoInvite, ref changed);
        Trade = Ensure(Trade, ref changed);
        PartyFinder = Ensure(PartyFinder, ref changed);
        PluginSwitcher = Ensure(PluginSwitcher, ref changed);
        Portrait = Ensure(Portrait, ref changed);
        Advanced = Ensure(Advanced, ref changed);
        Advanced.DutySpeed = Ensure(Advanced.DutySpeed, ref changed);
        Advanced.NormalSpeed = Ensure(Advanced.NormalSpeed, ref changed);
        Advanced.ZoneSpeeds = Ensure(Advanced.ZoneSpeeds, ref changed);
        Advanced.SelectedStatusOffBuffs = Ensure(
            Advanced.SelectedStatusOffBuffs,
            ref changed);
        Advanced.PartyBuffRemovedMessage = EnsureString(
            Advanced.PartyBuffRemovedMessage,
            ref changed);
        CombatUtilities = Ensure(CombatUtilities, ref changed);
        MachinistTrigger = Ensure(MachinistTrigger, ref changed);
        changed |= MachinistTrigger.Sanitize();
        Pvp = Ensure(Pvp, ref changed);
        Pvp.Normalize();
        MapGearset = Ensure(MapGearset, ref changed);
        OccultPot = Ensure(OccultPot, ref changed);
        AeAssistStartup = Ensure(AeAssistStartup, ref changed);
        VerificationMonitor = Ensure(VerificationMonitor, ref changed);
        PartyAlias = Ensure(PartyAlias, ref changed);
        AdventurerPlate = Ensure(AdventurerPlate, ref changed);
        FloatingDock = Ensure(FloatingDock, ref changed);
        WindowBlur = Ensure(WindowBlur, ref changed);
        changed |= WindowBlurPolicy.Sanitize(WindowBlur);
        TreasureForecast = Ensure(TreasureForecast, ref changed);
        ItemCollection = Ensure(ItemCollection, ref changed);
        ItemCollection.Favorites = Ensure(ItemCollection.Favorites, ref changed);
        ItemCollection.Characters = Ensure(ItemCollection.Characters, ref changed);
        TreasureForecast.PartyChatPrefix = EnsureString(TreasureForecast.PartyChatPrefix, ref changed);
        TreasureForecast.CustomTtsCommand = EnsureString(TreasureForecast.CustomTtsCommand, ref changed);
        if (string.IsNullOrWhiteSpace(TreasureForecast.CustomTtsCommand))
        {
            TreasureForecast.CustomTtsCommand = "/edgetts speak {text}";
            changed = true;
        }

        var clampedSoundEffect = Math.Clamp(TreasureForecast.PartyChatSoundEffect, 0, 16);
        if (TreasureForecast.PartyChatSoundEffect != clampedSoundEffect)
        {
            TreasureForecast.PartyChatSoundEffect = clampedSoundEffect;
            changed = true;
        }

        var clampedSapiVolume = Math.Clamp(TreasureForecast.SapiVolume, 0, 100);
        if (TreasureForecast.SapiVolume != clampedSapiVolume)
        {
            TreasureForecast.SapiVolume = clampedSapiVolume;
            changed = true;
        }

        var clampedSapiRate = Math.Clamp(TreasureForecast.SapiRate, -10, 10);
        if (TreasureForecast.SapiRate != clampedSapiRate)
        {
            TreasureForecast.SapiRate = clampedSapiRate;
            changed = true;
        }
        FloatingDock.BarLabel = EnsureString(FloatingDock.BarLabel, ref changed);
        if (string.IsNullOrWhiteSpace(FloatingDock.BarLabel))
        {
            FloatingDock.BarLabel = "悬浮窗";
            changed = true;
        }

        FloatingDock.Entries = Ensure(FloatingDock.Entries, ref changed);
        var clampedMaxColumns = Math.Clamp(FloatingDock.MaxColumns, 1, 12);
        if (FloatingDock.MaxColumns != clampedMaxColumns)
        {
            FloatingDock.MaxColumns = clampedMaxColumns;
            changed = true;
        }

        var dockEntryCount = FloatingDock.Entries.Count;
        FloatingDock.Entries.RemoveAll(static entry =>
            entry == null || string.IsNullOrWhiteSpace(entry.WindowName));
        changed |= dockEntryCount != FloatingDock.Entries.Count;
        foreach (var entry in FloatingDock.Entries)
        {
            var normalizedWindow = FloatingDockPolicy.NormalizeWindowPattern(entry.WindowName);
            if (!string.Equals(entry.WindowName, normalizedWindow, StringComparison.Ordinal))
            {
                entry.WindowName = normalizedWindow;
                changed = true;
            }

            if (string.IsNullOrWhiteSpace(entry.DisplayName))
            {
                entry.DisplayName = FloatingDockPolicy.SuggestDisplayName(entry.WindowName);
                changed = true;
            }
        }

        if (!FloatingDock.PresetsInitialized)
        {
            FloatingDock.PresetsInitialized = true;
            foreach (var preset in FloatingDockPolicy.BuiltInPresets)
            {
                if (!FloatingDock.Entries.Any(entry =>
                        FloatingDockPolicy.MatchesWindow(entry.WindowName, preset.WindowName)))
                {
                    FloatingDock.Entries.Add(new FloatingDockEntry
                    {
                        WindowName = preset.WindowName,
                        DisplayName = preset.DisplayName,
                        Enabled = true,
                    });
                }
            }
            changed = true;
        }

        AnonymousInstallId = EnsureString(AnonymousInstallId, ref changed);
        OccultPotAssistantConfig = EnsureString(OccultPotAssistantConfig, ref changed);
        Bmrai.CommandFormat = EnsureString(Bmrai.CommandFormat, ref changed);
        AutoInvite.TextPattern = EnsureString(AutoInvite.TextPattern, ref changed);
        Trade.ExtraCommands = EnsureString(Trade.ExtraCommands, ref changed);
        PluginSwitcher.DisableInPvp = EnsureString(PluginSwitcher.DisableInPvp, ref changed);
        PluginSwitcher.EnableInPvp = EnsureString(PluginSwitcher.EnableInPvp, ref changed);

        Duty.CommenceWhitelist = Ensure(Duty.CommenceWhitelist, ref changed);
        Duty.LeaveWhitelist = Ensure(Duty.LeaveWhitelist, ref changed);
        Duty.ImmediateLeaveWhitelist = Ensure(Duty.ImmediateLeaveWhitelist, ref changed);
        AutoInvite.ListenChannels = Ensure(AutoInvite.ListenChannels, ref changed);
        PartyFinder.BlockedKeywords = Ensure(PartyFinder.BlockedKeywords, ref changed);
        PluginSwitcher.MapRules = Ensure(PluginSwitcher.MapRules, ref changed);
        MapGearset.Rules = Ensure(MapGearset.Rules, ref changed);
        VerificationMonitor.LastNotifiedExpiryUnixSeconds = Ensure(
            VerificationMonitor.LastNotifiedExpiryUnixSeconds,
            ref changed);
        VerificationMonitor.LastKnownExpiryUnixSeconds = Ensure(
            VerificationMonitor.LastKnownExpiryUnixSeconds,
            ref changed);

        var aliases = PartyAlias.Aliases ?? [];
        if (aliases.Length != PartyAliasSettings.SlotCount)
        {
            var resized = new string[PartyAliasSettings.SlotCount];
            Array.Copy(aliases, resized, Math.Min(aliases.Length, resized.Length));
            aliases = resized;
            changed = true;
        }
        PartyAlias.Aliases = aliases;

        for (var i = 0; i < aliases.Length; i++)
        {
            var normalized = PartyAliasSettings.NormalizeAlias(aliases[i]);
            if (!string.Equals(aliases[i], normalized, StringComparison.Ordinal))
            {
                aliases[i] = normalized;
                changed = true;
            }
        }

        var mapRuleCount = PluginSwitcher.MapRules.Count;
        PluginSwitcher.MapRules.RemoveAll(static rule => rule == null);
        changed |= mapRuleCount != PluginSwitcher.MapRules.Count;
        foreach (var rule in PluginSwitcher.MapRules)
        {
            rule.Territories = EnsureString(rule.Territories, ref changed);
            rule.Disable = EnsureString(rule.Disable, ref changed);
            rule.Enable = EnsureString(rule.Enable, ref changed);
        }

        var gearsetRuleCount = MapGearset.Rules.Count;
        MapGearset.Rules.RemoveAll(static rule => rule == null);
        changed |= gearsetRuleCount != MapGearset.Rules.Count;
        foreach (var rule in MapGearset.Rules)
        {
            rule.TerritoryIds = Ensure(rule.TerritoryIds, ref changed);
            if (rule.TerritoryId > 0 && !rule.TerritoryIds.Contains(rule.TerritoryId))
            {
                rule.TerritoryIds.Add(rule.TerritoryId);
                changed = true;
            }

            var normalized = rule.TerritoryIds
                .Where(id => id > 0)
                .Distinct()
                .Order()
                .ToList();
            if (!rule.TerritoryIds.SequenceEqual(normalized))
            {
                rule.TerritoryIds = normalized;
                changed = true;
            }

            if (rule.TerritoryId != 0)
            {
                rule.TerritoryId = 0;
                changed = true;
            }
        }

        if (!Guid.TryParseExact(AnonymousInstallId, "N", out _))
        {
            AnonymousInstallId = Guid.NewGuid().ToString("N");
            changed = true;
        }

        if (Version < 7)
        {
            Version = 7;
            changed = true;
        }

        return changed;
    }

    private static T Ensure<T>(T? value, ref bool changed)
        where T : class, new()
    {
        if (value != null)
            return value;

        changed = true;
        return new T();
    }

    private static string EnsureString(string? value, ref bool changed)
    {
        if (value != null)
            return value;

        changed = true;
        return string.Empty;
    }
}

[Serializable]
public sealed class InterfaceSettings
{
    public bool ShowFloatingButton { get; set; } = true;
}

[Serializable]
public sealed class PartyAliasSettings
{
    public const int SlotCount = 8;

    public bool Enabled { get; set; } = true;
    public string[] Aliases { get; set; } = new string[SlotCount];

    public string GetAlias(int slot) =>
        slot is >= 0 and < SlotCount ? Aliases[slot] ?? string.Empty : string.Empty;

    public void SetAlias(int slot, string alias)
    {
        if (slot is >= 0 and < SlotCount)
            Aliases[slot] = NormalizeAlias(alias);
    }

    public void ClearAliases() => Array.Fill(Aliases, string.Empty);

    internal static string NormalizeAlias(string? alias)
    {
        var normalized = alias?.Trim() ?? string.Empty;
        return normalized.Length > 32 ? normalized[..32] : normalized;
    }
}

[Serializable]
public sealed class FeatureSwitches
{
    public bool AnnounceRecruitmentOnClear { get; set; }
    public bool AutoBmraiMaxDistance { get; set; }
    public bool AutoCommenceDuty { get; set; }
    public bool AutoInviteToParty { get; set; }
    public bool AutoLeaveDuty { get; set; }
    public bool AutoRefuseTrade { get; set; }
    public bool ImeGarbageFix { get; set; }
    public bool PartyFinderDutyFilter { get; set; }
    public bool PvpPluginSwitcher { get; set; }
    public bool PortraitGearSync { get; set; }
    public bool InstantReturn { get; set; }
    public bool IgnoreCharmAndFear { get; set; }
    public bool StatusBlock { get; set; }
    public bool FrontlineRemoteInteraction { get; set; }
    public bool MapGearsetSwitch { get; set; }
    public bool OccultPotAutoRevive { get; set; }
    public bool FashionReportAssistant { get; set; } = true;
    public bool AutoOutOnALimb { get; set; }
    public bool AutoTreasureOpen { get; set; }
    public bool TreasureForecast { get; set; }
    public bool AdventurerPlate { get; set; } = true;
}

public enum TreasureForecastTtsMode
{
    Auto,
    SystemSapi,
    EdgeTts,
    CustomCommand,
}

[Serializable]
public sealed class TreasureForecastSettings
{
    public bool PredictGate { get; set; } = true;
    public bool PredictWheel { get; set; } = true;
    public bool PredictHypnoslot { get; set; } = true;
    public bool OnlyInTreasureTerritory { get; set; } = true;
    public bool SendToLocalChat { get; set; } = true;
    public bool SendToPartyChat { get; set; }
    public string PartyChatPrefix { get; set; } = "[挖宝预测]";
    public int PartyChatSoundEffect { get; set; }
    public bool ShowToast { get; set; } = true;
    public bool ShowNotification { get; set; }
    public bool EnableTts { get; set; } = true;
    public TreasureForecastTtsMode TtsMode { get; set; } = TreasureForecastTtsMode.Auto;
    public int SapiVolume { get; set; } = 100;
    public int SapiRate { get; set; } = 1;
    public string CustomTtsCommand { get; set; } = "/edgetts speak {text}";
    public bool DebugLogging { get; set; }
}

[Serializable]
public sealed class AdventurerPlateSettings
{
    public bool AutoOpen { get; set; } = true;
    public bool IgnoreOwnPlate { get; set; }
    public bool Pinned { get; set; }
}

[Serializable]
public sealed class FloatingDockSettings
{
    public bool Enabled { get; set; }
    public string BarLabel { get; set; } = "悬浮窗";
    public bool ShowActiveCount { get; set; } = true;
    public bool HideBarWhenEmpty { get; set; }
    public bool ShowLabels { get; set; } = true;
    public bool AutoCloseOnClickOutside { get; set; } = true;
    public bool AutoCloseAfterIconClick { get; set; }
    public int MaxColumns { get; set; } = 6;
    public bool PresetsInitialized { get; set; }
    public List<FloatingDockEntry> Entries { get; set; } = [];
}

[Serializable]
public sealed class FloatingDockEntry
{
    public string WindowName { get; set; } = string.Empty;
    public string DisplayName { get; set; } = string.Empty;
    public bool Enabled { get; set; } = true;
}

[Serializable]
public sealed class WindowBlurSettings
{
    public bool Enabled { get; set; }
    public int BlurIterations { get; set; } = 3;
    public float BlurRadius { get; set; } = 1.55f;
    public bool HalfResolution { get; set; } = true;
    public float Desaturation { get; set; } = 0.20f;
    public float Brightness { get; set; } = 0.90f;
    public float FrostedOverlayAlpha { get; set; } = 0.08f;
    public Vector3 FrostedOverlayColor { get; set; } = new(0.06f, 0.07f, 0.10f);
    public bool ShowGlassBorder { get; set; } = true;
    public float BorderHighlightAlpha { get; set; } = 0.13f;
    public bool OverrideThemeOpacity { get; set; } = true;
    public float WindowBgMaxAlpha { get; set; } = 0.62f;
    public float PopupBgMaxAlpha { get; set; } = 0.72f;
    public float TitleBgMaxAlpha { get; set; } = 0.74f;
    public bool SuppressDalamudNativeBlur { get; set; } = true;
    public bool BlurNormalWindows { get; set; } = true;
    public bool BlurPopupsAndMenus { get; set; } = true;
    public bool BlurTooltips { get; set; } = true;
    public bool SkipBuiltInGlassPlugins { get; set; } = true;
    public List<string> ExcludedWindows { get; set; } = [];
}

[Serializable]
public sealed class BmraiSettings
{
    public float MeleeDistance { get; set; } = 3f;
    public float RangedDistance { get; set; } = 15f;
    public string CommandFormat { get; set; } = "/bmrai maxdistancetarget {0}";
    public bool CleanupBocchiAiOnCrescentExit { get; set; }
}

public enum RecruitmentOutput
{
    Echo,
    Toast,
    EchoAndToast,
}

[Serializable]
public sealed class DutySettings
{
    public RecruitmentOutput RecruitmentOutput { get; set; } = RecruitmentOutput.Echo;
    public HashSet<uint> CommenceWhitelist { get; set; } = [];
    public HashSet<uint> LeaveWhitelist { get; set; } = [];
    public HashSet<uint> ImmediateLeaveWhitelist { get; set; } = [];
    public int LeaveDelayMs { get; set; }
    public bool ForceLeave { get; set; }
    public bool SkipHighEndDuties { get; set; }
    public bool LeaveMentorRoulette { get; set; }
    public bool TreasureOpenSoloModeOnly { get; set; } = true;
    public float TreasureOpenMaxDistance { get; set; } = 30f;
    public int TreasureOpenCheckIntervalMs { get; set; } = 500;
    public int TreasureOpenPostCombatCooldownMs { get; set; } = 1500;
    public int TreasureOpenMoveDelayMs { get; set; } = 80;
    public int TreasureOpenReturnDelayMs { get; set; } = 120;
    public int TreasureOpenRetryCount { get; set; } = 2;
    public int TreasureOpenRetryDelayMs { get; set; } = 300;
    public bool TreasureOpenPreventPullback { get; set; }
    public bool ShowTreasureOpenNotification { get; set; } = true;
    public bool ShowTreasureOpenDebugLog { get; set; }
    public int TotalTreasureOpenCount { get; set; }
}

[Serializable]
public sealed class AutoInviteSettings
{
    public bool RuntimeEnabled { get; set; } = true;
    public string TextPattern { get; set; } = "111|求组队";
    public bool RegexMatch { get; set; } = true;
    public int InviteDelayMs { get; set; } = 1000;
    public bool PrintMessage { get; set; }
    public HashSet<XivChatType> ListenChannels { get; set; } = [XivChatType.Shout];
}

[Serializable]
public sealed class TradeSettings
{
    public bool AllowFriends { get; set; }
    public bool AllowPartyMembers { get; set; }
    public string ExtraCommands { get; set; } = string.Empty;
    public bool SendChat { get; set; } = true;
    public bool SendNotification { get; set; } = true;
    public uint DelayMs { get; set; } = 500;
}

[Serializable]
public sealed class PartyFinderSettings
{
    public List<string> BlockedKeywords { get; set; } = [];
}

[Serializable]
public sealed class PluginSwitcherSettings
{
    public string DisableInPvp { get; set; } = string.Empty;
    public string EnableInPvp { get; set; } = string.Empty;
    public List<MapRule> MapRules { get; set; } = [];
}

[Serializable]
public sealed class MapRule
{
    public string Territories { get; set; } = string.Empty;
    public string Disable { get; set; } = string.Empty;
    public string Enable { get; set; } = string.Empty;
}

[Serializable]
public sealed class PortraitSettings
{
    private bool? updatePortraitOnGearsetSwitch;

    public bool ReequipLinkedGlamourPlate { get; set; } = true;
    public bool UpdatePortraitOnGearsetUpdate { get; set; } = true;
    public bool SyncHeadgearChanges { get; set; } = true;
    public bool SyncRecommendedGear { get; set; } = true;
    public bool SyncAfterGlamourPlate { get; set; } = true;
    public bool UpdatePortraitOnGearsetSwitch
    {
        get => updatePortraitOnGearsetSwitch ?? true;
        set => updatePortraitOnGearsetSwitch = value;
    }

    [Newtonsoft.Json.JsonProperty("UpdateSharedPortraitsAfterGlamourPlate")]
    private bool LegacySharedPortraits
    {
        set => updatePortraitOnGearsetSwitch ??= value;
    }
}

[Serializable]
public sealed class AdvancedToolsSettings
{
    public bool SpeedHack { get; set; }
    public SpeedRuleSettings DutySpeed { get; set; } = new() { WithPlayers = -1f };
    public SpeedRuleSettings NormalSpeed { get; set; } = new();
    public Dictionary<uint, SpeedRuleSettings> ZoneSpeeds { get; set; } = [];
    public bool RemoveOtherPlayerBuffs { get; set; }
    public bool DetectPartyBuffs { get; set; }
    public string PartyBuffRemovedMessage { get; set; } =
        "“{姓名}”坏宝宝“点掉了{团辅名}”";
    public HashSet<string> SelectedStatusOffBuffs { get; set; } = [];
    public bool MovePermission { get; set; }
    public bool SkillPostActionMove { get; set; }
    public bool ActionRange { get; set; }
    public float ActionRangeValue { get; set; } = 3f;
    public bool GapCloserRange { get; set; }
    public bool SelfResurrect { get; set; }
    public bool NoFall { get; set; }
    public bool AntiKnockback { get; set; }
    public KnockbackHandlingMode AntiKnockbackMode { get; set; } = KnockbackHandlingMode.Block;
    public float AntiKnockbackDistanceMultiplier { get; set; } = 1f;
    public bool JumpRestrictionImmunity { get; set; }
    public bool LocalFlight { get; set; }
    public bool ImmediateSprint { get; set; }
    public bool KeepHeartbeat { get; set; }
    public bool KeepHeartbeatDisableInDuty { get; set; } = true;
    public bool ZOffset { get; set; }
    public float ZOffsetValue { get; set; }
    public bool DeepDungeonZOffsetMode { get; set; }
    public bool DebugLogging { get; set; }
}

[Serializable]
public sealed class SpeedRuleSettings
{
    public float InCombat { get; set; } = 1.12f;
    public float WithPlayers { get; set; } = 1f;
    public float Normal { get; set; } = 1f;

    public float Select(bool inCombat, bool playersAround)
    {
        if (InCombat > 0f && inCombat)
            return InCombat;
        if (WithPlayers > 0f && playersAround)
            return WithPlayers;
        return Normal > 0f ? Normal : 1f;
    }
}

[Serializable]
public sealed class CombatUtilitySettings
{
    public float FrontlineRangeBonus { get; set; } = 40f;
}

[Serializable]
public sealed class MapGearsetSettings
{
    public int DelayMs { get; set; } = 2000;
    public bool PrintChatMessage { get; set; }
    public List<MapGearsetRule> Rules { get; set; } = [];
}

[Serializable]
public sealed class OccultPotSettings
{
    public bool AutoRevivePartyOnly { get; set; } = true;
}

[Serializable]
public sealed class AeAssistStartupSettings
{
    public bool Enabled { get; set; } = true;
    public bool PrintChatMessage { get; set; } = true;
}

[Serializable]
public sealed class VerificationMonitorSettings
{
    public bool Enabled { get; set; } = true;
    public bool ShowServerInfoBar { get; set; } = true;
    public bool NotifyWithDalamud { get; set; } = true;
    public bool NotifyWithGameToast { get; set; }
    public bool NotifyWithChat { get; set; }
    public Dictionary<string, long> LastNotifiedExpiryUnixSeconds { get; set; } = [];
    public Dictionary<string, long> LastKnownExpiryUnixSeconds { get; set; } = [];
}

[Serializable]
public sealed class MapGearsetRule
{
    public List<uint> TerritoryIds { get; set; } = [];

    // Retained only to migrate configurations saved before version 2.
    public uint TerritoryId { get; set; }

    public int GearsetIndex { get; set; } = -1;
}
