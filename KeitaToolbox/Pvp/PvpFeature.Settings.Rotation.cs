using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using Dalamud.Bindings.ImGui;
using Newtonsoft.Json;
using SheetAction = Lumina.Excel.Sheets.Action;

namespace KeitaToolbox;

internal sealed unsafe partial class PvpFeature
{
    private static readonly string[] OptimizeModes = ["当前目标", "身前半圈", "全方向"];
    private static readonly string[] CycleOptions =
        ["关闭 → 自动 → 手动 → 教学", "自动与关闭", "手动与关闭", "教学与关闭", "关闭 → 自动 → 手动"];

    private void DrawLimitSettings()
    {
        var l = Config.Limit;
        GroupPicker("LimitGroup", ref limitGroup, "职业规则", "通用筛选", "方向优化", "统计与预设");
        if (limitGroup == 1) { DrawLimitFilters(l); return; }
        if (limitGroup == 2) { DrawLimitDirection(l); return; }
        if (limitGroup == 3) { DrawLimitStats(l); return; }
        Section("通用极限技   ·   所有职业共用");
        Toggle("按职业规则自动释放极限技", ref l.Enabled);
        Hint("单独开启的斩铁剑、星遁天诛、魔弹射手优先，由它们各自的斩杀条件负责。以下规则只管理通用极限技。");
        Section("职业规则");
        JobPicker("编辑职业", ref ruleJob, true);
        var global = ruleJob == uint.MaxValue;
        var specific = !global && l.Rules.ContainsKey(ruleJob);
        if (!global)
        {
            if (Toggle("使用独立规则", ref specific))
            {
                if (specific)
                {
                    var copy = l.Global.Copy();
                    copy.Source = PvpLbSource.User;
                    l.Rules[ruleJob] = copy;
                }
                else l.Rules.Remove(ruleJob);
            }
            ImGui.SameLine();
            if (ImGui.SmallButton("恢复该职业预设"))
            {
                l.Rules[ruleJob] = PvpLbSettings.Presets()[ruleJob];
                specific = edited = true;
            }
        }
        if (specific || global)
        {
            var rule = global ? l.Global : l.For(ruleJob);
            var changedBefore = edited;
            edited = false;
            ImGui.PushID((int)ruleJob);
            Choice("触发方式", ref rule.Mode, ["进攻 · 敌方血线", "防守 · 友方血线", "辅助 · 双方人数"]);
            if (rule.Mode == PvpLbMode.Offensive)
            {
                Choice("血线单位", ref rule.EnemyHpMode, ["百分比", "体力值"]);
                if (rule.EnemyHpMode == PvpThreshold.Percent)
                    Decimal("敌方有效血量低于", ref rule.EnemyHpPercent, 1, 100, "%.0f%%");
                else Integer("敌方体力加护盾低于", ref rule.EnemyHpAbsolute, 1, 250000);
                Integer("范围技能最少命中", ref rule.MinEnemiesInAoe, 1, 48, "%d 人");
                Hint("按体力加护盾判断。关闭自动选敌后只检查当前目标，忽略最低命中人数。");
            }
            else
            {
                if (rule.Mode == PvpLbMode.Defensive)
                    Decimal("友方有效血量低于", ref rule.AllyHpPercent, 1, 100, "%.0f%%");
                Integer("所需友方（含自己）", ref rule.AllyCountNear, 0, 24, "%d 人");
                Decimal("友方统计范围", ref rule.AllyRadiusYalms, 1, 60, "%.1f 米");
                Integer("所需敌方", ref rule.EnemyCountNear, 0, 48, "%d 人");
                Decimal("敌方统计范围", ref rule.EnemyRadiusYalms, 1, 60, "%.1f 米");
            }
            ImGui.PopID();
            if (edited && !global) rule.Source = PvpLbSource.User;
            edited |= changedBefore;
            if (!global) Hint(rule.Source == PvpLbSource.User ? "自定义规则会保留，不受预设更新影响。" : $"当前使用第 {l.PresetVersion} 版预设。");
        }
        else Hint("跟随全局默认规则。可在上方职业列表中选择「全局默认」编辑。");
    }

