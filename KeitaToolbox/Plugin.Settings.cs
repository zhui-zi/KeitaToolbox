using System;
using System.Numerics;
using Dalamud.Bindings.ImGui;
using Dalamud.Interface.Utility;
using Dalamud.Utility;

namespace KeitaToolbox;

public sealed partial class Plugin
{
    private const string ProjectUrl = "https://github.com/zhui-zi/KeitaToolbox";

    private enum SettingsPage
    {
        DutyAndParty,
        CharacterAndServices,
        ItemCollection,
        OccultCrescent,
        Pvp,
        GoldSaucer,
        Combat,
        Movement,
        Integrations,
        SystemAndAbout,
    }

    private SettingsPage selectedSettingsPage = SettingsPage.DutyAndParty;
    private bool pendingVoidServicesTab;
    private bool pendingIntegrationSwitcherTab;

    private static float UiScale => MathF.Max(1f, ImGuiHelpers.GlobalScale);

    internal static Vector4 GetThemeAccentColor()
    {
        var style = ImGui.GetStyle();
        var baseColor = style.Colors[(int)ImGuiCol.TabActive];
        if (baseColor.W < 0.2f)
            baseColor = style.Colors[(int)ImGuiCol.HeaderActive];

        // Lift dark theme accents slightly so indicator bars and highlights remain crisp.
        var lift = MathF.Max(0f, 0.65f - MathF.Max(baseColor.X, MathF.Max(baseColor.Y, baseColor.Z)));
        return new Vector4(
            Math.Clamp(baseColor.X + lift, 0f, 1f),
            Math.Clamp(baseColor.Y + lift, 0f, 1f),
            Math.Clamp(baseColor.Z + lift, 0f, 1f),
            1f);
    }

    private static Vector4 GetSecondaryTextColor()
    {
        var style = ImGui.GetStyle();
        var primary = style.Colors[(int)ImGuiCol.Text];
        var disabled = style.Colors[(int)ImGuiCol.TextDisabled];
        return Vector4.Lerp(primary, disabled, 0.42f) with { W = MathF.Max(0.78f, primary.W * 0.82f) };
    }

    private void OpenWindow() => windowOpen = true;

    private void DrawWindow()
    {
        if (!Config.DisclaimerAccepted)
        {
            DrawDisclaimerWindow();
            return;
        }

        if (!windowOpen)
            return;

        var scale = UiScale;
        var version = typeof(Plugin).Assembly.GetName().Version;
        var title = version == null
            ? "Keita 工具箱###KeitaToolboxMain"
            : $"Keita 工具箱  v{version}###KeitaToolboxMain";

        ImGui.SetNextWindowSize(new Vector2(960f * scale, 680f * scale), ImGuiCond.FirstUseEver);
        ImGui.SetNextWindowSizeConstraints(
            new Vector2(760f * scale, 480f * scale),
            new Vector2(float.MaxValue, float.MaxValue));

        bool open;
        ImGui.PushStyleVar(ImGuiStyleVar.WindowPadding, new Vector2(0f, 0f));
        try
        {
            open = ImGui.Begin(title, ref windowOpen);
        }
        finally
        {
            ImGui.PopStyleVar();
        }

        try
        {
            if (!open)
                return;

            DrawSidebarNavigation(scale);
            ImGui.SameLine(0f, 0f);

            // Single clean vertical divider between sidebar and content pane.
            var drawList = ImGui.GetWindowDrawList();
            var dividerPos = ImGui.GetCursorScreenPos();
            var dividerHeight = ImGui.GetContentRegionAvail().Y;
            var borderColor = ImGui.GetColorU32(ImGuiCol.Border);
            drawList.AddLine(
                dividerPos,
                new Vector2(dividerPos.X, dividerPos.Y + dividerHeight),
                borderColor,
                1f);

            ImGui.SetCursorPosX(ImGui.GetCursorPosX() + 1f);
            ImGui.PushStyleVar(ImGuiStyleVar.WindowPadding, new Vector2(18f * scale, 14f * scale));
            ImGui.PushStyleVar(ImGuiStyleVar.ItemSpacing, new Vector2(8f * scale, 7f * scale));
            var childVisible = ImGui.BeginChild(
                "ToolboxSettingsContent",
                Vector2.Zero,
                false,
                ImGuiWindowFlags.AlwaysUseWindowPadding);
            try
            {
                if (childVisible)
                    DrawSelectedSettingsPage(scale);
            }
            finally
            {
                ImGui.EndChild();
                ImGui.PopStyleVar(2);
            }
        }
        finally
        {
            ImGui.End();
        }
    }

