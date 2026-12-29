using System;
using System.Numerics;
using Dalamud.Bindings.ImGui;

namespace KeitaToolbox;

public sealed partial class Plugin
{
    private bool overviewOnlyEnabled;

    private readonly record struct OverviewStatusItem(
        string Label,
        bool Enabled,
        SettingsPageId Page,
        int TabIndex,
        string? CardId,
        string? CustomStatus = null,
        StatusTone? CustomTone = null);

    private void DrawOverviewPage(float scale)
    {
        DrawOverviewQuickActions(scale);

        ImGui.Dummy(new Vector2(0f, 4f * scale));
        var enabledCount = CountTotalEnabledFeatures();
        ImGui.AlignTextToFramePadding();
        ImGui.TextUnformatted("模块状态总览");
        ImGui.SameLine(0f, 10f * scale);
        PluginUi.DrawInlinePill($"已启用 {enabledCount} 项", enabledCount > 0 ? StatusTone.Success : StatusTone.Neutral);
        ImGui.SameLine(0f, 14f * scale);
        ImGui.Checkbox("仅显示已启用", ref overviewOnlyEnabled);
        const string overviewHint = "点击任意项直达对应设置";
        if (ImGui.GetContentRegionAvail().X > ImGui.CalcTextSize(overviewHint).X + 24f * scale)
        {
            ImGui.SameLine(0f, 12f * scale);
            ImGui.AlignTextToFramePadding();
            ImGui.TextColored(PluginUi.SecondaryTextColor, overviewHint);
        }

        var f = Config.Features;
        var adv = Config.Advanced;
        var pvp = Config.Pvp;
        var pvpAny = IsAnyPvpFeatureEnabled();
        var occultCount = occultPotFeature?.GetActiveFeatureCount() ?? 0;

        DrawOverviewGroup("日常与社交", scale,
        [
            new("自动开始任务", f.AutoCommenceDuty, SettingsPageId.DutyAndParty, 0, "duty.commence"),
            new("自动开箱", f.AutoTreasureOpen, SettingsPageId.DutyAndParty, 0, "duty.treasure_open"),
            new("自动退出任务", f.AutoLeaveDuty, SettingsPageId.DutyAndParty, 0, "duty.auto_leave"),
            new("通关招募回显", f.AnnounceRecruitmentOnClear, SettingsPageId.DutyAndParty, 0, "duty.announcement"),
            new("自动邀请入队", f.AutoInviteToParty, SettingsPageId.DutyAndParty, 1, "party.auto_invite",
                f.AutoInviteToParty ? (Config.AutoInvite.RuntimeEnabled ? "运行中" : "已暂停") : null,
                f.AutoInviteToParty ? (Config.AutoInvite.RuntimeEnabled ? StatusTone.Success : StatusTone.Warning) : null),
            new("招募板过滤", f.PartyFinderDutyFilter, SettingsPageId.DutyAndParty, 1, "party.pf_filter"),
            new("自动拒绝交易", f.AutoRefuseTrade, SettingsPageId.DutyAndParty, 1, "party.refuse_trade"),
            new("小队姓名伪装", Config.PartyAlias.Enabled, SettingsPageId.DutyAndParty, 1, "party.alias"),
            new("挖宝结果预测", f.TreasureForecast, SettingsPageId.DutyAndParty, 2, "duty.treasure_forecast"),
        ]);

        DrawOverviewGroup("角色与玩法", scale,
        [
            new("地图自动切装", f.MapGearsetSwitch, SettingsPageId.CharacterAndServices, 0, "char.map_gearset"),
            new("肖像套装同步", f.PortraitGearSync, SettingsPageId.CharacterAndServices, 0, "char.portrait_sync"),
            new("铭牌查看器", f.AdventurerPlate, SettingsPageId.CharacterAndServices, 0, "char.plate_viewer"),
            new("新月岛助手", occultCount > 0, SettingsPageId.OccultCrescent, 0, null,
                occultCount > 0 ? $"{occultCount} 项开启" : "未启用",
                occultCount > 0 ? StatusTone.Success : StatusTone.Neutral),
            new("PvP 与战场", pvpAny, SettingsPageId.Pvp, 0, null,
                !pvpAny ? "未启用" : pvp.Paused ? "已暂停" : "运行中",
                !pvpAny ? StatusTone.Neutral : pvp.Paused ? StatusTone.Warning : StatusTone.Success),
            new("孤树无援", f.AutoOutOnALimb, SettingsPageId.GoldSaucer, 0, "gs.out_on_a_limb"),
            new("时尚品鉴助手", f.FashionReportAssistant, SettingsPageId.GoldSaucer, 0, "gs.fashion_report"),
        ]);

        DrawOverviewGroup("战斗与移动", scale,
        [
            new("技能距离 / 防击退", adv.ActionRange || adv.GapCloserRange || adv.AntiKnockback, SettingsPageId.Combat, 0, "combat.action_range"),
            new("团辅管理", adv.RemoveOtherPlayerBuffs || adv.DetectPartyBuffs, SettingsPageId.Combat, 0, "combat.party_buffs"),
            new("即刻返回", f.InstantReturn, SettingsPageId.Combat, 1, "combat.instant_return"),
            new("原地复活", adv.SelfResurrect, SettingsPageId.Combat, 1, "combat.survival"),
            new("异常状态抗性", f.IgnoreCharmAndFear || f.StatusBlock, SettingsPageId.Combat, 1, "combat.status_resistance"),
            new("移动控制", adv.SpeedHack || adv.MovePermission || adv.SkillPostActionMove || adv.NoFall || adv.JumpRestrictionImmunity || adv.ImmediateSprint,
                SettingsPageId.Movement, 0, "move.control"),
            new("本地飞行 / Z 偏移", adv.LocalFlight || adv.ZOffset, SettingsPageId.Movement, 1, "move.exploration"),
        ]);

        DrawOverviewGroup("界面与系统", scale,
        [
            new("全局主题模糊", Config.WindowBlur.Enabled, SettingsPageId.Appearance, 0, null),
            new("常驻悬浮按钮", Config.Interface.ShowFloatingButton, SettingsPageId.Appearance, 1, "ui.floating_button"),
            new("悬浮窗收纳", Config.FloatingDock.Enabled, SettingsPageId.Appearance, 1, "ui.floating_dock"),
            new("插件验证监控", Config.VerificationMonitor.Enabled, SettingsPageId.Integrations, 0, "int.verification"),
            new("AEAssist 启动", Config.AeAssistStartup.Enabled, SettingsPageId.Integrations, 0, "int.aeassist"),
            new("BMR 距离联动", f.AutoBmraiMaxDistance || Config.Bmrai.CleanupBocchiAiOnCrescentExit, SettingsPageId.Integrations, 1, "int.bmrai"),
            new("场景插件切换", f.PvpPluginSwitcher, SettingsPageId.Integrations, 1, "int.plugin_switcher"),
            new("输入法清理", f.ImeGarbageFix, SettingsPageId.SystemAndAbout, 0, "sys.ime"),
            new("保持心电图", adv.KeepHeartbeat, SettingsPageId.SystemAndAbout, 0, "sys.heartbeat"),
        ]);
    }

