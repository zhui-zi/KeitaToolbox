using System;
using System.Linq;
using System.Numerics;
using Dalamud.Bindings.ImGui;
using Dalamud.Game.ClientState.Objects.SubKinds;

namespace KeitaToolbox;

internal sealed unsafe partial class PvpFeature
{
    private static readonly string[] GroundModes = ["原始坐标", "贴合地面", "来源角色高度", "自身高度", "自动贴地"];
    private int groundAction, mappedSource, mappedTarget;
    private PvpGroundMode groundMode;
    private int selectedRule;
    private int radarGroup;

    private void DrawAssistSettings()
    {
        var a = Config.Assist;
        GroupPicker("AssistGroup", ref assistGroup, "群攻选点", "队友同步", "地面落点", "同步码");
        if (assistGroup == 1) { DrawSyncSettings(a); return; }
        if (assistGroup == 2) { DrawGroundSettings(a); return; }
        if (assistGroup == 3) { DrawSyncCode(a); return; }
        Section("群攻选点");
        Toggle("允许用命令选择最佳范围目标", ref a.Aoe);
        Hint("添加技能并设置最低命中人数，用 /ktb pvp aoe 技能编号 尝试一次。地面技能会计算覆盖最多敌人的落点。");
        if (IdInput("Aoe", out var area))
        {
            if (!Shape(area).EnemyArea) Notice("请添加可作用于敌方的 PvP 范围技能。");
            else edited |= a.AreaActions.TryAdd(area, 1);
        }
        foreach (var (id, n) in a.AreaActions.ToArray())
        {
            ImGui.PushID($"Aoe{id}");
            var minimum = n;
            if (ImGui.SmallButton("使用")) QueueArea(["aoe", id.ToString()], false);
            ImGui.SameLine();
            if (ImGui.SmallButton("复制命令")) { ImGui.SetClipboardText($"/ktb pvp aoe {id}"); Notice("选点命令已复制。"); }
            ImGui.SameLine();
            if (ImGui.SmallButton("移除")) edited |= a.AreaActions.Remove(id);
            ImGui.SameLine();
            ImGui.SetNextItemWidth(130 * scale);
            if (ImGui.SliderInt($"{Name(id)} · {id}", ref minimum, 1, 48, "%d 人") && a.AreaActions.ContainsKey(id))
            { a.AreaActions[id] = minimum; edited = true; }
            ImGui.PopID();
        }
    }

    private void DrawSyncSettings(PvpAssist a)
    {
        Section("队友技能同步");
        Toggle("启用同步", ref a.Sync);
        Toggle("自己作为发起人", ref a.Host);
        if (a.Host)
        {
            Toggle("等待名单成员存活且可选中再出手", ref a.HostGate);
            if (a.HostGate) Toggle("手动使用列表内的非地面技能也要等队友", ref a.ManualGate);
            Hint("只检查名单和视线，无法读取队友冷却。成员缺失或同名时会暂缓已勾选的技能。");
            People("Members", a.Members, PvpAssist.MemberLimit);
        }
        else
        {
            if (ImGui.InputText("跟随角色名", ref a.Source, 96)) { sourceId = 0; edited = true; }
            if (ImGui.SmallButton("选取当前队友"))
            {
                if (Plugin.Targets.Target is IPlayerCharacter { Address: not 0 } actor &&
                    actor.EntityId != character && (actor.StatusFlags & (Dalamud.Game.ClientState.Objects.Enums.StatusFlags.PartyMember |
                    Dalamud.Game.ClientState.Objects.Enums.StatusFlags.AllianceMember)) != 0)
                { a.Source = actor.Name.TextValue; sourceId = actor.EntityId; edited = true; }
                else Notice("请选中一名小队或团队成员。");
            }
            Hint("仅跟随指定队友的技能。遇到同名队友请选中本人后重新选取。");
            Integer("失败重试", ref a.Retries, 0, 5, "%d 次");
            if (a.Retries > 0) Integer("重试间隔", ref a.RetryMs, 100, 2000, "%d 毫秒");
        }
        IdList("同步技能", a.Actions);
        if (Fold("技能对应关系"))
        {
            ActionPicker("队友技能", ref mappedSource);
            ActionPicker("自己的技能", ref mappedTarget);
            if (ImGui.Button("添加或替换对应关系"))
            {
                if (mappedSource <= 0 || mappedTarget <= 0 || Shape((uint)mappedSource).Id == 0 || Shape((uint)mappedTarget).Id == 0)
                    Notice("请填写两个有效的 PvP 技能编号。");
                else
                {
                    a.Actions.Add((uint)mappedSource);
                    a.Mappings[(uint)mappedSource] = (uint)mappedTarget;
                    edited = true;
                }
            }
            foreach (var (key, destination) in a.Mappings.ToArray())
            {
                if (ImGui.SmallButton($"移除##map{key}")) edited |= a.Mappings.Remove(key);
                ImGui.SameLine();
                ImGui.TextUnformatted($"{Name(key)}  {key}    →    {Name(destination)}  {destination}");
            }
        }
    }

