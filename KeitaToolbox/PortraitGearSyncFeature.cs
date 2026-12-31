using System;
using Dalamud.Bindings.ImGui;
using Dalamud.Game.Agent;
using Dalamud.Game.Agent.AgentArgTypes;
using Dalamud.Hooking;
using FFXIVClientStructs.FFXIV.Client.Game;
using FFXIVClientStructs.FFXIV.Client.Game.Character;
using FFXIVClientStructs.FFXIV.Client.Game.Control;
using FFXIVClientStructs.FFXIV.Client.Game.UI;
using FFXIVClientStructs.FFXIV.Client.UI;
using FFXIVClientStructs.FFXIV.Client.UI.Misc;

namespace KeitaToolbox;

internal sealed unsafe class PortraitGearSyncFeature : IDisposable
{
    private readonly Hook<RaptureGearsetModule.Delegates.UpdateGearset> updateGearsetHook;
    private readonly Hook<RecommendEquipModule.Delegates.EquipRecommendedGear> equipRecommendedHook;
    private readonly PortraitSyncPolicy sync = new();
    private bool internalGearsetUpdate;
    private int suppressPreviewFor = -1;

    public PortraitGearSyncFeature()
    {
        updateGearsetHook =
            Plugin.Interop.HookFromAddress<RaptureGearsetModule.Delegates.UpdateGearset>(
                (nint)RaptureGearsetModule.MemberFunctionPointers.UpdateGearset,
                UpdateGearsetDetour);
        equipRecommendedHook =
            Plugin.Interop.HookFromAddress<RecommendEquipModule.Delegates.EquipRecommendedGear>(
                (nint)RecommendEquipModule.MemberFunctionPointers.EquipRecommendedGear,
                EquipRecommendedGearDetour);

        Plugin.AgentLifecycle.RegisterListener(
            AgentEvent.PreShow,
            AgentId.BannerPreview,
            OnBannerPreviewPreShow);
        Plugin.Framework.Update += OnFrameworkUpdate;
        updateGearsetHook.Enable();
        equipRecommendedHook.Enable();
    }

    public void Dispose()
    {
        Plugin.Framework.Update -= OnFrameworkUpdate;
        Plugin.AgentLifecycle.UnregisterListener(
            AgentEvent.PreShow,
            AgentId.BannerPreview,
            OnBannerPreviewPreShow);
        equipRecommendedHook.Dispose();
        updateGearsetHook.Dispose();
    }

    private int UpdateGearsetDetour(RaptureGearsetModule* module, int gearsetId)
    {
        var settings = Plugin.Config.Portrait;
        if (!Plugin.Config.Features.PortraitGearSync || internalGearsetUpdate ||
            module == null || gearsetId != module->CurrentGearsetIndex ||
            (!settings.ReequipLinkedGlamourPlate && !settings.UpdatePortraitOnGearsetUpdate))
        {
            return updateGearsetHook.Original(module, gearsetId);
        }

        var previous = suppressPreviewFor;
        if (settings.UpdatePortraitOnGearsetUpdate)
            suppressPreviewFor = gearsetId;
        try
        {
            var result = updateGearsetHook.Original(module, gearsetId);
            if (result >= 0 && result != 255 && TryGetCurrent(module, out var target) &&
                target.GearsetId == gearsetId)
            {
                sync.GearsetSaved(target, Environment.TickCount64);
            }
            return result;
        }
        finally
        {
            suppressPreviewFor = previous;
        }
    }

    private void EquipRecommendedGearDetour(RecommendEquipModule* module)
    {
        if (!Plugin.Config.Features.PortraitGearSync || !Plugin.Config.Portrait.SyncRecommendedGear ||
            module->IsSetupForDifferentClassJob)
        {
            equipRecommendedHook.Original(module);
            return;
        }

        var gearsets = RaptureGearsetModule.Instance();
        var syncRecommended = TryGetCurrent(gearsets, out var target);
        equipRecommendedHook.Original(module);
        if (syncRecommended && TryGetCurrent(gearsets, out var current) && current == target)
            sync.RecommendedGearEquipped(target, Environment.TickCount64);
    }

    private void OnBannerPreviewPreShow(AgentEvent _, AgentArgs args)
    {
        if (suppressPreviewFor < 0)
            return;

        var module = RaptureGearsetModule.Instance();
        if (module != null && module->CurrentGearsetIndex == suppressPreviewFor)
            args.PreventOriginal();
    }