    private void DrawOverviewQuickActions(float scale)
    {
        PluginUi.DrawSectionHeader("快捷操作");

        var startX = ImGui.GetCursorScreenPos().X;
        var rightBound = startX + MathF.Max(180f * scale, ImGui.GetContentRegionAvail().X);
        var framePadX = ImGui.GetStyle().FramePadding.X * 2f;
        var gap = 6f * scale;
        var first = true;

        void PlaceAction(string label)
        {
            var width = ImGui.CalcTextSize(label).X + framePadX;
            if (!first)
            {
                ImGui.SameLine(0f, gap);
                if (ImGui.GetCursorScreenPos().X + width > rightBound)
                    ImGui.NewLine();
            }
            first = false;
        }

        var blurOn = Config.WindowBlur.Enabled;
        var blurLabel = blurOn ? "主题模糊：开" : "主题模糊：关";
        PlaceAction(blurLabel);
        if (DrawQuickToggleButton(blurLabel, blurOn, StatusTone.Success))
            windowBlurFeature?.ToggleEnabled();

        var dockOn = Config.FloatingDock.Enabled;
        var dockLabel = dockOn ? "展开/收起悬浮托盘" : "悬浮窗收纳设置";
        PlaceAction(dockLabel);
        if (DrawQuickToggleButton(dockLabel, dockOn, StatusTone.Info))
        {
            if (dockOn && floatingDockFeature != null)
                floatingDockFeature.ToggleDrawer();
            else
                NavigateTo(SettingsPageId.Appearance, tabIndex: 1, cardId: "ui.floating_dock");
        }

        if (IsAnyPvpFeatureEnabled())
        {
            var paused = Config.Pvp.Paused;
            var pvpLabel = paused ? "恢复 PvP 运行" : "暂停 PvP 功能";
            PlaceAction(pvpLabel);
            if (DrawQuickToggleButton(pvpLabel, !paused, paused ? StatusTone.Warning : StatusTone.Success))
            {
                Config.Pvp.Paused = !paused;
                Config.Save();
            }
        }

        if (voidAetherFeature != null)
        {
            PlaceAction("虚空修理");
            if (ImGui.Button("虚空修理"))
                VoidAetherFeature.OpenRepair();

            PlaceAction("传唤铃");
            if (ImGui.Button("传唤铃"))
                VoidAetherFeature.OpenSummoningBell();

            PlaceAction("部队箱");
            if (ImGui.Button("部队箱"))
                VoidAetherFeature.OpenCompanyChest();
        }
    }

