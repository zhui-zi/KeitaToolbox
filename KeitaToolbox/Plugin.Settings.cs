using System;
using System.Numerics;
using Dalamud.Bindings.ImGui;
using Dalamud.Utility;

namespace KeitaToolbox;

public sealed partial class Plugin
{
    private const string ProjectUrl = "https://github.com/zhui-zi/KeitaToolbox";

    private SettingsPageId selectedSettingsPage = SettingsPageId.Overview;
    private SettingsPageId? pendingTabPage;
    private int pendingTabIndex = -1;
    private bool pendingContentScrollTop;
    private string settingsSearchQuery = string.Empty;

    private static float UiScale => PluginUi.Scale;

    internal static Vector4 GetThemeAccentColor() => PluginUi.AccentColor;

    private static Vector4 GetSecondaryTextColor() => PluginUi.SecondaryTextColor;

    private void OpenWindow() => windowOpen = true;

    internal void NavigateTo(SettingsPageId page, int tabIndex = -1, string? cardId = null, string? command = null)
    {
        selectedSettingsPage = page;
        settingsSearchQuery = string.Empty;
        pendingTabPage = tabIndex >= 0 && SettingsNavigationPolicy.GetPage(page).Tabs.Length > 0 ? page : null;
        pendingTabIndex = tabIndex;
        pendingContentScrollTop = true;
        PluginUi.ClearRevealHighlight();

        if (page == SettingsPageId.Pvp)
        {
            if (string.Equals(cardId, "pvp.machinist", StringComparison.Ordinal))
                pvpFeature?.SelectPage(PvpPage.Machinist);
            else if (string.Equals(cardId, "pvp.battlefield_points", StringComparison.Ordinal))
                pvpFeature?.SelectPage(PvpPage.Battlefield);
            else if (string.Equals(cardId, "pvp.suite", StringComparison.Ordinal))
                pvpFeature?.SelectCommandSettings(command);
        }

        if (cardId is not (null or "collection.browser" or "occult.pot" or "pvp.suite" or "sys.commands"))
            PluginUi.RequestCardReveal(cardId);
    }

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

        ImGui.SetNextWindowSize(new Vector2(1020f * scale, 700f * scale), ImGuiCond.FirstUseEver);
        ImGui.SetNextWindowSizeConstraints(
            new Vector2(780f * scale, 500f * scale),
            new Vector2(float.MaxValue, float.MaxValue));

        bool open;
        ImGui.PushStyleVar(ImGuiStyleVar.WindowPadding, Vector2.Zero);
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

            var drawList = ImGui.GetWindowDrawList();
            var dividerPos = ImGui.GetCursorScreenPos();
            var dividerHeight = ImGui.GetContentRegionAvail().Y;
            drawList.AddLine(
                dividerPos,
                new Vector2(dividerPos.X, dividerPos.Y + dividerHeight),
                ImGui.GetColorU32(PluginUi.SubtleDividerColor),
                1f);

