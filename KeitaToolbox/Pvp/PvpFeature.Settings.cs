using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using Dalamud.Bindings.ImGui;
using Dalamud.Game.ClientState.Objects.SubKinds;

namespace KeitaToolbox;

internal sealed unsafe partial class PvpFeature
{
    private float scale = 1;
    private bool edited, scrollToTop;
    private readonly Dictionary<string, string> inputs = [];
    private uint rotationJob, ruleJob, defenseJob;
    private int finishGroup = -1, rotationGroup, targetGroup, survivalGroup, limitGroup, assistGroup;
    private string notice = "";
    private long noticeUntil;
    private static Vector4 Accent => Vector4.Lerp(Plugin.GetThemeAccentColor(), ImGui.GetStyle().Colors[(int)ImGuiCol.Text], 0.35f);
    private static void Hint(string text) => Plugin.DrawDisabledWrapped(text);
    private void Notice(string text)
    {
        notice = text;
        noticeUntil = Environment.TickCount64 + 5000;
    }

    internal void DrawSettings(float uiScale, Action<float> battlefield)
    {
        scale = uiScale;
        edited = false;
        var cfg = Config;
        var paused = IsPaused;
        ImGui.PushID("KtbPvp");
        ImGui.PushStyleVar(ImGuiStyleVar.ItemSpacing, new Vector2(8, 6) * scale);
        var style = ImGui.GetStyle();
        ImGui.PushStyleColor(ImGuiCol.FrameBg, Vector4.Lerp(style.Colors[(int)ImGuiCol.FrameBg],
            style.Colors[(int)ImGuiCol.Text], 0.075f));
        try
        {
            var label = cfg.Paused ? "恢复运行" : "全部暂停";
            var width = ImGui.CalcTextSize(label).X + 26 * scale;
            var line = ImGui.GetCursorPosX() + ImGui.GetContentRegionAvail().X;
            var indicator = paused ? warning : actionable ? good : Accent;
            var origin = ImGui.GetCursorScreenPos();
            ImGui.GetWindowDrawList().AddCircleFilled(origin + new Vector2(5 * scale, ImGui.GetFrameHeight() / 2), 4 * scale,
                ImGui.GetColorU32(indicator));
            ImGui.Dummy(new Vector2(5 * scale, ImGui.GetFrameHeight()));
            ImGui.SameLine();
            ImGui.AlignTextToFramePadding();
            ImGui.TextColored(indicator, state);
            if (line - ImGui.GetCursorPosX() > 490 * scale)
            {
                ImGui.SameLine(0, 18 * scale);
                ImGui.TextDisabled($"{PvpJobs.Name(job)}   ·   {RotationStatus}");
            }
            ImGui.SameLine(line - width);
            if (ImGui.Button(label, new Vector2(width, 0)))
            {
                cfg.Paused = !cfg.Paused;
                edited = true;
            }

            DrawConflictPause(conflicts);
            DrawNavigation();
            if (Environment.TickCount64 < noticeUntil) Plugin.DrawColoredWrapped(warning, notice);
            var visible = ImGui.BeginChild($"PvpBody{page}", new Vector2(0, 0), false);
            try
            {
                if (visible)
                {
                    if (scrollToTop)
                    {
                        ImGui.SetScrollY(0);
                        scrollToTop = false;
                    }
                    ImGui.PushItemWidth(MathF.Max(100, MathF.Min(300 * scale, ImGui.GetContentRegionAvail().X * 0.5f)));
                    try
                    {
                        switch (page)
                        {
                            case PvpPage.Overview: DrawOverview(); break;
                            case PvpPage.Marks: DrawMarkSettings(); break;
                            case PvpPage.Targets: DrawTargetSettings(); break;
                            case PvpPage.Survival: DrawSurvivalSettings(); break;
                            case PvpPage.Finish: DrawFinishSettings(); break;
                            case PvpPage.Machinist:
                                if (machinist == null) Hint("机工连招不可用。");
                                else machinist.DrawSettings();
                                break;
                            case PvpPage.Limit: DrawLimitSettings(); break;
                            case PvpPage.Rotation: DrawRotationSettings(); break;
                            case PvpPage.Assist: DrawAssistSettings(); break;
                            case PvpPage.Radar: DrawRadarSettings(); break;
                            case PvpPage.Focus: DrawFocusSettings(); break;
                            case PvpPage.Battlefield:
                                DrawBattleSettings();
                                ImGui.Spacing();
                                battlefield(scale);
                                break;
                            case PvpPage.Experimental: DrawExperimentalSettings(); break;
                            case PvpPage.General: DrawGeneralSettings(); break;
                        }
                        ImGui.Dummy(new Vector2(0, 12 * scale));
                    }
                    finally { ImGui.PopItemWidth(); }
                }
            }
            finally { ImGui.EndChild(); }
        }
        finally
        {
            ImGui.PopStyleColor();
            ImGui.PopStyleVar();
            ImGui.PopID();
            if (edited)
            {
                cfg.Normalize();
                Plugin.Config.Save();
            }
        }
    }