    private void DrawLimitFilters(PvpLbSettings l)
    {
        Section("通用筛选");
        Toggle("自动选择极限技目标", ref l.AutoTarget);
        Decimal("最大选敌半径", ref l.Range, 1, 60, "%.1f 米");
        Toggle("跳过预计 1.2 秒内倒地的目标", ref l.SkipDoomed);
        Toggle("跳过防御中的目标", ref l.SkipGuard);
        Toggle("跳过无敌目标", ref l.SkipImmune);
        Toggle("召唤师优先不死鸟", ref l.PreferPhoenix);
        JobSet("停用职业", l.ExcludedJobs);
        if (Fold("生效区域与排除名单"))
        {
            foreach (var (duty, name) in new[] { (PvpDuty.Crystal, "水晶冲突"), (PvpDuty.Custom, "自定义赛"),
                (PvpDuty.Frontline, "纷争前线"), (PvpDuty.Wings, "烈羽争锋"), (PvpDuty.Other, "其他 PvP 区域") })
            {
                var allowed = (l.Duties & duty) != 0;
                if (Toggle(name, ref allowed)) l.Duties = allowed ? l.Duties | duty : l.Duties & ~duty;
            }
            Hint("以下角色不会被选为通用极限技目标。");
            People("Blocklist", l.Blocklist);
        }
    }

    private void DrawLimitDirection(PvpLbSettings l)
    {
        Section("战士与暗黑骑士的命中优化");
        Toggle("夜昏按前后直线选方向", ref l.OptimizeKnight);
        Pick("夜昏选向", ref l.KnightMode, OptimizeModes);
        Toggle("原初的怒号按扇形选方向", ref l.OptimizeWarrior);
        Pick("怒号选向", ref l.WarriorMode, OptimizeModes);
        Integer("至少覆盖", ref l.Minimum, 1, 48, "%d 人");
        Toggle("手动按下上述极限技时也优化方向", ref l.ManualOptimization);
        if (l.ManualOptimization) Hint("手动施放不要求开启自动极限技。未达到人数时保留原操作，教学和暂停期间不改动。");
        Hint("自动释放沿用通用极限技条件。也可单独用 /ktb pvp lbopt 尝试一次，按最低人数选方向。夜昏会使角色转向。");
    }

    private void DrawLimitStats(PvpLbSettings l)
    {
        Section("极限技面板");
        Toggle("显示释放与倒地统计", ref l.Hud);
        Toggle("显示预计充能时间", ref Config.Display.Timer);
        if (Config.Display.Timer) Hint("先显示职业基础时间，再按最近 12 秒内观测到的极限槽增长速度估算。");
        if (l.Hud || Config.Display.Timer) Toggle("锁定面板位置", ref l.Locked);
        else Hint("开启上面任一项即可显示面板。");
        Section("释放提示与统计");
        Toggle("释放后在本地聊天栏提示", ref l.Chat);
        Toggle("释放后播放提示音", ref l.Sound);
        if (l.Sound) Integer("游戏提示音编号", ref l.SoundId, 1, 16);
        ImGui.TextUnformatted($"累计释放 {l.Uses} 次    预计覆盖 {l.Affected} 人    目标随后倒地 {l.Defeated} 次");
        Hint("收到游戏的技能生效记录后才提示并计数。主目标在释放后 5 秒内倒地会计入统计，无法确定击杀归属。");
        DrawStatActions(l);
        Section("预设共享");
        if (ImGui.Button("导出规则"))
        {
            ImGui.SetClipboardText(JsonConvert.SerializeObject(l.Rules, RuleFormat));
            Notice("职业规则已复制。");
        }
        ImGui.SameLine();
        if (ImGui.Button("从剪贴板更新预设"))
            Notice(ApplyPresets(ImGui.GetClipboardText() ?? "", l.PresetVersion)
                ? "已更新预设，自定义项目已保留。" : "无法读取职业规则，请检查内容。");
        Toggle("允许其他插件通过 PvpAutoLb 接口更新预设", ref l.AcceptPresets);
        if (l.AcceptPresets) Hint(ipcState);
    }

