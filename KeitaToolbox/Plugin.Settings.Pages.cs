using System;
using System.Numerics;
using Dalamud.Bindings.ImGui;

namespace KeitaToolbox;

public sealed partial class Plugin
{
    private static (string Title, string Description) GetPageInfo(SettingsPage page) => page switch
    {
        SettingsPage.DutyAndParty => (
            "副本与组队",
            "任务进出自动化、通关处理、挖宝结果预测与播报、组队邀请、招募过滤、交易保护与小队伪装。"),
        SettingsPage.CharacterAndServices => (
            "角色与虚空服务",
            "地图套装、肖像同步、铭牌查看，以及虚空修理、传唤铃、储物商店、水晶与风脉。"),
        SettingsPage.ItemCollection => (
            "物品收录",
            "查看收录进度与获取途径。右键固定详情，Ctrl + 右键试穿装备。"),
        SettingsPage.OccultCrescent => (
            "新月岛",
            "魔法罐追踪提醒、地图标记、入岛与挖罐自动化、战斗辅助及货币兑换。"),
        SettingsPage.Pvp => (
            "PvP 与战场",
            "标记预警、选敌、职业技能、极限技、雷达与战场工具。"),
        SettingsPage.GoldSaucer => (
            "金碟游乐场",
            "孤树无援小游戏自动化与时尚品鉴助手。"),
        SettingsPage.Combat => (
            "战斗辅助",
            "技能距离、防击退、团辅管理、即刻返回、生存应急与异常状态抗性。"),
        SettingsPage.Movement => (
            "移动与传送",
            "移速与动作移动控制、本地飞行、Z 轴偏移以及鼠标/旗标位置传送。"),
        SettingsPage.Integrations => (
            "插件联动与验证",
            "插件验证到期监控、AEAssist 启动自动化、BMR 参数联动与场景插件切换。"),
        SettingsPage.SystemAndAbout => (
            "系统与关于",
            "全局主题模糊、悬浮按钮入口、悬浮窗收纳、输入法修复、系统心跳、调试日志与项目许可信息。"),
        _ => throw new ArgumentOutOfRangeException(nameof(page), page, null),
    };

    private void DrawSelectedSettingsPage(float scale)
    {
        var (title, description) = GetPageInfo(selectedSettingsPage);
        DrawPageHeader(title, description, scale);

        ImGui.PushStyleVar(ImGuiStyleVar.FramePadding, new Vector2(10f * scale, 5f * scale));
        ImGui.PushStyleVar(ImGuiStyleVar.FrameRounding, 4f * scale);
        try
        {
            switch (selectedSettingsPage)
            {
                case SettingsPage.DutyAndParty:
                    DrawDutyAndPartyPage(scale);
                    break;
                case SettingsPage.CharacterAndServices:
                    DrawCharacterAndServicesPage(scale);
                    break;
                case SettingsPage.ItemCollection:
                    if (itemCollectionFeature == null)
                        DrawUnavailable("物品收录");
                    else
                        itemCollectionFeature.Draw(scale);
                    break;
                case SettingsPage.OccultCrescent:
                    if (occultPotFeature == null)
                        DrawUnavailable("魔法罐助手");
                    else
                        occultPotFeature.DrawSettings();
                    break;
                case SettingsPage.Pvp:
                    DrawPvpPage(scale);
                    break;
                case SettingsPage.GoldSaucer:
                    DrawGoldSaucerPage(scale);
                    break;
                case SettingsPage.Combat:
                    DrawCombatPage(scale);
                    break;
                case SettingsPage.Movement:
                    DrawMovementPage(scale);
                    break;
                case SettingsPage.Integrations:
                    DrawIntegrationsPage(scale);
                    break;
                case SettingsPage.SystemAndAbout:
                    DrawSystemAndAboutPage(scale);
                    break;
            }
        }
        finally
        {
            ImGui.PopStyleVar(2);
        }
    }