    internal static void DrawConflictPause(PvpPluginConflicts plugins)
    {
        if (!Config.PauseWithOtherPlugins || plugins.Detected.Length == 0) return;
        var rightEdge = ImGui.GetCursorScreenPos().X + ImGui.GetContentRegionAvail().X;
        if (plugins.PendingNames.Length != 0)
        {
            ImGui.Checkbox("忽略本次冲突", ref plugins.IgnoreOnce);
            if (ImGui.IsItemHovered())
                ImGui.SetTooltip("仅忽略当前冲突，不会解除「全部暂停」。\n冲突插件发生变化或工具箱重新加载后自动取消。");
            ImGui.SameLine();
        }
        if (plugins.Detected.Length == 1)
            DrawAlwaysIgnore(plugins, plugins.Detected[0].Id, "始终忽略");
        else
        {
            if (ImGui.Button("始终忽略…")) ImGui.OpenPopup("IgnoredPlugins");
            if (ImGui.BeginPopup("IgnoredPlugins"))
            {
                try
                {
                    ImGui.TextDisabled("勾选后不再因该插件自动暂停");
                    foreach (var (id, name) in plugins.Detected)
                        DrawAlwaysIgnore(plugins, id, name == id ? name : $"{name}（{id}）");
                }
                finally { ImGui.EndPopup(); }
            }
        }
        var allIgnored = plugins.PendingNames.Length == 0;
        var message = allIgnored ? $"已忽略 {plugins.Names}。" : $"同时加载了 {plugins.PendingNames}。";
        if (rightEdge - ImGui.GetItemRectMax().X >= ImGui.CalcTextSize(message).X + ImGui.GetStyle().ItemSpacing.X)
            ImGui.SameLine();
        if (allIgnored) Hint(message);
        else Plugin.DrawColoredWrapped(PluginUi.WarningColor, message);
    }

    private static void DrawAlwaysIgnore(PvpPluginConflicts plugins, string id, string label)
    {
        var saved = Config.IgnoredPluginIds;
        var ignore = saved.Contains(id);
        if (ImGui.Checkbox($"{label}##AlwaysIgnore{id}", ref ignore))
        {
            plugins.SetAlwaysIgnored(saved, id, ignore);
            Plugin.Config.Save();
        }
        if (ImGui.IsItemHovered())
            ImGui.SetTooltip($"只对 {id} 生效，重启后保留。可在「全局设置」中取消。");
    }

