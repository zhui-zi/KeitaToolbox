using System;
using System.Collections.Generic;
using System.Numerics;
using Dalamud.Bindings.ImGui;
using Dalamud.Interface.Utility;

namespace KeitaToolbox;

internal enum StatusTone
{
    Neutral,
    Info,
    Success,
    Warning,
    Danger,
}

internal static class PluginUi
{
    private static readonly Dictionary<string, bool> CardOpenStates = new(StringComparer.Ordinal);
    private static readonly Dictionary<string, long> CopiedCommandUntil = new(StringComparer.Ordinal);

    private static string? pendingRevealCardId;
    private static string? highlightedCardId;
    private static long highlightCardUntilMs;
    private static float currentRightInset;

    internal static float Scale => MathF.Max(1f, ImGuiHelpers.GlobalScale);
    internal static float CardPaddingX => MathF.Round(12f * Scale);
    internal static float CurrentRightInset => currentRightInset;
    internal static float StandardFieldWidth => MathF.Round(240f * Scale);
    internal static float CompactFieldWidth => MathF.Round(160f * Scale);

    internal static bool IsLightTheme
    {
        get
        {
            var bg = ImGui.GetStyle().Colors[(int)ImGuiCol.WindowBg];
            return (0.299f * bg.X) + (0.587f * bg.Y) + (0.114f * bg.Z) > 0.55f;
        }
    }

    internal static Vector4 AccentColor
    {
        get
        {
            var style = ImGui.GetStyle();
            var baseColor = style.Colors[(int)ImGuiCol.TabActive];
            if (baseColor.W < 0.2f)
                baseColor = style.Colors[(int)ImGuiCol.HeaderActive];

            if (IsLightTheme)
            {
                var maxChannel = MathF.Max(baseColor.X, MathF.Max(baseColor.Y, baseColor.Z));
                if (maxChannel > 0.72f)
                {
                    var darken = maxChannel - 0.55f;
                    return new Vector4(
                        Math.Clamp(baseColor.X - darken, 0f, 1f),
                        Math.Clamp(baseColor.Y - darken, 0f, 1f),
                        Math.Clamp(baseColor.Z - darken, 0f, 1f),
                        1f);
                }

                return baseColor with { W = 1f };
            }

            // Lift dark theme accents slightly so indicator bars and highlights remain crisp.
            var lift = MathF.Max(0f, 0.65f - MathF.Max(baseColor.X, MathF.Max(baseColor.Y, baseColor.Z)));
            return new Vector4(
                Math.Clamp(baseColor.X + lift, 0f, 1f),
                Math.Clamp(baseColor.Y + lift, 0f, 1f),
                Math.Clamp(baseColor.Z + lift, 0f, 1f),
                1f);
        }
    }

    internal static Vector4 PrimaryTextColor => ImGui.GetStyle().Colors[(int)ImGuiCol.Text];

    internal static Vector4 SecondaryTextColor
    {
        get
        {
            var style = ImGui.GetStyle();
            var primary = style.Colors[(int)ImGuiCol.Text];
            var disabled = style.Colors[(int)ImGuiCol.TextDisabled];
            return Vector4.Lerp(primary, disabled, 0.45f) with { W = MathF.Max(0.76f, primary.W * 0.80f) };
        }
    }

    internal static Vector4 SuccessColor => IsLightTheme
        ? new Vector4(0.12f, 0.58f, 0.28f, 1f)
        : new Vector4(0.42f, 0.88f, 0.56f, 1f);

    internal static Vector4 WarningColor => IsLightTheme
        ? new Vector4(0.76f, 0.45f, 0.05f, 1f)
        : new Vector4(0.98f, 0.74f, 0.30f, 1f);

    internal static Vector4 DangerColor => IsLightTheme
        ? new Vector4(0.78f, 0.18f, 0.18f, 1f)
        : new Vector4(0.98f, 0.42f, 0.40f, 1f);

    internal static Vector4 InfoColor => IsLightTheme
        ? new Vector4(0.10f, 0.48f, 0.78f, 1f)
        : new Vector4(0.42f, 0.82f, 1.00f, 1f);

