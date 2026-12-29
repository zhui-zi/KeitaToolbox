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
    private readonly record struct InspectedWindowEntry(
        string WindowName,
        string DisplayLabel,
        WindowBlurCategory Category,
        bool Blurred,
        string StatusText,
        ExclusionMatch ExclusionMatch);

    private static readonly ImGuiContextHookCallback RenderPreCallback = OnRenderPreStatic;
    private static readonly ImDrawCallback RenderCaptureCallback = OnRenderCaptureStatic;

    private static WindowBlurFeature? activeInstance;

    private readonly Action openSettingsAction;
    private readonly WindowBlurRenderer renderer = new();
    private readonly List<InspectedWindowEntry> inspectedWindows = [];
    private readonly Dictionary<uint, string> windowNameCache = [];

    private uint renderPreHookId;
    private bool hookInstalled;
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
        // Never touch native ImGui context hooks in the plugin constructor (which may run on a worker thread).
        Plugin.PluginInterface.UiBuilder.Draw += SyncLifecycleOnUiThread;
    }

    public bool IsHooksActive => hookInstalled;

    internal void ToggleEnabled()
    {
        var settings = Plugin.Config.WindowBlur;
        settings.Enabled = !settings.Enabled;
        if (settings.Enabled)
            renderer.ResetFault();
        Plugin.Config.Save();
    }

    internal static bool ShouldSoftenWindow(string windowName)
    {
        var settings = Plugin.Config.WindowBlur;
        if (!settings.Enabled ||
            !settings.OverrideThemeOpacity ||
            !settings.BlurNormalWindows)
        {
            return false;
        }

        return !WindowBlurPolicy.IsUserExcluded(windowName, settings.ExcludedWindows);
    }

    public void Dispose()
    {
        if (disposed)
            return;

        disposed = true;
        captureScheduledThisFrame = false;
        Interlocked.CompareExchange(ref activeInstance, null, this);
        Plugin.PluginInterface.UiBuilder.Draw -= SyncLifecycleOnUiThread;
        RemoveRenderPreHook();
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
            Plugin.Config.Save();
            Plugin.Chat.Print("[Keita 工具箱] 已关闭全局主题模糊。");
            return true;
        }

        settings.Enabled = !settings.Enabled;
        if (settings.Enabled)
            renderer.ResetFault();
        Plugin.Config.Save();
        Plugin.Chat.Print(settings.Enabled
            ? "[Keita 工具箱] 已开启全局主题模糊。"
            : "[Keita 工具箱] 已关闭全局主题模糊。");
        return true;
    }

    public void DrawSettings()
    {
        var settings = Plugin.Config.WindowBlur;
        var scale = PluginUi.Scale;

        Plugin.DrawFeatureToggle(
            "全局主题模糊（ComputeShader 高斯磨砂）",
            settings.Enabled,
            value =>
            {
                settings.Enabled = value;
                if (value)
                    renderer.ResetFault();
            });

        Plugin.DrawCommandHelp(
            "/ktb blur（切换模糊开关）",
            "/ktb blur on（开启模糊）",
            "/ktb blur off（关闭模糊）",
            "/ktb blur settings（打开模糊设置）");

        DrawStatusBanner(settings);
        ImGui.Spacing();

        DrawPresetRow(settings);
        ImGui.Spacing();

        using (var blurCard = PluginUi.BeginFeatureCard(
            "ui.window_blur",
            "模糊与磨砂质感",
            "高斯迭代次数、扩散半径、去饱和度与玻璃描边",
            badgeText: $"{settings.BlurIterations} 次 · {settings.BlurRadius:0.00}x",
            badgeTone: settings.Enabled ? StatusTone.Info : StatusTone.Neutral,
            defaultOpen: true))
        {
            if (blurCard.IsOpen)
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
                    ImGui.SetTooltip("磨砂底层叠色（位于模糊画面之上、窗口背景之下）");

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
        }

        using (var themeCard = PluginUi.BeginFeatureCard(
            "ui.window_blur_theme",
            "卫月主题适配",
            "背景不透明度柔化与原生模糊接管",
            enabled: settings.OverrideThemeOpacity,
            defaultOpen: true))
        {
            if (themeCard.IsOpen)
            {
                var overrideOpacity = settings.OverrideThemeOpacity;
                if (ImGui.Checkbox("自动柔化已模糊窗口的背景不透明度", ref overrideOpacity))
                {
                    settings.OverrideThemeOpacity = overrideOpacity;
                    Plugin.Config.Save();
                }
                Plugin.DrawHelp(
                    "仅对本帧实际施加模糊的窗口直接柔化其背景与标题栏绘制顶点，绝不改写共享的 ImGui 全局主题，" +
                    "因此不会影响卫月样式编辑器保存/切换主题，也不会误改已排除窗口的透明度。");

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
                Plugin.DrawHelp("仅在自定义模糊贴图成功注入该窗口时才会屏蔽卫月原生模糊，切换降采样或重建纹理时平滑衔接。");
            }
        }

        using (var scopeCard = PluginUi.BeginFeatureCard(
            "ui.window_blur_scope",
            "作用范围与排除名单",
            "按窗口类型控制模糊并管理自定义排除规则",
            badgeText: settings.ExcludedWindows.Count > 0 ? $"已排除 {settings.ExcludedWindows.Count}" : null,
            badgeTone: StatusTone.Info))
        {
            if (scopeCard.IsOpen)
            {
                var blurNormal = settings.BlurNormalWindows;
                if (ImGui.Checkbox("普通窗口（含卫月本体、WindowSystem 与裸 ImGui.Begin 插件）", ref blurNormal))
                {
                    settings.BlurNormalWindows = blurNormal;
                    Plugin.Config.Save();
                }

                var blurPopups = settings.BlurPopupsAndMenus;
                if (ImGui.Checkbox("弹窗、下拉框、右键菜单、二级菜单与模态对话框", ref blurPopups))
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

                PluginUi.DrawSectionHeader("手动排除名单");

                ImGui.SetNextItemWidth(260f * scale);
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
        }

        using var inspectorCard = PluginUi.BeginFeatureCard(
            "ui.window_blur_inspector",
            "实时窗口检测与快捷排除",
            "展开后实时查看主视口内 ImGui 窗口模糊状态",
            badgeText: inspectorExpanded && settings.Enabled ? $"{inspectedWindows.Count} 窗口" : null,
            badgeTone: StatusTone.Info);
        inspectorExpanded = inspectorCard.IsOpen;
        if (inspectorExpanded)
            DrawLiveWindowInspector();
    }

    private void DrawStatusBanner(WindowBlurSettings settings)
    {
        if (renderer.IsFaulted)
        {
            PluginUi.DrawStatusBanner(StatusTone.Danger, $"渲染器异常：{renderer.LastError}");
            if (ImGui.Button("重试初始化模糊渲染器"))
                renderer.ResetFault();
            return;
        }

        if (!settings.Enabled)
        {
            PluginUi.DrawStatusBanner(StatusTone.Neutral, "状态：未启用（零 GPU 与显存开销）。");
            return;
        }

        if (!hookInstalled)
        {
            PluginUi.DrawStatusBanner(StatusTone.Warning, "ImGui 上下文钩子正在等待渲染线程就绪……");
            return;
        }

        var status = renderer.BlurTextureWidth > 0
            ? $"状态：运行中 · 模糊贴图 {renderer.BlurTextureWidth}×{renderer.BlurTextureHeight}（源 {renderer.CaptureTextureWidth}×{renderer.CaptureTextureHeight}）· 当前帧已模糊 {lastFrameBlurredCount} 个窗口"
            : "状态：等待首帧捕获……";
        if (lastFrameSuppressedNativeCount > 0)
            status += $" · 已接管 {lastFrameSuppressedNativeCount} 个卫月原生模糊窗口";

        PluginUi.DrawStatusBanner(StatusTone.Success, status);
    }

    private static void DrawPresetRow(WindowBlurSettings settings)
    {
        var scale = PluginUi.Scale;
        var rightBound = ImGui.GetCursorScreenPos().X + MathF.Max(160f * scale, ImGui.GetContentRegionAvail().X);
        ImGui.AlignTextToFramePadding();
        ImGui.TextColored(PluginUi.SecondaryTextColor, "快捷预设");

        var presets = new (string Label, WindowBlurPreset Preset)[]
        {
            ("MissFisher 经典磨砂", WindowBlurPreset.MissFisherFrosted),
            ("轻盈通透玻璃", WindowBlurPreset.ClearGlass),
            ("深色高对比护眼", WindowBlurPreset.DeepDarkReadable),
            ("仅模糊不改主题透明", WindowBlurPreset.FollowThemeOpacity),
        };

        for (var i = 0; i < presets.Length; i++)
        {
            var (label, preset) = presets[i];
            var btnW = ImGui.CalcTextSize(label).X + ImGui.GetStyle().FramePadding.X * 2f + 4f * scale;
            ImGui.SameLine(0f, 6f * scale);
            if (ImGui.GetCursorScreenPos().X + btnW > rightBound && i > 0)
                ImGui.NewLine();
            if (ImGui.SmallButton(label))
            {
                WindowBlurPolicy.ApplyPreset(settings, preset);
                Plugin.Config.Save();
            }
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

        var scale = PluginUi.Scale;
        if (!ImGui.BeginTable(
                "###WindowBlurInspectorTable",
                4,
                ImGuiTableFlags.BordersInnerH | ImGuiTableFlags.RowBg | ImGuiTableFlags.SizingStretchProp,
                new Vector2(-PluginUi.CurrentRightInset, 0f)))
        {
            return;
        }

        try
        {
            ImGui.TableSetupColumn("窗口名称", ImGuiTableColumnFlags.WidthStretch, 2.4f);
            ImGui.TableSetupColumn("类型", ImGuiTableColumnFlags.WidthFixed, 72f * scale);
            ImGui.TableSetupColumn("状态", ImGuiTableColumnFlags.WidthStretch, 1.3f);
            ImGui.TableSetupColumn("操作", ImGuiTableColumnFlags.WidthFixed, 84f * scale);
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
                ImGui.TextColored(item.Blurred ? PluginUi.SuccessColor : PluginUi.SecondaryTextColor, item.StatusText);

                ImGui.TableNextColumn();
                switch (item.ExclusionMatch.Kind)
                {
                    case ExclusionMatchKind.ExactOrStableId:
                        if (ImGui.SmallButton("取消排除"))
                            RemoveSingleWindowExclusions(item.WindowName);
                        break;

                    case ExclusionMatchKind.Wildcard:
                        ImGui.TextDisabled("通配规则");
                        if (ImGui.IsItemHovered())
                            ImGui.SetTooltip($"由共享通配规则“{item.ExclusionMatch.MatchedPattern}”排除，请在上方排除名单中管理该规则。");
                        break;

                    default:
                        if (ImGui.SmallButton("排除"))
                        {
                            var stableId = WindowBlurPolicy.ExtractStableId(item.WindowName);
                            AddExclusionPattern(stableId.Length > 3 ? stableId : item.WindowName);
                        }
                        break;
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

    private void RemoveSingleWindowExclusions(string windowName)
    {
        var removed = WindowBlurPolicy.RemoveSingleWindowExclusions(
            windowName,
            Plugin.Config.WindowBlur.ExcludedWindows);
        if (removed > 0)
            Plugin.Config.Save();
    }

    // Runs exclusively on the ImGui render thread (inside UiBuilder.Draw) between frames.
    private void SyncLifecycleOnUiThread()
    {
        if (disposed)
            return;

        var settings = Plugin.Config.WindowBlur;
        if (!settings.Enabled)
        {
            captureScheduledThisFrame = false;
            lastFrameBlurredCount = 0;
            lastFrameSuppressedNativeCount = 0;
            hasPreviousViewportState = false;
            if (inspectedWindows.Count > 0)
                inspectedWindows.Clear();

            if (hookInstalled)
                RemoveRenderPreHook();

            // Safe to release all GPU textures here because the previous frame's RenderDrawData has already finished.
            if (renderer.CaptureTextureWidth > 0 || renderer.BlurTextureWidth > 0)
                renderer.ReleaseAllTexturesNow();

            return;
        }

        if (!hookInstalled)
            EnsureRenderPreHookInstalled();
    }

    private void EnsureRenderPreHookInstalled()
    {
        if (hookInstalled || disposed)
            return;

        var ctx = ImGui.GetCurrentContext();
        if (ctx.Handle == null)
            return;

        try
        {
            var renderPreHook = new ImGuiContextHook(
                type: ImGuiContextHookType.RenderPre,
                callback: RenderPreCallback);
            renderPreHookId = ImGuiP.AddContextHook(ctx, ref renderPreHook);
            hookInstalled = renderPreHookId != 0;
        }
        catch (Exception ex)
        {
            Plugin.Log.Error(ex, "Failed to install ImGui RenderPre hook for WindowBlurFeature.");
            RemoveRenderPreHook();
        }
    }

    private void RemoveRenderPreHook()
    {
        if (renderPreHookId != 0)
        {
            var ctx = ImGui.GetCurrentContext();
            if (ctx.Handle != null)
                ImGuiP.RemoveContextHook(ctx, renderPreHookId);
        }

        renderPreHookId = 0;
        hookInstalled = false;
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

    private static void OnRenderCaptureStatic(ImDrawList* drawList, ImDrawCmd* cmd)
    {
        var instance = Volatile.Read(ref activeInstance);
        if (instance == null || instance.disposed || !instance.captureScheduledThisFrame)
            return;

        instance.captureScheduledThisFrame = false;
        instance.renderer.CaptureAndBlurFromActiveContext(in instance.pendingGpuParams);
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
            // Use Active (current frame) rather than WasActive (previous frame) so first-frame and closed windows track accurately.
            if (win == null || win->Active == 0 || win->Hidden != 0 || win->DrawList == null)
                continue;

            var flags = win->Flags;
            var isTooltip = flags.HasFlag(ImGuiWindowFlags.Tooltip);
            var isPopupOrMenu = flags.HasFlag(ImGuiWindowFlags.Popup) ||
                                flags.HasFlag(ImGuiWindowFlags.Modal) ||
                                flags.HasFlag(ImGuiWindowFlags.ChildMenu);
            // Nested submenus carry both ChildWindow and ChildMenu; only skip true inline BeginChild regions.
            var isInlineChild = WindowBlurPolicy.IsInlineChildWindow(
                flags.HasFlag(ImGuiWindowFlags.ChildWindow),
                isPopupOrMenu,
                isTooltip);
            if (isInlineChild)
                continue;

            var windowName = ReadWindowName(win);
            var isDockHost = flags.HasFlag(ImGuiWindowFlags.DockNodeHost);
            var isDockTabChild = IsDockTabCoveredByOpaqueHost(win, isDockHost);
            var bgAnalysis = !flags.HasFlag(ImGuiWindowFlags.NoBackground)
                ? AnalyzeOpeningBackgroundCommand(win, out var bgCmdIndex)
                : SetInvalidBackgroundCmd(out bgCmdIndex);

            var candidate = new WindowBlurCandidate(
                WindowName: windowName,
                IsActive: win->Active != 0,
                IsHidden: win->Hidden != 0,
                IsMainViewport: win->ViewportId == mainViewport.ID,
                IsChildWindow: isInlineChild,
                IsNoBackground: flags.HasFlag(ImGuiWindowFlags.NoBackground),
                IsPopupOrMenu: isPopupOrMenu,
                IsTooltip: isTooltip,
                IsDockNodeHost: isDockHost,
                IsDockTabChild: isDockTabChild,
                HasVisibleBackground: bgAnalysis.HasVisibleBackground,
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
                        ExclusionMatch: WindowBlurPolicy.FindExclusionMatch(windowName, settings.ExcludedWindows)));
                }
                continue;
            }

            anyEligibleWindow = true;

            var injected = false;
            if (canDrawBackdrop)
            {
                var rect = WindowBlurPolicy.ComputeBackdropRect(win->Pos, win->Size, vpPos, vpSize);
                if (rect.IsValid)
                {
                    // Soften only this blurred window's own background/titlebar vertices; global ImGuiStyle stays untouched.
                    if (settings.OverrideThemeOpacity && bgCmdIndex >= 0)
                    {
                        var bodyMaxAlpha = decision.Category == WindowBlurCategory.NormalWindow
                            ? settings.WindowBgMaxAlpha
                            : settings.PopupBgMaxAlpha;
                        SoftenOpeningBackgroundCommand(
                            win->DrawList,
                            bgCmdIndex,
                            in bgAnalysis,
                            bodyMaxAlpha,
                            settings.TitleBgMaxAlpha);
                    }

                    // Suppress Dalamud's native Kawase blur only once our custom blurred backdrop is actually injected.
                    if (settings.SuppressDalamudNativeBlur && NeutralizeDalamudNativeBlur(win->DrawList))
                        lastFrameSuppressedNativeCount++;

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
                    ExclusionMatch: new ExclusionMatch(ExclusionMatchKind.None, string.Empty)));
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

    private static WindowBackgroundAnalysis SetInvalidBackgroundCmd(out int cmdIndex)
    {
        cmdIndex = -1;
        return default;
    }

    private static WindowBackgroundAnalysis AnalyzeOpeningBackgroundCommand(ImGuiWindow* win, out int cmdIndex)
    {
        cmdIndex = -1;
        var drawList = win->DrawList;
        if (drawList == null ||
            drawList->Data == null ||
            drawList->CmdBuffer.Size == 0 ||
            drawList->VtxBuffer.Size < 4 ||
            drawList->IdxBuffer.Size < 6)
        {
            return default;
        }

        var fontTexId = drawList->TextureIdStack.Size > 0
            ? drawList->TextureIdStack.Data[0]
            : default;
        var cmds = drawList->CmdBuffer.Data;
        var cmdCount = drawList->CmdBuffer.Size;

        for (var c = 0; c < cmdCount; c++)
        {
            ref var cmd = ref cmds[c];
            if (cmd.UserCallback != null || cmd.ElemCount < 6)
                continue;

            // The opening geometry command of a window with a visible background always uses the font atlas texture.
            if (fontTexId.Handle != 0 && cmd.TextureId.Handle != fontTexId.Handle)
                return default;

            if (!TryGetCommandGeometry(drawList, in cmd, out var vertices, out var indices))
                return default;

            var hasTitleBar = !win->Flags.HasFlag(ImGuiWindowFlags.NoTitleBar);
            var titleBarHeight = 0f;
            if (hasTitleBar)
            {
                var titleRect = new ImGuiWindowPtr(win).TitleBarRect();
                titleBarHeight = MathF.Max(0f, titleRect.Max.Y - titleRect.Min.Y);
            }

            var analysis = WindowBlurPolicy.AnalyzeWindowBackground(
                vertices,
                indices,
                drawList->Data->TexUvWhitePixel,
                win->Pos,
                win->Size,
                titleBarHeight,
                hasTitleBar,
                win->Collapsed != 0);
            if (analysis.HasVisibleBackground)
                cmdIndex = c;
            return analysis;
        }

        return default;
    }

    private static void SoftenOpeningBackgroundCommand(
        ImDrawList* drawList,
        int cmdIndex,
        in WindowBackgroundAnalysis analysis,
        float bodyMaxAlpha,
        float titleMaxAlpha)
    {
        if (cmdIndex < 0 || cmdIndex >= drawList->CmdBuffer.Size)
            return;

        ref var cmd = ref drawList->CmdBuffer.Data[cmdIndex];
        if (!TryGetCommandGeometry(drawList, in cmd, out var vertices, out var indices))
            return;

        WindowBlurPolicy.SoftenBackgroundVertices(vertices, indices, in analysis, bodyMaxAlpha, titleMaxAlpha);
    }

    private static bool TryGetCommandGeometry(
        ImDrawList* drawList,
        in ImDrawCmd cmd,
        out Span<BlurGeometryVertex> vertices,
        out ReadOnlySpan<ushort> indices)
    {
        vertices = default;
        indices = default;

        var vtxOffset = (int)cmd.VtxOffset;
        var idxOffset = (int)cmd.IdxOffset;
        if (vtxOffset < 0 ||
            idxOffset < 0 ||
            vtxOffset >= drawList->VtxBuffer.Size ||
            idxOffset >= drawList->IdxBuffer.Size)
        {
            return false;
        }

        var vtxCount = drawList->VtxBuffer.Size - vtxOffset;
        var idxCount = Math.Min((int)cmd.ElemCount, drawList->IdxBuffer.Size - idxOffset);
        if (vtxCount < 4 || idxCount < 6)
            return false;

        vertices = new Span<BlurGeometryVertex>((BlurGeometryVertex*)drawList->VtxBuffer.Data + vtxOffset, vtxCount);
        indices = new ReadOnlySpan<ushort>(drawList->IdxBuffer.Data + idxOffset, idxCount);
        return true;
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