    private void DrawNavigation()
    {
        var width = ImGui.GetContentRegionAvail().X;
        var minimum = MathF.Max(95 * scale, ImGui.CalcTextSize("标记预警").X + 16 * scale);
        var gap = 5f * scale;
        var columns = width + gap >= 7 * (minimum + gap) ? 7 : width >= 5 * minimum ? 5 : width >= 4 * minimum ? 4 : 3;
        var item = new Vector2(MathF.Floor((width - gap * (columns - 1)) / columns), 31 * scale);
        var accent = Accent;
        ImGui.PushStyleVar(ImGuiStyleVar.ItemSpacing, new Vector2(gap));
        ImGui.PushStyleVar(ImGuiStyleVar.FramePadding, new Vector2(2, 4) * scale);
        for (var i = 0; i < PageNames.Length; i++)
        {
            if (i % columns != 0) ImGui.SameLine();
            var selected = i == (int)page;
            var color = selected ? accent : ImGui.GetStyle().Colors[(int)ImGuiCol.Text];
            color.W = selected ? 0.24f : 0.055f;
            ImGui.PushStyleColor(ImGuiCol.Button, color);
            if (selected) ImGui.PushStyleColor(ImGuiCol.Text, accent);
            if (ImGui.Button(PageNames[i], item)) SelectPage((PvpPage)i);
            if (PageEnabled((PvpPage)i))
            {
                var start = ImGui.GetItemRectMin();
                var waiting = IsPaused || stopped && (PvpPage)i == PvpPage.Rotation;
                ImGui.GetWindowDrawList().AddCircleFilled(start + new Vector2(8 * scale, 7 * scale),
                    2.6f * scale, ImGui.GetColorU32(waiting ? warning : good));
            }
            if (selected)
            {
                var start = ImGui.GetItemRectMin();
                var end = ImGui.GetItemRectMax();
                ImGui.GetWindowDrawList().AddRectFilled(new Vector2(start.X + 6 * scale, end.Y - 2 * scale),
                    new Vector2(end.X - 6 * scale, end.Y), ImGui.GetColorU32(accent), 2);
            }
            ImGui.PopStyleColor(selected ? 2 : 1);
        }
        ImGui.PopStyleVar(2);
        ImGui.Spacing();
    }

    private void GroupPicker(string id, ref int selected, params string[] names)
    {
        ImGui.PushID(id);
        var gap = ImGui.GetStyle().ItemSpacing.X;
        var width = ImGui.GetContentRegionAvail().X;
        var columns = width >= names.Length * MathF.Max(85 * scale, ImGui.CalcTextSize("职业技能").X + 20 * scale)
            ? names.Length : (names.Length + 1) / 2;
        var cell = new Vector2(MathF.Floor((width - gap * (columns - 1)) / columns), ImGui.GetFrameHeight());
        for (var i = 0; i < names.Length; i++)
        {
            if (i % columns != 0) ImGui.SameLine();
            var activeGroup = selected == i;
            if (activeGroup)
            {
                ImGui.PushStyleColor(ImGuiCol.Button, PluginUi.AccentColor with { W = PluginUi.IsLightTheme ? 0.22f : 0.30f });
                ImGui.PushStyleColor(ImGuiCol.Text, PluginUi.IsLightTheme ? PluginUi.AccentColor : Vector4.One);
            }
            if (ImGui.Button(names[i], cell)) selected = i;
            if (activeGroup) ImGui.PopStyleColor(2);
        }
        ImGui.PopID();
        ImGui.Spacing();
    }

    internal static int CountEnabledPages()
    {
        var count = 0;
        for (var i = 0; i < PageNames.Length; i++)
            if (PageEnabled((PvpPage)i)) count++;
        return count;
    }

    private static bool PageEnabled(PvpPage p)
    {
        var c = Config;
        var d = c.Display;
        return p switch
        {
            PvpPage.Marks => c.Marks.Active,
            PvpPage.Targets => c.Targets.Enabled || c.Marks.Cluster,
            PvpPage.Survival => c.Survival.Active,
            PvpPage.Finish => c.Finish.Active || c.Finish.DrawSmite,
            PvpPage.Machinist => Plugin.Config.MachinistTrigger.Enabled,
            PvpPage.Limit => c.Limit.Enabled || c.Limit.Hud || d.Timer ||
                c.Limit.ManualOptimization && (c.Limit.OptimizeKnight || c.Limit.OptimizeWarrior),
            PvpPage.Rotation => c.Rotation.Active,
            PvpPage.Assist => c.Assist.Aoe || c.Assist.Sync,
            PvpPage.Radar => d.Radar || d.Watch || d.Map.Enabled || d.Mini.Enabled || d.MapIcons,
            PvpPage.Focus => d.Focus || d.Custom,
            PvpPage.Battlefield => d.Score || d.Dancer || d.Dragoon || d.DancerWarning || d.Monitor ||
                Plugin.Config.Features.FrontlineRemoteInteraction,
            PvpPage.Experimental => c.Experimental.Active,
            _ => false,
        };
    }