    internal static Vector4 SubtleHoverColor => PrimaryTextColor with { W = IsLightTheme ? 0.08f : 0.07f };
    internal static Vector4 SubtleDividerColor => PrimaryTextColor with { W = IsLightTheme ? 0.14f : 0.10f };
    internal static Vector4 CardHeaderBgColor => PrimaryTextColor with { W = IsLightTheme ? 0.055f : 0.045f };
    internal static Vector4 CardHeaderOpenBgColor => PrimaryTextColor with { W = IsLightTheme ? 0.085f : 0.070f };
    internal static Vector4 CardBorderColor => PrimaryTextColor with { W = IsLightTheme ? 0.16f : 0.11f };

    internal static Vector4 ToneColor(StatusTone tone) => tone switch
    {
        StatusTone.Info => InfoColor,
        StatusTone.Success => SuccessColor,
        StatusTone.Warning => WarningColor,
        StatusTone.Danger => DangerColor,
        _ => SecondaryTextColor,
    };

    internal static void RequestCardReveal(string? cardId)
    {
        if (string.IsNullOrWhiteSpace(cardId))
            return;

        pendingRevealCardId = cardId;
        highlightedCardId = cardId;
        highlightCardUntilMs = Environment.TickCount64 + 1800;
        CardOpenStates[cardId] = true;
    }

    internal static void ClearRevealHighlight()
    {
        pendingRevealCardId = null;
        highlightedCardId = null;
        highlightCardUntilMs = 0;
    }