    private void DrawSidebarNavigation(float scale)
    {
        var sidebarWidth = MathF.Round(188f * scale);
        var windowBg = ImGui.GetStyle().Colors[(int)ImGuiCol.WindowBg];
        var baseAlpha = WindowBlurFeature.ShouldSoftenWindow("###KeitaToolboxMain")
            ? WindowBlurPolicy.ComputeEffectiveThemeAlpha(windowBg.W, Config.WindowBlur.WindowBgMaxAlpha)
            : windowBg.W;
        var sidebarBg = new Vector4(
            Math.Clamp(windowBg.X * 0.84f, 0f, 1f),
            Math.Clamp(windowBg.Y * 0.84f, 0f, 1f),
            Math.Clamp(windowBg.Z * 0.84f, 0f, 1f),
            Math.Clamp(baseAlpha + 0.06f, 0.25f, 1f));

        ImGui.PushStyleColor(ImGuiCol.ChildBg, sidebarBg);
        ImGui.PushStyleVar(ImGuiStyleVar.WindowPadding, new Vector2(10f * scale, 12f * scale));
        ImGui.PushStyleVar(ImGuiStyleVar.ItemSpacing, new Vector2(6f * scale, 3f * scale));
        var visible = ImGui.BeginChild(
            "ToolboxSettingsNavigation",
            new Vector2(sidebarWidth, 0f),
            false,
            ImGuiWindowFlags.AlwaysUseWindowPadding);
        try
        {
            if (visible)
            {
                DrawNavigationGroup("日常与社交", first: true, scale);
                DrawNavigationItem(SettingsPage.DutyAndParty, "副本与组队", scale);
                DrawNavigationItem(SettingsPage.CharacterAndServices, "角色与虚空服务", scale);
                DrawNavigationItem(SettingsPage.ItemCollection, "物品收录", scale);

                DrawNavigationGroup("玩法专题", first: false, scale);
                DrawNavigationItem(SettingsPage.OccultCrescent, "新月岛", scale);
                DrawNavigationItem(SettingsPage.Pvp, "PvP 与战场", scale);
                DrawNavigationItem(SettingsPage.GoldSaucer, "金碟游乐场", scale);

                DrawNavigationGroup("战斗与移动", first: false, scale);
                DrawNavigationItem(SettingsPage.Combat, "战斗辅助", scale);
                DrawNavigationItem(SettingsPage.Movement, "移动与传送", scale);

                DrawNavigationGroup("生态与系统", first: false, scale);
                DrawNavigationItem(SettingsPage.Integrations, "插件联动与验证", scale);
                DrawNavigationItem(SettingsPage.SystemAndAbout, "系统与关于", scale);

                ImGui.Dummy(new Vector2(0f, 10f * scale));
                ImGui.Separator();
                ImGui.Dummy(new Vector2(0f, 4f * scale));
                DrawDisabledWrapped("所有修改均自动保存");
            }
        }
        finally
        {
            ImGui.EndChild();
            ImGui.PopStyleVar(2);
            ImGui.PopStyleColor();
        }
    }