    private void DrawGroundSettings(PvpAssist a)
    {
        Section("视线与地面技能");
        Toggle("检查发起人到目标的视线", ref a.CheckCaster);
        Toggle("检查跟随者到目标的视线", ref a.CheckMirror);
        Toggle("将远处落点限制在技能射程内", ref a.LimitRange);
        Toggle("缺少地面坐标时使用目标位置", ref a.Fallback);
        Choice("通用落点", ref a.Ground, GroundModes);
        Decimal("落点高度微调", ref a.HeightOffset, -10, 10, "%.1f 米");
        Decimal("允许的最大高度差", ref a.MaxHeight, 0, 30, "%.1f 米");
        if (Fold("单个技能的落点设置"))
        {
            ActionPicker("地面技能", ref groundAction, true);
            var index = (int)groundMode;
            if (Pick("独立落点", ref index, GroundModes, false)) groundMode = (PvpGroundMode)index;
            if (ImGui.Button("保存落点设置"))
            {
                if (groundAction > 0 && Shape((uint)groundAction).Ground)
                { a.GroundOverrides[(uint)groundAction] = groundMode; edited = true; }
                else Notice("请输入有效的 PvP 地面技能编号。");
            }
            foreach (var (id, mode) in a.GroundOverrides.ToArray())
            {
                if (ImGui.SmallButton($"移除##ground{id}")) edited |= a.GroundOverrides.Remove(id);
                ImGui.SameLine();
                ImGui.TextUnformatted($"{Name(id)} · {GroundModes[(int)mode]}");
            }
        }
        Hint("地面自测会实际使用技能。命令为 /ktb pvp synctest 技能编号 [距离] [高度微调]。");
    }

    private void DrawSyncCode(PvpAssist a)
    {
        Section("共享技能列表、对应关系和独立落点");
        if (ImGui.Button("复制同步码")) { ImGui.SetClipboardText(a.Export()); Notice("同步码已复制。"); }
        ImGui.SameLine();
        if (ImGui.Button("从剪贴板导入同步码"))
        {
            if (a.Import(ImGui.GetClipboardText() ?? "", id => Shape(id).Id != 0))
            { edited = true; Notice("已替换技能列表与对应关系。"); }
            else Notice("同步码无效，已保留原设置。");
        }
        Hint("使用工具箱自己的同步码格式，不包含角色名。");
    }