    internal static FeatureCardScope BeginFeatureCard(
        string id,
        string title,
        string? subtitle = null,
        bool? enabled = null,
        string? badgeText = null,
        StatusTone? badgeTone = null,
        bool defaultOpen = false)
    {
        var scale = Scale;
        var revealNow = string.Equals(pendingRevealCardId, id, StringComparison.Ordinal);
        if (revealNow)
            pendingRevealCardId = null;

        if (!CardOpenStates.TryGetValue(id, out var isOpen))
        {
            isOpen = defaultOpen || enabled == true;
            CardOpenStates[id] = isOpen;
        }

        if (revealNow)
        {
            isOpen = true;
            CardOpenStates[id] = true;
        }

        var highlighted = string.Equals(highlightedCardId, id, StringComparison.Ordinal) &&
                          Environment.TickCount64 < highlightCardUntilMs;

        var availWidth = MathF.Max(120f * scale, ImGui.GetContentRegionAvail().X);
        var headerHeight = MathF.Round(ImGui.GetFrameHeight() + 10f * scale);
        var headerMin = ImGui.GetCursorScreenPos();
        var headerMax = new Vector2(headerMin.X + availWidth, headerMin.Y + headerHeight);

        if (ImGui.InvisibleButton($"###CardHeader_{id}", new Vector2(availWidth, headerHeight)))
        {
            isOpen = !isOpen;
            CardOpenStates[id] = isOpen;
        }

        if (revealNow)
            ImGui.SetScrollHereY(0.12f);

        var hovered = ImGui.IsItemHovered();
        var drawList = ImGui.GetWindowDrawList();
        var accent = AccentColor;
        var rounding = 6f * scale;
        var headerCorners = isOpen ? ImDrawFlags.RoundCornersTop : ImDrawFlags.RoundCornersAll;

        var bgColor = highlighted
            ? accent with { W = IsLightTheme ? 0.22f : 0.20f }
            : hovered
                ? (isOpen ? CardHeaderOpenBgColor : SubtleHoverColor) with { W = (isOpen ? 0.105f : 0.085f) }
                : (isOpen ? CardHeaderOpenBgColor : CardHeaderBgColor);

        drawList.AddRectFilled(headerMin, headerMax, ImGui.GetColorU32(bgColor), rounding, headerCorners);

        if (enabled == true || highlighted)
        {
            var barColor = highlighted ? accent : SuccessColor;
            var barWidth = 3f * scale;
            drawList.AddRectFilled(
                new Vector2(headerMin.X + 1f, headerMin.Y + 4f * scale),
                new Vector2(headerMin.X + 1f + barWidth, headerMax.Y - 4f * scale),
                ImGui.GetColorU32(barColor),
                1.5f * scale);
        }

        if (isOpen)
        {
            drawList.AddLine(
                new Vector2(headerMin.X + 1f, headerMax.Y),
                new Vector2(headerMax.X - 1f, headerMax.Y),
                ImGui.GetColorU32(SubtleDividerColor),
                1f);
        }
        else
        {
            drawList.AddRect(
                headerMin,
                headerMax,
                ImGui.GetColorU32(highlighted ? accent with { W = 0.70f } : CardBorderColor),
                rounding,
                ImDrawFlags.RoundCornersAll,
                highlighted ? 1.5f : 1f);
        }

        // Vector chevron (zero font-glyph dependency).
        var centerY = headerMin.Y + headerHeight * 0.5f;
        var chevronX = headerMin.X + 13f * scale;
        var chevronColor = ImGui.GetColorU32(hovered ? PrimaryTextColor : SecondaryTextColor);
        var r = 3.6f * scale;
        if (isOpen)
        {
            drawList.AddTriangleFilled(
                new Vector2(chevronX - r, centerY - r * 0.55f),
                new Vector2(chevronX + r, centerY - r * 0.55f),
                new Vector2(chevronX, centerY + r * 0.75f),
                chevronColor);
        }
        else
        {
            drawList.AddTriangleFilled(
                new Vector2(chevronX - r * 0.55f, centerY - r),
                new Vector2(chevronX + r * 0.75f, centerY),
                new Vector2(chevronX - r * 0.55f, centerY + r),
                chevronColor);
        }

        var contentX = headerMin.X + 25f * scale;

        // Status dot for toggleable cards.
        if (enabled.HasValue)
        {
            var dotCenter = new Vector2(contentX + 3.5f * scale, centerY);
            if (enabled.Value)
                drawList.AddCircleFilled(dotCenter, 3.3f * scale, ImGui.GetColorU32(SuccessColor));
            else
                drawList.AddCircle(dotCenter, 3.2f * scale, ImGui.GetColorU32(SecondaryTextColor with { W = 0.55f }), 12, 1.3f);

            contentX += 14f * scale;
        }

        // Resolve right-aligned status pill badge.
        var resolvedBadge = badgeText;
        var resolvedTone = badgeTone ?? StatusTone.Neutral;
        if (resolvedBadge == null && enabled.HasValue)
        {
            resolvedBadge = enabled.Value ? "已启用" : "未启用";
            resolvedTone = enabled.Value ? StatusTone.Success : StatusTone.Neutral;
        }

        var rightLimitX = headerMax.X - 10f * scale;
        var titleSize = ImGui.CalcTextSize(title);
        var badgeTextWidth = rightLimitX - contentX - titleSize.X - 24f * scale;
        if (!string.IsNullOrEmpty(resolvedBadge) && badgeTextWidth >= ImGui.GetTextLineHeight())
        {
            resolvedBadge = TruncateToWidth(resolvedBadge, badgeTextWidth);
            var pillWidth = MeasurePillWidth(resolvedBadge, scale);
            var pillMin = new Vector2(rightLimitX - pillWidth, headerMin.Y + MathF.Round((headerHeight - (ImGui.GetTextLineHeight() + 6f * scale)) * 0.5f));
            DrawPillAt(drawList, pillMin, resolvedBadge, resolvedTone, scale);
            rightLimitX = pillMin.X - 10f * scale;
        }

        var titlePos = new Vector2(contentX, headerMin.Y + MathF.Round((headerHeight - titleSize.Y) * 0.5f));
        var titleColor = isOpen || enabled == true || hovered ? PrimaryTextColor : Vector4.Lerp(PrimaryTextColor, SecondaryTextColor, 0.15f);
        drawList.AddText(titlePos, ImGui.GetColorU32(titleColor), title);

        if (!string.IsNullOrWhiteSpace(subtitle))
        {
            var subtitleX = titlePos.X + titleSize.X + 10f * scale;
            var availableSubWidth = rightLimitX - subtitleX;
            if (availableSubWidth > 60f * scale)
            {
                var truncated = TruncateToWidth(subtitle, availableSubWidth);
                var subPos = new Vector2(subtitleX, titlePos.Y);
                drawList.AddText(subPos, ImGui.GetColorU32(SecondaryTextColor), truncated);
            }
        }

        if (!isOpen)
            return new FeatureCardScope(false, id, headerMin, headerMax, enabled == true, highlighted, 0f, scale);

        var padX = CardPaddingX;
        var prevInset = currentRightInset;
        currentRightInset = prevInset + padX;

        // Place body flush under header bar.
        ImGui.SetCursorScreenPos(new Vector2(headerMin.X, headerMax.Y));
        ImGui.BeginGroup();
        ImGui.Indent(padX);
        var wrapLocalX = ImGui.GetCursorPosX() + ImGui.GetContentRegionAvail().X - padX;
        ImGui.PushTextWrapPos(MathF.Max(ImGui.GetCursorPosX() + 60f * scale, wrapLocalX));
        var defaultItemWidth = Math.Clamp((availWidth - padX * 2f) * 0.44f, 150f * scale, 290f * scale);
        ImGui.PushItemWidth(defaultItemWidth);
        ImGui.Dummy(new Vector2(0f, 3f * scale));

        return new FeatureCardScope(true, id, headerMin, headerMax, enabled == true, highlighted, prevInset, scale);
    }

