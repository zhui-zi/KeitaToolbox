using System;
using System.Collections.Generic;
using System.Numerics;

namespace KeitaToolbox;

internal readonly record struct FloatingDockPreset(string WindowName, string DisplayName);

internal readonly record struct FloatingDockSlotInput(
    string Key,
    string DisplayName,
    Vector2 WindowSize);

internal readonly record struct FloatingDockSlotLayout(
    string Key,
    string DisplayName,
    Vector2 TileMin,
    Vector2 TileMax,
    Vector2 WindowPos,
    Vector2 WindowSize,
    Vector2 LabelCenter);

internal sealed class FloatingDockTrayLayout
{
    public FloatingDockTrayLayout(
        Vector2 trayPos,
        Vector2 traySize,
        float headerHeight,
        IReadOnlyList<FloatingDockSlotLayout> slots)
    {
        TrayPos = trayPos;
        TraySize = traySize;
        HeaderHeight = headerHeight;
        Slots = slots;
    }

    public Vector2 TrayPos { get; }
    public Vector2 TraySize { get; }
    public float HeaderHeight { get; }
    public IReadOnlyList<FloatingDockSlotLayout> Slots { get; }
}

internal static class FloatingDockPolicy
{
    internal const string TrayWindowName = "悬浮窗收纳###KeitaToolboxFloatingDockTray";
    internal const string FloatingButtonWindowName = "Keita 工具箱悬浮按钮###KeitaToolboxFloatingButton";
    private const string AeAssistDock = "AEAssist4###MainWindowDock";
    private const string AeAssistShortcut = "AEAssistShortcut";

    internal static readonly FloatingDockPreset[] BuiltInPresets =
    [
        new(FloatingButtonWindowName, "Keita 工具箱"),
        new("ACT Launcher###DalamudActCompatLauncher", "DalamudACT"),
        new("KodakkuAssistShortcut", "KodakkuAssist"),
        new(AeAssistDock, "AEAssist"),
        new("FastTeleportPanel-SmallIcon", "快捷传送"),
    ];

    private static readonly string[] IgnoredExactWindowNames =
    [
        "Debug##Default",
        "gizmo",
        "Display",
        "TitleScreenMenuOverlay",
    ];

    private static readonly string[] IgnoredPrefixes =
    [
        "##Tooltip_",
        "##Combo_",
        "##Popup_",
        "###Popup_",
        "##NotifyMainWindow",
        "Umbra:",
        "PctWindow#",
        "KodakkuAssistImguiDrawWindow",
    ];

    private static readonly string[] IgnoredStableIds =
    [
        "###KeitaToolboxMain",
        "###KeitaToolboxDisclaimer",
        "###KeitaToolboxFloatingDockTray",
        "###KeitaToolboxVerificationDiscord",
    ];

    internal static string NormalizeWindowPattern(string? pattern) =>
        pattern?.Trim() ?? string.Empty;

    internal static string ExtractStableId(string? windowName)
    {
        if (string.IsNullOrEmpty(windowName))
            return string.Empty;

        var index = windowName.IndexOf("###", StringComparison.Ordinal);
        return index >= 0 ? windowName[index..] : string.Empty;
    }

    // MainWindowDock is not unique to AEAssist. Match both versions by full name.
    private static (string? Alias, string StableId) GetAlternateMatches(string pattern) =>
        pattern switch
        {
            AeAssistDock => (AeAssistShortcut, string.Empty),
            AeAssistShortcut => (AeAssistDock, string.Empty),
            _ => (null, ExtractStableId(pattern)),
        };

    internal static IEnumerable<(FloatingDockEntry Entry, string Key, string StableId)> GetWindowRules(
        List<FloatingDockEntry> entries)
    {
        foreach (var entry in entries)
        {
            var key = NormalizeWindowPattern(entry.WindowName);
            if (!entry.Enabled || key.Length == 0)
                continue;

            var (alias, stableId) = GetAlternateMatches(key);
            yield return (entry, key, stableId);

            // An explicit entry owns its window even when disabled.
            if (alias != null && !entries.Exists(other => NormalizeWindowPattern(other.WindowName) == alias))
                yield return (entry, alias, string.Empty);
        }
    }

    internal static bool MatchesWindow(string? pattern, string? actualWindowName)
    {
        var normalizedPattern = NormalizeWindowPattern(pattern);
        if (normalizedPattern.Length == 0 || string.IsNullOrEmpty(actualWindowName))
            return false;

        if (string.Equals(normalizedPattern, actualWindowName, StringComparison.Ordinal))
            return true;

        var (alias, patternStableId) = GetAlternateMatches(normalizedPattern);
        if (alias != null)
            return string.Equals(alias, actualWindowName, StringComparison.Ordinal);

        if (patternStableId.Length > 3)
        {
            var actualStableId = ExtractStableId(actualWindowName);
            if (actualStableId.Length > 3 &&
                string.Equals(patternStableId, actualStableId, StringComparison.Ordinal))
            {
                return true;
            }
        }

        return false;
    }