    private static void DrawNavigationGroup(string label, bool first, float scale)
    {
        if (!first)
        {
            ImGui.Dummy(new Vector2(0f, 8f * scale));
            var drawList = ImGui.GetWindowDrawList();
            var start = ImGui.GetCursorScreenPos();
            var width = ImGui.GetContentRegionAvail().X;
            var lineColor = ImGui.GetColorU32(new Vector4(1f, 1f, 1f, 0.08f));
            drawList.AddLine(start, new Vector2(start.X + width, start.Y), lineColor, 1f);
            ImGui.Dummy(new Vector2(0f, 6f * scale));
        }

        ImGui.SetCursorPosX(ImGui.GetCursorPosX() + 4f * scale);
        ImGui.TextColored(GetSecondaryTextColor(), label);
        ImGui.Dummy(new Vector2(0f, 2f * scale));
    }

    private void DrawNavigationItem(SettingsPage page, string label, float scale)
    {
        var selected = selectedSettingsPage == page;
        var rowHeight = ImGui.GetFrameHeight() + 6f * scale;
        var availWidth = ImGui.GetContentRegionAvail().X;
        var pos = ImGui.GetCursorScreenPos();
        var end = new Vector2(pos.X + availWidth, pos.Y + rowHeight);

        if (ImGui.InvisibleButton($"###NavItem_{page}", new Vector2(availWidth, rowHeight)))
            selectedSettingsPage = page;

        var hovered = ImGui.IsItemHovered();
        var drawList = ImGui.GetWindowDrawList();
        var accent = GetThemeAccentColor();
        var rounding = 5f * scale;

        if (selected)
        {
            var fill = new Vector4(accent.X, accent.Y, accent.Z, 0.24f);
            drawList.AddRectFilled(pos, end, ImGui.GetColorU32(fill), rounding);
            var barWidth = 3.5f * scale;
            drawList.AddRectFilled(
                new Vector2(pos.X, pos.Y + 4f * scale),
                new Vector2(pos.X + barWidth, end.Y - 4f * scale),
                ImGui.GetColorU32(accent),
                2f * scale);
        }
        else if (hovered)
        {
            drawList.AddRectFilled(
                pos,
                end,
                ImGui.GetColorU32(new Vector4(1f, 1f, 1f, 0.07f)),
                rounding);
        }

        var textColor = selected
            ? new Vector4(1f, 1f, 1f, 1f)
            : hovered
                ? ImGui.GetStyle().Colors[(int)ImGuiCol.Text]
                : Vector4.Lerp(ImGui.GetStyle().Colors[(int)ImGuiCol.Text], GetSecondaryTextColor(), 0.22f);
        var textSize = ImGui.CalcTextSize(label);
        var textPos = new Vector2(
            pos.X + 12f * scale,
            pos.Y + MathF.Round((rowHeight - textSize.Y) * 0.5f));
        drawList.AddText(textPos, ImGui.GetColorU32(textColor), label);
    }

    private void DrawDisclaimerWindow()
    {
        var scale = UiScale;
        ImGui.SetNextWindowSize(new Vector2(620f * scale, 390f * scale), ImGuiCond.FirstUseEver);
        var visible = ImGui.Begin(
            "Keita 工具箱使用须知###KeitaToolboxDisclaimer",
            ImGuiWindowFlags.NoCollapse | ImGuiWindowFlags.NoSavedSettings);
        try
        {
            if (!visible)
                return;

            ImGui.TextColored(GetThemeAccentColor(), "免责声明");
            ImGui.Separator();
            ImGui.Spacing();
            DrawWrapped(
                "Keita 工具箱是第三方 Dalamud 插件，包含自动化、移动、战斗及系统相关功能。使用第三方工具可能违反游戏服务条款，并可能导致账号处罚、数据损坏、游戏崩溃或其他损失。");
            ImGui.Spacing();
            DrawWrapped(
                "本项目按“原样”提供，不作任何明示或默示保证。使用者应自行了解并承担全部风险；作者及贡献者不对因使用本插件产生的任何索赔、损害或其他责任负责。");
            ImGui.Spacing();
            DrawWrapped("项目地址：");
            DrawProjectLink();
            ImGui.Spacing();
            DrawWrapped("KeitaToolbox 源代码采用 MIT License 开源，随附的第三方组件适用其各自的许可证。完整许可文本见项目仓库中的 LICENSE 文件。");
            ImGui.Spacing();
            ImGui.Separator();
            ImGui.Spacing();
            DrawWrapped("点击“同意并继续”即表示你已阅读、理解并接受以上内容。");
            ImGui.Spacing();
            var buttonWidth = 160f * scale;
            ImGui.SetCursorPosX(Math.Max(ImGui.GetCursorPosX(), (ImGui.GetWindowWidth() - buttonWidth) / 2f));
            if (ImGui.Button("同意并继续", new Vector2(buttonWidth, 0f)))
            {
                Config.DisclaimerAccepted = true;
                Config.Save();
                InitializeRuntime();
                windowOpen = true;
            }
        }
        finally
        {
            ImGui.End();
        }
    }