    private void OnFrameworkUpdate(Dalamud.Plugin.Services.IFramework _)
    {
        if (!Plugin.Config.Features.PortraitGearSync || !Plugin.ClientState.IsLoggedIn)
        {
            sync.Reset();
            return;
        }

        try
        {
            ObserveCurrentGearset();
        }
        catch (Exception ex)
        {
            sync.Reset();
            Plugin.Log.Error(ex, "Portrait synchronization failed.");
        }
    }

    private void ObserveCurrentGearset()
    {
        var now = Environment.TickCount64;
        var module = RaptureGearsetModule.Instance();
        var player = (Character*)Control.GetLocalPlayer();
        var conditions = Conditions.Instance();
        if (player == null || conditions == null || !TryGetCurrent(module, out var target))
        {
            sync.Suspend(now);
            return;
        }

        var settings = Plugin.Config.Portrait;
        var manager = MirageManager.Instance();
        var recommended = RecommendEquipModule.Instance();
        var applying = manager != null && manager->IsApplyingGlamourPlate;
        var busy = player->ClassJob != target.ClassJob || Plugin.ClientState.IsGPosing ||
                   conditions->BetweenAreas || conditions->BetweenAreas51 ||
                   conditions->BoundByDuty56 || conditions->DutyRecorderPlayback ||
                   conditions->InCombat || conditions->EditingPortrait || conditions->LoggingOut ||
                   (recommended != null && recommended->IsUpdating);
        var visibility = new PortraitVisibility(
            player->DrawData.IsHatHidden,
            player->DrawData.IsVisorToggled);
        sync.Observe(target, visibility, applying, busy, settings, now);
        if (!sync.IsDue(target, now) || busy || applying || !module->IsValidGearset(target.GearsetId))
            return;

        var gearset = module->GetGearset(target.GearsetId);
        if (gearset == null || gearset->Id != target.GearsetId || gearset->BannerIndex != target.BannerIndex)
        {
            sync.Cancel();
            return;
        }

        var bannerModule = BannerModule.Instance();
        var banner = GetCurrentBanner(bannerModule, target);
        var checksum = UIGlobals.GenerateEquippedItemsChecksum();
        var savedVisibility = new PortraitVisibility(
            (gearset->Flags & RaptureGearsetModule.GearsetFlag.HeadgearVisible) == 0,
            (gearset->Flags & RaptureGearsetModule.GearsetFlag.VisorEnabled) != 0);
        var step = sync.Next(target, settings, now, checksum, banner == null ? null : banner->Checksum,
            visibility != savedVisibility, gearset->GlamourSetLink > 0 && UIGlobals.CanApplyGlamourPlates());

        switch (step)
        {
            case PortraitSyncStep.SaveCurrentGearset:
                if ((sync.IsRecommendation || MatchesEquippedItems(gearset)) &&
                    SaveCurrentGearset(module, target))
                    sync.Saved(now);
                else
                    sync.Cancel();
                break;
            case PortraitSyncStep.ReapplyPlate:
                sync.Reapplied(now);
                if (MatchesEquippedItems(gearset) &&
                    module->EquipGearset(target.GearsetId, gearset->GlamourSetLink) != 0)
                    Plugin.Log.Debug("Could not reapply the linked glamour plate.");
                break;
            case PortraitSyncStep.SendPortrait:
                if (SendPortraitUpdate(bannerModule, banner, player, checksum))
                    sync.Cancel();
                else if (!sync.RetrySend(now))
                    Plugin.Log.Warning("Could not update the instant portrait for gearset {Gearset}.", target.GearsetId + 1);
                break;
        }
    }

    private static bool TryGetCurrent(RaptureGearsetModule* module, out PortraitTarget target)
    {
        target = default;
        if (module == null || (uint)module->CurrentGearsetIndex >= module->Entries.Length)
            return false;

        var index = module->CurrentGearsetIndex;
        ref var gearset = ref module->Entries[index];
        if (gearset.Id != index || (gearset.Flags & RaptureGearsetModule.GearsetFlag.Exists) == 0)
            return false;
        target = new PortraitTarget(index, gearset.ClassJob, gearset.BannerIndex);
        return true;
    }