    private static void DrawPageHeader(string title, string description, float scale)
    {
        var drawList = ImGui.GetWindowDrawList();
        var startPos = ImGui.GetCursorScreenPos();
        var accent = GetThemeAccentColor();
        var barWidth = 3.5f * scale;

        ImGui.SetCursorPosX(ImGui.GetCursorPosX() + barWidth + 8f * scale);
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

        ImGui.Dummy(new Vector2(0f, 6f * scale));
        ImGui.Separator();
        ImGui.Dummy(new Vector2(0f, 6f * scale));
    }

    private static void DrawTabBar(string id, Action drawTabs)
    {
        if (!ImGui.BeginTabBar(id))
            return;

        try
        {
            drawTabs();
        }
        finally
        {
            ImGui.EndTabBar();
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
            drawContent();
        }
        finally
        {
            ImGui.EndTabItem();
        }
    }

    private void DrawDutyAndPartyPage(float scale)
    {
        DrawTabBar("###DutyAndPartyTabs", () =>
        {
            DrawTabItem("副本流程", () =>
            {
                ImGui.Dummy(new Vector2(0f, 4f * scale));
                basicFeatures?.DrawCommenceSettings();
                ImGui.Spacing();
                if (autoTreasureOpenFeature == null)
                    DrawUnavailable("自动开箱");
                else
                    autoTreasureOpenFeature.DrawSettings();
                ImGui.Spacing();
                autoLeaveFeature?.DrawSettings();
                ImGui.Spacing();
                basicFeatures?.DrawAnnouncementSettings();
            });

            DrawTabItem("挖宝预测", () =>
            {
                ImGui.Dummy(new Vector2(0f, 4f * scale));
                if (treasureForecastFeature == null)
                    DrawUnavailable("挖宝选门 / 转盘预测");
                else
                    treasureForecastFeature.DrawSettings();
            });

            DrawTabItem("组队与交易", () =>
            {
                ImGui.Dummy(new Vector2(0f, 4f * scale));
                autoInviteFeature?.DrawSettings();
                ImGui.Spacing();
                basicFeatures?.DrawPartyFinderSettings();
                ImGui.Spacing();
                if (autoRefuseTradeFeature == null)
                    DrawUnavailable("按条件自动拒绝交易");
                else
                    autoRefuseTradeFeature.DrawSettings();
                ImGui.Spacing();
                if (partyAliasFeature == null)
                    DrawUnavailable("小队姓名伪装");
                else
                    partyAliasFeature.DrawSettings();
            });
        });
    }