    private void DrawRadarSettings()
    {
        var d = Config.Display;
        GroupPicker("RadarGroup", ref radarGroup, "场景与连线", "大地图", "小地图");
        DrawFrontlineLegend();
        if (radarGroup != 0)
        {
            DrawMapSettings(d, radarGroup == 2);
            return;
        }
        Section("场景雷达");
        Toggle("在游戏场景中标出玩家", ref d.Radar);
        Toggle("允许在 PvP 区域外使用场景雷达", ref d.Outside);
        if (Fold("目标信息与可见范围"))
        {
            Toggle("只显示敌方", ref d.EnemyOnly);
            Toggle("只画圆点", ref d.DotsOnly);
            if (!d.DotsOnly)
            {
                Toggle("显示圆点", ref d.Dot);
                Toggle("职业图标", ref d.Job);
                Toggle("角色名称", ref d.Names);
                Toggle("技能读条", ref d.Cast);
                Toggle("目标标记", ref d.Signs);
            }
            Toggle("屏幕边缘指示", ref d.Edges);
            Toggle("场地标记", ref d.Fields);
            Integer("显示上限 · 0 不限制", ref d.Distance, 0, 150, "%d 米");
            Decimal("圆点半径", ref d.DotSize, 2, 24);
            Decimal("遮挡时不透明度", ref d.Occluded, 0.1f, 1, "%.2f");
            Tint("默认敌方颜色", ref d.EnemyColor);
            Tint("默认友方颜色", ref d.AllyColor);
        }
        Section("敌我目标连线");
        Toggle("显示目标关系", ref d.Watch);
        if (Fold("连线与威胁圆点"))
        {
            Toggle("敌人正在选中我", ref d.LinesSelf);
            Decimal("受威胁连线宽度", ref d.SelfWidth, 1, 12);
            Tint("受威胁颜色", ref d.SelfColor);
            Toggle("我选中的目标", ref d.LinesTarget);
            Decimal("当前目标连线宽度", ref d.TargetWidth, 1, 12);
            Tint("当前目标颜色", ref d.TargetColor);
            Toggle("队友选中的敌人", ref d.LinesParty);
            Decimal("队友连线宽度", ref d.PartyWidth, 1, 12);
            Tint("队友连线颜色", ref d.PartyColor);
            Toggle("选中我的敌人显示圆环", ref d.ThreatDots);
            Decimal("圆环半径", ref d.ThreatSize, 2, 32);
        }
    }

    private void DrawFrontlineLegend()
    {
        var h = ImGui.GetFrameHeight();
        var iconJob = PvpJobs.All.Contains(job) ? job : 31u;
        ImGui.AlignTextToFramePadding();
        ImGui.TextDisabled("纷争前线");
        for (var i = 0; i < PvpObjectives.Names.Length; i++)
        {
            ImGui.SameLine(0, 14 * scale);
            var p = ImGui.GetCursorScreenPos();
            var tint = PvpDisplay.FrontlineTint(i, Vector4.One);
            DrawFrontlineJob(ImGui.GetWindowDrawList(), p + new Vector2(h / 2), iconJob, h - 3, i, ImGui.GetColorU32(tint));
            ImGui.Dummy(new Vector2(h));
            ImGui.SameLine(0, 4 * scale);
            ImGui.AlignTextToFramePadding();
            ImGui.TextUnformatted(PvpObjectives.Names[i]);
        }
    }