    private static bool DrawQuickToggleButton(string label, bool active, StatusTone activeTone)
    {
        var color = active ? PluginUi.ToneColor(activeTone) : PluginUi.PrimaryTextColor;
        var bgAlpha = active ? (PluginUi.IsLightTheme ? 0.20f : 0.24f) : (PluginUi.IsLightTheme ? 0.08f : 0.075f);
        ImGui.PushStyleColor(ImGuiCol.Button, color with { W = bgAlpha });
        ImGui.PushStyleColor(ImGuiCol.ButtonHovered, color with { W = bgAlpha + 0.10f });
        if (active)
            ImGui.PushStyleColor(ImGuiCol.Text, PluginUi.IsLightTheme ? color : new Vector4(1f, 1f, 1f, 1f));
        try
        {
            return ImGui.Button(label);
        }
        finally
        {
            ImGui.PopStyleColor(active ? 3 : 2);
        }
    }

    private void DrawOverviewGroup(string title, float scale, OverviewStatusItem[] items)
    {
        var visibleCount = 0;
        foreach (var item in items)
        {
            if (!overviewOnlyEnabled || item.Enabled)
                visibleCount++;
        }

        if (visibleCount == 0)
            return;

        PluginUi.DrawSectionHeader(title);
        var availWidth = ImGui.GetContentRegionAvail().X;
        var minCellWidth = 190f * scale;
        var columns = availWidth >= 3 * minCellWidth ? 3 : availWidth >= 2 * minCellWidth ? 2 : 1;

        ImGui.PushStyleVar(ImGuiStyleVar.CellPadding, new Vector2(10f * scale, 5f * scale));
        var tableVisible = ImGui.BeginTable(
            $"###Overview_{title}",
            columns,
            ImGuiTableFlags.SizingStretchSame | ImGuiTableFlags.RowBg | ImGuiTableFlags.BordersInnerV | ImGuiTableFlags.PadOuterX);
        ImGui.PopStyleVar();
        if (!tableVisible)
            return;

        try
        {
            for (var i = 0; i < items.Length; i++)
            {
                var item = items[i];
                if (overviewOnlyEnabled && !item.Enabled)
                    continue;

                ImGui.TableNextColumn();
                var pos = ImGui.GetCursorScreenPos();
                var cellWidth = ImGui.GetContentRegionAvail().X;
                var statusText = item.CustomStatus ?? (item.Enabled ? "已启用" : "未启用");
                var tone = item.CustomTone ?? (item.Enabled ? StatusTone.Success : StatusTone.Neutral);
                var statusColor = tone == StatusTone.Neutral ? PluginUi.SecondaryTextColor : PluginUi.ToneColor(tone);
                var statusWidth = ImGui.CalcTextSize(statusText).X;

                if (ImGui.Selectable($"###Ov_{title}_{i}", false, ImGuiSelectableFlags.None, new Vector2(cellWidth, 0f)))
                    NavigateTo(item.Page, item.TabIndex, item.CardId);

                if (ImGui.IsItemHovered())
                    ImGui.SetTooltip($"前往「{SettingsNavigationPolicy.FormatBreadcrumb(item.Page, item.TabIndex)}」");

                var drawList = ImGui.GetWindowDrawList();
                var lineH = ImGui.GetTextLineHeight();
                var dotCenter = new Vector2(pos.X + 4f * scale, pos.Y + lineH * 0.5f);
                if (item.Enabled)
                    drawList.AddCircleFilled(dotCenter, 3f * scale, ImGui.GetColorU32(statusColor));
                else
                    drawList.AddCircle(dotCenter, 2.8f * scale, ImGui.GetColorU32(PluginUi.SecondaryTextColor with { W = 0.5f }), 12, 1.2f);

                var labelX = pos.X + 14f * scale;
                var maxLabelWidth = MathF.Max(40f * scale, cellWidth - statusWidth - 22f * scale);
                drawList.AddText(
                    new Vector2(labelX, pos.Y),
                    ImGui.GetColorU32(item.Enabled ? PluginUi.PrimaryTextColor : PluginUi.SecondaryTextColor),
                    PluginUi.TruncateToWidth(item.Label, maxLabelWidth));

                drawList.AddText(
                    new Vector2(pos.X + cellWidth - statusWidth - 4f * scale, pos.Y),
                    ImGui.GetColorU32(statusColor),
                    statusText);
            }
        }
        finally
        {
            ImGui.EndTable();
        }
    }