    private void Section(string title) => PluginUi.DrawSectionHeader(title);

    private static bool Fold(string name, bool show = false)
        => ImGui.CollapsingHeader(name, show ? ImGuiTreeNodeFlags.DefaultOpen : ImGuiTreeNodeFlags.None);

    private bool Toggle(string label, ref bool value)
    {
        var changed = ImGui.Checkbox(label, ref value);
        edited |= changed;
        return changed;
    }

    private void Integer(string label, ref int value, int lo, int hi, string format = "%d") =>
        edited |= ImGui.SliderInt(label, ref value, lo, hi, format);

    private void Decimal(string label, ref float value, float lo, float hi, string format = "%.1f") =>
        edited |= ImGui.SliderFloat(label, ref value, lo, hi, format);

    private void Input(string label, ref string value, int length = 256)
    {
        ImGui.SetNextItemWidth(MathF.Max(100 * scale, ImGui.GetContentRegionAvail().X - ImGui.CalcTextSize(label).X - 16 * scale));
        edited |= ImGui.InputText(label, ref value, length);
    }

    private void Tint(string label, ref Vector4 value) =>
        edited |= ImGui.ColorEdit4(label, ref value, ImGuiColorEditFlags.AlphaBar | ImGuiColorEditFlags.NoInputs);

    private bool Pick(string title, ref int value, string[] labels, bool save = true)
    {
        var changed = false;
        if (ImGui.BeginCombo(title, labels[Math.Clamp(value, 0, labels.Length - 1)]))
        {
            for (var i = 0; i < labels.Length; i++)
            {
                if (ImGui.Selectable(labels[i] + "##" + i, i == value))
                {
                    value = i;
                    changed = true;
                }
                if (value == i) ImGui.SetItemDefaultFocus();
            }
            ImGui.EndCombo();
        }
        if (save) edited |= changed;
        return changed;
    }

    private bool Choice<T>(string title, ref T value, string[] labels) where T : struct, Enum
    {
        var number = Convert.ToInt32(value);
        if (!Pick(title, ref number, labels)) return false;
        value = (T)Enum.ToObject(typeof(T), number);
        return true;
    }

    private void JobPicker(string label, ref uint chosen, bool allowGlobal = false)
    {
        if (!PvpJobs.All.Contains(chosen) && (!allowGlobal || chosen != uint.MaxValue)) chosen = PvpJobs.All.Contains(job) ? job : 19;
        if (ImGui.BeginCombo(label, chosen == uint.MaxValue ? "全局默认" : PvpJobs.Name(chosen)))
        {
            if (allowGlobal && ImGui.Selectable("全局默认", chosen == uint.MaxValue)) chosen = uint.MaxValue;
            foreach (var id in PvpJobs.All)
            {
                if (ImGui.Selectable(PvpJobs.Name(id), chosen == id)) chosen = id;
                if (chosen == id) ImGui.SetItemDefaultFocus();
            }
            ImGui.EndCombo();
        }
        if (PvpJobs.All.Contains(job))
        {
            ImGui.SameLine();
            if (ImGui.SmallButton($"当前职业##{label}")) chosen = job;
        }
    }

    private void JobSet(string label, HashSet<uint> jobs)
    {
        var preview = jobs.Count == 0 ? "未指定" : string.Join("、", jobs.Select(PvpJobs.Name));
        if (!ImGui.BeginCombo(label, preview)) return;
        foreach (var id in PvpJobs.All)
        {
            var on = jobs.Contains(id);
            if (!Toggle(PvpJobs.Name(id), ref on)) continue;
            if (on) jobs.Add(id); else jobs.Remove(id);
        }
        ImGui.EndCombo();
    }

    private string StatusName(uint id) =>
        Plugin.Data.GetExcelSheet<Lumina.Excel.Sheets.Status>().TryGetRow(id, out var status) ? status.Name.ToString() : "";

