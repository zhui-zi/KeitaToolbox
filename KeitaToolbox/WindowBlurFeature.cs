using System;
using System.Collections.Generic;
using System.Numerics;
using System.Runtime.InteropServices;
using System.Threading;
using Dalamud.Bindings.ImGui;
using Dalamud.Interface.Utility;

namespace KeitaToolbox;

internal sealed unsafe class WindowBlurFeature : IDisposable
{
    private readonly record struct SavedStyleColor(ImGuiCol Slot, Vector4 OriginalColor);

    private readonly record struct InspectedWindowEntry(
        string WindowName,
        string DisplayLabel,
        WindowBlurCategory Category,
        bool Blurred,
        string StatusText,
        bool IsUserExcluded);

    private static readonly ImGuiContextHookCallback NewFramePostCallback = OnNewFramePostStatic;
    private static readonly ImGuiContextHookCallback RenderPreCallback = OnRenderPreStatic;
    private static readonly ImGuiContextHookCallback RenderPostCallback = OnRenderPostStatic;
    private static readonly ImDrawCallback RenderCaptureCallback = OnRenderCaptureStatic;

    private static readonly ImGuiCol[] ManagedWindowThemeColors =
    [
        ImGuiCol.WindowBg,
    ];

    private static readonly ImGuiCol[] ManagedPopupThemeColors =
    [
        ImGuiCol.PopupBg,
    ];

    private static readonly ImGuiCol[] ManagedTitleThemeColors =
    [
        ImGuiCol.TitleBg,
        ImGuiCol.TitleBgActive,
        ImGuiCol.TitleBgCollapsed,
    ];

    private static WindowBlurFeature? activeInstance;

    private readonly Action openSettingsAction;
    private readonly WindowBlurRenderer renderer = new();
    private readonly SavedStyleColor[] savedThemeColors = new SavedStyleColor[8];
    private readonly List<InspectedWindowEntry> inspectedWindows = [];
    private readonly Dictionary<uint, string> windowNameCache = [];

    private uint newFramePostHookId;
    private uint renderPreHookId;
    private uint renderPostHookId;
    private bool hooksInstalled;
    private int savedThemeColorCount;
    private bool themeOverrideActive;
    private Vector2 lastViewportSize;
    private bool lastHalfResolution;
    private bool hasPreviousViewportState;
    private WindowBlurGpuParams pendingGpuParams;
    private bool captureScheduledThisFrame;
    private int lastFrameBlurredCount;
    private int lastFrameSuppressedNativeCount;
    private bool inspectorExpanded;
    private string customExcludeInput = string.Empty;
    private bool disposed;

    public WindowBlurFeature(Action openSettingsAction)
    {
        this.openSettingsAction = openSettingsAction;
        Volatile.Write(ref activeInstance, this);
        InstallContextHooks();
    }

    public bool IsHooksActive => hooksInstalled;

    public void Dispose()
    {
        if (disposed)
            return;

        disposed = true;
        Interlocked.CompareExchange(ref activeInstance, null, this);
        RestoreThemeOverride();
        RemoveContextHooks();
        renderer.Dispose();
    }

