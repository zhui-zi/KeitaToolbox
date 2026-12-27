using System;
using System.Collections.Generic;
using System.Numerics;

namespace KeitaToolbox;

internal enum WindowBlurPreset
{
    MissFisherFrosted,
    ClearGlass,
    DeepDarkReadable,
    FollowThemeOpacity,
}

internal enum WindowBlurCategory
{
    NormalWindow,
    PopupOrMenu,
    Tooltip,
}

internal readonly record struct WindowBlurCandidate(
    string WindowName,
    bool IsActive,
    bool IsHidden,
    bool IsMainViewport,
    bool IsChildWindow,
    bool IsNoBackground,
    bool IsPopupOrMenu,
    bool IsTooltip,
    bool IsDockNodeHost,
    bool IsDockTabChild,
    bool HasVisibleBackground,
    Vector2 Pos,
    Vector2 Size,
    Vector2 ViewportPos,
    Vector2 ViewportSize);

internal readonly record struct WindowBlurDecision(
    bool ShouldBlur,
    WindowBlurCategory Category,
    string SkipReason);

internal readonly record struct ClampedBackdropRect(
    bool IsValid,
    Vector2 Min,
    Vector2 Max,
    Vector2 UvMin,
    Vector2 UvMax,
    bool RoundTopLeft,
    bool RoundTopRight,
    bool RoundBottomLeft,
    bool RoundBottomRight);

internal static class WindowBlurPolicy
{
    internal const int MinIterations = 1;
    internal const int MaxIterations = 8;
    internal const float MinBlurRadius = 0.5f;
    internal const float MaxBlurRadius = 4.0f;
    internal const float MinThemeAlpha = 0.15f;
    internal const float MaxThemeAlpha = 1.0f;
    internal const float MinOverlayAlpha = 0.0f;
    internal const float MaxOverlayAlpha = 0.65f;
    internal const float MinDesaturation = 0.0f;
    internal const float MaxDesaturation = 1.0f;
    internal const float MinBrightness = 0.4f;
    internal const float MaxBrightness = 1.25f;
    internal const float MinBorderAlpha = 0.0f;
    internal const float MaxBorderAlpha = 0.45f;
    internal const float MinWindowExtent = 18f;
    internal const float FullscreenCoverageThreshold = 0.96f;
    internal const float TransparentThemeAlphaEpsilon = 0.02f;

    private static readonly string[] AlwaysIgnoredExactNames =
    [
        "Debug##Default",
        "gizmo",
        "Display",
        "TitleScreenMenuOverlay",
    ];

    private static readonly string[] AlwaysIgnoredPrefixes =
    [
        "KodakkuAssistImguiDrawWindow",
        "Umbra:",
        "PctWindow#",
        "NyaDraw",
    ];

    // Plugins that already render their own custom glass/backdrop blur pipeline.
    private static readonly string[] BuiltInGlassExactNames =
    [
        "AEAssist4###MainWindowDock",
        "AEAssistShortcut",
    ];

    private static readonly string[] BuiltInGlassPrefixes =
    [
        "AEAssist4",
        "AE4",
        "MissFisher",
        "钓鱼小姐",
    ];

    private static readonly string[] BuiltInGlassSubstrings =
    [
        "###AEAssist",
        "###MissFisher",
        "##MissFisher",
        "###KeitaToolboxFloatingButton",
    ];

    internal static string NormalizePattern(string? pattern) =>
        pattern?.Trim() ?? string.Empty;

    internal static string ExtractStableId(string? windowName)
    {
        if (string.IsNullOrEmpty(windowName))
            return string.Empty;

        var index = windowName.IndexOf("###", StringComparison.Ordinal);
        return index >= 0 ? windowName[index..] : string.Empty;
    }