    private void IdList(string label, ICollection<uint> ids, bool status = false)
    {
        if (!ImGui.TreeNode($"{label}  ·  {ids.Count}###list{label}")) return;
        try
        {
            if (IdInput(label, out var id, status) && !ids.Contains(id)) { ids.Add(id); edited = true; }
            uint? remove = null, move = null;
            foreach (var row in ids)
            {
                ImGui.PushID((int)row);
                if (ImGui.SmallButton("移除")) remove = row;
                ImGui.SameLine();
                if (ids is List<uint> list && list[0] != row)
                {
                    if (ImGui.SmallButton("上移")) move = row;
                    ImGui.SameLine();
                }
                ImGui.TextUnformatted($"{(status ? StatusName(row) : Name(row))}   ·   {row}");
                ImGui.PopID();
            }
            if (remove.HasValue) edited |= ids.Remove(remove.Value);
            else if (move.HasValue && ids is List<uint> ordered)
            {
                var i = ordered.IndexOf(move.Value);
                (ordered[i], ordered[i - 1]) = (ordered[i - 1], ordered[i]);
                edited = true;
            }
        }
        finally { ImGui.TreePop(); }
    }

    private bool IdInput(string key, out uint id, bool status = false)
    {
        var text = inputs.GetValueOrDefault(key, "");
        ImGui.SetNextItemWidth(130 * scale);
        if (ImGui.InputTextWithHint($"##input{key}", status ? "状态编号" : "技能编号", ref text, 14)) inputs[key] = text;
        ImGui.SameLine();
        if (Lookup(key, status, out var selected, areaOnly: key == "Aoe"))
            inputs[key] = text = selected.ToString();
        var ok = uint.TryParse(text, out id) && id > 0 && (status ? StatusName(id).Length > 0 : Shape(id).Id != 0);
        ImGui.SameLine();
        var add = ImGui.SmallButton($"添加##{key}");
        ImGui.SameLine();
        ImGui.TextDisabled(ok ? status ? StatusName(id) : Name(id) : text.Length != 0 ? "编号无效" : "");
        if (!add || !ok) return false;
        inputs[key] = "";
        return true;
    }

    private void People(string key, List<string> names, int limit = int.MaxValue)
    {
        ImGui.PushID(key);
        var full = names.Count >= limit;
        if (full) Hint($"名单最多可添加 {limit} 人，请先移除已有成员。");
        ImGui.BeginDisabled(full);
        var name = inputs.GetValueOrDefault(key, "");
        if (ImGui.InputText("角色名", ref name, 96)) inputs[key] = name;
        ImGui.SameLine();
        var add = ImGui.SmallButton("添加");
        if (ImGui.SmallButton("添加当前目标") && Plugin.Targets.Target is IPlayerCharacter current)
        {
            name = current.Name.TextValue;
            add = true;
        }
        ImGui.EndDisabled();
        name = name.Trim();
        if (!full && add && name.Length > 0 && !names.Contains(name, StringComparer.OrdinalIgnoreCase))
        { names.Add(name); inputs[key] = ""; edited = true; }
        for (var i = names.Count - 1; i >= 0; i--)
        {
            if (ImGui.SmallButton($"移除##{i}")) { names.RemoveAt(i); edited = true; continue; }
            ImGui.SameLine();
            ImGui.TextUnformatted(names[i]);
        }
        ImGui.PopID();
    }

    private void Grid(string label, ref bool value)
    {
        ImGui.TableNextColumn();
        Toggle(label, ref value);
    }

    private string RotationStatus => stopped && Config.Rotation.Mode != PvpRunMode.Off
        ? "循环待启动" : $"循环 · {ModeName(Config.Rotation.Mode)}";

    private void RotationSelector()
    {
        var mode = Config.Rotation.Mode;
        if (Choice("循环模式", ref mode, ModeNames)) SetMode(mode);
        if (!stopped || mode == PvpRunMode.Off) return;
        if (ImGui.GetContentRegionAvail().X > 525 * scale) ImGui.SameLine();
        if (ImGui.SmallButton("启动循环")) SetMode(mode);
        if (!Config.Rotation.AutoStart && !Config.Rotation.StartOnCombat)
            Hint("未启用自动启动。进入对局后需要手动启动循环。");
    }