            ImGui.SetCursorPosX(ImGui.GetCursorPosX() + 1f);
            ImGui.PushStyleVar(ImGuiStyleVar.WindowPadding, new Vector2(20f * scale, 16f * scale));
            ImGui.PushStyleVar(ImGuiStyleVar.ItemSpacing, new Vector2(8f * scale, 8f * scale));
            ImGui.PushStyleVar(ImGuiStyleVar.FramePadding, new Vector2(10f * scale, 5f * scale));
            ImGui.PushStyleVar(ImGuiStyleVar.FrameRounding, 4f * scale);
            ImGui.PushStyleVar(ImGuiStyleVar.TabRounding, 5f * scale);
            var accent = PluginUi.AccentColor;
            ImGui.PushStyleColor(ImGuiCol.Tab, PluginUi.PrimaryTextColor with { W = PluginUi.IsLightTheme ? 0.06f : 0.055f });
            ImGui.PushStyleColor(ImGuiCol.TabHovered, accent with { W = 0.24f });
            ImGui.PushStyleColor(ImGuiCol.TabActive, accent with { W = PluginUi.IsLightTheme ? 0.24f : 0.30f });
            var childVisible = ImGui.BeginChild(
                "ToolboxSettingsContent",
                Vector2.Zero,
                false,
                ImGuiWindowFlags.AlwaysUseWindowPadding);
            try
            {
                if (childVisible)
                {
                    if (pendingContentScrollTop)
                    {
                        ImGui.SetScrollY(0f);
                        pendingContentScrollTop = false;
                    }

                    if (!string.IsNullOrWhiteSpace(settingsSearchQuery))
                        DrawGlobalSearchResults(scale);
                    else
                        DrawSelectedSettingsPage(scale);
                }
            }
            finally
            {
                ImGui.EndChild();
                ImGui.PopStyleColor(3);
                ImGui.PopStyleVar(5);
            }
        }
        finally
        {
            ImGui.End();
        }
    }

    private void DrawDisclaimerWindow()
    {
        var scale = UiScale;
        ImGui.SetNextWindowSize(new Vector2(620f * scale, 400f * scale), ImGuiCond.FirstUseEver);
        var visible = ImGui.Begin(
            "Keita 工具箱使用须知###KeitaToolboxDisclaimer",
            ImGuiWindowFlags.NoCollapse | ImGuiWindowFlags.NoSavedSettings);
        try
        {
            if (!visible)
                return;

            if (TryGetPluginIcon(out var texture) && texture != null)
            {
                var iconSize = MathF.Round(28f * scale);
                ImGui.Image(texture.Handle, new Vector2(iconSize, iconSize));
                ImGui.SameLine(0f, 10f * scale);
            }

            ImGui.AlignTextToFramePadding();
            ImGui.TextColored(PluginUi.AccentColor, "免责声明与开源许可");
            ImGui.Separator();
            ImGui.Spacing();
            PluginUi.DrawStatusBanner(
                StatusTone.Warning,
                "Keita 工具箱是第三方 Dalamud 插件，包含自动化、移动、战斗及系统相关功能。使用第三方工具可能违反游戏服务条款，并可能导致账号处罚、数据损坏、游戏崩溃或其他损失。");
            ImGui.Spacing();
            DrawWrapped(
                "本项目按“原样”提供，不作任何明示或默示保证。使用者应自行了解并承担全部风险；作者及贡献者不对因使用本插件产生的任何索赔、损害或其他责任负责。");
            ImGui.Spacing();
            ImGui.TextUnformatted("项目主页：");
            ImGui.SameLine();
            DrawProjectLink();
            ImGui.Spacing();
            DrawWrapped("KeitaToolbox 源代码采用 MIT License 开源，随附的第三方组件适用其各自的许可证。完整许可文本见项目仓库中的 LICENSE 文件。");
            ImGui.Spacing();
            ImGui.Separator();
            ImGui.Spacing();
            DrawDisabledWrapped("点击“同意并继续”即表示你已阅读、理解并接受以上内容。");
            ImGui.Spacing();
            var buttonWidth = 170f * scale;
            ImGui.SetCursorPosX(Math.Max(ImGui.GetCursorPosX(), (ImGui.GetWindowWidth() - buttonWidth) / 2f));
            if (ImGui.Button("同意并继续", new Vector2(buttonWidth, ImGui.GetFrameHeight() + 6f * scale)))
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
        if (!ImGui.Checkbox(SettingsNavigationPolicy.FormatFeatureToggleLabel(label), ref changedValue))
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
        var wrapPosition = ImGui.GetCursorPosX() + MathF.Max(40f, ImGui.GetContentRegionAvail().X - PluginUi.CurrentRightInset);
        ImGui.PushTextWrapPos(wrapPosition);
        ImGui.TextColored(GetSecondaryTextColor(), PreservePhraseSpacing(text));
        ImGui.PopTextWrapPos();
    }

    internal static void DrawColoredWrapped(Vector4 color, string text)
    {
        var wrapPosition = ImGui.GetCursorPosX() + MathF.Max(40f, ImGui.GetContentRegionAvail().X - PluginUi.CurrentRightInset);
        ImGui.PushTextWrapPos(wrapPosition);
        ImGui.TextColored(color, PreservePhraseSpacing(text));
        ImGui.PopTextWrapPos();
    }

    internal static void DrawWrapped(string text)
    {
        var wrapPosition = ImGui.GetCursorPosX() + MathF.Max(40f, ImGui.GetContentRegionAvail().X - PluginUi.CurrentRightInset);
        ImGui.PushTextWrapPos(wrapPosition);
        ImGui.TextUnformatted(PreservePhraseSpacing(text));
        ImGui.PopTextWrapPos();
    }

    private static string PreservePhraseSpacing(string text) =>
        text.Contains(' ') ? text.Replace(' ', '\u00a0') : text;

    private bool DrawProtectedFeatureGate()
    {
        if (!PasswordProtectionEnabled || Config.ProtectedFeaturesUnlocked)
            return true;

        CompleteUnlockRequest();
        using var card = PluginUi.BeginFeatureCard("sys.protected_gate", "高级功能解锁", defaultOpen: true);
        if (!card.IsOpen)
            return false;

        DrawWrapped("首次输入工具箱密码即可解锁本机的受保护功能，后续无需再次输入。");
        ImGui.SetNextItemWidth(280f * UiScale);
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
                DrawColoredWrapped(PluginUi.DangerColor, unlockError);
            DrawHelp("密码通过 HTTPS 验证且不会保存，本地仅记录验证成功状态。");
        }

        return ProtectedFeaturesUnlocked;
    }

    private static void DrawUnavailable(string name) =>
        PluginUi.DrawStatusBanner(StatusTone.Warning, $"{name}当前不可用，请检查 Dalamud 日志。");
}