    internal static string GetDisplayLabel(string? windowName)
    {
        var normalized = NormalizePattern(windowName);
        if (normalized.Length == 0)
            return "(未命名窗口)";

        var hashIndex = normalized.IndexOf("##", StringComparison.Ordinal);
        if (hashIndex > 0)
            return normalized[..hashIndex].Trim();

        return normalized;
    }

    internal static bool MatchesPattern(string? pattern, string? windowName)
    {
        var normalizedPattern = NormalizePattern(pattern);
        if (normalizedPattern.Length == 0 || string.IsNullOrEmpty(windowName))
            return false;

        if (string.Equals(normalizedPattern, windowName, StringComparison.OrdinalIgnoreCase))
            return true;

        var patternStableId = ExtractStableId(normalizedPattern);
        if (patternStableId.Length > 3)
        {
            var actualStableId = ExtractStableId(windowName);
            if (actualStableId.Length > 3 &&
                string.Equals(patternStableId, actualStableId, StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
        }

        if (normalizedPattern.EndsWith('*') && normalizedPattern.Length > 1)
        {
            var prefix = normalizedPattern[..^1];
            return windowName.StartsWith(prefix, StringComparison.OrdinalIgnoreCase);
        }

        return false;
    }

    internal static bool IsAlwaysIgnoredWindow(string? windowName)
    {
        if (string.IsNullOrWhiteSpace(windowName))
            return true;

        foreach (var exact in AlwaysIgnoredExactNames)
        {
            if (string.Equals(windowName, exact, StringComparison.Ordinal))
                return true;
        }

        foreach (var prefix in AlwaysIgnoredPrefixes)
        {
            if (windowName.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
                return true;
        }

        return false;
    }

    internal static bool IsBuiltInGlassPluginWindow(string? windowName)
    {
        if (string.IsNullOrWhiteSpace(windowName))
            return false;

        foreach (var exact in BuiltInGlassExactNames)
        {
            if (string.Equals(windowName, exact, StringComparison.OrdinalIgnoreCase))
                return true;
        }

        foreach (var prefix in BuiltInGlassPrefixes)
        {
            if (windowName.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
                return true;
        }

        foreach (var token in BuiltInGlassSubstrings)
        {
            if (windowName.Contains(token, StringComparison.OrdinalIgnoreCase))
                return true;
        }

        return false;
    }

    internal static bool IsUserExcluded(string? windowName, IReadOnlyList<string>? excludedPatterns)
    {
        if (string.IsNullOrWhiteSpace(windowName) || excludedPatterns == null || excludedPatterns.Count == 0)
            return false;

        for (var i = 0; i < excludedPatterns.Count; i++)
        {
            if (MatchesPattern(excludedPatterns[i], windowName))
                return true;
        }

        return false;
    }

    internal static WindowBlurDecision EvaluateWindow(
        in WindowBlurCandidate candidate,
        WindowBlurSettings settings)
    {
        var category = candidate.IsTooltip
            ? WindowBlurCategory.Tooltip
            : candidate.IsPopupOrMenu
                ? WindowBlurCategory.PopupOrMenu
                : WindowBlurCategory.NormalWindow;

        if (!candidate.IsActive || candidate.IsHidden)
            return new WindowBlurDecision(false, category, "未显示");

        if (!candidate.IsMainViewport)
            return new WindowBlurDecision(false, category, "独立副视口");

        if (candidate.IsChildWindow)
            return new WindowBlurDecision(false, category, "子容器");

        if (candidate.IsDockTabChild)
            return new WindowBlurDecision(false, category, "已停靠页签");

        if (candidate.IsNoBackground)
            return new WindowBlurDecision(false, category, "无背景标志");

        if (IsAlwaysIgnoredWindow(candidate.WindowName))
            return new WindowBlurDecision(false, category, "系统/绘制层");

        if (settings.SkipBuiltInGlassPlugins && IsBuiltInGlassPluginWindow(candidate.WindowName))
            return new WindowBlurDecision(false, category, "自带模糊插件");

        if (IsUserExcluded(candidate.WindowName, settings.ExcludedWindows))
            return new WindowBlurDecision(false, category, "用户排除");

        if (candidate.Size.X < MinWindowExtent || candidate.Size.Y < MinWindowExtent)
            return new WindowBlurDecision(false, category, "尺寸过小");

        if (candidate.ViewportSize.X > 1f &&
            candidate.ViewportSize.Y > 1f &&
            candidate.Size.X >= candidate.ViewportSize.X * FullscreenCoverageThreshold &&
            candidate.Size.Y >= candidate.ViewportSize.Y * FullscreenCoverageThreshold)
        {
            return new WindowBlurDecision(false, category, "全屏覆盖层");
        }

        if (!candidate.HasVisibleBackground)
            return new WindowBlurDecision(false, category, "透明背景");

        if (category == WindowBlurCategory.Tooltip && !settings.BlurTooltips)
            return new WindowBlurDecision(false, category, "未开启提示框模糊");

        if (category == WindowBlurCategory.PopupOrMenu && !settings.BlurPopupsAndMenus)
            return new WindowBlurDecision(false, category, "未开启弹窗模糊");

        if (category == WindowBlurCategory.NormalWindow && !settings.BlurNormalWindows)
            return new WindowBlurDecision(false, category, "未开启普通窗口模糊");

        return new WindowBlurDecision(true, category, string.Empty);
    }

    internal static ClampedBackdropRect ComputeBackdropRect(
        Vector2 windowPos,
        Vector2 windowSize,
        Vector2 viewportPos,
        Vector2 viewportSize)
    {
        if (windowSize.X <= 1f || windowSize.Y <= 1f || viewportSize.X <= 1f || viewportSize.Y <= 1f)
            return default;

        var rawMin = windowPos;
        var rawMax = windowPos + windowSize;
        var vpMax = viewportPos + viewportSize;

        var min = new Vector2(
            MathF.Max(rawMin.X, viewportPos.X),
            MathF.Max(rawMin.Y, viewportPos.Y));
        var max = new Vector2(
            MathF.Min(rawMax.X, vpMax.X),
            MathF.Min(rawMax.Y, vpMax.Y));

        if (max.X - min.X < 2f || max.Y - min.Y < 2f)
            return default;

        var uvMin = new Vector2(
            Math.Clamp((min.X - viewportPos.X) / viewportSize.X, 0f, 1f),
            Math.Clamp((min.Y - viewportPos.Y) / viewportSize.Y, 0f, 1f));
        var uvMax = new Vector2(
            Math.Clamp((max.X - viewportPos.X) / viewportSize.X, 0f, 1f),
            Math.Clamp((max.Y - viewportPos.Y) / viewportSize.Y, 0f, 1f));

        var clippedLeft = min.X > rawMin.X + 0.5f;
        var clippedTop = min.Y > rawMin.Y + 0.5f;
        var clippedRight = max.X < rawMax.X - 0.5f;
        var clippedBottom = max.Y < rawMax.Y - 0.5f;

        return new ClampedBackdropRect(
            true,
            min,
            max,
            uvMin,
            uvMax,
            RoundTopLeft: !clippedLeft && !clippedTop,
            RoundTopRight: !clippedRight && !clippedTop,
            RoundBottomLeft: !clippedLeft && !clippedBottom,
            RoundBottomRight: !clippedRight && !clippedBottom);
    }

    internal static float ComputeEffectiveThemeAlpha(float originalAlpha, float targetMaxAlpha)
    {
        if (originalAlpha <= TransparentThemeAlphaEpsilon)
            return originalAlpha;

        var clampedTarget = Math.Clamp(targetMaxAlpha, MinThemeAlpha, MaxThemeAlpha);
        return MathF.Min(originalAlpha, clampedTarget);
    }

    internal static (uint Width, uint Height, uint Divisor) ComputeBlurTargetSize(
        uint sourceWidth,
        uint sourceHeight,
        bool downsampleEnabled)
    {
        if (sourceWidth == 0 || sourceHeight == 0)
            return (1u, 1u, 1u);

        uint divisor = !downsampleEnabled
            ? 1u
            : sourceHeight >= 1600u
                ? 4u
                : 2u;

        var targetWidth = Math.Max(1u, (sourceWidth + divisor - 1u) / divisor);
        var targetHeight = Math.Max(1u, (sourceHeight + divisor - 1u) / divisor);
        return (targetWidth, targetHeight, divisor);
    }

    internal static void ApplyPreset(WindowBlurSettings settings, WindowBlurPreset preset)
    {
        switch (preset)
        {
            case WindowBlurPreset.MissFisherFrosted:
                settings.BlurIterations = 3;
                settings.BlurRadius = 1.55f;
                settings.HalfResolution = true;
                settings.Desaturation = 0.20f;
                settings.Brightness = 0.90f;
                settings.FrostedOverlayAlpha = 0.08f;
                settings.FrostedOverlayColor = new Vector3(0.06f, 0.07f, 0.10f);
                settings.ShowGlassBorder = true;
                settings.BorderHighlightAlpha = 0.13f;
                settings.OverrideThemeOpacity = true;
                settings.WindowBgMaxAlpha = 0.62f;
                settings.PopupBgMaxAlpha = 0.72f;
                settings.TitleBgMaxAlpha = 0.74f;
                break;

            case WindowBlurPreset.ClearGlass:
                settings.BlurIterations = 2;
                settings.BlurRadius = 1.15f;
                settings.HalfResolution = true;
                settings.Desaturation = 0.10f;
                settings.Brightness = 0.96f;
                settings.FrostedOverlayAlpha = 0.05f;
                settings.FrostedOverlayColor = new Vector3(0.10f, 0.13f, 0.18f);
                settings.ShowGlassBorder = true;
                settings.BorderHighlightAlpha = 0.18f;
                settings.OverrideThemeOpacity = true;
                settings.WindowBgMaxAlpha = 0.46f;
                settings.PopupBgMaxAlpha = 0.58f;
                settings.TitleBgMaxAlpha = 0.60f;
                break;

            case WindowBlurPreset.DeepDarkReadable:
                settings.BlurIterations = 4;
                settings.BlurRadius = 2.0f;
                settings.HalfResolution = true;
                settings.Desaturation = 0.35f;
                settings.Brightness = 0.72f;
                settings.FrostedOverlayAlpha = 0.16f;
                settings.FrostedOverlayColor = new Vector3(0.04f, 0.045f, 0.06f);
                settings.ShowGlassBorder = true;
                settings.BorderHighlightAlpha = 0.10f;
                settings.OverrideThemeOpacity = true;
                settings.WindowBgMaxAlpha = 0.72f;
                settings.PopupBgMaxAlpha = 0.80f;
                settings.TitleBgMaxAlpha = 0.82f;
                break;

            case WindowBlurPreset.FollowThemeOpacity:
                settings.BlurIterations = 3;
                settings.BlurRadius = 1.55f;
                settings.HalfResolution = true;
                settings.Desaturation = 0.15f;
                settings.Brightness = 0.92f;
                settings.FrostedOverlayAlpha = 0.04f;
                settings.FrostedOverlayColor = new Vector3(0.06f, 0.07f, 0.10f);
                settings.ShowGlassBorder = false;
                settings.BorderHighlightAlpha = 0.10f;
                settings.OverrideThemeOpacity = false;
                break;
        }
    }

    internal static bool Sanitize(WindowBlurSettings settings)
    {
        var changed = false;

        var iterations = Math.Clamp(settings.BlurIterations, MinIterations, MaxIterations);
        if (settings.BlurIterations != iterations)
        {
            settings.BlurIterations = iterations;
            changed = true;
        }

        var radius = ClampFinite(settings.BlurRadius, MinBlurRadius, MaxBlurRadius, 1.55f);
        if (settings.BlurRadius != radius)
        {
            settings.BlurRadius = radius;
            changed = true;
        }

        var desat = ClampFinite(settings.Desaturation, MinDesaturation, MaxDesaturation, 0.20f);
        if (settings.Desaturation != desat)
        {
            settings.Desaturation = desat;
            changed = true;
        }

        var brightness = ClampFinite(settings.Brightness, MinBrightness, MaxBrightness, 0.90f);
        if (settings.Brightness != brightness)
        {
            settings.Brightness = brightness;
            changed = true;
        }

        var overlayAlpha = ClampFinite(settings.FrostedOverlayAlpha, MinOverlayAlpha, MaxOverlayAlpha, 0.08f);
        if (settings.FrostedOverlayAlpha != overlayAlpha)
        {
            settings.FrostedOverlayAlpha = overlayAlpha;
            changed = true;
        }

        var overlayColor = new Vector3(
            ClampFinite(settings.FrostedOverlayColor.X, 0f, 1f, 0.06f),
            ClampFinite(settings.FrostedOverlayColor.Y, 0f, 1f, 0.07f),
            ClampFinite(settings.FrostedOverlayColor.Z, 0f, 1f, 0.10f));
        if (settings.FrostedOverlayColor != overlayColor)
        {
            settings.FrostedOverlayColor = overlayColor;
            changed = true;
        }

        var borderAlpha = ClampFinite(settings.BorderHighlightAlpha, MinBorderAlpha, MaxBorderAlpha, 0.13f);
        if (settings.BorderHighlightAlpha != borderAlpha)
        {
            settings.BorderHighlightAlpha = borderAlpha;
            changed = true;
        }

        var winAlpha = ClampFinite(settings.WindowBgMaxAlpha, MinThemeAlpha, MaxThemeAlpha, 0.62f);
        if (settings.WindowBgMaxAlpha != winAlpha)
        {
            settings.WindowBgMaxAlpha = winAlpha;
            changed = true;
        }

        var popupAlpha = ClampFinite(settings.PopupBgMaxAlpha, MinThemeAlpha, MaxThemeAlpha, 0.72f);
        if (settings.PopupBgMaxAlpha != popupAlpha)
        {
            settings.PopupBgMaxAlpha = popupAlpha;
            changed = true;
        }

        var titleAlpha = ClampFinite(settings.TitleBgMaxAlpha, MinThemeAlpha, MaxThemeAlpha, 0.74f);
        if (settings.TitleBgMaxAlpha != titleAlpha)
        {
            settings.TitleBgMaxAlpha = titleAlpha;
            changed = true;
        }

        if (settings.ExcludedWindows == null)
        {
            settings.ExcludedWindows = [];
            changed = true;
        }
        else
        {
            var deduplicated = new List<string>(settings.ExcludedWindows.Count);
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var raw in settings.ExcludedWindows)
            {
                var normalized = NormalizePattern(raw);
                if (normalized.Length > 0 && seen.Add(normalized))
                    deduplicated.Add(normalized);
            }

            if (deduplicated.Count != settings.ExcludedWindows.Count ||
                !SequenceEqualsOrdinal(deduplicated, settings.ExcludedWindows))
            {
                settings.ExcludedWindows = deduplicated;
                changed = true;
            }
        }

        return changed;
    }

    private static float ClampFinite(float value, float min, float max, float fallback) =>
        float.IsFinite(value) ? Math.Clamp(value, min, max) : fallback;

    private static bool SequenceEqualsOrdinal(List<string> left, List<string> right)
    {
        if (left.Count != right.Count)
            return false;

        for (var i = 0; i < left.Count; i++)
        {
            if (!string.Equals(left[i], right[i], StringComparison.Ordinal))
                return false;
        }

        return true;
    }
}