    internal static void DrawSectionHeader(string title, string? hint = null)
    {
        var scale = Scale;
        ImGui.Dummy(new Vector2(0f, 3f * scale));
        var top = ImGui.GetCursorScreenPos();
        var draw = ImGui.GetWindowDrawList();
        var availWidth = MathF.Max(40f, ImGui.GetContentRegionAvail().X - currentRightInset);
        var textHeight = ImGui.GetTextLineHeight();
        var accent = AccentColor;
        var accentU32 = ImGui.GetColorU32(accent);

        draw.AddRectFilled(
            new Vector2(top.X, top.Y + 1f * scale),
            new Vector2(top.X + 3f * scale, top.Y + textHeight - 1f * scale),
            accentU32,
            1.5f * scale);

        var textPos = new Vector2(top.X + 9f * scale, top.Y);
        draw.AddText(textPos, accentU32, title);

        var lineStart = textPos.X + ImGui.CalcTextSize(title).X + 10f * scale;
        var lineEnd = top.X + availWidth;
        if (lineEnd > lineStart + 12f * scale)
        {
            var lineY = top.Y + textHeight * 0.5f;
            draw.AddLine(
                new Vector2(lineStart, lineY),
                new Vector2(lineEnd, lineY),
                ImGui.GetColorU32(SubtleDividerColor),
                1f);
        }

        ImGui.Dummy(new Vector2(0f, textHeight + 5f * scale));
        if (!string.IsNullOrWhiteSpace(hint))
            Plugin.DrawDisabledWrapped(hint);
    }

