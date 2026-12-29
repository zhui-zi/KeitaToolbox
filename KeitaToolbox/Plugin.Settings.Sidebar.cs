using System;
using System.Numerics;
using Dalamud.Bindings.ImGui;

namespace KeitaToolbox;

public sealed partial class Plugin
{
    private void DrawSidebarNavigation(float scale)
    {
        var sidebarWidth = MathF.Round(210f * scale);
        var windowBg = ImGui.GetStyle().Colors[(int)ImGuiCol.WindowBg];
        var baseAlpha = WindowBlurFeature.ShouldSoftenWindow("###KeitaToolboxMain")
            ? WindowBlurPolicy.ComputeEffectiveThemeAlpha(windowBg.W, Config.WindowBlur.WindowBgMaxAlpha)
            : windowBg.W;
        var tintFactor = PluginUi.IsLightTheme ? 0.94f : 0.80f;
        var sidebarBg = new Vector4(
            Math.Clamp(windowBg.X * tintFactor, 0f, 1f),
            Math.Clamp(windowBg.Y * tintFactor, 0f, 1f),
            Math.Clamp(windowBg.Z * tintFactor, 0f, 1f),
            Math.Clamp(baseAlpha + 0.06f, 0.25f, 1f));

        ImGui.PushStyleColor(ImGuiCol.ChildBg, sidebarBg);
        ImGui.PushStyleVar(ImGuiStyleVar.WindowPadding, new Vector2(11f * scale, 12f * scale));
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
                DrawSidebarBrand(scale);
                DrawSidebarSearch(scale);

                DrawNavigationItem(SettingsNavigationPolicy.GetPage(SettingsPageId.Overview), scale);

                foreach (var (group, label) in SettingsNavigationPolicy.Groups)
                {
                    DrawNavigationGroup(label, scale);
                    foreach (var page in SettingsNavigationPolicy.Pages)
                    {
                        if (page.Group == group)
                            DrawNavigationItem(page, scale);
                    }
                }

                DrawSidebarFooter(scale);
            }
        }
        finally
        {
            ImGui.EndChild();
            ImGui.PopStyleVar(2);
            ImGui.PopStyleColor();
        }
    }

    private void DrawSidebarBrand(float scale)
    {
        var iconSize = MathF.Round(32f * scale);
        var hasIcon = TryGetPluginIcon(out var texture) && texture != null;
        if (hasIcon)
        {
            ImGui.Image(texture!.Handle, new Vector2(iconSize, iconSize));
            ImGui.SameLine(0f, 8f * scale);
        }

        ImGui.BeginGroup();
        ImGui.TextUnformatted("Keita 工具箱");
        var version = typeof(Plugin).Assembly.GetName().Version;
        if (version != null)
            ImGui.TextColored(PluginUi.SecondaryTextColor, $"v{version}");
        ImGui.EndGroup();
        ImGui.Dummy(new Vector2(0f, 5f * scale));
    }

    private void DrawSidebarSearch(float scale)
    {
        var hasQuery = settingsSearchQuery.Length > 0;
        var clearWidth = hasQuery ? MathF.Round(24f * scale) : 0f;
        var gap = hasQuery ? 4f * scale : 0f;
        var inputWidth = MathF.Max(60f * scale, ImGui.GetContentRegionAvail().X - clearWidth - gap);

        ImGui.PushStyleVar(ImGuiStyleVar.FrameRounding, 5f * scale);
        ImGui.PushStyleVar(ImGuiStyleVar.FramePadding, new Vector2(8f * scale, 5f * scale));
        try
        {
            ImGui.SetNextItemWidth(inputWidth);
            ImGui.InputTextWithHint("##GlobalSettingsSearch", "搜索功能、命令…", ref settingsSearchQuery, 96);
            if (hasQuery)
            {
                ImGui.SameLine(0f, gap);
                if (ImGui.Button("×##ClearGlobalSearch", new Vector2(clearWidth, 0f)))
                    settingsSearchQuery = string.Empty;
                if (ImGui.IsItemHovered())
                    ImGui.SetTooltip("清空搜索");
            }
        }
        finally
        {
            ImGui.PopStyleVar(2);
        }

        ImGui.Dummy(new Vector2(0f, 6f * scale));
    }

    private static void DrawNavigationGroup(string label, float scale)
    {
        ImGui.Dummy(new Vector2(0f, 6f * scale));
        var drawList = ImGui.GetWindowDrawList();
        var start = ImGui.GetCursorScreenPos();
        var width = ImGui.GetContentRegionAvail().X;
        drawList.AddLine(start, new Vector2(start.X + width, start.Y), ImGui.GetColorU32(PluginUi.SubtleDividerColor), 1f);
        ImGui.Dummy(new Vector2(0f, 5f * scale));

        ImGui.SetCursorPosX(ImGui.GetCursorPosX() + 4f * scale);
        ImGui.TextColored(PluginUi.SecondaryTextColor, label);
        ImGui.Dummy(new Vector2(0f, 1f * scale));
    }

    private void DrawNavigationItem(SettingsPageDescriptor page, float scale)
    {
        var selected = string.IsNullOrWhiteSpace(settingsSearchQuery) && selectedSettingsPage == page.Id;
        var rowHeight = MathF.Round(ImGui.GetFrameHeight() + 6f * scale);
        var availWidth = ImGui.GetContentRegionAvail().X;
        var pos = ImGui.GetCursorScreenPos();
        var end = new Vector2(pos.X + availWidth, pos.Y + rowHeight);

        if (ImGui.InvisibleButton($"###NavItem_{page.Id}", new Vector2(availWidth, rowHeight)))
        {
            selectedSettingsPage = page.Id;
            settingsSearchQuery = string.Empty;
            pendingContentScrollTop = true;
            PluginUi.ClearRevealHighlight();
        }

        var hovered = ImGui.IsItemHovered();
        var drawList = ImGui.GetWindowDrawList();
        var accent = PluginUi.AccentColor;
        var rounding = 5f * scale;

        if (selected)
        {
            var fillAlpha = PluginUi.IsLightTheme ? 0.18f : 0.22f;
            drawList.AddRectFilled(pos, end, ImGui.GetColorU32(accent with { W = fillAlpha }), rounding);
            var barWidth = 3.5f * scale;
            drawList.AddRectFilled(
                new Vector2(pos.X, pos.Y + 4f * scale),
                new Vector2(pos.X + barWidth, end.Y - 4f * scale),
                ImGui.GetColorU32(accent),
                2f * scale);
        }
        else if (hovered)
        {
            drawList.AddRectFilled(pos, end, ImGui.GetColorU32(PluginUi.SubtleHoverColor), rounding);
        }

        var primary = PluginUi.PrimaryTextColor;
        var textColor = selected
            ? (PluginUi.IsLightTheme ? accent : new Vector4(1f, 1f, 1f, 1f))
            : hovered
                ? primary
                : Vector4.Lerp(primary, PluginUi.SecondaryTextColor, 0.22f);
        var textSize = ImGui.CalcTextSize(page.NavLabel);
        var textPos = new Vector2(
            pos.X + 12f * scale,
            pos.Y + MathF.Round((rowHeight - textSize.Y) * 0.5f));
        drawList.AddText(textPos, ImGui.GetColorU32(textColor), page.NavLabel);

        var (badgeText, badgeTone) = GetPageSidebarBadge(page.Id);
        if (!string.IsNullOrEmpty(badgeText))
        {
            var pillWidth = PluginUi.MeasurePillWidth(badgeText, scale);
            var pillHeight = ImGui.GetTextLineHeight() + 4f * scale;
            var pillMin = new Vector2(end.X - pillWidth - 6f * scale, pos.Y + MathF.Round((rowHeight - pillHeight) * 0.5f));
            var badgeColor = PluginUi.ToneColor(badgeTone);
            var fill = badgeColor with { W = PluginUi.IsLightTheme ? 0.15f : 0.18f };
            drawList.AddRectFilled(
                pillMin,
                new Vector2(pillMin.X + pillWidth, pillMin.Y + pillHeight),
                ImGui.GetColorU32(fill),
                pillHeight * 0.5f);
            var numSize = ImGui.CalcTextSize(badgeText);
            drawList.AddText(
                new Vector2(
                    pillMin.X + MathF.Round((pillWidth - numSize.X) * 0.5f),
                    pillMin.Y + MathF.Round((pillHeight - numSize.Y) * 0.5f)),
                ImGui.GetColorU32(badgeColor),
                badgeText);
        }
    }

    private void DrawSidebarFooter(float scale)
    {
        ImGui.Dummy(new Vector2(0f, 10f * scale));
        var drawList = ImGui.GetWindowDrawList();
        var start = ImGui.GetCursorScreenPos();
        drawList.AddLine(
            start,
            new Vector2(start.X + ImGui.GetContentRegionAvail().X, start.Y),
            ImGui.GetColorU32(PluginUi.SubtleDividerColor),
            1f);
        ImGui.Dummy(new Vector2(0f, 6f * scale));

        var enabledTotal = CountTotalEnabledFeatures();
        ImGui.SetCursorPosX(ImGui.GetCursorPosX() + 4f * scale);
        ImGui.TextColored(
            enabledTotal > 0 ? PluginUi.SuccessColor : PluginUi.SecondaryTextColor,
            $"已启用 {enabledTotal} 项功能");
        ImGui.SetCursorPosX(ImGui.GetCursorPosX() + 4f * scale);
        ImGui.TextColored(PluginUi.SecondaryTextColor, "所有修改均自动保存");
    }
}