    private void DrawCharacterAndServicesPage(float scale)
    {
        DrawTabBar("###CharacterAndServicesTabs", () =>
        {
            DrawTabItem("装备与外观", () =>
            {
                ImGui.Dummy(new Vector2(0f, 4f * scale));
                if (mapGearsetFeature == null)
                    DrawUnavailable("按地图自动切换装备套装");
                else
                    mapGearsetFeature.DrawSettings();
                ImGui.Spacing();
                if (portraitFeature == null)
                    DrawUnavailable("肖像与装备套装同步");
                else
                    portraitFeature.DrawSettings();
                ImGui.Spacing();
                adventurerPlateFeature?.DrawSettings();
            });

            var voidServicesTabFlags = pendingVoidServicesTab
                ? ImGuiTabItemFlags.SetSelected
                : ImGuiTabItemFlags.None;
            pendingVoidServicesTab = false;
            DrawTabItem("虚空便捷服务", () =>
            {
                ImGui.Dummy(new Vector2(0f, 4f * scale));
                if (voidAetherFeature == null)
                {
                    DrawUnavailable("虚空便捷服务");
                }
                else
                {
                    voidAetherFeature.DrawCharacterAndInterfaceSettings();
                    ImGui.Spacing();
                    voidAetherFeature.DrawPartyAndTradeSettings();
                    ImGui.Spacing();
                    voidAetherFeature.DrawMovementAndSystemSettings();
                }
            }, voidServicesTabFlags);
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

        ImGui.Dummy(new Vector2(0f, 8f * scale));
        ImGui.Separator();
        ImGui.Dummy(new Vector2(0f, 4f * scale));
        DrawDisabledWrapped("需要在进入或离开 PvP 区域时自动启停其他插件？");
        if (ImGui.Button("前往「插件联动与验证 → 联动切换」"))
        {
            selectedSettingsPage = SettingsPage.Integrations;
            pendingIntegrationSwitcherTab = true;
        }
    }

    private void DrawGoldSaucerPage(float scale)
    {
        if (outOnALimbFeature == null)
            DrawUnavailable("自动游玩孤树无援");
        else
            outOnALimbFeature.DrawSettings();
        ImGui.Dummy(new Vector2(0f, 4f * scale));
        if (fashionReportFeature == null)
            DrawUnavailable("时尚品鉴助手");
        else
            fashionReportFeature.DrawSettings();
    }

    private void DrawCombatPage(float scale)
    {
        if (!DrawProtectedFeatureGate())
            return;

        DrawTabBar("###CombatToolsTabs", () =>
        {
            DrawTabItem("技能与团辅", () =>
            {
                ImGui.Dummy(new Vector2(0f, 4f * scale));
                if (advancedToolsFeature == null)
                    DrawUnavailable("技能距离与团辅管理");
                else
                    advancedToolsFeature.DrawCombatOffenseSettings();
            });

            DrawTabItem("生存与状态", () =>
            {
                ImGui.Dummy(new Vector2(0f, 4f * scale));
                DrawInstantReturnSettings();
                ImGui.Spacing();
                if (advancedToolsFeature == null)
                    DrawUnavailable("生存与异常状态设置");
                else
                    advancedToolsFeature.DrawCombatUtilitySettings();
            });
        });
    }

    private void DrawMovementPage(float scale)
    {
        if (!DrawProtectedFeatureGate())
            return;

        DrawTabBar("###MovementToolsTabs", () =>
        {
            DrawTabItem("移动控制", () =>
            {
                ImGui.Dummy(new Vector2(0f, 4f * scale));
                if (advancedToolsFeature == null)
                    DrawUnavailable("移动控制");
                else
                    advancedToolsFeature.DrawMovementControlSettings();
            });

            DrawTabItem("探索与传送", () =>
            {
                ImGui.Dummy(new Vector2(0f, 4f * scale));
                if (advancedToolsFeature == null)
                    DrawUnavailable("探索与传送设置");
                else
                    advancedToolsFeature.DrawExplorationAndTeleportSettings();
            });
        });
    }

    private void DrawIntegrationsPage(float scale)
    {
        DrawTabBar("###IntegrationsTabs", () =>
        {
            DrawTabItem("验证与启动", () =>
            {
                ImGui.Dummy(new Vector2(0f, 4f * scale));
                if (verificationMonitorFeature == null)
                {
                    DrawUnavailable("插件验证监控");
                }
                else if (ImGui.CollapsingHeader("插件验证监控", ImGuiTreeNodeFlags.DefaultOpen))
                {
                    verificationMonitorFeature.DrawSettings();
                }

                ImGui.Spacing();
                if (aeAssistStartupFeature == null)
                    DrawUnavailable("AEAssist 启动自动化");
                else
                    aeAssistStartupFeature.DrawSettings();
            });

            var switcherTabFlags = pendingIntegrationSwitcherTab
                ? ImGuiTabItemFlags.SetSelected
                : ImGuiTabItemFlags.None;
            pendingIntegrationSwitcherTab = false;
            DrawTabItem("联动切换", () =>
            {
                ImGui.Dummy(new Vector2(0f, 4f * scale));
                basicFeatures?.DrawBmraiSettings();
                ImGui.Spacing();
                basicFeatures?.DrawPluginSwitcherSettings();
            }, switcherTabFlags);
        });
    }

    private bool pendingSystemInterfaceTab;
    private bool pendingSystemBlurTab;

    private void OpenFloatingDockSettings()
    {
        selectedSettingsPage = SettingsPage.SystemAndAbout;
        pendingSystemInterfaceTab = true;
        windowOpen = true;
    }

    private void OpenWindowBlurSettings()
    {
        selectedSettingsPage = SettingsPage.SystemAndAbout;
        pendingSystemBlurTab = true;
        windowOpen = true;
    }

    private void DrawSystemAndAboutPage(float scale)
    {
        DrawTabBar("###SystemAndAboutTabs", () =>
        {
            var interfaceTabFlags = pendingSystemInterfaceTab
                ? ImGuiTabItemFlags.SetSelected
                : ImGuiTabItemFlags.None;
            pendingSystemInterfaceTab = false;
            DrawTabItem("界面与系统", () =>
            {
                ImGui.Dummy(new Vector2(0f, 4f * scale));
                DrawFloatingButtonSettings();
                ImGui.Spacing();
                if (ImGui.CollapsingHeader("悬浮窗收纳（基本情报栏）", ImGuiTreeNodeFlags.DefaultOpen))
                {
                    if (floatingDockFeature == null)
                        DrawUnavailable("悬浮窗收纳");
                    else
                        floatingDockFeature.DrawSettings();
                }
                ImGui.Spacing();
                basicFeatures?.DrawImeSettings();
                if (DrawProtectedFeatureGate())
                {
                    ImGui.Spacing();
                    if (advancedToolsFeature == null)
                        DrawUnavailable("系统状态与诊断");
                    else
                        advancedToolsFeature.DrawSystemAndDiagnosticsSettings();
                }
            }, interfaceTabFlags);

            var blurTabFlags = pendingSystemBlurTab
                ? ImGuiTabItemFlags.SetSelected
                : ImGuiTabItemFlags.None;
            pendingSystemBlurTab = false;
            DrawTabItem("主题模糊", () =>
            {
                ImGui.Dummy(new Vector2(0f, 4f * scale));
                if (windowBlurFeature == null)
                    DrawUnavailable("全局主题模糊");
                else
                    windowBlurFeature.DrawSettings();
            }, blurTabFlags);

            DrawTabItem("关于", () =>
            {
                ImGui.Dummy(new Vector2(0f, 4f * scale));
                DrawAboutSection();
            });
        });
    }

    private static void DrawAboutSection()
    {
        if (ImGui.CollapsingHeader("项目信息", ImGuiTreeNodeFlags.DefaultOpen))
        {
            var version = typeof(Plugin).Assembly.GetName().Version;
            if (version != null)
                ImGui.TextUnformatted($"当前版本：{version}");
            ImGui.TextUnformatted("项目主页：");
            ImGui.SameLine();
            DrawProjectLink();
        }

        ImGui.Spacing();
        if (ImGui.CollapsingHeader("免责声明", ImGuiTreeNodeFlags.DefaultOpen))
        {
            DrawWrapped(
                "本插件按“原样”提供，不作任何明示或默示保证。使用者自行承担使用第三方插件及相关功能的全部风险，作者及贡献者不对由此产生的任何索赔、损害或其他责任负责。");
        }

        ImGui.Spacing();
        if (ImGui.CollapsingHeader("开源许可", ImGuiTreeNodeFlags.DefaultOpen))
        {
            DrawWrapped("KeitaToolbox 源代码采用 MIT License 开源，随附的第三方组件适用其各自的许可证。完整许可文本见项目仓库中的 LICENSE 文件。");
        }
    }

    private static void DrawFloatingButtonSettings()
    {
        if (!ImGui.CollapsingHeader("工具箱入口", ImGuiTreeNodeFlags.DefaultOpen))
            return;

        DrawFeatureToggle(
            "常驻悬浮按钮",
            Config.Interface.ShowFloatingButton,
            value => Config.Interface.ShowFloatingButton = value);
        DrawHelpWithCommand("使用插件图标显示；左键打开设置，右键拖动位置。", "/ktb");
    }

    private void DrawBattlefieldFallbackSettings()
    {
        if (!ImGui.CollapsingHeader("战场点位交互", ImGuiTreeNodeFlags.DefaultOpen))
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
        if (!ImGui.CollapsingHeader("即刻返回", ImGuiTreeNodeFlags.DefaultOpen))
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