    private void DrawRotationSettings()
    {
        var r = Config.Rotation;
        GroupPicker("RotationGroup", ref rotationGroup, "常规", "职业技能", "启停与显示");
        if (rotationGroup == 1) { DrawRotationJob(r); return; }
        if (rotationGroup == 2) { DrawRotationMode(r); return; }
        RotationSelector();
        Hint("自动模式按选敌策略寻找目标。手动模式对你选中的目标执行循环。教学模式显示建议，不自动出手。");
        Hint("关闭循环后，独立开启的生存、斩杀、极限技和机工连招仍会运行。");
        Choice("群攻策略", ref r.Aoe, ["只用单体", "以目标为中心", "允许全部范围技能"]);
        if (ImGui.BeginTable("RotationQuick", ImGui.GetContentRegionAvail().X >= 480 * scale ? 2 : 1,
            ImGuiTableFlags.SizingStretchSame))
        {
            Grid("使用爆发技能", ref r.Burst);
            Grid("使用能力技", ref r.Abilities);
            Grid("使用已选职能技能", ref r.RoleActions);
            Grid("允许远距离突进与后跳", ref r.Movement);
            Grid("治疗小队成员", ref r.HealAllies);
            ImGui.EndTable();
        }
        Percent("循环治疗血量线", ref r.HealPercent);
        JobSet("选敌时忽略免疫的职业", r.IgnoreImmune);
        if (Fold("临时技能与位移指令"))
        {
            Hint("需处于自动或手动模式。可用技能名或编号，超时、换职业或暂停后取消。");
            Hint("/ktb pvp doactions 高跳-2   在接下来 2 秒内尝试一次高跳。");
            Hint("/ktb pvp toggleactions 高跳   切换循环对该技能的禁用状态。");
            Hint("/ktb pvp forward   龙骑士、武士、召唤师前进。   /ktb pvp back   龙骑士后跳。");
            Hint("/ktb pvp nextaction   尝试当前循环建议的技能。");
        }
    }

    private void DrawRotationMode(PvpRotationSettings r)
    {
        if (Fold("自动启停与模式切换", true))
        {
            Toggle("进入对局时启动已选循环", ref r.AutoStart);
            Toggle("进入战斗时恢复循环", ref r.StartOnCombat);
            Toggle("仅战斗中运行循环", ref r.OnlyCombat);
            Toggle("倒地后停止循环", ref r.StopOnDeath);
            Toggle("对局结束时停止循环", ref r.AutoEnd);
            Toggle("切换职业后暂停循环", ref r.StopOnJob);
            Toggle("进入过场动画时暂停循环", ref r.StopCutscene);
            Toggle("离开战斗一段时间后停止", ref r.StopAfter);
            if (r.StopAfter) Integer("脱战等待", ref r.StopSeconds, 0, 600, "%d 秒");
            Pick("点击状态栏切换顺序", ref r.Cycle, CycleOptions);
            Toggle("切换时弹出提示", ref r.Toast);
            Toggle("仅在对局内运行，不在木人区练习", ref r.OnlyInDuty);
            foreach (var (mask, label) in new[] { (PvpDuty.Crystal, "水晶冲突"), (PvpDuty.Custom, "自定义赛"),
                (PvpDuty.Frontline, "纷争前线"), (PvpDuty.Wings, "烈羽争锋"), (PvpDuty.Other, "其他 PvP 区域") })
            {
                var enabled = (r.Duties & mask) != 0;
                if (Toggle(label, ref enabled)) r.Duties = enabled ? r.Duties | mask : r.Duties & ~mask;
            }
        }
        if (Fold("教学与悬浮窗"))
        {
            Toggle("教学时在战斗中选择建议目标", ref r.TeachTarget);
            Toggle("教学时显示技能名称", ref r.TeachName);
            Toggle("在下一技能窗口显示建议目标", ref r.TeachTargetName);
            Toggle("教学时高亮快捷栏建议技能", ref r.Highlight);
            if (r.Highlight) Tint("快捷栏高亮颜色", ref r.HighlightColor);
            Toggle("在快捷栏标红已禁用的技能", ref r.TintDisabled);
            Toggle("悬停时显示技能编号与说明", ref r.Tooltips);
            Toggle("显示模式控制窗", ref r.ShowControl);
            Toggle("显示下一技能", ref r.ShowNext);
            Toggle("显示冷却面板", ref r.ShowCooldown);
            Toggle("显示技能时间线", ref r.ShowTimeline);
            Toggle("脱战时隐藏循环面板", ref r.HideIdle);
            Toggle("锁定悬浮窗与多焦点面板", ref r.Locked);
            Toggle("在游戏基本情报栏显示循环状态", ref r.ShowBar);
        }
    }