    private bool StatusGroup(string name)
    {
        Section(name);
        var width = ImGui.GetContentRegionAvail().X;
        var minimum = ImGui.CalcTextSize("半血以下非坦克  已开").X + 35 * scale;
        ImGui.PushStyleVar(ImGuiStyleVar.CellPadding, new Vector2(10 * scale, ImGui.GetStyle().CellPadding.Y));
        var visible = ImGui.BeginTable(name, width >= 3 * minimum ? 3 : width >= 2 * minimum ? 2 : 1,
            ImGuiTableFlags.SizingStretchSame | ImGuiTableFlags.RowBg | ImGuiTableFlags.BordersInnerV | ImGuiTableFlags.PadOuterX);
        ImGui.PopStyleVar();
        return visible;
    }

    private void StatusLink(string label, bool enabled, PvpPage target, int group = 0, string? status = null)
    {
        ImGui.TableNextColumn();
        var p = ImGui.GetCursorScreenPos();
        var width = ImGui.GetContentRegionAvail().X;
        if (ImGui.Selectable(label, false, ImGuiSelectableFlags.None, new Vector2(width, 0)))
        {
            switch (target)
            {
                case PvpPage.Targets: targetGroup = group; break;
                case PvpPage.Survival: survivalGroup = group; break;
                case PvpPage.Finish: finishGroup = group; break;
                case PvpPage.Limit: limitGroup = group; break;
                case PvpPage.Rotation: rotationGroup = group; break;
                case PvpPage.Assist: assistGroup = group; break;
                case PvpPage.Radar: radarGroup = group; break;
            }
            SelectPage(target);
            scrollToTop = true;
        }
        if (ImGui.IsItemHovered()) ImGui.SetTooltip($"前往「{PageNames[(int)target]}」");
        status ??= enabled ? "已开" : "已关";
        var style = ImGui.GetStyle();
        var color = enabled ? good : Vector4.Lerp(style.Colors[(int)ImGuiCol.TextDisabled], style.Colors[(int)ImGuiCol.Text], 0.3f);
        ImGui.GetWindowDrawList().AddText(p + new Vector2(width - ImGui.CalcTextSize(status).X - 5 * scale, 0),
            ImGui.GetColorU32(color), status);
    }