    internal static void DrawStatusBanner(StatusTone tone, string message)
    {
        if (string.IsNullOrWhiteSpace(message))
            return;

        var scale = Scale;
        var color = ToneColor(tone);
        var availWidth = MathF.Max(100f * scale, ImGui.GetContentRegionAvail().X - currentRightInset);
        var padX = 11f * scale;
        var padY = 7f * scale;
        var barWidth = 3f * scale;
        var textWrapWidth = MathF.Max(60f * scale, availWidth - padX * 2f - barWidth - 4f * scale);
        var textSize = ImGui.CalcTextSize(message, false, textWrapWidth);
        var bannerHeight = textSize.Y + padY * 2f;

        var min = ImGui.GetCursorScreenPos();
        var max = new Vector2(min.X + availWidth, min.Y + bannerHeight);
        var draw = ImGui.GetWindowDrawList();
        var rounding = 5f * scale;

        var bgAlpha = IsLightTheme ? 0.12f : 0.11f;
        draw.AddRectFilled(min, max, ImGui.GetColorU32(color with { W = bgAlpha }), rounding);
        draw.AddRect(min, max, ImGui.GetColorU32(color with { W = 0.28f }), rounding, ImDrawFlags.None, 1f);
        draw.AddRectFilled(
            new Vector2(min.X + 1f, min.Y + 3f * scale),
            new Vector2(min.X + 1f + barWidth, max.Y - 3f * scale),
            ImGui.GetColorU32(color),
            1.5f * scale);

        var textPos = new Vector2(min.X + barWidth + padX, min.Y + padY);
        var textColor = tone == StatusTone.Neutral ? SecondaryTextColor : Vector4.Lerp(color, PrimaryTextColor, 0.20f);
        draw.AddText(ImGui.GetFont(), ImGui.GetFontSize(), textPos, ImGui.GetColorU32(textColor), message, textWrapWidth);

        ImGui.Dummy(new Vector2(availWidth, bannerHeight + 2f * scale));
    }

    internal static void DrawCommandPills(params string[] commands)
    {
        if (commands.Length == 0)
            return;

        var scale = Scale;
        var now = Environment.TickCount64;
        var availRight = ImGui.GetCursorScreenPos().X + MathF.Max(80f * scale, ImGui.GetContentRegionAvail().X - currentRightInset);
        var startScreenX = ImGui.GetCursorScreenPos().X;

        ImGui.PushStyleVar(ImGuiStyleVar.FrameRounding, 4f * scale);
        ImGui.PushStyleVar(ImGuiStyleVar.FramePadding, new Vector2(7f * scale, 2.5f * scale));
        ImGui.PushStyleColor(ImGuiCol.Button, PrimaryTextColor with { W = IsLightTheme ? 0.08f : 0.075f });
        ImGui.PushStyleColor(ImGuiCol.ButtonHovered, AccentColor with { W = 0.22f });
        ImGui.PushStyleColor(ImGuiCol.ButtonActive, AccentColor with { W = 0.34f });

        try
        {
            ImGui.AlignTextToFramePadding();
            ImGui.TextColored(SecondaryTextColor, "命令");

            var sameLine = true;
            for (var i = 0; i < commands.Length; i++)
            {
                var raw = commands[i];
                if (string.IsNullOrWhiteSpace(raw))
                    continue;

                var copyTarget = SettingsNavigationPolicy.ExtractExecutableCommand(raw);
                var copied = CopiedCommandUntil.TryGetValue(copyTarget, out var until) && now < until;
                var display = copied ? $"{raw} [已复制]" : raw;
                var chipWidth = ImGui.CalcTextSize(display).X + 14f * scale;

                if (sameLine)
                {
                    ImGui.SameLine(0f, 6f * scale);
                    if (ImGui.GetCursorScreenPos().X + chipWidth > availRight && ImGui.GetCursorScreenPos().X > startScreenX + 50f * scale)
                        ImGui.NewLine();
                }

                if (copied)
                    ImGui.PushStyleColor(ImGuiCol.Text, SuccessColor);

                if (ImGui.SmallButton($"{display}###CmdChip_{i}_{raw}"))
                {
                    ImGui.SetClipboardText(copyTarget);
                    CopiedCommandUntil[copyTarget] = now + 1500;
                }

                if (copied)
                    ImGui.PopStyleColor();

                if (ImGui.IsItemHovered())
                    ImGui.SetTooltip(copied ? $"已复制：{copyTarget}" : $"点击复制：{copyTarget}");

                sameLine = true;
            }
        }
        finally
        {
            ImGui.PopStyleColor(3);
            ImGui.PopStyleVar(2);
        }

        ImGui.Dummy(new Vector2(0f, 2f * scale));
    }

    internal static float MeasurePillWidth(string text, float scale) =>
        ImGui.CalcTextSize(text).X + 14f * scale;