    private void DrawMapSettings(PvpDisplay d, bool editMini)
    {
        var m = editMini ? d.Mini : d.Map;
        ImGui.PushID(editMini ? "mini" : "area");
        Toggle(editMini ? "启用小地图雷达" : "启用大地图雷达", ref m.Enabled);
        if (!editMini) Toggle("独立显示敌方职业图标（大地图与水晶冲突地图）", ref d.MapIcons);
        if (!editMini && d.MapIcons)
        {
            Toggle("倒地后保留灰色职业图标", ref d.MapDead);
            if (combat.Duty is PvpDuty.Crystal or PvpDuty.Custom)
                Hint(crystalMatches > 0 ? $"专用地图已对齐 {crystalMatches} 个图标。" :
                    "专用地图仅在图标足够且位置能校准时显示。");
        }
        Section("显示范围");
        Toggle("允许在 PvP 区域外显示", ref m.Outside);
        Toggle("PvP 内隐藏友方", ref m.HideAllies);
        Toggle("显示敌方", ref m.ShowEnemies);
        if (ImGui.BeginTable("MapGroups", 2, ImGuiTableFlags.SizingStretchSame))
        {
            Grid("小队成员", ref m.Party);
            Grid("团队成员", ref m.Alliance);
            Grid("好友", ref m.Friends);
            Grid("其他玩家", ref m.Others);
            Grid("血量条", ref m.Health);
            Grid("血量百分比", ref m.HealthText);
            Grid(m.SeparateGroups ? "敌方姓名" : "姓名", ref m.Names);
            Grid(m.SeparateGroups ? "敌方职业图标" : "显示职业图标", ref m.JobIcons);
            Grid("经典图标（前线外）", ref m.Classic);
            Grid("玩家加载范围", ref m.ShowRange);
            Grid("据点剩余分值或比例", ref m.Points);
            Grid("据点倒计时", ref m.Countdown);
            ImGui.EndTable();
        }
        Toggle("分别设置各类玩家的标记", ref m.SeparateGroups);
        if (m.SeparateGroups)
        {
            Toggle("敌方使用经典图标（纷争前线外）", ref m.ClassicEnemy);
            if (ImGui.BeginTable("GroupStyle", 4, ImGuiTableFlags.SizingStretchSame))
            {
                MapGroup("小队成员", m.PartyStyle);
                MapGroup("团队成员", m.AllianceStyle);
                MapGroup("好友", m.FriendStyle);
                MapGroup("其他玩家", m.OtherStyle);
                ImGui.EndTable();
            }
        }
        JobSet("突出显示的职业", m.Highlight);
        Decimal("地图圆点半径", ref m.Radius, 1, 10);
        Decimal("职业图标缩放", ref m.Scale, 0.4f, 3, "%.2f");
        DrawMapTextStyle("姓名与血量样式", m.PlayerText);
        DrawMapTextStyle("据点文字样式", m.MarkerText);
        if (Fold("校准地图覆盖层"))
        {
            Hint("仅校准工具箱图标相对自身的位置。更改游戏地图缩放后可在这里修正偏差。");
            Decimal("距离倍率", ref m.Zoom, 0.1f, 6, "%.2f");
            Decimal("横向偏移", ref m.OffsetX, -300, 300, "%.0f 像素");
            Decimal("纵向偏移", ref m.OffsetY, -300, 300, "%.0f 像素");
            if (ImGui.Button("恢复默认校准")) { m.Zoom = 1; m.OffsetX = m.OffsetY = 0; edited = true; }
        }
        ImGui.PopID();
    }

    private void MapGroup(string title, PvpMapGroup group)
    {
        ImGui.PushID(title);
        ImGui.TableNextColumn();
        ImGui.AlignTextToFramePadding();
        ImGui.TextUnformatted(title);
        Grid("圆点", ref group.Dot);
        Grid("职业", ref group.Icon);
        Grid("姓名", ref group.Name);
        ImGui.PopID();
    }

    private void DrawMapTextStyle(string title, PvpMapLabel label)
    {
        if (!Fold(title)) return;
        ImGui.PushID(title);
        Decimal("字体倍率", ref label.Scale, 0.5f, 3, "%.1f");
        Toggle("自定义颜色", ref label.CustomColor);
        if (label.CustomColor) Tint("文字颜色", ref label.Color);
        Toggle("文字描边", ref label.Outline);
        if (label.Outline)
        {
            Tint("描边颜色", ref label.EdgeColor);
            Decimal("描边粗细", ref label.Thickness, 0.5f, 5, "%.1f");
        }
        Integer("左右偏移", ref label.X, -150, 150, "%d 像素");
        Integer("上下偏移", ref label.Y, -150, 150, "%d 像素");
        ImGui.PopID();
    }