    private void DrawGlobalSearchResults(float scale)
    {
        var matches = SettingsNavigationPolicy.Search(settingsSearchQuery);
        DrawPageHeader(
            $"搜索结果（{matches.Count}）",
            $"关键词：{settingsSearchQuery.Trim()}  ·  点击任意卡片直接定位到对应功能",
            scale);

        if (ImGui.SmallButton("返回当前页面"))
        {
            settingsSearchQuery = string.Empty;
            return;
        }

        ImGui.Dummy(new Vector2(0f, 6f * scale));

        if (matches.Count == 0)
        {
            PluginUi.DrawStatusBanner(StatusTone.Neutral, "未找到匹配的功能或命令，请尝试更换关键词（例如：模糊、虚空、团辅、心电图、PvP、/ktb）。");
            return;
        }

        var drawList = ImGui.GetWindowDrawList();
        var accent = PluginUi.AccentColor;
        var rounding = 6f * scale;

        for (var i = 0; i < matches.Count; i++)
        {
            var match = matches[i];
            var entry = match.Entry;
            var availWidth = ImGui.GetContentRegionAvail().X;
            var lineH = ImGui.GetTextLineHeight();
            var cardHeight = MathF.Round(lineH * 2f + 22f * scale);
            var min = ImGui.GetCursorScreenPos();
            var max = new Vector2(min.X + availWidth, min.Y + cardHeight);

            if (ImGui.InvisibleButton($"###SearchHit_{i}_{entry.CardId}", new Vector2(availWidth, cardHeight)))
            {
                NavigateTo(entry.Page, entry.TabIndex, entry.CardId);
                return;
            }

            var hovered = ImGui.IsItemHovered();
            drawList.AddRectFilled(
                min,
                max,
                ImGui.GetColorU32(hovered ? PluginUi.CardHeaderOpenBgColor : PluginUi.CardHeaderBgColor),
                rounding);
            drawList.AddRect(
                min,
                max,
                ImGui.GetColorU32(hovered ? accent with { W = 0.65f } : PluginUi.CardBorderColor),
                rounding,
                ImDrawFlags.None,
                hovered ? 1.4f : 1f);

            var padX = 12f * scale;
            var topY = min.Y + 8f * scale;
            var breadcrumbWidth = PluginUi.MeasurePillWidth(match.Breadcrumb, scale);
            PluginUi.DrawPillAt(
                drawList,
                new Vector2(max.X - breadcrumbWidth - padX, topY - 2f * scale),
                match.Breadcrumb,
                StatusTone.Info,
                scale);

            drawList.AddText(
                new Vector2(min.X + padX, topY),
                ImGui.GetColorU32(hovered ? accent : PluginUi.PrimaryTextColor),
                entry.Title);

            if (!string.IsNullOrEmpty(entry.Command))
            {
                var cmdX = min.X + padX + ImGui.CalcTextSize(entry.Title).X + 10f * scale;
                if (cmdX + 80f * scale < max.X - breadcrumbWidth - padX)
                {
                    drawList.AddText(
                        new Vector2(cmdX, topY),
                        ImGui.GetColorU32(PluginUi.SecondaryTextColor),
                        entry.Command);
                }
            }

            var subMaxWidth = MathF.Max(80f * scale, availWidth - padX * 2f);
            drawList.AddText(
                new Vector2(min.X + padX, topY + lineH + 5f * scale),
                ImGui.GetColorU32(PluginUi.SecondaryTextColor),
                PluginUi.TruncateToWidth(entry.Subtitle, subMaxWidth));
        }
    }

    private (string? Text, StatusTone Tone) GetPageSidebarBadge(SettingsPageId page)
    {
        var count = CountEnabledFeaturesForPage(page);
        if (page == SettingsPageId.Pvp)
        {
            if (count == 0)
                return (null, StatusTone.Neutral);
            return Config.Pvp.Paused ? ("暂停", StatusTone.Warning) : (count.ToString(), StatusTone.Success);
        }

        return count > 0 ? (count.ToString(), StatusTone.Success) : (null, StatusTone.Neutral);
    }

