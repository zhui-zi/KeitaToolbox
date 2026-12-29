using System;
using System.Numerics;
using Dalamud.Bindings.ImGui;

namespace KeitaToolbox;

public sealed partial class Plugin
{
    private string commandSearchQuery = string.Empty;

    private void DrawSelectedSettingsPage(float scale)
    {
        var page = SettingsNavigationPolicy.GetPage(selectedSettingsPage);
        DrawPageHeader(page.Title, page.Description, scale);

        switch (selectedSettingsPage)
        {
            case SettingsPageId.Overview:
                DrawOverviewPage(scale);
                break;
            case SettingsPageId.DutyAndParty:
                DrawDutyAndPartyPage(scale);
                break;
            case SettingsPageId.CharacterAndServices:
                DrawCharacterAndServicesPage(scale);
                break;
            case SettingsPageId.ItemCollection:
                if (itemCollectionFeature == null)
                    DrawUnavailable("物品收录");
                else
                    itemCollectionFeature.Draw(scale);
                break;
            case SettingsPageId.OccultCrescent:
                if (occultPotFeature == null)
                    DrawUnavailable("魔法罐助手");
                else
                    occultPotFeature.DrawSettings();
                break;
            case SettingsPageId.Pvp:
                DrawPvpPage(scale);
                break;
            case SettingsPageId.GoldSaucer:
                DrawGoldSaucerPage(scale);
                break;
            case SettingsPageId.Combat:
                DrawCombatPage(scale);
                break;
            case SettingsPageId.Movement:
                DrawMovementPage(scale);
                break;
            case SettingsPageId.Appearance:
                DrawAppearancePage(scale);
                break;
            case SettingsPageId.Integrations:
                DrawIntegrationsPage(scale);
                break;
            case SettingsPageId.SystemAndAbout:
                DrawSystemAndAboutPage(scale);
                break;
        }
    }

    private static void DrawPageHeader(string title, string description, float scale)
    {
        var drawList = ImGui.GetWindowDrawList();
        var startPos = ImGui.GetCursorScreenPos();
        var accent = PluginUi.AccentColor;
        var barWidth = 3.5f * scale;

        ImGui.SetCursorPosX(ImGui.GetCursorPosX() + barWidth + 9f * scale);
        ImGui.BeginGroup();
        ImGui.TextUnformatted(title);
        DrawDisabledWrapped(description);
        ImGui.EndGroup();

        var endY = ImGui.GetItemRectMax().Y;
        drawList.AddRectFilled(
            new Vector2(startPos.X, startPos.Y + 2f * scale),
            new Vector2(startPos.X + barWidth, MathF.Max(startPos.Y + 14f * scale, endY - 2f * scale)),
            ImGui.GetColorU32(accent),
            2f * scale);

        ImGui.Dummy(new Vector2(0f, 5f * scale));
        var sepStart = ImGui.GetCursorScreenPos();
        drawList.AddLine(
            sepStart,
            new Vector2(sepStart.X + ImGui.GetContentRegionAvail().X, sepStart.Y),
            ImGui.GetColorU32(PluginUi.SubtleDividerColor),
            1f);
        ImGui.Dummy(new Vector2(0f, 7f * scale));
    }

    private void DrawTabBar(SettingsPageId page, string id, Action<Func<int, ImGuiTabItemFlags>> drawTabs)
    {
        var scale = UiScale;
        var targetTab = pendingTabPage == page ? pendingTabIndex : -1;
        if (pendingTabPage == page)
        {
            pendingTabPage = null;
            pendingTabIndex = -1;
        }

        ImGui.PushStyleVar(ImGuiStyleVar.FramePadding, new Vector2(12f * scale, 6f * scale));
        try
        {
            if (!ImGui.BeginTabBar(id))
                return;

            try
            {
                drawTabs(index => index == targetTab ? ImGuiTabItemFlags.SetSelected : ImGuiTabItemFlags.None);
            }
            finally
            {
                ImGui.EndTabBar();
            }
        }
        finally
        {
            ImGui.PopStyleVar();
        }
    }

    private static void DrawTabItem(
        string label,
        Action drawContent,
        ImGuiTabItemFlags flags = ImGuiTabItemFlags.None)
    {
        if (!ImGui.BeginTabItem(label, flags))
            return;

        try
        {
            ImGui.Dummy(new Vector2(0f, 6f * UiScale));
            drawContent();
        }
        finally
        {
            ImGui.EndTabItem();
        }
    }