    internal static void DrawPillAt(
        ImDrawListPtr drawList,
        Vector2 min,
        string text,
        StatusTone tone,
        float scale)
    {
        var textSize = ImGui.CalcTextSize(text);
        var padX = 7f * scale;
        var padY = 3f * scale;
        var max = new Vector2(min.X + textSize.X + padX * 2f, min.Y + textSize.Y + padY * 2f);
        var rounding = (max.Y - min.Y) * 0.5f;

        var color = ToneColor(tone);
        var fillAlpha = tone == StatusTone.Neutral
            ? (IsLightTheme ? 0.10f : 0.11f)
            : (IsLightTheme ? 0.16f : 0.18f);
        drawList.AddRectFilled(min, max, ImGui.GetColorU32(color with { W = fillAlpha }), rounding);
        drawList.AddText(
            new Vector2(min.X + padX, min.Y + padY),
            ImGui.GetColorU32(tone == StatusTone.Neutral ? SecondaryTextColor : color),
            text);
    }

    internal static void DrawInlinePill(string text, StatusTone tone)
    {
        var scale = Scale;
        var textSize = ImGui.CalcTextSize(text);
        var width = textSize.X + 14f * scale;
        var height = textSize.Y + 6f * scale;
        var pos = ImGui.GetCursorScreenPos();
        DrawPillAt(ImGui.GetWindowDrawList(), pos, text, tone, scale);
        ImGui.Dummy(new Vector2(width, height));
    }

    internal static string TruncateToWidth(string text, float maxWidth)
    {
        if (string.IsNullOrEmpty(text) || ImGui.CalcTextSize(text).X <= maxWidth)
            return text;

        const string ellipsis = "…";
        var ellipsisWidth = ImGui.CalcTextSize(ellipsis).X;
        if (maxWidth <= ellipsisWidth)
            return ellipsis;

        var low = 0;
        var high = text.Length;
        while (low < high)
        {
            var mid = (low + high + 1) / 2;
            if (ImGui.CalcTextSize(text[..mid]).X + ellipsisWidth <= maxWidth)
                low = mid;
            else
                high = mid - 1;
        }

        return low <= 0 ? ellipsis : text[..low] + ellipsis;
    }

    internal readonly struct FeatureCardScope : IDisposable
    {
        private readonly string id;
        private readonly Vector2 headerMin;
        private readonly Vector2 headerMax;
        private readonly bool active;
        private readonly bool highlighted;
        private readonly float previousInset;
        private readonly float scale;

        public bool IsOpen { get; }

        public FeatureCardScope(
            bool isOpen,
            string id,
            Vector2 headerMin,
            Vector2 headerMax,
            bool active,
            bool highlighted,
            float previousInset,
            float scale)
        {
            IsOpen = isOpen;
            this.id = id;
            this.headerMin = headerMin;
            this.headerMax = headerMax;
            this.active = active;
            this.highlighted = highlighted;
            this.previousInset = previousInset;
            this.scale = scale;
        }

        public void Dispose()
        {
            if (IsOpen)
            {
                ImGui.Dummy(new Vector2(0f, 3f * scale));
                ImGui.PopItemWidth();
                ImGui.PopTextWrapPos();
                ImGui.Unindent(CardPaddingX);
                ImGui.EndGroup();
                currentRightInset = previousInset;

                var bodyMaxY = MathF.Max(headerMax.Y + 6f * scale, ImGui.GetItemRectMax().Y);
                var cardMax = new Vector2(headerMax.X, bodyMaxY);
                var drawList = ImGui.GetWindowDrawList();
                var rounding = 6f * scale;
                var borderColor = highlighted
                    ? AccentColor with { W = 0.72f }
                    : active
                        ? SuccessColor with { W = IsLightTheme ? 0.42f : 0.32f }
                        : CardBorderColor;

                drawList.AddRect(
                    headerMin,
                    cardMax,
                    ImGui.GetColorU32(borderColor),
                    rounding,
                    ImDrawFlags.RoundCornersAll,
                    highlighted ? 1.5f : 1f);
            }
        }
    }
}