    private int CountTotalEnabledFeatures()
    {
        var total = 0;
        foreach (var page in SettingsNavigationPolicy.Pages)
        {
            if (page.Id != SettingsPageId.Overview)
                total += CountEnabledFeaturesForPage(page.Id);
        }

        return total;
    }

    private int CountEnabledFeaturesForPage(SettingsPageId page)
    {
        var f = Config.Features;
        var adv = Config.Advanced;
        return page switch
        {
            SettingsPageId.DutyAndParty =>
                BoolCount(f.AutoCommenceDuty) +
                BoolCount(f.AutoTreasureOpen) +
                BoolCount(f.AutoLeaveDuty) +
                BoolCount(f.AnnounceRecruitmentOnClear) +
                BoolCount(f.AutoInviteToParty) +
                BoolCount(f.PartyFinderDutyFilter) +
                BoolCount(f.AutoRefuseTrade) +
                BoolCount(Config.PartyAlias.Enabled) +
                BoolCount(f.TreasureForecast),

            SettingsPageId.CharacterAndServices =>
                BoolCount(f.MapGearsetSwitch) +
                BoolCount(f.PortraitGearSync) +
                BoolCount(f.AdventurerPlate),

            SettingsPageId.OccultCrescent =>
                occultPotFeature?.GetActiveFeatureCount() ?? 0,

            SettingsPageId.Pvp => CountEnabledPvpModules(),

            SettingsPageId.GoldSaucer =>
                BoolCount(f.AutoOutOnALimb) +
                BoolCount(f.FashionReportAssistant),

            SettingsPageId.Combat =>
                BoolCount(adv.ActionRange || adv.GapCloserRange || adv.AntiKnockback) +
                BoolCount(adv.RemoveOtherPlayerBuffs || adv.DetectPartyBuffs) +
                BoolCount(f.InstantReturn) +
                BoolCount(adv.SelfResurrect) +
                BoolCount(f.IgnoreCharmAndFear || f.StatusBlock),

            SettingsPageId.Movement =>
                BoolCount(adv.SpeedHack || adv.MovePermission || adv.SkillPostActionMove || adv.NoFall || adv.JumpRestrictionImmunity || adv.ImmediateSprint) +
                BoolCount(adv.LocalFlight || adv.ZOffset),

            SettingsPageId.Appearance =>
                BoolCount(Config.WindowBlur.Enabled) +
                BoolCount(Config.Interface.ShowFloatingButton) +
                BoolCount(Config.FloatingDock.Enabled),

            SettingsPageId.Integrations =>
                BoolCount(Config.VerificationMonitor.Enabled) +
                BoolCount(Config.AeAssistStartup.Enabled) +
                BoolCount(f.AutoBmraiMaxDistance || Config.Bmrai.CleanupBocchiAiOnCrescentExit) +
                BoolCount(f.PvpPluginSwitcher),

            SettingsPageId.SystemAndAbout =>
                BoolCount(f.ImeGarbageFix) +
                BoolCount(adv.KeepHeartbeat),

            _ => 0,
        };
    }

    private bool IsAnyPvpFeatureEnabled() => CountEnabledPvpModules() > 0;

    private int CountEnabledPvpModules()
    {
        var c = Config.Pvp;
        var d = c.Display;
        return BoolCount(c.Marks.Active) +
               BoolCount(c.Targets.Enabled || c.Marks.Cluster) +
               BoolCount(c.Survival.Active) +
               BoolCount(c.Finish.Active || c.Finish.DrawSmite) +
               BoolCount(Config.MachinistTrigger.Enabled) +
               BoolCount(c.Limit.Enabled || c.Limit.Hud || d.Timer ||
                         (c.Limit.ManualOptimization && (c.Limit.OptimizeKnight || c.Limit.OptimizeWarrior))) +
               BoolCount(c.Rotation.Mode != PvpRunMode.Off) +
               BoolCount(c.Assist.Aoe || c.Assist.Sync) +
               BoolCount(d.Radar || d.Watch || d.Map.Enabled || d.Mini.Enabled || d.MapIcons) +
               BoolCount(d.Focus || d.Custom) +
               BoolCount(d.Score || d.Dancer || d.Dragoon || d.DancerWarning || d.Monitor || Config.Features.FrontlineRemoteInteraction) +
               BoolCount(c.Experimental.Active);
    }

    private static int BoolCount(bool value) => value ? 1 : 0;
}