    private void DrawFocusSettings()
    {
        var d = Config.Display;
        Section("多焦点");
        Toggle("启用多焦点", ref d.Focus);
        if (ImGui.Button("添加当前目标")) FocusCurrent(true);
        ImGui.SameLine();
        if (ImGui.Button("移除当前目标")) FocusCurrent(false);
        ImGui.SameLine();
        if (ImGui.Button("清空")) ClearFocus();
        Hint("使用 /ktb pvp 焦点+、焦点-、焦点清 管理列表。点击监控面板中的名字切换目标。换区后清空。");
        Integer("焦点上限", ref d.FocusCount, 1, 12, "%d 人");
        Toggle("允许在 PvP 区域外使用焦点", ref d.FocusOutside);
        Toggle("将游戏焦点同步进列表", ref d.FollowFocus);
        Toggle("目标丢失后尝试找回", ref d.Refocus);
        Toggle("倒地时从列表移除", ref d.RemoveDead);
        Toggle("在头顶显示焦点标记", ref d.FocusHead);
        Toggle("显示焦点监控面板", ref d.FocusPanel);
        if (focuses.Count > 0 && Fold("当前焦点与头顶标记"))
        {
            if (ImGui.SmallButton("全部显示")) foreach (var item in focuses) item.Marker = true;
            ImGui.SameLine();
            if (ImGui.SmallButton("全部隐藏")) foreach (var item in focuses) item.Marker = false;
            for (var i = 0; i < focuses.Count; i++)
            {
                var entry = focuses[i];
                ImGui.PushID(i);
                ImGui.Checkbox($"{i + 1}  {entry.Name}" + (entry.Id == 0 ? "  ·  超出视野" : ""), ref entry.Marker);
                ImGui.SameLine();
                var remove = ImGui.SmallButton("移除");
                ImGui.PopID();
                if (remove) { focuses.RemoveAt(i); break; }
            }
        }
        if (Fold("焦点显示细节"))
        {
            Pick("标记形状", ref d.FocusStyle, ["圆形", "菱形", "向下箭头"]);
            Toggle("按角色名牌位置定位", ref d.FocusAnchor);
            Toggle("头顶同时显示焦点信息", ref d.FocusDetails);
            Decimal("头顶高度倍率", ref d.HeadHeight, 0.5f, 2.5f);
            Decimal("头顶高度微调", ref d.FocusHeadOffset, -2, 5, "%.2f 米");
            Toggle("标记呼吸效果", ref d.FocusPulse);
            Toggle("显示序号", ref d.FocusIndex);
            Toggle("角色姓名", ref d.FocusName);
            Toggle("职业图标", ref d.FocusJob);
            Toggle("血量条", ref d.FocusHp);
            Toggle("读条", ref d.FocusCast);
            Toggle("距离", ref d.FocusDistance);
            Decimal("标记大小", ref d.FocusSize, 5, 40);
            Decimal("标记纵向偏移", ref d.FocusOffset, -200, 200);
            Integer("面板宽度", ref d.FocusWidth, 180, 450);
            Tint("标记颜色", ref d.FocusColor);
        }
        Section("自定义头顶与脚下标记");
        Toggle("启用自定义标记", ref d.Custom);
        Choice("规则匹配者脚下场标", ref d.FieldsMode, ["关闭", "本地绘制", "游戏共享场标"]);
        if (d.FieldsMode == PvpFieldMode.Shared)
        {
            Plugin.DrawColoredWrapped(warning, "共享场标会向游戏申请放置 A 至 D、1 至 4。仅在游戏允许时生效，其他人放置的场标会保留。");
            Integer("场标请求间隔", ref d.FieldInterval, 500, 10000, "%d 毫秒");
        }
        if (d.FieldsMode != PvpFieldMode.Disabled && fields.Overflow > 0) Hint($"有 {fields.Overflow} 人因场标已满未分配。");
        Toggle("脚下显示阵营圈", ref d.Feet);
        if (d.Feet)
        {
            Decimal("脚下半径", ref d.FeetRadius, 0.5f, 20, "%.1f 米");
            Toggle("脚下圆圈使用阵营颜色", ref d.FeetFollow);
            if (!d.FeetFollow) Tint("脚下圆圈颜色", ref d.FootColor);
        }
        if (Fold("标记与脚下圆圈的阵营颜色"))
        {
            Toggle("纷争前线区分三个阵营", ref d.FollowTeam);
            if (d.FollowTeam)
            {
                Tint(PvpObjectives.Names[0], ref d.TeamOne);
                Tint(PvpObjectives.Names[1], ref d.TeamTwo);
                Tint(PvpObjectives.Names[2], ref d.TeamThree);
            }
            Hint("未识别阵营时使用场景雷达中的敌友颜色。");
        }
        if (ImGui.Button("新建规则"))
        {
            d.Rules.Add(new() { Label = "注意" });
            selectedRule = d.Rules.Count - 1;
            edited = true;
        }
        if (d.Rules.Count == 0) return;
        selectedRule = Math.Clamp(selectedRule, 0, d.Rules.Count - 1);
        ImGui.SameLine();
        if (ImGui.Button("移除当前规则"))
        {
            d.Rules.RemoveAt(selectedRule);
            edited = true;
            return;
        }
        Pick("编辑规则", ref selectedRule, d.Rules.Select((r, i) => $"{i + 1}  {r.Label}").ToArray(), false);
        var rule = d.Rules[selectedRule];
        ImGui.PushID(selectedRule);
        Toggle("启用当前规则", ref rule.Enabled);
        Input("显示文字", ref rule.Label, 80);
        Input("指定玩家", ref rule.Name, 96);
        Pick("阵营", ref rule.Faction, ["所有玩家", "敌方", "友方"]);
        JobSet("限定职业", rule.Jobs);
        IdList("匹配任一状态", rule.Statuses, true);
        Hint("未填写的条件不限。指定玩家时请使用完整角色名。");
        Toggle("显示在头顶", ref rule.Overhead);
        Toggle("包括职业", ref rule.Job);
        Toggle("包括姓名", ref rule.Player);
        Toggle("沿用阵营颜色", ref rule.TeamColor);
        if (!rule.TeamColor) Tint("自定颜色", ref rule.Color);
        Decimal("文字大小", ref rule.Size, 0.5f, 3, "%.1f 倍");
        ImGui.PopID();
    }