    private static bool MatchesEquippedItems(RaptureGearsetModule.GearsetEntry* gearset)
    {
        var inventory = InventoryManager.Instance();
        var equipped = inventory == null ? null : inventory->GetInventoryContainer(InventoryType.EquippedItems);
        if (equipped == null || !equipped->IsLoaded || equipped->Items == null ||
            equipped->Size < gearset->Items.Length)
            return false;

        for (var slot = 0; slot < gearset->Items.Length; slot++)
        {
            var item = equipped->Items + slot;
            if (item->IsSymbolic || item->GetItemId() != gearset->Items[slot].ItemId)
                return false;
        }

        return true;
    }

    private bool SaveCurrentGearset(RaptureGearsetModule* module, PortraitTarget target)
    {
        if (!TryGetCurrent(module, out var current) || current != target)
            return false;

        internalGearsetUpdate = true;
        suppressPreviewFor = sync.UpdatesPortrait(Plugin.Config.Portrait) ? target.GearsetId : -1;
        try
        {
            // UpdateGearset copies all equipped items into the specified slot.
            var result = module->UpdateGearset(module->CurrentGearsetIndex);
            return result >= 0 && result != 255;
        }
        finally
        {
            suppressPreviewFor = -1;
            internalGearsetUpdate = false;
        }
    }

    private static BannerModuleEntry* GetCurrentBanner(BannerModule* module, PortraitTarget target)
    {
        if (module == null || module->Data == null || target.BannerIndex == 0 ||
            target.BannerIndex > module->Data->Entries.Length)
            return null;

        var index = target.BannerIndex - 1;
        var id = module->GetBannerIdByBannerIndex(index);
        var banner = id < 0 ? null : module->GetBannerById(id);
        return banner != null && banner->BannerIndex == index ? banner : null;
    }

    private static bool SendPortraitUpdate(
        BannerModule* module, BannerModuleEntry* banner, Character* player, uint checksum)
    {
        var uiModule = UIModule.Instance();
        var helpers = uiModule == null ? null : uiModule->GetUIModuleHelpers();
        var helper = helpers == null ? null : helpers->BannerHelper;
        if (banner == null || helper == null || helper->IsEditingBanner || helper->IsEditingCharaCard ||
            !helper->BannerModuleEntry_IsCurrentCharaCardBannerOutdated(banner, false) ||
            !helper->BannerModuleEntry_IsCharacterDataOutdated(banner, false))
            return false;

        // Stage the change so a rejected send cannot hide a checksum mismatch.
        var candidate = *banner;
        candidate.LastUpdated = (int)DateTimeOffset.UtcNow.ToUnixTimeSeconds();
        candidate.Checksum = checksum;
        helper->BannerModuleEntry_ApplyRaceGenderHeightTribe(&candidate, player);

        var data = new BannerData();
        helper->BannerData_ApplyBannerModuleEntry(&data, &candidate);
        if (!helper->SendBannerData(&data))
            return false;

        banner->LastUpdated = candidate.LastUpdated;
        banner->Checksum = candidate.Checksum;
        helper->BannerModuleEntry_ApplyRaceGenderHeightTribe(banner, player);
        module->UserFileEvent.HasChanges = true;
        return true;
    }