    private void DrawDutyAndPartyPage(float scale)
    {
        DrawTabBar(SettingsPageId.DutyAndParty, "###DutyAndPartyTabs", flagsFor =>
        {
            DrawTabItem("副本流程", () =>
            {
                basicFeatures?.DrawCommenceSettings();
                if (autoTreasureOpenFeature == null)
                    DrawUnavailable("自动开箱");
                else
                    autoTreasureOpenFeature.DrawSettings();
                autoLeaveFeature?.DrawSettings();
                basicFeatures?.DrawAnnouncementSettings();
            }, flagsFor(0));

            DrawTabItem("组队与社交", () =>
            {
                autoInviteFeature?.DrawSettings();
                basicFeatures?.DrawPartyFinderSettings();
                if (autoRefuseTradeFeature == null)
                    DrawUnavailable("按条件自动拒绝交易");
                else
                    autoRefuseTradeFeature.DrawSettings();
                if (partyAliasFeature == null)
                    DrawUnavailable("小队姓名伪装");
                else
                    partyAliasFeature.DrawSettings();
            }, flagsFor(1));

            DrawTabItem("挖宝预测", () =>
            {
                if (treasureForecastFeature == null)
                    DrawUnavailable("挖宝选门 / 转盘预测");
                else
                    treasureForecastFeature.DrawSettings();
            }, flagsFor(2));
        });
    }

    private void DrawCharacterAndServicesPage(float scale)
    {
        DrawTabBar(SettingsPageId.CharacterAndServices, "###CharacterAndServicesTabs", flagsFor =>
        {
            DrawTabItem("装备与外观", () =>
            {
                if (mapGearsetFeature == null)
                    DrawUnavailable("按地图自动切换装备套装");
                else
                    mapGearsetFeature.DrawSettings();
                if (portraitFeature == null)
                    DrawUnavailable("肖像与装备套装同步");
                else
                    portraitFeature.DrawSettings();
                adventurerPlateFeature?.DrawSettings();
            }, flagsFor(0));

            DrawTabItem("虚空服务", () =>
            {
                if (voidAetherFeature == null)
                {
                    DrawUnavailable("虚空便捷服务");
                }
                else
                {
                    voidAetherFeature.DrawCharacterAndInterfaceSettings();
                    voidAetherFeature.DrawPartyAndTradeSettings();
                    voidAetherFeature.DrawMovementAndSystemSettings();
                }
            }, flagsFor(1));
        });
    }

    private void DrawPvpPage(float scale)
    {
        if (pvpFeature != null)
            pvpFeature.DrawSettings(scale, DrawBattlefieldSettings);
        else
        {
            DrawBattlefieldSettings(scale);
            machinistTriggerFeature?.DrawSettings();
        }
    }

    private void DrawBattlefieldSettings(float scale)
    {
        if (voidAetherFeature == null)
            DrawBattlefieldFallbackSettings();
        else
            voidAetherFeature.DrawCombatAndStatusSettings();

        ImGui.Dummy(new Vector2(0f, 4f * scale));
        PluginUi.DrawStatusBanner(StatusTone.Info, "需要在进入或离开 PvP 区域时自动启停其他插件？");
        if (ImGui.Button("前往「插件联动 → 联动切换」"))
            NavigateTo(SettingsPageId.Integrations, tabIndex: 1, cardId: "int.plugin_switcher");
    }

    private void DrawGoldSaucerPage(float scale)
    {
        if (outOnALimbFeature == null)
            DrawUnavailable("自动游玩孤树无援");
        else
            outOnALimbFeature.DrawSettings();

        if (fashionReportFeature == null)
            DrawUnavailable("时尚品鉴助手");
        else
            fashionReportFeature.DrawSettings();
    }

    private void DrawCombatPage(float scale)
    {
        if (!DrawProtectedFeatureGate())
            return;

        DrawTabBar(SettingsPageId.Combat, "###CombatToolsTabs", flagsFor =>
        {
            DrawTabItem("技能与团辅", () =>
            {
                if (advancedToolsFeature == null)
                    DrawUnavailable("技能距离与团辅管理");
                else
                    advancedToolsFeature.DrawCombatOffenseSettings();
            }, flagsFor(0));

            DrawTabItem("生存与状态", () =>
            {
                DrawInstantReturnSettings();
                if (advancedToolsFeature == null)
                    DrawUnavailable("生存与异常状态设置");
                else
                    advancedToolsFeature.DrawCombatUtilitySettings();
            }, flagsFor(1));
        });
    }