    internal static bool IsIgnoredCandidateWindow(string? windowName)
    {
        if (string.IsNullOrWhiteSpace(windowName))
            return true;

        foreach (var exact in IgnoredExactWindowNames)
        {
            if (string.Equals(windowName, exact, StringComparison.Ordinal))
                return true;
        }

        foreach (var prefix in IgnoredPrefixes)
        {
            if (windowName.StartsWith(prefix, StringComparison.Ordinal))
                return true;
        }

        var stableId = ExtractStableId(windowName);
        if (stableId.Length > 0)
        {
            foreach (var ignoredId in IgnoredStableIds)
            {
                if (string.Equals(stableId, ignoredId, StringComparison.Ordinal))
                    return true;
            }
        }

        return false;
    }

    internal static bool IsLikelyFloatingButton(
        string? windowName,
        Vector2 size,
        Vector2 viewportSize,
        bool hasParent,
        bool isNoInputs,
        bool isPopupOrTooltip)
    {
        if (hasParent || isNoInputs || isPopupOrTooltip || IsIgnoredCandidateWindow(windowName))
            return false;

        if (size.X < 16f || size.Y < 16f)
            return false;

        if (viewportSize.X > 0f && size.X >= viewportSize.X * 0.5f)
            return false;

        if (viewportSize.Y > 0f && size.Y >= viewportSize.Y * 0.5f)
            return false;

        return size.X <= 260f && size.Y <= 260f;
    }

    internal static string SuggestDisplayName(string? windowName)
    {
        var normalized = NormalizeWindowPattern(windowName);
        if (normalized.Length == 0)
            return "未命名";

        foreach (var preset in BuiltInPresets)
        {
            if (MatchesWindow(preset.WindowName, normalized))
                return preset.DisplayName;
        }

        var tripleHash = normalized.IndexOf("###", StringComparison.Ordinal);
        if (tripleHash > 0)
            return normalized[..tripleHash].Trim();
        if (tripleHash == 0 && normalized.Length > 3)
            return normalized[3..].Trim();

        var doubleHash = normalized.IndexOf("##", StringComparison.Ordinal);
        if (doubleHash > 0)
            return normalized[..doubleHash].Trim();
        if (doubleHash == 0 && normalized.Length > 2)
            return normalized[2..].Trim();

        return normalized;
    }