    public bool HandleCommand(string arguments)
    {
        var trimmed = arguments.Trim();
        if (!trimmed.Equals("blur", StringComparison.OrdinalIgnoreCase) &&
            !trimmed.StartsWith("blur ", StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        var sub = trimmed.Length > 4 ? trimmed[4..].Trim() : string.Empty;
        var settings = Plugin.Config.WindowBlur;

        if (sub.Equals("settings", StringComparison.OrdinalIgnoreCase) ||
            sub.Equals("config", StringComparison.OrdinalIgnoreCase))
        {
            openSettingsAction();
            return true;
        }

        if (sub.Equals("on", StringComparison.OrdinalIgnoreCase) ||
            sub.Equals("enable", StringComparison.OrdinalIgnoreCase))
        {
            settings.Enabled = true;
            renderer.ResetFault();
            Plugin.Config.Save();
            Plugin.Chat.Print("[Keita 工具箱] 已开启全局主题模糊。");
            return true;
        }

        if (sub.Equals("off", StringComparison.OrdinalIgnoreCase) ||
            sub.Equals("disable", StringComparison.OrdinalIgnoreCase))
        {
            settings.Enabled = false;
            RestoreThemeOverride();
            Plugin.Config.Save();
            Plugin.Chat.Print("[Keita 工具箱] 已关闭全局主题模糊。");
            return true;
        }

        settings.Enabled = !settings.Enabled;
        if (settings.Enabled)
            renderer.ResetFault();
        else
            RestoreThemeOverride();
        Plugin.Config.Save();
        Plugin.Chat.Print(settings.Enabled
            ? "[Keita 工具箱] 已开启全局主题模糊。"
            : "[Keita 工具箱] 已关闭全局主题模糊。");
        return true;
    }

    public void DrawSettings()
    {
        var settings = Plugin.Config.WindowBlur;
        var scale = MathF.Max(1f, ImGuiHelpers.GlobalScale);

        if (Plugin.DrawFeatureToggle(
                "全局主题模糊（ComputeShader 高斯磨砂）",
                settings.Enabled,
                value =>
                {
                    settings.Enabled = value;
                    if (value)
                        renderer.ResetFault();
                    else
                        RestoreThemeOverride();
                }))
        {
            if (settings.Enabled)
                InstallContextHooks();
        }

        Plugin.DrawHelp(
            "采用与 MissFisher 类似的单次全屏 D3D11 ComputeShader 可分离高斯模糊管线：每帧仅模糊 1 次，零颗粒噪点、多窗口开销恒定，" +
            "同时覆盖卫月自带窗口、WindowSystem 插件、裸 ImGui.Begin 插件以及弹窗/下拉菜单/提示框，并按需柔化当前卫月主题的背景透明度（关闭或卸载后自动无痕恢复）。");
        Plugin.DrawCommandHelp("/ktb blur", "/ktb blur on", "/ktb blur off", "/ktb blur settings");

        DrawStatusBanner(settings);
        ImGui.Spacing();

        DrawPresetRow(settings);
        ImGui.Spacing();

        if (ImGui.CollapsingHeader("模糊与磨砂质感", ImGuiTreeNodeFlags.DefaultOpen))
        {
            ImGui.SetNextItemWidth(240f * scale);
            var iterations = settings.BlurIterations;
            if (ImGui.SliderInt("模糊迭代次数", ref iterations, WindowBlurPolicy.MinIterations, WindowBlurPolicy.MaxIterations))
            {
                settings.BlurIterations = iterations;
                Plugin.Config.Save();
            }
            Plugin.DrawHelp("每增加 1 次都会执行一轮水平 + 垂直 13-tap 高斯模糊。推荐 2~4 次。");

            ImGui.SetNextItemWidth(240f * scale);
            var radius = settings.BlurRadius;
            if (ImGui.SliderFloat("采样扩散半径", ref radius, WindowBlurPolicy.MinBlurRadius, WindowBlurPolicy.MaxBlurRadius, "%.2fx"))
            {
                settings.BlurRadius = radius;
                Plugin.Config.Save();
            }
            Plugin.DrawHelp("控制每轮高斯的扩散步长；数值越大模糊范围越宽、越柔和。");

            var halfRes = settings.HalfResolution;
            if (ImGui.Checkbox("自动降采样模糊（推荐，高分屏/4K 下更细腻且大幅降低 GPU 开销）", ref halfRes))
            {
                settings.HalfResolution = halfRes;
                Plugin.Config.Save();
            }

            ImGui.SetNextItemWidth(240f * scale);
            var desaturationPct = settings.Desaturation * 100f;
            if (ImGui.SliderFloat("背景去饱和度", ref desaturationPct, WindowBlurPolicy.MinDesaturation * 100f, WindowBlurPolicy.MaxDesaturation * 100f, "%.0f%%"))
            {
                settings.Desaturation = desaturationPct / 100f;
                Plugin.Config.Save();
            }
            Plugin.DrawHelp("轻微降低模糊背景的色彩饱和度，避免亮色游戏画面干扰 UI 文字辨识度。");

            ImGui.SetNextItemWidth(240f * scale);
            var brightnessPct = settings.Brightness * 100f;
            if (ImGui.SliderFloat("模糊背景亮度", ref brightnessPct, WindowBlurPolicy.MinBrightness * 100f, WindowBlurPolicy.MaxBrightness * 100f, "%.0f%%"))
            {
                settings.Brightness = brightnessPct / 100f;
                Plugin.Config.Save();
            }

            ImGui.SetNextItemWidth(240f * scale);
            var overlayAlpha = settings.FrostedOverlayAlpha;
            if (ImGui.SliderFloat("额外磨砂着色浓度", ref overlayAlpha, WindowBlurPolicy.MinOverlayAlpha, WindowBlurPolicy.MaxOverlayAlpha, "%.2f"))
            {
                settings.FrostedOverlayAlpha = overlayAlpha;
                Plugin.Config.Save();
            }

            ImGui.SameLine();
            var overlayColor = settings.FrostedOverlayColor;
            if (ImGui.ColorEdit3("##FrostedOverlayColor", ref overlayColor, ImGuiColorEditFlags.NoInputs))
            {
                settings.FrostedOverlayColor = overlayColor;
                Plugin.Config.Save();
            }
            if (ImGui.IsItemHovered())
                ImGui.SetTooltip("磨砂底层叠色（位于模糊画面之上、主题背景之下）");

            var showBorder = settings.ShowGlassBorder;
            if (ImGui.Checkbox("绘制玻璃边缘微光描边", ref showBorder))
            {
                settings.ShowGlassBorder = showBorder;
                Plugin.Config.Save();
            }
            if (settings.ShowGlassBorder)
            {
                ImGui.Indent();
                ImGui.SetNextItemWidth(220f * scale);
                var borderAlpha = settings.BorderHighlightAlpha;
                if (ImGui.SliderFloat("描边透明度", ref borderAlpha, WindowBlurPolicy.MinBorderAlpha, WindowBlurPolicy.MaxBorderAlpha, "%.2f"))
                {
                    settings.BorderHighlightAlpha = borderAlpha;
                    Plugin.Config.Save();
                }
                ImGui.Unindent();
            }
        }

        ImGui.Spacing();
        if (ImGui.CollapsingHeader("卫月主题适配", ImGuiTreeNodeFlags.DefaultOpen))
        {
            var overrideOpacity = settings.OverrideThemeOpacity;
            if (ImGui.Checkbox("自动柔化当前卫月主题的背景不透明度", ref overrideOpacity))
            {
                settings.OverrideThemeOpacity = overrideOpacity;
                if (!overrideOpacity)
                    RestoreThemeOverride();
                Plugin.Config.Save();
            }
            Plugin.DrawHelp(
                "仅在绘制期间临时将不透明主题的背景 Alpha 压低到下方上限，保留主题原本配色，不会修改卫月配置文件；" +
                "只影响跟随卫月主题的窗口，不影响 AE4/MissFisher 等独立配色插件。");

            if (settings.OverrideThemeOpacity)
            {
                ImGui.Indent();
                ImGui.SetNextItemWidth(220f * scale);
                var winAlpha = settings.WindowBgMaxAlpha;
                if (ImGui.SliderFloat("普通窗口背景上限", ref winAlpha, WindowBlurPolicy.MinThemeAlpha, WindowBlurPolicy.MaxThemeAlpha, "%.2f"))
                {
                    settings.WindowBgMaxAlpha = winAlpha;
                    Plugin.Config.Save();
                }

                ImGui.SetNextItemWidth(220f * scale);
                var popupAlpha = settings.PopupBgMaxAlpha;
                if (ImGui.SliderFloat("弹窗/菜单背景上限", ref popupAlpha, WindowBlurPolicy.MinThemeAlpha, WindowBlurPolicy.MaxThemeAlpha, "%.2f"))
                {
                    settings.PopupBgMaxAlpha = popupAlpha;
                    Plugin.Config.Save();
                }

                ImGui.SetNextItemWidth(220f * scale);
                var titleAlpha = settings.TitleBgMaxAlpha;
                if (ImGui.SliderFloat("标题栏背景上限", ref titleAlpha, WindowBlurPolicy.MinThemeAlpha, WindowBlurPolicy.MaxThemeAlpha, "%.2f"))
                {
                    settings.TitleBgMaxAlpha = titleAlpha;
                    Plugin.Config.Save();
                }
                ImGui.Unindent();
            }

            var suppressNative = settings.SuppressDalamudNativeBlur;
            if (ImGui.Checkbox("接管并关闭卫月原生单窗口 Kawase 模糊（防止重糊与多 Pass 掉帧）", ref suppressNative))
            {
                settings.SuppressDalamudNativeBlur = suppressNative;
                Plugin.Config.Save();
            }
            Plugin.DrawHelp("如果你当前使用的卫月主题本身开启了样式编辑器里的模糊，勾选此项可自动用本功能的高斯模糊替代原生带噪点模糊。");
        }

        ImGui.Spacing();
        if (ImGui.CollapsingHeader("作用范围与排除名单"))
        {
            var blurNormal = settings.BlurNormalWindows;
            if (ImGui.Checkbox("普通窗口（含卫月本体、WindowSystem 与裸 ImGui.Begin 插件）", ref blurNormal))
            {
                settings.BlurNormalWindows = blurNormal;
                Plugin.Config.Save();
            }

            var blurPopups = settings.BlurPopupsAndMenus;
            if (ImGui.Checkbox("弹窗、下拉框、右键菜单与模态对话框", ref blurPopups))
            {
                settings.BlurPopupsAndMenus = blurPopups;
                Plugin.Config.Save();
            }

            var blurTooltips = settings.BlurTooltips;
            if (ImGui.Checkbox("鼠标悬停提示框（Tooltip）", ref blurTooltips))
            {
                settings.BlurTooltips = blurTooltips;
                Plugin.Config.Save();
            }

            var skipBuiltIn = settings.SkipBuiltInGlassPlugins;
            if (ImGui.Checkbox("自动跳过自带玻璃/模糊效果的插件（如 AE4、MissFisher）", ref skipBuiltIn))
            {
                settings.SkipBuiltInGlassPlugins = skipBuiltIn;
                Plugin.Config.Save();
            }

            ImGui.Spacing();
            ImGui.Separator();
            ImGui.Spacing();

            ImGui.SetNextItemWidth(280f * scale);
            ImGui.InputTextWithHint("##WindowBlurExcludeInput", "输入窗口名、###稳定ID 或 前缀*", ref customExcludeInput, 128);
            ImGui.SameLine();
            if (ImGui.Button("添加排除"))
            {
                AddExclusionPattern(customExcludeInput);
                customExcludeInput = string.Empty;
            }

            if (settings.ExcludedWindows.Count > 0)
            {
                ImGui.Spacing();
                for (var i = 0; i < settings.ExcludedWindows.Count; i++)
                {
                    var pattern = settings.ExcludedWindows[i];
                    ImGui.PushID(i);
                    if (ImGui.SmallButton("移除"))
                    {
                        settings.ExcludedWindows.RemoveAt(i);
                        Plugin.Config.Save();
                        ImGui.PopID();
                        break;
                    }
                    ImGui.SameLine();
                    ImGui.TextUnformatted(pattern);
                    ImGui.PopID();
                }
            }
            else
            {
                Plugin.DrawDisabledWrapped("当前没有手动添加的排除窗口。");
            }
        }

        ImGui.Spacing();
        inspectorExpanded = ImGui.CollapsingHeader("实时窗口检测与快捷排除");
        if (inspectorExpanded)
            DrawLiveWindowInspector();
    }

    private void DrawStatusBanner(WindowBlurSettings settings)
    {
        if (renderer.IsFaulted)
        {
            Plugin.DrawColoredWrapped(
                new Vector4(1f, 0.42f, 0.42f, 1f),
                $"渲染器异常：{renderer.LastError}");
            if (ImGui.Button("重试初始化模糊渲染器"))
                renderer.ResetFault();
            return;
        }

        if (!hooksInstalled)
        {
            Plugin.DrawColoredWrapped(
                new Vector4(1f, 0.72f, 0.32f, 1f),
                "ImGui 上下文钩子未激活，请检查 Dalamud 日志。");
            return;
        }

        if (!settings.Enabled)
        {
            Plugin.DrawDisabledWrapped("状态：未启用（零 GPU 开销）。");
            return;
        }

        var status = renderer.BlurTextureWidth > 0
            ? $"状态：运行中 · 模糊贴图 {renderer.BlurTextureWidth}×{renderer.BlurTextureHeight}（源 {renderer.CaptureTextureWidth}×{renderer.CaptureTextureHeight}）· 当前帧已模糊 {lastFrameBlurredCount} 个窗口"
            : "状态：等待首帧捕获……";
        if (lastFrameSuppressedNativeCount > 0)
            status += $" · 已接管 {lastFrameSuppressedNativeCount} 个卫月原生模糊窗口";

        Plugin.DrawColoredWrapped(new Vector4(0.55f, 0.90f, 0.65f, 1f), status);
    }

    private static void DrawPresetRow(WindowBlurSettings settings)
    {
        ImGui.TextUnformatted("快捷预设：");
        ImGui.SameLine();
        if (ImGui.SmallButton("MissFisher 经典磨砂"))
        {
            WindowBlurPolicy.ApplyPreset(settings, WindowBlurPreset.MissFisherFrosted);
            Plugin.Config.Save();
        }
        ImGui.SameLine();
        if (ImGui.SmallButton("轻盈通透玻璃"))
        {
            WindowBlurPolicy.ApplyPreset(settings, WindowBlurPreset.ClearGlass);
            Plugin.Config.Save();
        }
        ImGui.SameLine();
        if (ImGui.SmallButton("深色高对比护眼"))
        {
            WindowBlurPolicy.ApplyPreset(settings, WindowBlurPreset.DeepDarkReadable);
            Plugin.Config.Save();
        }
        ImGui.SameLine();
        if (ImGui.SmallButton("仅模糊不改主题透明"))
        {
            WindowBlurPolicy.ApplyPreset(settings, WindowBlurPreset.FollowThemeOpacity);
            Plugin.Config.Save();
        }
    }

    private void DrawLiveWindowInspector()
    {
        if (!Plugin.Config.WindowBlur.Enabled)
        {
            Plugin.DrawDisabledWrapped("启用全局主题模糊后，这里会实时列出当前主视口内的 ImGui 窗口与处理状态。");
            return;
        }

        if (inspectedWindows.Count == 0)
        {
            Plugin.DrawDisabledWrapped("当前未检测到可见窗口。");
            return;
        }

        if (!ImGui.BeginTable(
                "###WindowBlurInspectorTable",
                4,
                ImGuiTableFlags.BordersInnerH | ImGuiTableFlags.RowBg | ImGuiTableFlags.SizingStretchProp))
        {
            return;
        }

        try
        {
            ImGui.TableSetupColumn("窗口名称", ImGuiTableColumnFlags.WidthStretch, 2.4f);
            ImGui.TableSetupColumn("类型", ImGuiTableColumnFlags.WidthFixed, 72f);
            ImGui.TableSetupColumn("状态", ImGuiTableColumnFlags.WidthStretch, 1.3f);
            ImGui.TableSetupColumn("操作", ImGuiTableColumnFlags.WidthFixed, 76f);
            ImGui.TableHeadersRow();

            for (var i = 0; i < inspectedWindows.Count; i++)
            {
                var item = inspectedWindows[i];
                ImGui.TableNextRow();
                ImGui.PushID(i);

                ImGui.TableNextColumn();
                ImGui.TextUnformatted(item.DisplayLabel);
                if (ImGui.IsItemHovered())
                    ImGui.SetTooltip(item.WindowName);

                ImGui.TableNextColumn();
                ImGui.TextUnformatted(item.Category switch
                {
                    WindowBlurCategory.PopupOrMenu => "弹窗/菜单",
                    WindowBlurCategory.Tooltip => "提示框",
                    _ => "窗口",
                });

                ImGui.TableNextColumn();
                if (item.Blurred)
                    ImGui.TextColored(new Vector4(0.55f, 0.90f, 0.65f, 1f), item.StatusText);
                else
                    ImGui.TextColored(new Vector4(0.72f, 0.72f, 0.76f, 1f), item.StatusText);

                ImGui.TableNextColumn();
                if (item.IsUserExcluded)
                {
                    if (ImGui.SmallButton("取消排除"))
                        RemoveMatchingExclusions(item.WindowName);
                }
                else if (ImGui.SmallButton("排除"))
                {
                    var stableId = WindowBlurPolicy.ExtractStableId(item.WindowName);
                    AddExclusionPattern(stableId.Length > 3 ? stableId : item.WindowName);
                }

                ImGui.PopID();
            }
        }
        finally
        {
            ImGui.EndTable();
        }
    }

    private void AddExclusionPattern(string? pattern)
    {
        var normalized = WindowBlurPolicy.NormalizePattern(pattern);
        if (normalized.Length == 0)
            return;

        var list = Plugin.Config.WindowBlur.ExcludedWindows;
        foreach (var existing in list)
        {
            if (string.Equals(existing, normalized, StringComparison.OrdinalIgnoreCase))
                return;
        }

        list.Add(normalized);
        Plugin.Config.Save();
    }

    private void RemoveMatchingExclusions(string windowName)
    {
        var list = Plugin.Config.WindowBlur.ExcludedWindows;
        var removed = list.RemoveAll(pattern => WindowBlurPolicy.MatchesPattern(pattern, windowName));
        if (removed > 0)
            Plugin.Config.Save();
    }

    private void InstallContextHooks()
    {
        if (hooksInstalled || disposed)
            return;

        var ctx = ImGui.GetCurrentContext();
        if (ctx.Handle == null)
        {
            Plugin.Log.Warning("ImGui context was not available when installing WindowBlurFeature hooks.");
            return;
        }

        try
        {
            var newFrameHook = new ImGuiContextHook(
                type: ImGuiContextHookType.NewFramePost,
                callback: NewFramePostCallback);
            newFramePostHookId = ImGuiP.AddContextHook(ctx, ref newFrameHook);

            var renderPreHook = new ImGuiContextHook(
                type: ImGuiContextHookType.RenderPre,
                callback: RenderPreCallback);
            renderPreHookId = ImGuiP.AddContextHook(ctx, ref renderPreHook);

            var renderPostHook = new ImGuiContextHook(
                type: ImGuiContextHookType.RenderPost,
                callback: RenderPostCallback);
            renderPostHookId = ImGuiP.AddContextHook(ctx, ref renderPostHook);

            hooksInstalled = newFramePostHookId != 0 && renderPreHookId != 0 && renderPostHookId != 0;
            if (!hooksInstalled)
                RemoveContextHooks();
        }
        catch (Exception ex)
        {
            Plugin.Log.Error(ex, "Failed to install ImGui context hooks for WindowBlurFeature.");
            RemoveContextHooks();
        }
    }

    private void RemoveContextHooks()
    {
        var ctx = ImGui.GetCurrentContext();
        if (ctx.Handle != null)
        {
            if (newFramePostHookId != 0)
                ImGuiP.RemoveContextHook(ctx, newFramePostHookId);
            if (renderPreHookId != 0)
                ImGuiP.RemoveContextHook(ctx, renderPreHookId);
            if (renderPostHookId != 0)
                ImGuiP.RemoveContextHook(ctx, renderPostHookId);
        }

        newFramePostHookId = 0;
        renderPreHookId = 0;
        renderPostHookId = 0;
        hooksInstalled = false;
    }

    private static void OnNewFramePostStatic(ImGuiContext* ctx, ImGuiContextHook* _)
    {
        var instance = Volatile.Read(ref activeInstance);
        if (instance == null || instance.disposed || ctx == null)
            return;

        try
        {
            instance.OnNewFramePost(ctx);
        }
        catch (Exception ex)
        {
            Plugin.Log.Error(ex, "WindowBlurFeature NewFramePost hook failed.");
        }
    }

    private static void OnRenderPreStatic(ImGuiContext* ctx, ImGuiContextHook* _)
    {
        var instance = Volatile.Read(ref activeInstance);
        if (instance == null || instance.disposed || ctx == null)
            return;

        try
        {
            instance.OnRenderPre(ctx);
        }
        catch (Exception ex)
        {
            Plugin.Log.Error(ex, "WindowBlurFeature RenderPre hook failed.");
        }
    }

    private static void OnRenderPostStatic(ImGuiContext* ctx, ImGuiContextHook* _)
    {
        var instance = Volatile.Read(ref activeInstance);
        if (instance == null || instance.disposed || ctx == null)
            return;

        try
        {
            instance.RestoreThemeOverride(ctx);
        }
        catch (Exception ex)
        {
            Plugin.Log.Error(ex, "WindowBlurFeature RenderPost hook failed.");
        }
    }

    private static void OnRenderCaptureStatic(ImDrawList* drawList, ImDrawCmd* cmd)
    {
        var instance = Volatile.Read(ref activeInstance);
        if (instance == null || instance.disposed || !instance.captureScheduledThisFrame)
            return;

        instance.captureScheduledThisFrame = false;
        instance.renderer.CaptureAndBlurFromActiveContext(in instance.pendingGpuParams);
    }

    private void OnNewFramePost(ImGuiContext* ctx)
    {
        var settings = Plugin.Config.WindowBlur;
        if (!settings.Enabled || !settings.OverrideThemeOpacity || renderer.IsFaulted)
        {
            RestoreThemeOverride(ctx);
            return;
        }

        // Only soften theme opacity once our blur pipeline has produced at least one valid frame,
        // or immediately if the renderer is initializing cleanly.
        ApplyThemeOverride(ctx, settings);
    }

    private void ApplyThemeOverride(ImGuiContext* ctx, WindowBlurSettings settings)
    {
        if (themeOverrideActive)
            RestoreThemeOverride(ctx);

        savedThemeColorCount = 0;
        ref var style = ref ctx->Style;

        OverrideThemeSlots(ref style, ManagedWindowThemeColors, settings.WindowBgMaxAlpha);
        OverrideThemeSlots(ref style, ManagedPopupThemeColors, settings.PopupBgMaxAlpha);
        OverrideThemeSlots(ref style, ManagedTitleThemeColors, settings.TitleBgMaxAlpha);
        themeOverrideActive = savedThemeColorCount > 0;
    }

    private void OverrideThemeSlots(ref ImGuiStyle style, ImGuiCol[] slots, float targetMaxAlpha)
    {
        for (var i = 0; i < slots.Length; i++)
        {
            var slot = slots[i];
            var original = style.Colors[(int)slot];
            var effectiveAlpha = WindowBlurPolicy.ComputeEffectiveThemeAlpha(original.W, targetMaxAlpha);
            if (MathF.Abs(effectiveAlpha - original.W) <= 0.0005f)
                continue;

            if (savedThemeColorCount < savedThemeColors.Length)
                savedThemeColors[savedThemeColorCount++] = new SavedStyleColor(slot, original);

            style.Colors[(int)slot] = original with { W = effectiveAlpha };
        }
    }

    private void RestoreThemeOverride()
    {
        if (!themeOverrideActive)
            return;

        var ctx = ImGui.GetCurrentContext();
        if (ctx.Handle != null)
            RestoreThemeOverride(ctx.Handle);
        else
        {
            savedThemeColorCount = 0;
            themeOverrideActive = false;
        }
    }

    private void RestoreThemeOverride(ImGuiContext* ctx)
    {
        if (!themeOverrideActive)
            return;

        if (ctx != null)
        {
            ref var style = ref ctx->Style;
            for (var i = 0; i < savedThemeColorCount; i++)
            {
                var saved = savedThemeColors[i];
                style.Colors[(int)saved.Slot] = saved.OriginalColor;
            }
        }

        savedThemeColorCount = 0;
        themeOverrideActive = false;
    }

    private void OnRenderPre(ImGuiContext* ctx)
    {
        // Release retired D3D11 textures from previous frames now that the prior frame finished rendering.
        renderer.ReleaseRetiredResources();
        captureScheduledThisFrame = false;
        lastFrameBlurredCount = 0;
        lastFrameSuppressedNativeCount = 0;

        var settings = Plugin.Config.WindowBlur;
        if (!settings.Enabled || renderer.IsFaulted)
        {
            if (inspectedWindows.Count > 0)
                inspectedWindows.Clear();
            return;
        }

        var mainViewport = ImGui.GetMainViewport();
        if (mainViewport.Handle == null)
            return;

        var vpPos = mainViewport.Pos;
        var vpSize = mainViewport.Size;
        if (vpSize.X <= 1f || vpSize.Y <= 1f)
            return;

        var viewportUnchanged = hasPreviousViewportState &&
                                MathF.Abs(vpSize.X - lastViewportSize.X) < 0.5f &&
                                MathF.Abs(vpSize.Y - lastViewportSize.Y) < 0.5f &&
                                lastHalfResolution == settings.HalfResolution;
        lastViewportSize = vpSize;
        lastHalfResolution = settings.HalfResolution;
        hasPreviousViewportState = true;

        var blurredSrv = renderer.BlurredSrvHandle;
        var canDrawBackdrop = viewportUnchanged && blurredSrv != nint.Zero;

        var collectInspector = inspectorExpanded;
        if (collectInspector)
            inspectedWindows.Clear();

        var overlayU32 = settings.FrostedOverlayAlpha > 0.001f
            ? ImGui.GetColorU32(new Vector4(
                settings.FrostedOverlayColor.X,
                settings.FrostedOverlayColor.Y,
                settings.FrostedOverlayColor.Z,
                settings.FrostedOverlayAlpha))
            : 0u;
        var borderU32 = settings.ShowGlassBorder && settings.BorderHighlightAlpha > 0.001f
            ? ImGui.GetColorU32(new Vector4(1f, 1f, 1f, settings.BorderHighlightAlpha))
            : 0u;

        var anyEligibleWindow = false;
        var windowCount = ctx->Windows.Size;
        var windowsData = ctx->Windows.Data;
        if (windowNameCache.Count > 512)
            windowNameCache.Clear();

        for (var i = 0; i < windowCount; i++)
        {
            var win = windowsData[i].Handle;
            if (win == null || win->WasActive == 0 || win->Hidden != 0 || win->DrawList == null)
                continue;

            var flags = win->Flags;
            var isChild = flags.HasFlag(ImGuiWindowFlags.ChildWindow);
            if (isChild)
                continue;

            var windowName = ReadWindowName(win);
            var isDockHost = flags.HasFlag(ImGuiWindowFlags.DockNodeHost);
            var isDockTabChild = IsDockTabCoveredByOpaqueHost(win, isDockHost);
            var isTooltip = flags.HasFlag(ImGuiWindowFlags.Tooltip);
            var isPopupOrMenu = flags.HasFlag(ImGuiWindowFlags.Popup) ||
                                flags.HasFlag(ImGuiWindowFlags.Modal) ||
                                flags.HasFlag(ImGuiWindowFlags.ChildMenu);
            var hasVisibleBg = !flags.HasFlag(ImGuiWindowFlags.NoBackground) &&
                               HasVisibleWindowBackground(win);

            var candidate = new WindowBlurCandidate(
                WindowName: windowName,
                IsActive: win->WasActive != 0,
                IsHidden: win->Hidden != 0,
                IsMainViewport: win->ViewportId == mainViewport.ID,
                IsChildWindow: isChild,
                IsNoBackground: flags.HasFlag(ImGuiWindowFlags.NoBackground),
                IsPopupOrMenu: isPopupOrMenu,
                IsTooltip: isTooltip,
                IsDockNodeHost: isDockHost,
                IsDockTabChild: isDockTabChild,
                HasVisibleBackground: hasVisibleBg,
                Pos: win->Pos,
                Size: win->Size,
                ViewportPos: vpPos,
                ViewportSize: vpSize);

            var decision = WindowBlurPolicy.EvaluateWindow(in candidate, settings);
            if (!decision.ShouldBlur)
            {
                if (collectInspector && win->ViewportId == mainViewport.ID && !WindowBlurPolicy.IsAlwaysIgnoredWindow(windowName))
                {
                    inspectedWindows.Add(new InspectedWindowEntry(
                        windowName,
                        WindowBlurPolicy.GetDisplayLabel(windowName),
                        decision.Category,
                        Blurred: false,
                        StatusText: $"跳过（{decision.SkipReason}）",
                        IsUserExcluded: WindowBlurPolicy.IsUserExcluded(windowName, settings.ExcludedWindows)));
                }
                continue;
            }

            anyEligibleWindow = true;

            if (settings.SuppressDalamudNativeBlur && NeutralizeDalamudNativeBlur(win->DrawList))
                lastFrameSuppressedNativeCount++;

            var injected = false;
            if (canDrawBackdrop)
            {
                var rect = WindowBlurPolicy.ComputeBackdropRect(win->Pos, win->Size, vpPos, vpSize);
                if (rect.IsValid)
                {
                    InjectWindowBackdrop(
                        win->DrawList,
                        in rect,
                        win->WindowRounding,
                        new ImTextureID(blurredSrv),
                        overlayU32,
                        borderU32);
                    injected = true;
                    lastFrameBlurredCount++;
                }
            }

            if (collectInspector)
            {
                inspectedWindows.Add(new InspectedWindowEntry(
                    windowName,
                    WindowBlurPolicy.GetDisplayLabel(windowName),
                    decision.Category,
                    Blurred: injected,
                    StatusText: injected ? "已模糊" : "准备中",
                    IsUserExcluded: false));
            }
        }

        if (anyEligibleWindow)
        {
            pendingGpuParams = new WindowBlurGpuParams(
                settings.BlurIterations,
                settings.BlurRadius,
                settings.HalfResolution,
                settings.Desaturation,
                settings.Brightness);
            captureScheduledThisFrame = true;

            var bgDrawList = ImGui.GetBackgroundDrawList(mainViewport);
            if (bgDrawList.Handle != null)
                bgDrawList.AddCallback(RenderCaptureCallback, null);
        }
    }

    private string ReadWindowName(ImGuiWindow* win)
    {
        if (win->Name == null)
            return string.Empty;

        if (windowNameCache.TryGetValue(win->ID, out var cached))
            return cached;

        var decoded = Marshal.PtrToStringUTF8((nint)win->Name) ?? string.Empty;
        windowNameCache[win->ID] = decoded;
        return decoded;
    }

    private static bool IsDockTabCoveredByOpaqueHost(ImGuiWindow* win, bool isDockHost)
    {
        if (isDockHost || !win->DockIsActive || win->DockNode == null)
            return false;

        var host = win->DockNode->HostWindow;
        if (host == null || host == win)
            return false;

        return !host->Flags.HasFlag(ImGuiWindowFlags.NoBackground);
    }

    private static bool NeutralizeDalamudNativeBlur(ImDrawList* drawList)
    {
        var cmdCount = drawList->CmdBuffer.Size;
        var cmds = drawList->CmdBuffer.Data;
        var neutralized = false;

        for (var i = 0; i < cmdCount; i++)
        {
            // Dalamud's Dx11Renderer identifies built-in blur commands by UserCallback == (void*)-1.
            // Zeroing ClipRect makes Dx11Renderer return BlurCallbackData to its pool without running Kawase passes.
            if (cmds[i].UserCallback == (void*)(-1))
            {
                cmds[i].ClipRect = Vector4.Zero;
                neutralized = true;
            }
        }

        return neutralized;
    }

    private static bool HasVisibleWindowBackground(ImGuiWindow* win)
    {
        var drawList = win->DrawList;
        if (drawList == null ||
            drawList->CmdBuffer.Size == 0 ||
            drawList->VtxBuffer.Size < 4 ||
            drawList->IdxBuffer.Size < 6)
        {
            return false;
        }

        var fontTexId = drawList->TextureIdStack.Size > 0
            ? drawList->TextureIdStack.Data[0]
            : default;

        var cmds = drawList->CmdBuffer.Data;
        var cmdCount = drawList->CmdBuffer.Size;
        var vtxData = drawList->VtxBuffer.Data;
        var vtxCount = (uint)drawList->VtxBuffer.Size;
        var idxData = drawList->IdxBuffer.Data;
        var idxCount = (uint)drawList->IdxBuffer.Size;

        var minX = float.MaxValue;
        var maxX = float.MinValue;
        var minY = float.MaxValue;
        var maxY = float.MinValue;
        var inspectedFontCmds = 0;

        for (var c = 0; c < cmdCount && inspectedFontCmds < 2; c++)
        {
            ref var cmd = ref cmds[c];
            if (cmd.UserCallback != null || cmd.ElemCount < 6)
                continue;

            // The first geometry command of a window with a visible background always uses the font atlas texture.
            if (inspectedFontCmds == 0 && fontTexId.Handle != 0 && cmd.TextureId.Handle != fontTexId.Handle)
                return false;

            if (fontTexId.Handle != 0 && cmd.TextureId.Handle != fontTexId.Handle)
                break;

            inspectedFontCmds++;
            var sampleCount = Math.Min(cmd.ElemCount, 72u);
            for (var k = 0u; k < sampleCount; k++)
            {
                var idxPos = cmd.IdxOffset + k;
                if (idxPos >= idxCount)
                    break;

                var vtxPos = cmd.VtxOffset + idxData[idxPos];
                if (vtxPos >= vtxCount)
                    continue;

                var vtx = vtxData[vtxPos];
                if ((vtx.Col >> 24) < 8u)
                    continue;

                if (vtx.Pos.X < minX) minX = vtx.Pos.X;
                if (vtx.Pos.X > maxX) maxX = vtx.Pos.X;
                if (vtx.Pos.Y < minY) minY = vtx.Pos.Y;
                if (vtx.Pos.Y > maxY) maxY = vtx.Pos.Y;
            }
        }

        if (minX > maxX || minY > maxY)
            return false;

        var coveredW = maxX - minX;
        var coveredH = maxY - minY;
        return coveredW >= win->Size.X - 8f &&
               coveredH >= MathF.Min(win->Size.Y * 0.45f, 18f);
    }

    private static void InjectWindowBackdrop(
        ImDrawList* drawListPtr,
        in ClampedBackdropRect rect,
        float windowRounding,
        ImTextureID blurredTexId,
        uint overlayU32,
        uint borderU32)
    {
        var drawList = new ImDrawListPtr(drawListPtr);
        var width = rect.Max.X - rect.Min.X;
        var height = rect.Max.Y - rect.Min.Y;
        var rounding = Math.Clamp(windowRounding, 0f, MathF.Min(width, height) * 0.5f);
        var roundFlags = BuildRoundFlags(in rect, rounding);

        var prevIdxCount = (uint)drawListPtr->IdxBuffer.Size;

        drawList.PushClipRect(rect.Min, rect.Max, intersectWithCurrentClipRect: false);
        drawList.AddImageRounded(
            blurredTexId,
            rect.Min,
            rect.Max,
            rect.UvMin,
            rect.UvMax,
            0xFFFFFFFFu,
            rounding,
            roundFlags);

        if (overlayU32 != 0u)
            drawList.AddRectFilled(rect.Min, rect.Max, overlayU32, rounding, roundFlags);

        drawList.PopClipRect();

        PrependNewCommands(drawListPtr, prevIdxCount);

        if (borderU32 != 0u)
        {
            drawList.PushClipRect(rect.Min, rect.Max, intersectWithCurrentClipRect: false);
            drawList.AddDrawCmd();
            drawList.AddRect(
                rect.Min + new Vector2(0.5f, 0.5f),
                rect.Max - new Vector2(0.5f, 0.5f),
                borderU32,
                MathF.Max(0f, rounding - 0.5f),
                roundFlags,
                1f);
            drawList.PopClipRect();
        }
    }

    private static ImDrawFlags BuildRoundFlags(in ClampedBackdropRect rect, float rounding)
    {
        if (rounding <= 0.01f)
            return ImDrawFlags.RoundCornersNone;

        var flags = ImDrawFlags.None;
        if (rect.RoundTopLeft) flags |= ImDrawFlags.RoundCornersTopLeft;
        if (rect.RoundTopRight) flags |= ImDrawFlags.RoundCornersTopRight;
        if (rect.RoundBottomLeft) flags |= ImDrawFlags.RoundCornersBottomLeft;
        if (rect.RoundBottomRight) flags |= ImDrawFlags.RoundCornersBottomRight;
        return flags == ImDrawFlags.None ? ImDrawFlags.RoundCornersNone : flags;
    }

    private static void PrependNewCommands(ImDrawList* drawList, uint prevIdxCount)
    {
        var cmdCount = drawList->CmdBuffer.Size;
        if (cmdCount <= 1)
            return;

        var cmds = drawList->CmdBuffer.Data;
        var firstNew = -1;
        var lastNew = -1;

        for (var i = 0; i < cmdCount; i++)
        {
            if (cmds[i].UserCallback == null &&
                cmds[i].ElemCount > 0 &&
                cmds[i].IdxOffset >= prevIdxCount)
            {
                if (firstNew < 0)
                    firstNew = i;
                lastNew = i;
            }
        }

        if (firstNew <= 0 || lastNew < firstNew)
            return;

        var moveCount = lastNew - firstNew + 1;
        if (moveCount > 8)
            return;

        var scratch = stackalloc ImDrawCmd[moveCount];
        var cmdSize = (long)sizeof(ImDrawCmd);
        Buffer.MemoryCopy(cmds + firstNew, scratch, moveCount * cmdSize, moveCount * cmdSize);
        Buffer.MemoryCopy(cmds, cmds + moveCount, firstNew * cmdSize, firstNew * cmdSize);
        Buffer.MemoryCopy(scratch, cmds, moveCount * cmdSize, moveCount * cmdSize);
    }
}