    private void DrawMovementPage(float scale)
    {
        if (!DrawProtectedFeatureGate())
            return;

        DrawTabBar(SettingsPageId.Movement, "###MovementToolsTabs", flagsFor =>
        {
            DrawTabItem("移动控制", () =>
            {
                if (advancedToolsFeature == null)
                    DrawUnavailable("移动控制");
                else
                    advancedToolsFeature.DrawMovementControlSettings();
            }, flagsFor(0));

            DrawTabItem("探索与传送", () =>
            {
                if (advancedToolsFeature == null)
                    DrawUnavailable("探索与传送设置");
                else
                    advancedToolsFeature.DrawExplorationAndTeleportSettings();
            }, flagsFor(1));
        });
    }

    private void DrawAppearancePage(float scale)
    {
        DrawTabBar(SettingsPageId.Appearance, "###AppearanceTabs", flagsFor =>
        {
            DrawTabItem("主题模糊", () =>
            {
                if (windowBlurFeature == null)
                    DrawUnavailable("全局主题模糊");
                else
                    windowBlurFeature.DrawSettings();
            }, flagsFor(0));

            DrawTabItem("悬浮窗与入口", () =>
            {
                DrawFloatingButtonSettings();
                if (floatingDockFeature == null)
                    DrawUnavailable("悬浮窗收纳");
                else
                    floatingDockFeature.DrawSettings();
            }, flagsFor(1));
        });
    }

    private void DrawIntegrationsPage(float scale)
    {
        DrawTabBar(SettingsPageId.Integrations, "###IntegrationsTabs", flagsFor =>
        {
            DrawTabItem("验证与启动", () =>
            {
                if (verificationMonitorFeature == null)
                    DrawUnavailable("插件验证监控");
                else
                    verificationMonitorFeature.DrawSettings();

                if (aeAssistStartupFeature == null)
                    DrawUnavailable("AEAssist 启动自动化");
                else
                    aeAssistStartupFeature.DrawSettings();
            }, flagsFor(0));

            DrawTabItem("联动切换", () =>
            {
                basicFeatures?.DrawBmraiSettings();
                basicFeatures?.DrawPluginSwitcherSettings();
            }, flagsFor(1));
        });
    }

    private void OpenFloatingDockSettings()
    {
        NavigateTo(SettingsPageId.Appearance, tabIndex: 1, cardId: "ui.floating_dock");
        windowOpen = true;
    }

    private void OpenWindowBlurSettings()
    {
        NavigateTo(SettingsPageId.Appearance, tabIndex: 0);
        windowOpen = true;
    }

    private void DrawSystemAndAboutPage(float scale)
    {
        DrawTabBar(SettingsPageId.SystemAndAbout, "###SystemAndAboutTabs", flagsFor =>
        {
            DrawTabItem("系统与诊断", () =>
            {
                basicFeatures?.DrawImeSettings();
                if (DrawProtectedFeatureGate())
                {
                    if (advancedToolsFeature == null)
                        DrawUnavailable("系统状态与诊断");
                    else
                        advancedToolsFeature.DrawSystemAndDiagnosticsSettings();
                }
            }, flagsFor(0));

            DrawTabItem("命令速查", () => DrawCommandReferenceTab(scale), flagsFor(1));

            DrawTabItem("关于", DrawAboutSection, flagsFor(2));
        });
    }