    private void DrawOverview()
    {
        var c = Config;
        if (conflicts.PendingNames.Length != 0)
        {
            var detected = c.PauseWithOtherPlugins ? "" : $"同时加载了 {conflicts.PendingNames}。";
            Plugin.DrawColoredWrapped(PluginUi.WarningColor, detected + "请避免重复开启同一技能、标记或雷达。");
        }
        if (eventError || eventErrors != 0) Plugin.DrawColoredWrapped(warning, "技能事件读取异常，部分反制和同步可能延迟或不可用。");
        if (inputError) Plugin.DrawColoredWrapped(warning, "手动技能辅助未加载。选向与队友检查仅对工具箱出手生效。");
        Hint("点击功能进入对应设置。暂停时仍显示保存的开关状态。");
        var m = c.Marks;
        if (StatusGroup(m.LocalOnly ? "标记与选敌   ·   标记仅自己可见" : "标记与选敌   ·   标记队伍可见"))
        {
            StatusLink("地天武士", m.Chiten, PvpPage.Marks);
            StatusLink("舞者与黑骑", m.Incoming, PvpPage.Marks);
            StatusLink("半血以下非坦克", m.Wounded, PvpPage.Marks);
            StatusLink("语音与宏", m.Rear.Enabled || m.Dancer.Enabled || m.Knight.Enabled, PvpPage.Marks);
            StatusLink("独立选敌", c.Targets.Enabled, PvpPage.Targets);
            StatusLink("敌群集火", m.Cluster, PvpPage.Targets, 2);
            ImGui.EndTable();
        }
        var s = c.Survival;
        if (StatusGroup("生存反制"))
        {
            StatusLink("自动防御", s.Guard, PvpPage.Survival);
            StatusLink("自动冲刺", s.Sprint, PvpPage.Survival);
            StatusLink("自动净化", s.Purify, PvpPage.Survival, 1);
            StatusLink("自动自愈", s.Recuperate, PvpPage.Survival, 2);
            StatusLink("军用圣灵药", s.Elixir, PvpPage.Survival, 2);
            StatusLink("职业减伤", s.Defensives, PvpPage.Survival, 5);
            StatusLink("崩破护盾", s.Shields, PvpPage.Survival, 3);
            StatusLink("骑士卫护", s.Guardian, PvpPage.Survival, 3);
            StatusLink("黑魔反制", s.Counter, PvpPage.Survival, 4);
            ImGui.EndTable();
        }
        var f = c.Finish;
        if (StatusGroup("职业与技能"))
        {
            StatusLink("职业循环", c.Rotation.Mode != PvpRunMode.Off, PvpPage.Rotation, status: ModeName(c.Rotation.Mode));
            StatusLink("通用极限技", c.Limit.Enabled, PvpPage.Limit);
            StatusLink("机工连招", Plugin.Config.MachinistTrigger.Enabled, PvpPage.Machinist);
            StatusLink("斩铁剑", f.Samurai != PvpSamurai.Off, PvpPage.Finish,
                status: f.Samurai switch { PvpSamurai.Single => "单斩", PvpSamurai.Multi => "多斩", _ => "已关" });
            StatusLink("星遁天诛", f.Ninja, PvpPage.Finish, 1);
            StatusLink("完人", f.Reaper, PvpPage.Finish, 2);
            StatusLink("猛击", f.Smite, PvpPage.Finish, 3);
            StatusLink("锐眼追击", f.Eagle, PvpPage.Finish, 4);
            StatusLink("魔弹射手", f.Marksman, PvpPage.Finish, 4);
            StatusLink("群攻选点", c.Assist.Aoe, PvpPage.Assist);
            StatusLink("队友同步", c.Assist.Sync, PvpPage.Assist, 1);
            StatusLink("极限技面板", c.Limit.Hud || c.Display.Timer, PvpPage.Limit, 3);
            ImGui.EndTable();
        }
        var d = c.Display;
        if (StatusGroup("雷达与显示"))
        {
            StatusLink("场景雷达", d.Radar, PvpPage.Radar);
            StatusLink("大地图雷达", d.Map.Enabled, PvpPage.Radar, 1);
            StatusLink("小地图雷达", d.Mini.Enabled, PvpPage.Radar, 2);
            StatusLink("目标连线", d.Watch, PvpPage.Radar);
            StatusLink("多焦点", d.Focus, PvpPage.Focus);
            StatusLink("独立地图图标", d.MapIcons, PvpPage.Radar, 1);
            ImGui.EndTable();
        }
        if (detail.Length > 0) Plugin.DrawWrapped(detail);
        if (markStatus.Length > 0) Hint(markStatus);
        if (ImGui.SmallButton("运行记录")) showLog = true;
    }

    private void DrawGeneralSettings()
    {
        var c = Config;
        Section("全局运行与诊断");
        if (Toggle("检测到其他 PvP 战斗插件时暂停", ref c.PauseWithOtherPlugins))
            conflicts.IgnoreOnce = false;
        if (c.IgnoredPluginIds.Count != 0)
        {
            ImGui.Indent();
            foreach (var id in c.IgnoredPluginIds.Order(StringComparer.Ordinal))
                DrawAlwaysIgnore(conflicts, id, $"始终忽略 {id}");
            ImGui.Unindent();
        }
        Toggle("逐帧扫描", ref c.FastScan);
        Toggle("记录技能请求到 Dalamud 日志", ref c.Log);
        Hint("绿点表示该类功能已开启，黄点表示暂停或待启动。输入 /ktb pvp help 查看命令。");
        Hint("木人练习仅在狼狱停船场选中对战木人时运行。");
        DrawProfiles();
    }
}