    private void DrawBattleSettings()
    {
        var d = Config.Display;
        Section("战场提示");
        Toggle("显示敌方龙骑冲天范围", ref d.Dragoon);
        Toggle("显示敌方舞者行列舞范围", ref d.Dancer);
        if (d.Dancer) Integer("行列舞范围", ref d.DancerRadius, 1, 30, "%d 米");
        Toggle("附近有敌方舞者时提示距离", ref d.DancerWarning);
        if (d.DancerWarning) Integer("舞者提示范围", ref d.WarningRange, 1, 60, "%d 米");
        Toggle("纷争前线战略值估计", ref d.Score);
        Hint("仅能估计已观测到完整占领过程或剩余比例的昂萨哈凯尔据点。其他战场尝试显示当前读数。");
        Section("水晶冲突   ·   敌方技能观测");
        Toggle("显示敌方技能与冷却", ref d.Monitor);
        if (d.Monitor)
        {
            Hint("冷却从观测到对手使用技能开始计时。未显示倒计时不代表技能一定就绪。");
            Decimal("图标缩放", ref d.SkillScale, 0.5f, 2);
            if (IdInput("Monitor", out var skill))
            {
                var seconds = Plugin.Data.GetExcelSheet<Lumina.Excel.Sheets.Action>().TryGetRow(skill, out var a)
                    ? Math.Max(1, a.Recast100ms / 10) : 30;
                edited |= d.Cooldowns.TryAdd(skill, seconds);
            }
            foreach (var (id, cd) in d.Cooldowns.ToArray())
            {
                ImGui.PushID((int)id);
                var seconds = cd;
                if (ImGui.SmallButton("移除")) edited |= d.Cooldowns.Remove(id);
                ImGui.SameLine();
                if (ImGui.SliderInt($"{Name(id)} · {id}", ref seconds, 1, 600, "%d 秒") && d.Cooldowns.ContainsKey(id))
                { d.Cooldowns[id] = seconds; edited = true; }
                ImGui.PopID();
            }
        }
        Section("战场点位与交互");
    }
}