    private void DrawRotationJob(PvpRotationSettings r)
    {
        Section("职业与技能");
        JobPicker("职业", ref rotationJob);
        ImGui.PushID((int)rotationJob);
        var previousEdits = edited;
        edited = false;
        var options = r.Jobs.GetValueOrDefault(rotationJob) ?? new();
        Toggle("停用该职业循环", ref options.Disabled);
        if (!r.Movement) Toggle("该职业单独允许远距离突进与后跳", ref options.AllowMovement);
        if (r.RoleActions) Toggle("该职业使用职能技能", ref options.RoleActions);
        if (r.HealAllies && PvpJobs.Healer(rotationJob)) Toggle("该职业治疗小队成员", ref options.HealAllies);
        DrawJobOptions(rotationJob, options);
        var skills = PvpRotation.Jobs[rotationJob].Sorted(options.Priority);
        if (Fold("编辑技能优先顺序"))
        {
            Hint("列表内的技能在所属类别中优先。禁用、距离、冷却和连击条件仍会检查。");
            IdList("优先技能", options.Priority);
        }
        Hint("点击技能可停用或恢复。范围技能可单独指定最低命中人数，职能技能仍需在游戏中选用。");
        RotationList("应急", skills.Emergency, options);
        RotationList("治疗", skills.Healing, options);
        RotationList("能力技", skills.Abilities, options);
        RotationList("战技与魔法", skills.Weaponskills, options);
        var showDisabled = Fold("技能禁用列表");
        if (showDisabled) IdList("当前职业停用技能", options.DisabledSkills);
        if (edited) r.Jobs[rotationJob] = options;
        edited |= previousEdits;
        if (showDisabled) IdList("所有职业停用技能", r.Disabled);
        ImGui.PopID();
    }