    internal static FloatingDockTrayLayout ComputeTrayLayout(
        Vector2 anchorMin,
        Vector2 anchorMax,
        Vector2 viewportPos,
        Vector2 viewportSize,
        IReadOnlyList<FloatingDockSlotInput> items,
        int maxColumns,
        bool showLabels,
        float uiScale)
    {
        var scale = Math.Clamp(uiScale, 0.75f, 2.5f);
        var columnsLimit = Math.Clamp(maxColumns, 1, 12);
        var outerPad = MathF.Round(10f * scale);
        var headerHeight = MathF.Round(28f * scale);
        var headerGap = MathF.Round(8f * scale);
        var slotGap = MathF.Round(8f * scale);
        var tileInnerPad = MathF.Round(6f * scale);
        var labelHeight = showLabels ? MathF.Round(20f * scale) : 0f;
        var minTileEdge = MathF.Round(56f * scale);
        var maxUniformEdge = MathF.Round(140f * scale);
        var minTrayWidth = MathF.Round(220f * scale);

        if (items.Count == 0)
        {
            var emptySize = new Vector2(
                MathF.Round(280f * scale),
                headerHeight + headerGap + MathF.Round(76f * scale) + outerPad * 2f);
            var emptyPos = ResolveTrayOrigin(anchorMin, anchorMax, viewportPos, viewportSize, emptySize, scale);
            return new FloatingDockTrayLayout(emptyPos, emptySize, headerHeight, []);
        }

        var sanitizedSizes = new Vector2[items.Count];
        var uniformSquare = minTileEdge;
        for (var i = 0; i < items.Count; i++)
        {
            var w = Math.Clamp(items[i].WindowSize.X, 24f, 480f);
            var h = Math.Clamp(items[i].WindowSize.Y, 24f, 480f);
            sanitizedSizes[i] = new Vector2(w, h);
            if (w <= maxUniformEdge && h <= maxUniformEdge)
                uniformSquare = MathF.Max(uniformSquare, MathF.Max(w, h));
        }

        var rowCount = (items.Count + columnsLimit - 1) / columnsLimit;
        var rowHeights = new float[rowCount];
        var rowWidths = new float[rowCount];
        var tileWidths = new float[items.Count];
        var tileIconHeights = new float[items.Count];

        for (var i = 0; i < items.Count; i++)
        {
            var row = i / columnsLimit;
            var iconW = MathF.Max(uniformSquare, sanitizedSizes[i].X);
            var iconH = MathF.Max(uniformSquare, sanitizedSizes[i].Y);
            var tileW = MathF.Round(iconW + tileInnerPad * 2f);
            var tileH = MathF.Round(iconH + tileInnerPad * 2f + labelHeight);
            tileWidths[i] = tileW;
            tileIconHeights[i] = iconH;

            if (rowWidths[row] > 0f)
                rowWidths[row] += slotGap;
            rowWidths[row] += tileW;
            rowHeights[row] = MathF.Max(rowHeights[row], tileH);
        }

        var contentWidth = 0f;
        for (var r = 0; r < rowCount; r++)
            contentWidth = MathF.Max(contentWidth, rowWidths[r]);

        var contentHeight = 0f;
        for (var r = 0; r < rowCount; r++)
        {
            if (r > 0)
                contentHeight += slotGap;
            contentHeight += rowHeights[r];
        }

        var traySize = new Vector2(
            MathF.Max(minTrayWidth, contentWidth + outerPad * 2f),
            outerPad + headerHeight + headerGap + contentHeight + outerPad);
        var trayPos = ResolveTrayOrigin(anchorMin, anchorMax, viewportPos, viewportSize, traySize, scale);

        var slots = new List<FloatingDockSlotLayout>(items.Count);
        var currentY = trayPos.Y + outerPad + headerHeight + headerGap;
        for (var r = 0; r < rowCount; r++)
        {
            var startIdx = r * columnsLimit;
            var endIdx = Math.Min(items.Count, startIdx + columnsLimit);
            var rowStartX = trayPos.X + MathF.Round((traySize.X - rowWidths[r]) * 0.5f);
            var currentX = rowStartX;

            for (var i = startIdx; i < endIdx; i++)
            {
                var tileW = tileWidths[i];
                var tileH = rowHeights[r];
                var tileMin = new Vector2(currentX, currentY);
                var tileMax = new Vector2(currentX + tileW, currentY + tileH);

                var iconAreaHeight = tileH - labelHeight;
                var winSize = sanitizedSizes[i];
                var winPos = new Vector2(
                    MathF.Round(tileMin.X + (tileW - winSize.X) * 0.5f),
                    MathF.Round(tileMin.Y + (iconAreaHeight - winSize.Y) * 0.5f));
                var labelCenter = new Vector2(
                    tileMin.X + tileW * 0.5f,
                    tileMax.Y - labelHeight * 0.5f);

                slots.Add(new FloatingDockSlotLayout(
                    items[i].Key,
                    items[i].DisplayName,
                    tileMin,
                    tileMax,
                    winPos,
                    winSize,
                    labelCenter));

                currentX += tileW + slotGap;
            }

            currentY += rowHeights[r] + slotGap;
        }

        return new FloatingDockTrayLayout(trayPos, traySize, headerHeight, slots);
    }

    internal static Vector2 ResolveTrayOrigin(
        Vector2 anchorMin,
        Vector2 anchorMax,
        Vector2 viewportPos,
        Vector2 viewportSize,
        Vector2 traySize,
        float scale)
    {
        var margin = MathF.Round(8f * scale);
        var gap = MathF.Round(6f * scale);
        var hasValidViewport = viewportSize.X > 1f && viewportSize.Y > 1f;
        var hasValidAnchor = anchorMax.X > anchorMin.X || anchorMax.Y > anchorMin.Y;

        Vector2 pos;
        if (!hasValidAnchor)
        {
            pos = hasValidViewport
                ? new Vector2(
                    viewportPos.X + (viewportSize.X - traySize.X) * 0.5f,
                    viewportPos.Y + MathF.Round(48f * scale))
                : new Vector2(100f, 48f);
        }
        else
        {
            var anchorCenterX = (anchorMin.X + anchorMax.X) * 0.5f;
            var anchorCenterY = (anchorMin.Y + anchorMax.Y) * 0.5f;
            var openAbove = hasValidViewport &&
                            anchorCenterY > viewportPos.Y + viewportSize.Y * 0.5f;

            var x = anchorCenterX - traySize.X * 0.5f;
            var y = openAbove
                ? anchorMin.Y - gap - traySize.Y
                : anchorMax.Y + gap;
            pos = new Vector2(x, y);
        }

        if (!hasValidViewport)
            return new Vector2(MathF.Round(pos.X), MathF.Round(pos.Y));

        var minX = viewportPos.X + margin;
        var maxX = MathF.Max(minX, viewportPos.X + viewportSize.X - traySize.X - margin);
        var minY = viewportPos.Y + margin;
        var maxY = MathF.Max(minY, viewportPos.Y + viewportSize.Y - traySize.Y - margin);
        return new Vector2(
            MathF.Round(Math.Clamp(pos.X, minX, maxX)),
            MathF.Round(Math.Clamp(pos.Y, minY, maxY)));
    }

    internal static bool IsPointInsideRect(Vector2 point, Vector2 min, Vector2 max, float padding = 0f) =>
        point.X >= min.X - padding &&
        point.X <= max.X + padding &&
        point.Y >= min.Y - padding &&
        point.Y <= max.Y + padding;
}