    private static void DrawProjectLink()
    {
        if (ImGui.Selectable(ProjectUrl, false))
            Util.OpenLink(ProjectUrl);
        if (ImGui.IsItemHovered())
            ImGui.SetTooltip("点击打开 GitHub 项目主页");
    }

    internal static bool DrawFeatureToggle(string label, bool value, Action<bool> setter)
    {
        var changedValue = value;
        if (!ImGui.Checkbox($"启用{label}", ref changedValue))
            return false;

        setter(changedValue);
        Config.Save();
        return true;
    }

    internal static void DrawHelp(string text)
    {
        ImGui.Indent();
        DrawDisabledWrapped(text);
        ImGui.Unindent();
        ImGui.Spacing();
    }

    internal static void DrawDisabledWrapped(string text)
    {
        var wrapPosition = ImGui.GetCursorPosX() + ImGui.GetContentRegionAvail().X;
        ImGui.PushTextWrapPos(wrapPosition);
        ImGui.TextColored(GetSecondaryTextColor(), PreservePhraseSpacing(text));
        ImGui.PopTextWrapPos();
    }

    internal static void DrawColoredWrapped(Vector4 color, string text)
    {
        var wrapPosition = ImGui.GetCursorPosX() + ImGui.GetContentRegionAvail().X;
        ImGui.PushTextWrapPos(wrapPosition);
        ImGui.TextColored(color, PreservePhraseSpacing(text));
        ImGui.PopTextWrapPos();
    }

    internal static void DrawWrapped(string text) =>
        ImGui.TextWrapped(PreservePhraseSpacing(text));

    private static string PreservePhraseSpacing(string text) =>
        text.Contains(' ') ? text.Replace(' ', '\u00a0') : text;

    private bool DrawProtectedFeatureGate()
    {
        if (!PasswordProtectionEnabled || Config.ProtectedFeaturesUnlocked)
            return true;

        CompleteUnlockRequest();
        if (!ImGui.CollapsingHeader("高级功能解锁", ImGuiTreeNodeFlags.DefaultOpen))
            return false;

        DrawWrapped(
            "首次输入工具箱密码即可解锁本机的受保护功能，后续无需再次输入。");
        ImGui.SetNextItemWidth(300f * UiScale);
        var submitted = ImGui.InputText(
            "密码",
            ref protectedPassword,
            128,
            ImGuiInputTextFlags.Password | ImGuiInputTextFlags.EnterReturnsTrue);
        ImGui.SameLine();
        submitted |= ImGui.Button("解锁");

        if (submitted && unlockTask == null)
        {
            unlockError = string.Empty;
            unlockTask = VerifyProtectedPasswordAsync(protectedPassword);
            protectedPassword = string.Empty;
        }

        if (!ProtectedFeaturesUnlocked)
        {
            if (unlockTask != null)
                DrawDisabledWrapped("正在验证……");
            else if (unlockError.Length > 0)
                DrawColoredWrapped(new Vector4(1f, 0.35f, 0.35f, 1f), unlockError);
            DrawHelp("密码通过 HTTPS 验证且不会保存，本地仅记录验证成功状态。");
        }

        return ProtectedFeaturesUnlocked;
    }

    private static void DrawUnavailable(string name) =>
        DrawDisabledWrapped($"{name}当前不可用，请检查 Dalamud 日志。");
}