    private void DrawJobOptions(uint id, PvpJobOptions o)
    {
        if (PvpJobs.Melee(id) && !PvpJobs.Tank(id))
        {
            Percent("浴血自身血线", ref o.Bloodbath, 0);
            Percent("循环猛击目标血线", ref o.Smite, 0);
        }
        switch (id)
        {
            case 19:
                Toggle("低血量时卫护队友", ref o.Guardian);
                if (o.Guardian) Percent("卫护血线", ref o.GuardianHp, 0);
                Toggle("神圣领域时卫护队友", ref o.HallowedGuardian);
                if (o.HallowedGuardian) Percent("神圣领域卫护血线", ref o.HallowedHp, 0);
                break;
            case 32: Percent("暗影使者自身血线下限", ref o.ShadowHp, 0); break;
            case 37: Percent("爆破领域目标血线上限", ref o.ZoneHp, 0); break;
            case 20:
                Toggle("近身使用金刚转轮", ref o.EarthAttack);
                Toggle("金刚即将结束时使用金刚转轮", ref o.EarthExpiry);
                Percent("金刚转轮自身血线", ref o.Earth, 0);
                break;
            case 22: Toggle("近身使用高跳", ref o.Jump); break;
            case 34:
                Toggle("允许早天突进追击", ref o.Dash);
                Toggle("刀背击打无需崩破", ref o.MineuchiAny);
                break;
            case 39:
                Toggle("优先尽早使用团契", ref o.ImmediateCommunio);
                Percent("循环完人血线", ref o.Perfectio, 0, 25);
                break;
            case 23: case 24: Toggle("同时为队友解除异常状态", ref o.Esuna); break;
            case 25:
                Toggle("优先使用冰系魔法", ref o.PreferIce);
                Percent("自身血量低于此值用异言", ref o.LowHp, 0);
                Percent("自身血量高于此值用异言", ref o.HighHp, 0);
                break;
            case 42:
                Toggle("构想技能不限目标血量", ref o.FreeBurst);
                if (!o.FreeBurst) Percent("构想目标血线", ref o.BurstHp, 0);
                break;
        }
    }

    private void RotationList(string label, uint[] list, PvpJobOptions options)
    {
        if (list.Length == 0) return;
        Section(label);
        var r = Config.Rotation;
        if (!ImGui.BeginTable(label, ImGui.GetContentRegionAvail().X >= 570 * scale ? 2 : 1, ImGuiTableFlags.SizingStretchSame))
            return;
        try
        {
            foreach (var id in list.Distinct())
            {
                ImGui.TableNextColumn();
                ImGui.PushID(label);
                ImGui.PushID((int)id);
                var left = ImGui.GetCursorPosX();
                var cell = ImGui.GetContentRegionAvail().X;
                var enabled = !r.Disabled.Contains(id) && !options.DisabledSkills.Contains(id);
                var size = ImGui.GetFrameHeight();
                if (Plugin.Data.GetExcelSheet<SheetAction>().TryGetRow(id, out var a))
                    Icon(ImGui.GetWindowDrawList(), ImGui.GetCursorScreenPos() + new Vector2(size / 2), a.Icon, size,
                        enabled ? 0xffffffff : 0xff777777);
                ImGui.Dummy(new Vector2(size));
                ImGui.SameLine();
                if (ImGui.Checkbox(Name(id) + "###skill", ref enabled))
                {
                    if (r.Disabled.Contains(id))
                    {
                        enabled = false;
                        Notice("该技能已在所有职业中禁用，请在下方禁用列表中移除。");
                    }
                    else edited |= enabled ? options.DisabledSkills.Remove(id) : options.DisabledSkills.Add(id);
                }
                if (r.Tooltips && ImGui.IsItemHovered())
                    ImGui.SetTooltip($"{id} · {Name(id)}\n{(enabled ? "点击停用此技能" : "点击恢复此技能")}" +
                        (Shape(id).EnemyArea ? "，可设置最低命中人数" : ""));
                if (Shape(id).EnemyArea)
                {
                    if (cell > ImGui.CalcTextSize(Name(id)).X + 2 * size + 103 * scale)
                        ImGui.SameLine(left + cell - 82 * scale);
                    var count = options.MinTargets.GetValueOrDefault(id, r.AoeCounts.GetValueOrDefault(id, 1));
                    ImGui.SetNextItemWidth(78 * scale);
                    if (ImGui.SliderInt("##hits", ref count, 1, 48, "%d 人"))
                    {
                        options.MinTargets[id] = count;
                        edited = true;
                    }
                }
                ImGui.PopID();
                ImGui.PopID();
            }
        }
        finally { ImGui.EndTable(); }
    }
}