    private void DrawCommandReferenceTab(float scale)
    {
        ImGui.SetNextItemWidth(MathF.Min(320f * scale, ImGui.GetContentRegionAvail().X));
        ImGui.InputTextWithHint("##CommandRefSearch", "过滤命令或说明…", ref commandSearchQuery, 64);
        ImGui.SameLine();
        DrawDisabledWrapped("点击任意命令按钮即可复制");
        ImGui.Dummy(new Vector2(0f, 4f * scale));

        var filter = commandSearchQuery.Trim();
        var tableFlags = ImGuiTableFlags.BordersInnerH |
                         ImGuiTableFlags.RowBg |
                         ImGuiTableFlags.SizingStretchProp |
                         ImGuiTableFlags.PadOuterX;

        if (!ImGui.BeginTable("###CommandReferenceTable", 3, tableFlags))
            return;

        try
        {
            ImGui.TableSetupColumn("分类", ImGuiTableColumnFlags.WidthFixed, 96f * scale);
            ImGui.TableSetupColumn("命令（点击复制）", ImGuiTableColumnFlags.WidthFixed, 185f * scale);
            ImGui.TableSetupColumn("功能说明", ImGuiTableColumnFlags.WidthStretch, 1f);
            ImGui.TableHeadersRow();

            for (var i = 0; i < SettingsNavigationPolicy.CommandReferences.Length; i++)
            {
                var item = SettingsNavigationPolicy.CommandReferences[i];
                if (filter.Length > 0 &&
                    !item.Category.Contains(filter, StringComparison.OrdinalIgnoreCase) &&
                    !item.Command.Contains(filter, StringComparison.OrdinalIgnoreCase) &&
                    !item.Description.Contains(filter, StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }

                ImGui.TableNextRow();
                ImGui.PushID(i);

                ImGui.TableNextColumn();
                ImGui.AlignTextToFramePadding();
                ImGui.TextColored(PluginUi.SecondaryTextColor, item.Category);

                ImGui.TableNextColumn();
                if (ImGui.SmallButton($"{item.Command}###CopyRefCmd"))
                    ImGui.SetClipboardText(item.Command);
                if (ImGui.IsItemHovered())
                    ImGui.SetTooltip($"点击复制：{item.Command}");

                ImGui.TableNextColumn();
                ImGui.AlignTextToFramePadding();
                DrawWrapped(item.Description);

                ImGui.PopID();
            }
        }
        finally
        {
            ImGui.EndTable();
        }
    }

    private static void DrawAboutSection()
    {
        using (var infoCard = PluginUi.BeginFeatureCard("sys.about", "项目信息", "版本与仓库地址", defaultOpen: true))
        {
            if (infoCard.IsOpen)
            {
                var version = typeof(Plugin).Assembly.GetName().Version;
                if (version != null)
                {
                    ImGui.TextColored(PluginUi.SecondaryTextColor, "当前版本");
                    ImGui.SameLine(96f * UiScale);
                    ImGui.TextUnformatted($"v{version}");
                }

                ImGui.TextColored(PluginUi.SecondaryTextColor, "项目主页");
                ImGui.SameLine(96f * UiScale);
                DrawProjectLink();
            }
        }

        using (var disclaimerCard = PluginUi.BeginFeatureCard("sys.disclaimer", "免责声明", defaultOpen: true))
        {
            if (disclaimerCard.IsOpen)
            {
                DrawWrapped(
                    "本插件按“原样”提供，不作任何明示或默示保证。使用者自行承担使用第三方插件及相关功能的全部风险，作者及贡献者不对由此产生的任何索赔、损害或其他责任负责。");
            }
        }

        using (var licenseCard = PluginUi.BeginFeatureCard("sys.license", "开源许可", "MIT License", defaultOpen: true))
        {
            if (licenseCard.IsOpen)
            {
                DrawWrapped("KeitaToolbox 源代码采用 MIT License 开源，随附的第三方组件适用其各自的许可证。完整许可文本见项目仓库中的 LICENSE 文件。");
            }
        }
    }

    private static void DrawFloatingButtonSettings()
    {
        using var card = PluginUi.BeginFeatureCard(
            "ui.floating_button",
            "工具箱常驻悬浮按钮",
            "屏幕图标快捷入口",
            enabled: Config.Interface.ShowFloatingButton,
            defaultOpen: true);
        if (!card.IsOpen)
            return;

        DrawFeatureToggle(
            "常驻悬浮按钮",
            Config.Interface.ShowFloatingButton,
            value => Config.Interface.ShowFloatingButton = value);
        DrawHelpWithCommand("使用插件图标显示；左键打开设置，右键拖动位置。", "/ktb");
    }

    private void DrawBattlefieldFallbackSettings()
    {
        using var card = PluginUi.BeginFeatureCard(
            "pvp.battlefield_points",
            "战场点位交互",
            "远程摸点与快捷触发",
            enabled: Config.Features.FrontlineRemoteInteraction,
            defaultOpen: true);
        if (!card.IsOpen)
            return;

        if (advancedToolsFeature == null)
            DrawUnavailable("远程摸点");
        else
            advancedToolsFeature.DrawFrontlineRemoteInteractionSettings();

        ImGui.Separator();
        DrawUnavailable("战场点位");
    }

    private static void DrawInstantReturnSettings()
    {
        using var card = PluginUi.BeginFeatureCard(
            "combat.instant_return",
            "即刻返回",
            "立即执行返回命令",
            enabled: Config.Features.InstantReturn,
            defaultOpen: true);
        if (!card.IsOpen)
            return;

        DrawFeatureToggle(
            "即刻返回",
            Config.Features.InstantReturn,
            value => Config.Features.InstantReturn = value);
        DrawHelpWithCommand("立即执行返回命令。", "/ktb return");

        if (ImGui.Button("立即返回"))
            ExecuteInstantReturn();
    }
}
