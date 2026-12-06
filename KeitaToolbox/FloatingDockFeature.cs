using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using System.Runtime.InteropServices;
using System.Text;
using Dalamud.Bindings.ImGui;
using Dalamud.Game.Gui.Dtr;
using Dalamud.Game.Text.SeStringHandling;
using Dalamud.Hooking;
using Dalamud.Interface.Utility;

namespace KeitaToolbox;

internal sealed unsafe class FloatingDockFeature : IDisposable
{
    private const string DtrEntryName = "KeitaToolbox-FloatingDock";
    private const ushort ActiveBarColor = 506;
    private static readonly Vector2 OffscreenPos = new(-32000f, -32000f);

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate byte ImGuiBeginDelegate(byte* name, byte* pOpen, ImGuiWindowFlags flags);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)]
    private static extern nint GetModuleHandleW(string lpModuleName);

    private readonly Action openSettingsAction;
    private readonly IDtrBarEntry dtrEntry;
    private readonly Dictionary<string, WindowRuntimeState> runtimeStates = new(StringComparer.Ordinal);
    private readonly List<ScannedWindowCandidate> scannedCandidates = [];

    private nint loadedCimguiHandle;
    private Hook<ImGuiBeginDelegate>? beginHook;
    private CompiledRuleSet compiledRules = CompiledRuleSet.Empty;
    private FloatingDockTrayLayout? frameLayout;
    private int frameLayoutFrame = -1;
    private int lastKnownImGuiFrame = -1;
    private bool drawerOpen;
    private bool isPinned;
    private int justOpenedFrames;
    private bool trackedIconMouseDown;
    private bool pendingAutoCloseAfterClick;
    private Vector2 anchorMin;
    private Vector2 anchorMax;
    private bool hasAnchor;
    private bool showAllTopLevelCandidates;
    private string customWindowInput = string.Empty;
    private string customLabelInput = string.Empty;
    private bool disposed;
    private string lastDtrText = string.Empty;
    private string lastDtrTooltip = string.Empty;
    private bool lastDtrDrawerOpen;

    public FloatingDockFeature(Action openSettingsAction)
    {
        this.openSettingsAction = openSettingsAction;
        dtrEntry = Plugin.DtrBar.Get(DtrEntryName);
        dtrEntry.OnClick = OnDtrClick;
        RebuildCompiledRules();
        InstallBeginHook();
        Plugin.PluginInterface.UiBuilder.Draw += Draw;
        UpdateDtrEntry(force: true);
    }

    public bool IsHookActive => beginHook is { IsEnabled: true };

    public void Dispose()
    {
        if (disposed)
            return;

        disposed = true;
        drawerOpen = false;
        Plugin.PluginInterface.UiBuilder.Draw -= Draw;

        try
        {
            RestoreAllTrackedWindows();
        }
        catch (Exception ex)
        {
            Plugin.Log.Warning(ex, "Failed to restore docked floating windows during dispose.");
        }

        try
        {
            beginHook?.Dispose();
            beginHook = null;
        }
        catch (Exception ex)
        {
            Plugin.Log.Error(ex, "Failed to dispose ImGui.Begin hook for floating dock.");
        }

        if (loadedCimguiHandle != nint.Zero)
        {
            NativeLibrary.Free(loadedCimguiHandle);
            loadedCimguiHandle = nint.Zero;
        }

        dtrEntry.Remove();
    }

    public void Update()
    {
        if (disposed)
            return;

        UpdateDtrEntry(force: false);
    }

    public void ToggleDrawer()
    {
        if (!Plugin.Config.FloatingDock.Enabled)
        {
            Plugin.Chat.PrintError("[Keita 工具箱] 请先在「系统与关于 → 界面与系统」中启用悬浮窗收纳。");
            return;
        }

        CaptureAnchorFromDtrEntry(null);
        SetDrawerOpen(!drawerOpen);
    }

    public bool IsWindowDocked(string windowName)
    {
        if (!Plugin.Config.FloatingDock.Enabled || string.IsNullOrEmpty(windowName))
            return false;

        foreach (var entry in Plugin.Config.FloatingDock.Entries)
        {
            if (entry.Enabled && FloatingDockPolicy.MatchesWindow(entry.WindowName, windowName))
                return true;
        }

        return false;
    }

    public void DrawSettings()
    {
        var settings = Plugin.Config.FloatingDock;
        if (Plugin.DrawFeatureToggle(
                "悬浮窗收纳（基本情报栏）",
                settings.Enabled,
                value => settings.Enabled = value))
        {
            if (!settings.Enabled)
            {
                drawerOpen = false;
                RestoreAllTrackedWindows();
            }

            RebuildCompiledRules();
            UpdateDtrEntry(force: true);
        }

        Plugin.DrawHelp(
            "将其他插件（AEAssist、KodakkuAssist、DalamudACT、OmniToolbox 等）以及本插件的悬浮图标统一收纳到游戏“基本情报”栏的一个按钮中。" +
            "平时自动隐藏，点击基本情报栏按钮后在托盘中整齐展开，原悬浮窗的左键、右键、中键、悬停提示与右键菜单均可正常使用。");
        Plugin.DrawCommandHelp("/ktb dock", "/ktb dock settings");

        if (!IsHookActive)
        {
            Plugin.DrawColoredWrapped(
                new Vector4(1f, 0.42f, 0.35f, 1f),
                "未能挂载 cimgui 窗口拦截钩子，悬浮窗收纳当前无法接管其他插件窗口。请检查 Dalamud 日志。");
        }

        var scale = MathF.Max(1f, ImGuiHelpers.GlobalScale);
        if (ImGui.Button(drawerOpen ? "收起托盘" : "展开托盘"))
        {
            if (!settings.Enabled)
            {
                settings.Enabled = true;
                Plugin.Config.Save();
                RebuildCompiledRules();
                UpdateDtrEntry(force: true);
            }

            CaptureAnchorFromDtrEntry(null);
            SetDrawerOpen(!drawerOpen);
        }

        ImGui.SameLine();
        if (ImGui.Button("补充常见插件预设"))
            AddBuiltInPresets();

        ImGui.SameLine();
        if (ImGui.Button("全部恢复原位"))
        {
            drawerOpen = false;
            RestoreAllTrackedWindows();
        }

        ImGui.Spacing();
        ImGui.SetNextItemWidth(160f * scale);
        var barLabel = settings.BarLabel;
        if (ImGui.InputText("基本情报栏按钮文字", ref barLabel, 32))
        {
            settings.BarLabel = barLabel;
            Plugin.Config.Save();
            UpdateDtrEntry(force: true);
        }

        if (ImGui.IsItemDeactivatedAfterEdit())
        {
            var normalized = string.IsNullOrWhiteSpace(settings.BarLabel)
                ? "悬浮窗"
                : settings.BarLabel.Trim();
            if (!string.Equals(settings.BarLabel, normalized, StringComparison.Ordinal))
            {
                settings.BarLabel = normalized;
                Plugin.Config.Save();
                UpdateDtrEntry(force: true);
            }
        }

        DrawCheckbox(
            "在按钮文字后显示当前活跃数量",
            settings.ShowActiveCount,
            value => settings.ShowActiveCount = value,
            () => UpdateDtrEntry(force: true));
        DrawCheckbox(
            "没有活跃的已收纳悬浮窗时隐藏基本情报栏按钮",
            settings.HideBarWhenEmpty,
            value => settings.HideBarWhenEmpty = value,
            () => UpdateDtrEntry(force: true));
        DrawCheckbox(
            "在展开托盘中显示图标下方名称",
            settings.ShowLabels,
            value => settings.ShowLabels = value,
            InvalidateFrameLayout);
        DrawCheckbox(
            "点击托盘外部或按 Esc 自动收起",
            settings.AutoCloseOnClickOutside,
            value => settings.AutoCloseOnClickOutside = value);
        DrawCheckbox(
            "左键点击图标后自动收起（未弹出菜单时）",
            settings.AutoCloseAfterIconClick,
            value => settings.AutoCloseAfterIconClick = value);

        ImGui.SetNextItemWidth(140f * scale);
        var maxColumns = settings.MaxColumns;
        if (ImGui.SliderInt("托盘每行最多图标数", ref maxColumns, 1, 12))
        {
            settings.MaxColumns = Math.Clamp(maxColumns, 1, 12);
            Plugin.Config.Save();
            InvalidateFrameLayout();
        }

        ImGui.Spacing();
        ImGui.Separator();
        ImGui.Spacing();
        DrawConfiguredEntriesSection(scale);

        ImGui.Spacing();
        ImGui.Separator();
        ImGui.Spacing();
        DrawScannerSection(scale);
    }

    private void InstallBeginHook()
    {
        try
        {
            var moduleHandle = GetModuleHandleW("cimgui.dll");
            if (moduleHandle == nint.Zero)
            {
                if (!NativeLibrary.TryLoad("cimgui", typeof(ImGui).Assembly, null, out loadedCimguiHandle) &&
                    !NativeLibrary.TryLoad("cimgui.dll", out loadedCimguiHandle))
                {
                    Plugin.Log.Warning("FloatingDock could not locate cimgui.dll.");
                    return;
                }

                moduleHandle = loadedCimguiHandle;
            }

            if (!NativeLibrary.TryGetExport(moduleHandle, "igBegin", out var address) || address == nint.Zero)
            {
                Plugin.Log.Warning("FloatingDock could not resolve cimgui export igBegin.");
                if (loadedCimguiHandle != nint.Zero)
                {
                    NativeLibrary.Free(loadedCimguiHandle);
                    loadedCimguiHandle = nint.Zero;
                }

                return;
            }

            beginHook = Plugin.Interop.HookFromAddress<ImGuiBeginDelegate>(address, OnImGuiBegin);
            beginHook.Enable();
        }
        catch (Exception ex)
        {
            Plugin.Log.Error(ex, "Failed to install cimgui igBegin hook for FloatingDock.");
            beginHook?.Dispose();
            beginHook = null;
            if (loadedCimguiHandle != nint.Zero)
            {
                NativeLibrary.Free(loadedCimguiHandle);
                loadedCimguiHandle = nint.Zero;
            }
        }
    }

    private byte OnImGuiBegin(byte* name, byte* pOpen, ImGuiWindowFlags flags)
    {
        var hook = beginHook;
        if (hook == null)
            return 0;

        if (disposed || name == null || !Plugin.Config.FloatingDock.Enabled)
            return hook.Original(name, pOpen, flags);

        var rules = compiledRules;
        if (rules.Rules.Length == 0)
            return hook.Original(name, pOpen, flags);

        CompiledRule? matchedRule;
        try
        {
            matchedRule = rules.Match(name);
        }
        catch
        {
            return hook.Original(name, pOpen, flags);
        }

        if (matchedRule == null)
            return hook.Original(name, pOpen, flags);

        try
        {
            var ctx = ImGuiNative.GetCurrentContext();
            var viewport = ImGuiNative.GetMainViewport();
            if (ctx == null || viewport == null)
                return hook.Original(name, pOpen, flags);

            var currentFrame = ctx->FrameCount;
            lastKnownImGuiFrame = currentFrame;
            var state = GetOrCreateRuntimeState(matchedRule.Key, name, currentFrame);

            // Capture the window's original screen position once before relocating it.
            if (!state.HasSavedPos)
            {
                var existing = FindWindowByNameRaw(ctx, name);
                if (existing != null &&
                    existing->Pos.X > -10000f &&
                    existing->Pos.Y > -10000f)
                {
                    state.SavedOriginalPos = existing->Pos;
                    state.HasSavedPos = true;
                }
                else if ((ctx->NextWindowData.Flags & ImGuiNextWindowDataFlags.HasPos) != 0 &&
                         ctx->NextWindowData.PosVal.X > -10000f &&
                         ctx->NextWindowData.PosVal.Y > -10000f)
                {
                    state.SavedOriginalPos = ctx->NextWindowData.PosVal;
                    state.HasSavedPos = true;
                }
            }

            if (drawerOpen)
            {
                var layout = EnsureFrameLayout(currentFrame, viewport);
                var slotPos = ResolveSlotPosition(layout, matchedRule.Key, currentFrame, viewport);
                ImGuiNative.SetNextWindowViewport(viewport->ID);
                ImGuiNative.SetNextWindowPos(slotPos, ImGuiCond.Always, Vector2.Zero);

                // Prevent ImGui from persisting temporary tray coordinates into dalamudUI.ini.
                var dockedFlags = flags |
                                  ImGuiWindowFlags.NoMove |
                                  ImGuiWindowFlags.NoSavedSettings;
                var result = hook.Original(name, pOpen, dockedFlags);
                var currentWindow = ctx->CurrentWindow;
                if (currentWindow != null)
                {
                    currentWindow->HiddenFramesForRenderOnly = 0;
                    UpdateStateFromWindow(state, currentWindow);
                }

                return result;
            }
            else
            {
                ImGuiNative.SetNextWindowViewport(viewport->ID);
                ImGuiNative.SetNextWindowPos(OffscreenPos, ImGuiCond.Always, Vector2.Zero);

                var hiddenFlags = flags |
                                  ImGuiWindowFlags.NoInputs |
                                  ImGuiWindowFlags.NoNav |
                                  ImGuiWindowFlags.NoFocusOnAppearing |
                                  ImGuiWindowFlags.NoBringToFrontOnFocus |
                                  ImGuiWindowFlags.NoMove |
                                  ImGuiWindowFlags.NoSavedSettings;
                var result = hook.Original(name, pOpen, hiddenFlags);
                var currentWindow = ctx->CurrentWindow;
                if (currentWindow != null)
                {
                    currentWindow->HiddenFramesForRenderOnly = 1;
                    UpdateStateFromWindow(state, currentWindow);
                }

                return result;
            }
        }
        catch (Exception ex)
        {
            Plugin.Log.Error(ex, "FloatingDock igBegin detour failed; falling back to original Begin.");
            return hook.Original(name, pOpen, flags);
        }
    }

    private void Draw()
    {
        if (disposed || !Plugin.Config.DisclaimerAccepted || !Plugin.Config.FloatingDock.Enabled)
            return;

        var ctx = ImGuiNative.GetCurrentContext();
        var viewport = ImGuiNative.GetMainViewport();
        if (ctx == null || viewport == null)
            return;

        lastKnownImGuiFrame = ctx->FrameCount;

        if (!drawerOpen)
            return;

        var layout = EnsureFrameLayout(ctx->FrameCount, viewport);
        DrawTrayWindow(ctx, viewport, layout);
        EnforceTrayZOrder(ctx);
        HandleTrayDismissal(ctx, layout);
    }

    private void DrawTrayWindow(
        ImGuiContext* ctx,
        ImGuiViewport* viewport,
        FloatingDockTrayLayout layout)
    {
        var scale = MathF.Max(1f, ImGuiHelpers.GlobalScale);
        var settings = Plugin.Config.FloatingDock;

        ImGuiNative.SetNextWindowViewport(viewport->ID);
        ImGui.SetNextWindowPos(layout.TrayPos, ImGuiCond.Always);
        ImGui.SetNextWindowSize(layout.TraySize, ImGuiCond.Always);

        ImGui.PushStyleVar(ImGuiStyleVar.WindowPadding, new Vector2(MathF.Round(10f * scale), MathF.Round(10f * scale)));
        ImGui.PushStyleVar(ImGuiStyleVar.WindowRounding, 8f * scale);
        ImGui.PushStyleVar(ImGuiStyleVar.WindowBorderSize, 1f);
        ImGui.PushStyleColor(ImGuiCol.WindowBg, new Vector4(0.10f, 0.11f, 0.14f, 0.94f));
        ImGui.PushStyleColor(ImGuiCol.Border, new Vector4(1f, 1f, 1f, 0.16f));

        var flags = ImGuiWindowFlags.NoTitleBar |
                    ImGuiWindowFlags.NoResize |
                    ImGuiWindowFlags.NoMove |
                    ImGuiWindowFlags.NoCollapse |
                    ImGuiWindowFlags.NoScrollbar |
                    ImGuiWindowFlags.NoScrollWithMouse |
                    ImGuiWindowFlags.NoSavedSettings |
                    ImGuiWindowFlags.NoBringToFrontOnFocus |
                    ImGuiWindowFlags.NoFocusOnAppearing;

        var opened = ImGui.Begin(FloatingDockPolicy.TrayWindowName, flags);
        try
        {
            if (!opened)
                return;

            var drawList = ImGui.GetWindowDrawList();
            var accent = Plugin.GetThemeAccentColor();
            var mousePos = ImGui.GetMousePos();

            DrawTrayHeader(drawList, accent, layout, scale);

            if (layout.Slots.Count == 0)
            {
                ImGui.Dummy(new Vector2(0f, 6f * scale));
                Plugin.DrawDisabledWrapped("当前没有活跃的已收纳悬浮窗。");
                ImGui.Spacing();
                if (ImGui.Button("打开收纳设置", new Vector2(-1f, 0f)))
                {
                    openSettingsAction();
                    if (!isPinned)
                        drawerOpen = false;
                }

                return;
            }

            var tileBg = ImGui.GetColorU32(new Vector4(1f, 1f, 1f, 0.055f));
            var tileHoverBg = ImGui.GetColorU32(new Vector4(accent.X, accent.Y, accent.Z, 0.18f));
            var tileBorder = ImGui.GetColorU32(new Vector4(1f, 1f, 1f, 0.10f));
            var tileHoverBorder = ImGui.GetColorU32(new Vector4(accent.X, accent.Y, accent.Z, 0.75f));
            var labelColor = ImGui.GetColorU32(new Vector4(0.92f, 0.94f, 0.97f, 0.92f));
            var rounding = 6f * scale;

            foreach (var slot in layout.Slots)
            {
                var hovered = FloatingDockPolicy.IsPointInsideRect(mousePos, slot.TileMin, slot.TileMax);
                drawList.AddRectFilled(
                    slot.TileMin,
                    slot.TileMax,
                    hovered ? tileHoverBg : tileBg,
                    rounding);
                drawList.AddRect(
                    slot.TileMin,
                    slot.TileMax,
                    hovered ? tileHoverBorder : tileBorder,
                    rounding,
                    ImDrawFlags.None,
                    hovered ? 1.5f : 1f);

                if (settings.ShowLabels && !string.IsNullOrWhiteSpace(slot.DisplayName))
                {
                    var maxLabelWidth = MathF.Max(20f, slot.TileMax.X - slot.TileMin.X - 6f * scale);
                    var displayText = TruncateTextToWidth(slot.DisplayName, maxLabelWidth);
                    var textSize = ImGui.CalcTextSize(displayText);
                    var textPos = new Vector2(
                        MathF.Round(slot.LabelCenter.X - textSize.X * 0.5f),
                        MathF.Round(slot.LabelCenter.Y - textSize.Y * 0.5f));
                    drawList.AddText(textPos, labelColor, displayText);
                }
            }
        }
        finally
        {
            ImGui.End();
            ImGui.PopStyleColor(2);
            ImGui.PopStyleVar(3);
        }
    }

    private void DrawTrayHeader(
        ImDrawListPtr drawList,
        Vector4 accent,
        FloatingDockTrayLayout layout,
        float scale)
    {
        var headerStart = ImGui.GetCursorScreenPos();
        var barWidth = 3f * scale;
        drawList.AddRectFilled(
            new Vector2(headerStart.X, headerStart.Y + 3f * scale),
            new Vector2(headerStart.X + barWidth, headerStart.Y + layout.HeaderHeight - 5f * scale),
            ImGui.GetColorU32(accent),
            1.5f * scale);

        ImGui.SetCursorPosX(ImGui.GetCursorPosX() + barWidth + 7f * scale);
        ImGui.AlignTextToFramePadding();
        ImGui.TextUnformatted($"悬浮窗收纳 ({layout.Slots.Count})");

        var pinLabel = isPinned ? "已固定" : "固定";
        var settingsLabel = "管理";
        var closeLabel = "×";
        var spacing = 4f * scale;
        var framePadX = ImGui.GetStyle().FramePadding.X * 2f;
        var pinWidth = ImGui.CalcTextSize(pinLabel).X + framePadX;
        var settingsWidth = ImGui.CalcTextSize(settingsLabel).X + framePadX;
        var closeWidth = MathF.Max(ImGui.GetFrameHeight(), ImGui.CalcTextSize(closeLabel).X + framePadX);
        var rightButtonsWidth = pinWidth + settingsWidth + closeWidth + spacing * 2f;

        var targetX = ImGui.GetWindowContentRegionMax().X - rightButtonsWidth;
        if (targetX > ImGui.GetCursorPosX() + 6f * scale)
            ImGui.SameLine(targetX);
        else
            ImGui.SameLine();

        ImGui.PushStyleVar(ImGuiStyleVar.FrameRounding, 4f * scale);
        try
        {
            var wasPinned = isPinned;
            if (wasPinned)
                ImGui.PushStyleColor(ImGuiCol.Button, new Vector4(accent.X, accent.Y, accent.Z, 0.35f));
            try
            {
                if (ImGui.SmallButton($"{pinLabel}###FloatingDockPin"))
                    isPinned = !isPinned;
            }
            finally
            {
                if (wasPinned)
                    ImGui.PopStyleColor();
            }

            if (ImGui.IsItemHovered())
                ImGui.SetTooltip(isPinned ? "取消固定（点击外部将自动收起）" : "固定托盘（点击外部不自动收起）");

            ImGui.SameLine(0f, spacing);
            if (ImGui.SmallButton($"{settingsLabel}###FloatingDockSettings"))
                openSettingsAction();
            if (ImGui.IsItemHovered())
                ImGui.SetTooltip("打开悬浮窗收纳管理设置");

            ImGui.SameLine(0f, spacing);
            if (ImGui.SmallButton($"{closeLabel}###FloatingDockClose"))
                drawerOpen = false;
        }
        finally
        {
            ImGui.PopStyleVar();
        }

        var lineY = headerStart.Y + layout.HeaderHeight;
        drawList.AddLine(
            new Vector2(headerStart.X, lineY),
            new Vector2(layout.TrayPos.X + layout.TraySize.X - MathF.Round(10f * scale), lineY),
            ImGui.GetColorU32(new Vector4(1f, 1f, 1f, 0.10f)),
            1f);
    }

    private void EnforceTrayZOrder(ImGuiContext* ctx)
    {
        var trayWin = FindWindowByName(FloatingDockPolicy.TrayWindowName);
        if (trayWin == null)
            return;

        var activeWindows = new List<ImGuiWindowPtr>();
        foreach (var entry in Plugin.Config.FloatingDock.Entries)
        {
            if (!entry.Enabled)
                continue;

            var key = FloatingDockPolicy.NormalizeWindowPattern(entry.WindowName);
            if (!runtimeStates.TryGetValue(key, out var state) || !IsStateActive(state, ctx->FrameCount))
                continue;

            var win = ResolveRuntimeWindow(ctx, state);
            if (win != null)
                activeWindows.Add(win);
        }

        if (justOpenedFrames > 0)
        {
            ImGuiP.BringWindowToDisplayFront(trayWin);
            foreach (var dockedWin in activeWindows)
                ImGuiP.BringWindowToDisplayFront(dockedWin);
            justOpenedFrames--;
            return;
        }

        if (activeWindows.Count == 0)
            return;

        var trayIndex = ImGuiP.FindWindowDisplayIndex(trayWin);
        ImGuiWindow* lowestBelowTray = null;
        var lowestIndex = int.MaxValue;
        foreach (var dockedWin in activeWindows)
        {
            var idx = ImGuiP.FindWindowDisplayIndex(dockedWin);
            if (idx >= 0 && idx < trayIndex && idx < lowestIndex)
            {
                lowestIndex = idx;
                lowestBelowTray = dockedWin.Handle;
            }
        }

        if (lowestBelowTray != null)
            ImGuiP.BringWindowToDisplayBehind(trayWin, lowestBelowTray);
    }

    private void HandleTrayDismissal(ImGuiContext* ctx, FloatingDockTrayLayout layout)
    {
        var hasOpenPopup = ctx->OpenPopupStack.Size > 0;
        var settings = Plugin.Config.FloatingDock;

        if (pendingAutoCloseAfterClick)
        {
            pendingAutoCloseAfterClick = false;
            if (!isPinned && !hasOpenPopup)
            {
                drawerOpen = false;
                return;
            }
        }

        if (isPinned || justOpenedFrames > 0 || hasOpenPopup)
            return;

        if (ImGui.IsKeyPressed(ImGuiKey.Escape))
        {
            drawerOpen = false;
            return;
        }

        var mousePos = ImGui.GetMousePos();
        if (settings.AutoCloseAfterIconClick)
        {
            if (ImGui.IsMouseClicked(ImGuiMouseButton.Left) && IsMouseInsideAnySlot(mousePos, layout))
                trackedIconMouseDown = true;

            if (trackedIconMouseDown && ImGui.IsMouseReleased(ImGuiMouseButton.Left))
            {
                trackedIconMouseDown = false;
                pendingAutoCloseAfterClick = true;
            }
        }
        else
        {
            trackedIconMouseDown = false;
        }

        if (!settings.AutoCloseOnClickOutside)
            return;

        if (!ImGui.IsMouseClicked(ImGuiMouseButton.Left) &&
            !ImGui.IsMouseClicked(ImGuiMouseButton.Right))
        {
            return;
        }

        var insideTray = FloatingDockPolicy.IsPointInsideRect(
            mousePos,
            layout.TrayPos,
            layout.TrayPos + layout.TraySize,
            2f);
        if (insideTray || IsMouseInsideAnySlot(mousePos, layout))
            return;

        var (dtrMin, dtrMax) = GetResolvedDtrBounds();
        if (dtrMax.X > dtrMin.X &&
            FloatingDockPolicy.IsPointInsideRect(mousePos, dtrMin, dtrMax, 6f))
        {
            return;
        }

        drawerOpen = false;
    }

    private static bool IsMouseInsideAnySlot(Vector2 mousePos, FloatingDockTrayLayout layout)
    {
        foreach (var slot in layout.Slots)
        {
            if (FloatingDockPolicy.IsPointInsideRect(
                    mousePos,
                    slot.WindowPos,
                    slot.WindowPos + slot.WindowSize,
                    2f))
            {
                return true;
            }
        }

        return false;
    }

    private void OnDtrClick(DtrInteractionEvent ev)
    {
        if (disposed)
            return;

        if (ev.ClickType == MouseClickType.Right)
        {
            openSettingsAction();
            return;
        }

        CaptureAnchorFromDtrEntry(ev.Position);
        SetDrawerOpen(!drawerOpen);
    }

    private void SetDrawerOpen(bool open)
    {
        drawerOpen = open;
        trackedIconMouseDown = false;
        pendingAutoCloseAfterClick = false;
        if (open)
            justOpenedFrames = 3;
        InvalidateFrameLayout();
        UpdateDtrEntry(force: true);
    }

    private void CaptureAnchorFromDtrEntry(Vector2? clickPosition)
    {
        var (min, max) = GetResolvedDtrBounds();
        if (max.X > min.X && max.Y > min.Y)
        {
            anchorMin = min;
            anchorMax = max;
            hasAnchor = true;
            return;
        }

        if (clickPosition is { } click && (click.X > 0f || click.Y > 0f))
        {
            anchorMin = click - new Vector2(24f, 12f);
            anchorMax = click + new Vector2(24f, 12f);
            hasAnchor = true;
            return;
        }

        hasAnchor = false;
    }

    private (Vector2 Min, Vector2 Max) GetResolvedDtrBounds()
    {
        var (min, max) = dtrEntry.ScreenBounds;
        if (max.X <= min.X || max.Y <= min.Y)
            return (Vector2.Zero, Vector2.Zero);

        var viewport = ImGuiNative.GetMainViewport();
        if (viewport != null && (viewport->Pos.X != 0f || viewport->Pos.Y != 0f))
        {
            // ScreenBounds is client-area relative; shift into desktop viewport space when needed.
            var shiftedMin = viewport->Pos + min;
            var shiftedMax = viewport->Pos + max;
            var mouse = ImGui.GetMousePos();
            var rawDist = Vector2.DistanceSquared(mouse, (min + max) * 0.5f);
            var shiftedDist = Vector2.DistanceSquared(mouse, (shiftedMin + shiftedMax) * 0.5f);
            if (shiftedDist < rawDist)
                return (shiftedMin, shiftedMax);
        }

        return (min, max);
    }

    private FloatingDockTrayLayout EnsureFrameLayout(int currentFrame, ImGuiViewport* viewport)
    {
        if (frameLayout != null && frameLayoutFrame == currentFrame)
            return frameLayout;

        var settings = Plugin.Config.FloatingDock;
        var activeItems = new List<FloatingDockSlotInput>();
        foreach (var entry in settings.Entries)
        {
            if (!entry.Enabled)
                continue;

            var key = FloatingDockPolicy.NormalizeWindowPattern(entry.WindowName);
            if (!runtimeStates.TryGetValue(key, out var state) || !IsStateActive(state, currentFrame))
                continue;

            var label = string.IsNullOrWhiteSpace(entry.DisplayName)
                ? FloatingDockPolicy.SuggestDisplayName(entry.WindowName)
                : entry.DisplayName;
            activeItems.Add(new FloatingDockSlotInput(key, label, state.MeasuredSize));
        }

        var (liveMin, liveMax) = GetResolvedDtrBounds();
        var useMin = liveMax.X > liveMin.X ? liveMin : (hasAnchor ? anchorMin : Vector2.Zero);
        var useMax = liveMax.X > liveMin.X ? liveMax : (hasAnchor ? anchorMax : Vector2.Zero);

        frameLayout = FloatingDockPolicy.ComputeTrayLayout(
            useMin,
            useMax,
            viewport->WorkPos,
            viewport->WorkSize,
            activeItems,
            settings.MaxColumns,
            settings.ShowLabels,
            MathF.Max(1f, ImGuiHelpers.GlobalScale));
        frameLayoutFrame = currentFrame;
        return frameLayout;
    }

    private Vector2 ResolveSlotPosition(
        FloatingDockTrayLayout layout,
        string key,
        int currentFrame,
        ImGuiViewport* viewport)
    {
        foreach (var slot in layout.Slots)
        {
            if (string.Equals(slot.Key, key, StringComparison.Ordinal))
                return slot.WindowPos;
        }

        // A docked window just became active mid-frame; recompute layout once with it included.
        frameLayoutFrame = -1;
        var refreshed = EnsureFrameLayout(currentFrame, viewport);
        foreach (var slot in refreshed.Slots)
        {
            if (string.Equals(slot.Key, key, StringComparison.Ordinal))
                return slot.WindowPos;
        }

        return refreshed.TrayPos + new Vector2(12f, refreshed.HeaderHeight + 16f);
    }

    private void InvalidateFrameLayout() => frameLayoutFrame = -1;

    private void UpdateDtrEntry(bool force)
    {
        var settings = Plugin.Config.FloatingDock;
        var activeNames = GetActiveDockedDisplayNames();
        var activeCount = activeNames.Count;

        var shouldShow = settings.Enabled && (!settings.HideBarWhenEmpty || activeCount > 0);
        if (dtrEntry.Shown != shouldShow)
            dtrEntry.Shown = shouldShow;
        if (!shouldShow)
            return;

        var baseLabel = string.IsNullOrWhiteSpace(settings.BarLabel) ? "悬浮窗" : settings.BarLabel.Trim();
        var textString = settings.ShowActiveCount && activeCount > 0
            ? $"{baseLabel}({activeCount})"
            : baseLabel;

        var tooltipBuilder = new StringBuilder();
        tooltipBuilder.Append("悬浮窗收纳");
        if (activeCount > 0)
        {
            tooltipBuilder.Append($" (活跃 {activeCount} 个)");
            foreach (var displayName in activeNames)
            {
                tooltipBuilder.Append('\n');
                tooltipBuilder.Append("• ");
                tooltipBuilder.Append(displayName);
            }
        }
        else
        {
            tooltipBuilder.Append("\n当前无活跃的已收纳悬浮窗");
        }

        tooltipBuilder.Append("\n左键：展开/收起悬浮窗托盘");
        tooltipBuilder.Append("\n右键：打开收纳管理设置");
        var tooltipString = tooltipBuilder.ToString();

        if (!force &&
            lastDtrDrawerOpen == drawerOpen &&
            string.Equals(lastDtrText, textString, StringComparison.Ordinal) &&
            string.Equals(lastDtrTooltip, tooltipString, StringComparison.Ordinal))
        {
            return;
        }

        lastDtrDrawerOpen = drawerOpen;
        lastDtrText = textString;
        lastDtrTooltip = tooltipString;

        var seBuilder = new SeStringBuilder();
        if (drawerOpen)
            seBuilder.AddUiForeground(textString, ActiveBarColor);
        else
            seBuilder.AddText(textString);
        dtrEntry.Text = seBuilder.BuiltString;
        dtrEntry.Tooltip = tooltipString;
    }

    private List<string> GetActiveDockedDisplayNames()
    {
        var result = new List<string>();
        var currentFrame = lastKnownImGuiFrame;
        if (currentFrame < 0)
            return result;

        foreach (var entry in Plugin.Config.FloatingDock.Entries)
        {
            if (!entry.Enabled)
                continue;

            var key = FloatingDockPolicy.NormalizeWindowPattern(entry.WindowName);
            if (!runtimeStates.TryGetValue(key, out var state) || !IsStateActive(state, currentFrame))
                continue;

            result.Add(string.IsNullOrWhiteSpace(entry.DisplayName)
                ? FloatingDockPolicy.SuggestDisplayName(entry.WindowName)
                : entry.DisplayName);
        }

        return result;
    }

    private void DrawConfiguredEntriesSection(float scale)
    {
        var entries = Plugin.Config.FloatingDock.Entries;
        ImGui.TextUnformatted($"已收纳列表 ({entries.Count})");
        Plugin.DrawDisabledWrapped("绿点表示该悬浮窗当前正在显示；取消勾选或移除后会立即恢复其原屏幕位置。");
        ImGui.Spacing();

        if (entries.Count == 0)
        {
            Plugin.DrawDisabledWrapped("列表为空，可点击上方“补充常见插件预设”或在下方扫描当前悬浮窗添加。");
            return;
        }

        var moveFrom = -1;
        var moveTo = -1;
        var removeIndex = -1;
        var rulesDirty = false;
        var currentFrame = lastKnownImGuiFrame;

        for (var i = 0; i < entries.Count; i++)
        {
            var entry = entries[i];
            var key = FloatingDockPolicy.NormalizeWindowPattern(entry.WindowName);
            var isActive = runtimeStates.TryGetValue(key, out var state) &&
                           currentFrame >= 0 &&
                           IsStateActive(state, currentFrame);

            ImGui.PushID(i);
            try
            {
                var enabled = entry.Enabled;
                if (ImGui.Checkbox("##Enabled", ref enabled))
                {
                    entry.Enabled = enabled;
                    if (!enabled)
                        RestoreWindowByKey(key);
                    rulesDirty = true;
                }

                ImGui.SameLine();
                var dotColor = isActive
                    ? new Vector4(0.40f, 0.90f, 0.50f, 1f)
                    : new Vector4(0.55f, 0.58f, 0.62f, 1f);
                ImGui.TextColored(dotColor, "●");
                if (ImGui.IsItemHovered())
                {
                    ImGui.SetTooltip(isActive && state != null
                        ? $"活跃中 ({state.MeasuredSize.X:0}×{state.MeasuredSize.Y:0})"
                        : "当前未显示");
                }

                ImGui.SameLine();
                ImGui.SetNextItemWidth(135f * scale);
                var displayName = entry.DisplayName;
                if (ImGui.InputText("##DisplayName", ref displayName, 48))
                {
                    entry.DisplayName = displayName;
                    Plugin.Config.Save();
                    InvalidateFrameLayout();
                    UpdateDtrEntry(force: true);
                }

                ImGui.SameLine();
                ImGui.BeginDisabled(i == 0);
                try
                {
                    if (ImGui.SmallButton("↑"))
                    {
                        moveFrom = i;
                        moveTo = i - 1;
                    }
                }
                finally
                {
                    ImGui.EndDisabled();
                }

                ImGui.SameLine();
                ImGui.BeginDisabled(i == entries.Count - 1);
                try
                {
                    if (ImGui.SmallButton("↓"))
                    {
                        moveFrom = i;
                        moveTo = i + 1;
                    }
                }
                finally
                {
                    ImGui.EndDisabled();
                }

                ImGui.SameLine();
                if (ImGui.SmallButton("移除"))
                    removeIndex = i;

                ImGui.SameLine();
                ImGui.TextColored(new Vector4(0.65f, 0.70f, 0.78f, 0.85f), entry.WindowName);
            }
            finally
            {
                ImGui.PopID();
            }
        }

        if (moveFrom >= 0 && moveTo >= 0 && moveTo < entries.Count)
        {
            (entries[moveFrom], entries[moveTo]) = (entries[moveTo], entries[moveFrom]);
            rulesDirty = true;
        }

        if (removeIndex >= 0 && removeIndex < entries.Count)
        {
            var removedKey = FloatingDockPolicy.NormalizeWindowPattern(entries[removeIndex].WindowName);
            entries.RemoveAt(removeIndex);
            RestoreWindowByKey(removedKey);
            rulesDirty = true;
        }

        if (rulesDirty)
        {
            Plugin.Config.Save();
            RebuildCompiledRules();
            InvalidateFrameLayout();
            UpdateDtrEntry(force: true);
        }
    }

    private void DrawScannerSection(float scale)
    {
        ImGui.TextUnformatted("扫描当前活跃悬浮窗");
        ImGui.SameLine();
        ImGui.Checkbox("显示全部顶层窗口", ref showAllTopLevelCandidates);
        Plugin.DrawDisabledWrapped("支持直接扫描任意插件（如 OmniToolbox、DailyRoutines 等）当前显示在屏幕上的悬浮窗并一键收纳。");
        ImGui.Spacing();

        RefreshScannedCandidates();
        if (scannedCandidates.Count == 0)
        {
            Plugin.DrawDisabledWrapped(showAllTopLevelCandidates
                ? "当前没有可收纳的其他活跃顶层窗口。"
                : "未发现新的疑似悬浮图标窗口（可勾选“显示全部顶层窗口”查看更多）。");
        }
        else
        {
            for (var i = 0; i < scannedCandidates.Count; i++)
            {
                var candidate = scannedCandidates[i];
                ImGui.PushID($"Scan_{i}");
                try
                {
                    if (ImGui.SmallButton("收纳"))
                        AddDockedWindow(candidate.Name, FloatingDockPolicy.SuggestDisplayName(candidate.Name));

                    ImGui.SameLine();
                    var tag = candidate.IsLikelyFloatingButton ? "[推荐]" : "[窗口]";
                    var tagColor = candidate.IsLikelyFloatingButton
                        ? new Vector4(0.45f, 0.85f, 0.55f, 1f)
                        : new Vector4(0.65f, 0.70f, 0.78f, 1f);
                    ImGui.TextColored(tagColor, tag);
                    ImGui.SameLine();
                    ImGui.TextUnformatted($"{candidate.Name}  ({candidate.Size.X:0}×{candidate.Size.Y:0})");
                }
                finally
                {
                    ImGui.PopID();
                }
            }
        }

        ImGui.Spacing();
        ImGui.TextUnformatted("手动添加窗口名称或 ###ID");
        ImGui.SetNextItemWidth(260f * scale);
        ImGui.InputTextWithHint("##CustomDockWindow", "窗口名或 ###稳定ID", ref customWindowInput, 160);
        ImGui.SameLine();
        ImGui.SetNextItemWidth(130f * scale);
        ImGui.InputTextWithHint("##CustomDockLabel", "显示名称（可选）", ref customLabelInput, 48);
        ImGui.SameLine();
        var canAdd = !string.IsNullOrWhiteSpace(customWindowInput);
        ImGui.BeginDisabled(!canAdd);
        if (ImGui.Button("添加"))
        {
            AddDockedWindow(customWindowInput, customLabelInput);
            customWindowInput = string.Empty;
            customLabelInput = string.Empty;
        }
        ImGui.EndDisabled();
    }

    private void RefreshScannedCandidates()
    {
        scannedCandidates.Clear();
        var ctx = ImGuiNative.GetCurrentContext();
        var viewport = ImGuiNative.GetMainViewport();
        if (ctx == null || viewport == null)
            return;

        var currentFrame = ctx->FrameCount;
        var entries = Plugin.Config.FloatingDock.Entries;
        var count = ctx->Windows.Size;
        for (var i = 0; i < count; i++)
        {
            var winPtr = ctx->Windows.Data[i];
            var win = winPtr.Handle;
            if (win == null || win->Name == null)
                continue;

            if (win->Active == 0 || win->LastFrameActive < currentFrame - 2)
                continue;

            if (win->ParentWindow != null)
                continue;

            var name = Marshal.PtrToStringUTF8((nint)win->Name);
            if (string.IsNullOrWhiteSpace(name) || FloatingDockPolicy.IsIgnoredCandidateWindow(name))
                continue;

            var alreadyConfigured = false;
            for (var e = 0; e < entries.Count; e++)
            {
                if (FloatingDockPolicy.MatchesWindow(entries[e].WindowName, name))
                {
                    alreadyConfigured = true;
                    break;
                }
            }

            if (alreadyConfigured)
                continue;

            var isNoInputs = (win->Flags & ImGuiWindowFlags.NoInputs) != 0;
            var isPopupOrTooltip = (win->Flags & (ImGuiWindowFlags.Popup | ImGuiWindowFlags.Tooltip | ImGuiWindowFlags.ChildWindow)) != 0;
            if (isPopupOrTooltip)
                continue;

            var likely = FloatingDockPolicy.IsLikelyFloatingButton(
                name,
                win->Size,
                viewport->Size,
                hasParent: false,
                isNoInputs: isNoInputs,
                isPopupOrTooltip: false);

            if (!likely && !showAllTopLevelCandidates)
                continue;

            scannedCandidates.Add(new ScannedWindowCandidate(name, win->Size, likely));
        }

        scannedCandidates.Sort(static (a, b) =>
        {
            var likelyCmp = b.IsLikelyFloatingButton.CompareTo(a.IsLikelyFloatingButton);
            return likelyCmp != 0
                ? likelyCmp
                : string.Compare(a.Name, b.Name, StringComparison.OrdinalIgnoreCase);
        });
    }

    private void AddBuiltInPresets()
    {
        var entries = Plugin.Config.FloatingDock.Entries;
        var changed = false;
        foreach (var preset in FloatingDockPolicy.BuiltInPresets)
        {
            if (entries.Any(entry => FloatingDockPolicy.MatchesWindow(entry.WindowName, preset.WindowName)))
                continue;

            entries.Add(new FloatingDockEntry
            {
                WindowName = preset.WindowName,
                DisplayName = preset.DisplayName,
                Enabled = true,
            });
            changed = true;
        }

        if (!changed)
            return;

        Plugin.Config.Save();
        RebuildCompiledRules();
        InvalidateFrameLayout();
        UpdateDtrEntry(force: true);
    }

    private void AddDockedWindow(string windowName, string? displayName)
    {
        var normalized = FloatingDockPolicy.NormalizeWindowPattern(windowName);
        if (normalized.Length == 0 || FloatingDockPolicy.IsIgnoredCandidateWindow(normalized))
            return;

        var entries = Plugin.Config.FloatingDock.Entries;
        if (entries.Any(entry => FloatingDockPolicy.MatchesWindow(entry.WindowName, normalized)))
            return;

        entries.Add(new FloatingDockEntry
        {
            WindowName = normalized,
            DisplayName = string.IsNullOrWhiteSpace(displayName)
                ? FloatingDockPolicy.SuggestDisplayName(normalized)
                : displayName.Trim(),
            Enabled = true,
        });
        Plugin.Config.Save();
        RebuildCompiledRules();
        InvalidateFrameLayout();
        UpdateDtrEntry(force: true);
    }

    private void RebuildCompiledRules()
    {
        var list = new List<CompiledRule>();
        var hashes = new HashSet<ulong>();

        foreach (var entry in Plugin.Config.FloatingDock.Entries)
        {
            if (!entry.Enabled)
                continue;

            var key = FloatingDockPolicy.NormalizeWindowPattern(entry.WindowName);
            if (key.Length == 0)
                continue;

            var exactBytes = Encoding.UTF8.GetBytes(key);
            var exactHash = ComputeFnv1a(exactBytes);
            hashes.Add(exactHash);

            var stableId = FloatingDockPolicy.ExtractStableId(key);
            byte[]? stableBytes = null;
            ulong stableHash = 0;
            if (stableId.Length > 3)
            {
                stableBytes = Encoding.UTF8.GetBytes(stableId);
                stableHash = ComputeFnv1a(stableBytes);
                hashes.Add(stableHash);
            }

            list.Add(new CompiledRule(key, exactBytes, exactHash, stableBytes, stableHash));
        }

        compiledRules = new CompiledRuleSet(list.ToArray(), hashes);
    }

    private WindowRuntimeState GetOrCreateRuntimeState(string key, byte* rawName, int currentFrame)
    {
        if (!runtimeStates.TryGetValue(key, out var state))
        {
            state = new WindowRuntimeState
            {
                ActualWindowName = Marshal.PtrToStringUTF8((nint)rawName) ?? key,
                MeasuredSize = new Vector2(64f, 64f),
            };
            runtimeStates[key] = state;
        }

        state.LastSeenFrame = currentFrame;
        return state;
    }

    private static void UpdateStateFromWindow(WindowRuntimeState state, ImGuiWindow* window)
    {
        state.LastWindowId = window->ID;
        var size = window->SizeFull.X >= 16f && window->SizeFull.Y >= 16f
            ? window->SizeFull
            : window->Size;
        if (size.X >= 16f && size.Y >= 16f)
            state.MeasuredSize = size;
    }

    private static bool IsStateActive(WindowRuntimeState state, int currentFrame) =>
        state.LastSeenFrame >= 0 && currentFrame - state.LastSeenFrame <= 2;

    private void RestoreAllTrackedWindows()
    {
        foreach (var key in runtimeStates.Keys.ToArray())
            RestoreWindowByKey(key);
    }

    private void RestoreWindowByKey(string key)
    {
        if (!runtimeStates.TryGetValue(key, out var state))
            return;

        var ctx = ImGuiNative.GetCurrentContext();
        if (ctx == null)
            return;

        var win = ResolveRuntimeWindow(ctx, state);
        if (win == null)
            return;

        win->HiddenFramesForRenderOnly = 0;
        win->DisableInputsFrames = 0;
        if (state.HasSavedPos)
            ImGuiP.SetWindowPos(win, state.SavedOriginalPos, ImGuiCond.Always);
    }

    private static ImGuiWindow* ResolveRuntimeWindow(ImGuiContext* ctx, WindowRuntimeState state)
    {
        if (state.LastWindowId != 0)
        {
            var count = ctx->Windows.Size;
            for (var i = 0; i < count; i++)
            {
                var w = ctx->Windows.Data[i].Handle;
                if (w != null && w->ID == state.LastWindowId)
                    return w;
            }
        }

        return string.IsNullOrEmpty(state.ActualWindowName)
            ? null
            : FindWindowByName(state.ActualWindowName);
    }

    private static ImGuiWindow* FindWindowByName(string name)
    {
        var ptr = ImGuiP.FindWindowByName(name);
        return ptr.Handle;
    }

    private static ImGuiWindow* FindWindowByNameRaw(ImGuiContext* ctx, byte* rawName)
    {
        if (ctx == null || rawName == null)
            return null;

        var length = GetUtf8Length(rawName, 512);
        if (length <= 0)
            return null;

        var target = new ReadOnlySpan<byte>(rawName, length);
        var count = ctx->Windows.Size;
        for (var i = 0; i < count; i++)
        {
            var w = ctx->Windows.Data[i].Handle;
            if (w == null || w->Name == null)
                continue;

            var winLen = GetUtf8Length(w->Name, 512);
            if (winLen == length && target.SequenceEqual(new ReadOnlySpan<byte>(w->Name, winLen)))
                return w;
        }

        return null;
    }

    private static int GetUtf8Length(byte* ptr, int maxLen)
    {
        var i = 0;
        while (i < maxLen && ptr[i] != 0)
            i++;
        return i;
    }

    private static ulong ComputeFnv1a(ReadOnlySpan<byte> bytes)
    {
        const ulong offsetBasis = 14695981039346656037UL;
        const ulong prime = 1099511628211UL;
        var hash = offsetBasis;
        for (var i = 0; i < bytes.Length; i++)
        {
            hash ^= bytes[i];
            hash *= prime;
        }

        return hash;
    }

    private static string TruncateTextToWidth(string text, float maxWidth)
    {
        if (ImGui.CalcTextSize(text).X <= maxWidth)
            return text;

        const string ellipsis = "…";
        var ellipsisWidth = ImGui.CalcTextSize(ellipsis).X;
        var limit = MathF.Max(0f, maxWidth - ellipsisWidth);
        var len = text.Length;
        while (len > 1 && ImGui.CalcTextSize(text.AsSpan(0, len)).X > limit)
            len--;

        return len <= 0 ? ellipsis : $"{text[..len]}{ellipsis}";
    }

    private static void DrawCheckbox(
        string label,
        bool value,
        Action<bool> setter,
        Action? afterSave = null)
    {
        var changedValue = value;
        if (!ImGui.Checkbox(label, ref changedValue))
            return;

        setter(changedValue);
        Plugin.Config.Save();
        afterSave?.Invoke();
    }

    private sealed class WindowRuntimeState
    {
        public string ActualWindowName { get; set; } = string.Empty;
        public uint LastWindowId { get; set; }
        public int LastSeenFrame { get; set; } = -1;
        public Vector2 MeasuredSize { get; set; } = new(64f, 64f);
        public Vector2 SavedOriginalPos { get; set; }
        public bool HasSavedPos { get; set; }
    }

    private readonly record struct ScannedWindowCandidate(
        string Name,
        Vector2 Size,
        bool IsLikelyFloatingButton);

    private sealed class CompiledRule(
        string key,
        byte[] exactUtf8,
        ulong exactHash,
        byte[]? stableIdUtf8,
        ulong stableIdHash)
    {
        public string Key { get; } = key;
        public byte[] ExactUtf8 { get; } = exactUtf8;
        public ulong ExactHash { get; } = exactHash;
        public byte[]? StableIdUtf8 { get; } = stableIdUtf8;
        public ulong StableIdHash { get; } = stableIdHash;
    }

    private sealed class CompiledRuleSet(CompiledRule[] rules, HashSet<ulong> hashes)
    {
        public static readonly CompiledRuleSet Empty = new([], []);

        public CompiledRule[] Rules { get; } = rules;

        public CompiledRule? Match(byte* rawName)
        {
            const ulong offsetBasis = 14695981039346656037UL;
            const ulong prime = 1099511628211UL;

            var fullHash = offsetBasis;
            var tripleHashIndex = -1;
            var i = 0;
            while (i < 512)
            {
                var b = rawName[i];
                if (b == 0)
                    break;

                fullHash ^= b;
                fullHash *= prime;

                if (tripleHashIndex < 0 &&
                    b == (byte)'#' &&
                    rawName[i + 1] == (byte)'#' &&
                    rawName[i + 2] == (byte)'#')
                {
                    tripleHashIndex = i;
                }

                i++;
            }

            if (i == 0 || i == 512)
                return null;

            var exactHit = hashes.Contains(fullHash);
            ulong stableHash = 0;
            var stableHit = false;
            var stableLen = 0;
            if (tripleHashIndex >= 0 && i - tripleHashIndex > 3)
            {
                stableLen = i - tripleHashIndex;
                stableHash = ComputeFnv1a(new ReadOnlySpan<byte>(rawName + tripleHashIndex, stableLen));
                stableHit = hashes.Contains(stableHash);
            }

            if (!exactHit && !stableHit)
                return null;

            var fullSpan = new ReadOnlySpan<byte>(rawName, i);
            if (exactHit)
            {
                for (var r = 0; r < Rules.Length; r++)
                {
                    var rule = Rules[r];
                    if (rule.ExactHash == fullHash && fullSpan.SequenceEqual(rule.ExactUtf8))
                        return rule;
                }
            }

            if (stableHit)
            {
                var stableSpan = new ReadOnlySpan<byte>(rawName + tripleHashIndex, stableLen);
                for (var r = 0; r < Rules.Length; r++)
                {
                    var rule = Rules[r];
                    if (rule.StableIdUtf8 != null &&
                        rule.StableIdHash == stableHash &&
                        stableSpan.SequenceEqual(rule.StableIdUtf8))
                    {
                        return rule;
                    }
                }
            }

            return null;
        }
    }
}