    public void DrawSettings()
    {
        var enabled = Plugin.Config.Features.PortraitGearSync;
        var presetLabel = GetSyncPreset() switch
        {
            PortraitSyncPreset.Full => "全面同步",
            PortraitSyncPreset.CurrentGearset => "当前套装",
            _ => "自定义",
        };
        using var card = PluginUi.BeginFeatureCard(
            "char.portrait_sync",
            "肖像与装备套装同步",
            "按实际穿着更新当前套装的即时肖像",
            enabled: enabled,
            badgeText: enabled ? $"已启用 · {presetLabel}" : "未启用",
            badgeTone: enabled ? StatusTone.Success : StatusTone.Neutral);
        if (!card.IsOpen)
            return;

        Plugin.DrawFeatureToggle(
            "肖像与装备套装同步",
            Plugin.Config.Features.PortraitGearSync,
            value => Plugin.Config.Features.PortraitGearSync = value);

        DrawSyncPreset();

        if (!ImGui.TreeNode("高级同步规则"))
            return;

        Plugin.DrawDisabledWrapped("保存装备套装后");
        DrawOption(
            "重新应用关联的投影模板",
            Plugin.Config.Portrait.ReequipLinkedGlamourPlate,
            value => Plugin.Config.Portrait.ReequipLinkedGlamourPlate = value);
        DrawOption(
            "更新当前即时肖像",
            Plugin.Config.Portrait.UpdatePortraitOnGearsetUpdate,
            value => Plugin.Config.Portrait.UpdatePortraitOnGearsetUpdate = value);

        ImGui.Spacing();
        Plugin.DrawDisabledWrapped("其他装备变更");
        DrawOption(
            "同步头部显示与面罩状态",
            Plugin.Config.Portrait.SyncHeadgearChanges,
            value => Plugin.Config.Portrait.SyncHeadgearChanges = value);
        DrawOption(
            "同步最强装备",
            Plugin.Config.Portrait.SyncRecommendedGear,
            value => Plugin.Config.Portrait.SyncRecommendedGear = value);

        ImGui.Spacing();
        Plugin.DrawDisabledWrapped("应用投影模板后");
        DrawOption(
            "更新当前套装与即时肖像",
            Plugin.Config.Portrait.SyncAfterGlamourPlate,
            value => Plugin.Config.Portrait.SyncAfterGlamourPlate = value);
        ImGui.Spacing();
        Plugin.DrawDisabledWrapped("切换装备套装后");
        DrawOption(
            "按实际穿着更新即时肖像",
            Plugin.Config.Portrait.UpdatePortraitOnGearsetSwitch,
            value => Plugin.Config.Portrait.UpdatePortraitOnGearsetSwitch = value);
        Plugin.DrawHelp("切换时只更新肖像，不会自动保存套装。");
        ImGui.TreePop();
    }

    private static void DrawSyncPreset()
    {
        var preset = GetSyncPreset();
        var preview = preset switch
        {
            PortraitSyncPreset.Full => "全面同步",
            PortraitSyncPreset.CurrentGearset => "仅同步当前套装",
            _ => "自定义",
        };

        ImGui.SetNextItemWidth(PluginUi.StandardFieldWidth);
        if (ImGui.BeginCombo("同步方案", preview))
        {
            if (ImGui.Selectable("全面同步", preset == PortraitSyncPreset.Full))
                ApplySyncPreset(PortraitSyncPreset.Full);
            if (ImGui.Selectable(
                    "仅同步当前套装",
                    preset == PortraitSyncPreset.CurrentGearset))
            {
                ApplySyncPreset(PortraitSyncPreset.CurrentGearset);
            }

            ImGui.EndCombo();
        }

        Plugin.DrawHelp(preset switch
        {
            PortraitSyncPreset.Full =>
                "保存或切换套装后，按实际穿着更新当前肖像。其他套装保持不变。",
            PortraitSyncPreset.CurrentGearset =>
                "只在保存套装、调整头部显示、装备最强装备或应用投影模板后同步，切换套装时不更新。",
            _ => "当前使用高级同步规则中的自定义设置。",
        });
    }

    private static PortraitSyncPreset GetSyncPreset()
    {
        var settings = Plugin.Config.Portrait;
        var currentGearsetEnabled =
            settings.ReequipLinkedGlamourPlate &&
            settings.UpdatePortraitOnGearsetUpdate &&
            settings.SyncHeadgearChanges &&
            settings.SyncRecommendedGear &&
            settings.SyncAfterGlamourPlate;
        if (!currentGearsetEnabled)
            return PortraitSyncPreset.Custom;

        return settings.UpdatePortraitOnGearsetSwitch
            ? PortraitSyncPreset.Full
            : PortraitSyncPreset.CurrentGearset;
    }

    private static void ApplySyncPreset(PortraitSyncPreset preset)
    {
        var settings = Plugin.Config.Portrait;
        settings.ReequipLinkedGlamourPlate = true;
        settings.UpdatePortraitOnGearsetUpdate = true;
        settings.SyncHeadgearChanges = true;
        settings.SyncRecommendedGear = true;
        settings.SyncAfterGlamourPlate = true;
        settings.UpdatePortraitOnGearsetSwitch = preset == PortraitSyncPreset.Full;
        Plugin.Config.Save();
    }

    private static void DrawOption(string label, bool value, Action<bool> setter)
    {
        var changed = value;
        if (!ImGui.Checkbox(label, ref changed))
            return;

        setter(changed);
        Plugin.Config.Save();
    }

    private enum PortraitSyncPreset
    {
        Full,
        CurrentGearset,
        Custom,
    }
}
