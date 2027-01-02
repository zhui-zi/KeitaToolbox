using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using Dalamud.Bindings.ImGui;

namespace KeitaToolbox;

internal sealed unsafe partial class PvpFeature
{
    private void DrawMarkSettings()
    {
        var m = Config.Marks;
        Section($"自动标记   ·   敌方玩家 {PvpMarks.ApplyRange} 米内");
        Toggle("地天武士    禁止 1、2，释放斩铁剑后改为攻击 3、4", ref m.Chiten);
        Toggle("正在接近的舞者或暗黑骑士    止步 1 至 3", ref m.Incoming);
        Toggle("血量低于 50% 的非坦克    攻击 5 至 8", ref m.Wounded);
        var markTypes = Access.Restricted ? "自动标记" : "自动标记和集火标记";
        Toggle($"{markTypes}仅自己可见", ref m.LocalOnly);
        ImGui.BeginDisabled(m.LocalOnly);
        Toggle("允许覆盖队友的标记", ref m.AllowOverwritePartyMarks);
        ImGui.EndDisabled();
        Hint(m.LocalOnly ? "仅在自己的画面显示，不发送队伍标记。" : m.AllowOverwritePartyMarks
            ? $"{markTypes}可覆盖队友的标记。撤标时只清除工具箱放置的标记。"
            : $"{markTypes}会避开队友已用的编号和已标记的目标。");
        Hint($"目标倒地或距离超过 {PvpMarks.ReleaseRange} 米时撤标。编号用满时，可直接转给更近的威胁或血量比例更低的敌人。");
        Section("语音与宏   ·   可与标记分开使用");
        Hint("每类威胁消失后再次出现才提醒。可用 {count} 人数、{distance} 最近距离、{job} 职业。宏填写一行以 / 开头的命令，可能发到聊天频道。");
        AlertSettings("舞者接近", m.Dancer, "舞者");
        AlertSettings("黑骑接近", m.Knight, "黑骑");
        AlertSettings("后方多人突进", m.Rear, "敌人", m.RearCount);
        Section("接近判定");
        Decimal("舞者与黑骑最低速度", ref m.ApproachSpeed, 0.5f, 12, "%.1f 米/秒");
        Integer("镜头后方 180° 监测距离", ref m.RearRange, 5, 100, "%d 米");
        Integer("后方同时接近人数", ref m.RearCount, 1, 48, "%d 人");
        Decimal("后方快速接近速度", ref m.RearSpeed, 1, 20, "%.1f 米/秒");
        Hint("后方随镜头转动。敌人必须主动靠近且双方距离缩短，你自己跑向静止敌人不会触发。");
    }

    private void AlertSettings(string title, PvpAlert a, string role, int count = 1)
    {
        ImGui.PushID(title);
        ImGui.AlignTextToFramePadding();
        ImGui.TextUnformatted(title);
        ImGui.SameLine(142 * scale);
        Toggle("语音", ref a.Speak);
        ImGui.SameLine();
        Toggle("执行宏", ref a.Send);
        if (a.Enabled)
        {
            ImGui.Indent();
            if (a.Speak)
            {
                Input("播报内容", ref a.Text);
                if (speech == null) Plugin.DrawColoredWrapped(warning, "语音服务未加载。");
                else if (ImGui.SmallButton("试听") && !string.IsNullOrWhiteSpace(a.Text))
                    speech.SpeakAlert(PvpAlert.Format(a.Text, count, 20, role).Replace('\r', ' ').Replace('\n', ' '));
            }
            if (a.Send)
            {
                Input("宏命令", ref a.Command, 500);
                if (!PvpAlert.ValidCommand(PvpAlert.Format(a.Command, count, 30, role)))
                    Plugin.DrawColoredWrapped(warning, "请填写有效的单行命令。命令无效时会跳过。");
            }
            Integer("最短间隔", ref a.Cooldown, 1, 120, "%d 秒");
            ImGui.Unindent();
        }
        ImGui.PopID();
    }

    private void DrawTargetSettings()
    {
        var t = Config.Targets;
        var m = Config.Marks;
        GroupPicker("TargetGroup", ref targetGroup, "选敌条件", "优先顺序", "敌群集火");
        if (targetGroup == 1) { DrawTargetOrder(t); return; }
        if (targetGroup == 2) { DrawCluster(m); return; }
        Section("选敌范围");
        if (ImGui.BeginTable("TargetOptions", ImGui.GetContentRegionAvail().X >= 420 * scale ? 2 : 1, ImGuiTableFlags.SizingStretchSame))
        {
            Grid("启用独立选敌", ref t.Enabled);
            Grid("同步切换游戏目标", ref t.HardTarget);
            Grid("排除无敌目标", ref t.ExcludeProtected);
            Grid("跳过防御中的目标", ref t.SkipGuard);
            Grid("避开地天中的武士", ref t.AvoidChiten);
            Grid("检查视线遮挡", ref t.LineOfSight);
            ImGui.EndTable();
        }
        Integer("搜索半径", ref t.Range, 1, 50, "%d 米");
        Integer("切换间隔", ref t.Interval, 33, 2000, "%d 毫秒");
        Toggle("只选血量低于阈值的玩家", ref t.LowOnly);
        if (t.LowOnly) Percent("血量阈值", ref t.Hp);
        Toggle("优先保留带有自己减益的当前目标", ref t.Sticky);
        if (t.Sticky) Integer("减益剩余时间上限", ref t.StickySeconds, 1, 60, "%d 秒");
        Toggle("碎冰战优先大型冰封石文", ref t.IceA);
        Toggle("碎冰战优先小型冰封石文", ref t.IceB);
        if (Fold("标记、视角与排除名单"))
        {
            Toggle("避开禁止 1、2", ref t.FilterStop);
            Toggle("优先攻击标记，编号小的在前", ref t.AttackMark);
            Toggle("忽略只剩 1 点体力的敌人", ref t.IgnoreOneHp);
            Toggle("只选屏幕内目标", ref t.ScreenOnly);
            Integer("角色面向范围", ref t.Cone, 10, 360, "%d°");
            Hint("下列玩家不参与自动选敌。单独斩杀、集火和手动选敌分别判断。");
            People("Excluded", t.ExcludedNames);
        }
    }

    private void DrawTargetOrder(PvpTargetSettings t)
    {
        Section("优先顺序");
        var selected = (int)t.Order;
        if (Pick("当前策略", ref selected, OrderNames))
        {
            if (!t.Orders.Contains((PvpOrder)selected)) t.Orders.Add((PvpOrder)selected);
            t.Index = t.Orders.IndexOf((PvpOrder)selected);
        }
        if (ImGui.SmallButton("下一策略")) CycleTarget();
        ImGui.SameLine();
        ImGui.TextDisabled("/ktb pvp target");
        if (Fold("编辑可轮换的策略"))
        {
            for (var i = 0; i < t.Orders.Count; i++)
            {
                ImGui.PushID(i);
                var order = t.Orders[i];
                if (ImGui.SmallButton("上移") && i > 0)
                {
                    (t.Orders[i - 1], t.Orders[i]) = (t.Orders[i], t.Orders[i - 1]);
                    t.Index = t.Orders.IndexOf((PvpOrder)selected);
                    edited = true;
                }
                ImGui.SameLine();
                if (ImGui.SmallButton("移除") && t.Orders.Count > 1)
                {
                    t.Orders.RemoveAt(i);
                    t.Index = Math.Max(0, t.Orders.IndexOf((PvpOrder)selected));
                    edited = true;
                    ImGui.PopID();
                    break;
                }
                ImGui.SameLine();
                ImGui.TextUnformatted(OrderNames[(int)order]);
                ImGui.PopID();
            }
            Hint("选择列表以外的策略会自动加入。至少保留一种。");
        }
    }

    private void DrawCluster(PvpMarkSettings m)
    {
        Section("敌群集火   ·   /ktb pvp 集火");
        Toggle("允许使用集火命令", ref m.Cluster);
        Hint($"集火目标须在 {PvpMarks.ReleaseRange} 米内。所选编号优先用于集火 10 秒，之后可转给其他目标。可见范围和是否覆盖队友的标记在「标记预警」中设置。");
        Pick("标记编号", ref m.ClusterSlot, PvpMarks.Names);
        Integer("集火搜索距离", ref m.ClusterRange, 1, PvpMarks.ReleaseRange, "%d 米");
        Decimal("敌群半径", ref m.ClusterRadius, 1, 20, "%.1f 米");
        Decimal("最大高度差", ref m.MaxHeight, 0, 30, "%.1f 米");
        Integer("敌群至少", ref m.Minimum, 1, 48, "%d 人");
        Toggle("选中集火中心", ref m.SelectCluster);
        Toggle("显示集火反馈", ref m.Feedback);
        if (ImGui.Button("立即标记集火目标")) RequestCluster();
    }

    private void Percent(string label, ref int value, int low = 1, int high = 100) =>
        Integer(label, ref value, low, high, "%d%%");

    private void DrawSurvivalSettings()
    {
        var s = Config.Survival;
        GroupPicker("SurvivalGroup", ref survivalGroup, "防御冲刺", "净化", "自愈药品", "崩破保护", "减益反制", "职业减伤");
        if (survivalGroup == 0)
        {
            Section("防御");
            Toggle("自动防御", ref s.Guard);
            Percent("防御血线 · 0 仅按技能", ref s.GuardHp, 0);
            Integer("防御延迟", ref s.GuardDelay, 0, 5000, "%d 毫秒");
            Toggle("附近龙骑冲天时防御", ref s.GuardDragoon);
            if (s.GuardDragoon) Integer("冲天判定半径", ref s.DragoonRange, 1, 30, "%d 米");
            IdList("触发防御的敌方技能", s.GuardActions);
            Toggle("防御期间暂停工具箱其他技能（手动防御也生效）", ref s.LockGuard);
            Section("冲刺");
            Toggle("自动冲刺", ref s.Sprint);
            Toggle("战斗中无目标也使用冲刺", ref s.SprintWithoutTarget);
        }
        else if (survivalGroup == 1)
        {
            Section("净化与提前响应");
            Toggle("自动净化", ref s.Purify);
            Toggle("收到异常状态效果时提前净化", ref s.PrePurify);
            Toggle("快速响应献身", ref s.FastBlota);
            Toggle("快速响应绝空拳", ref s.FastReply);
            Toggle("响应附近范围控制", ref s.AoePurify);
            if (s.AoePurify)
            {
                Integer("范围控制判定半径", ref s.AoeRange, 1, 30, "%d 米");
                Integer("范围控制最短延迟", ref s.AoeMinMs, 0, 5000, "%d 毫秒");
                Integer("范围控制最长延迟", ref s.AoeMaxMs, s.AoeMinMs, 5000, "%d 毫秒");
            }
            Integer("最短净化延迟", ref s.PurifyMin, 0, 5000, "%d 毫秒");
            Integer("最长净化延迟", ref s.PurifyMax, s.PurifyMin, 5000, "%d 毫秒");
            Integer("指定技能延迟", ref s.SpecialDelay, 0, 5000, "%d 毫秒");
            IdList("可净化状态", s.PurifyStatuses, true);
            IdList("指定单体控制", s.PurifyActions);
            IdList("指定范围控制", s.AreaActions);
        }
        else if (survivalGroup == 2)
        {
            Section("自愈");
            Toggle("自动自愈", ref s.Recuperate);
            Toggle("按损失体力触发自愈", ref s.HealByLoss);
            if (s.HealByLoss)
            {
                Integer("至少损失体力", ref s.MissingHp, 1, 100000);
                var rule = PvpDefense.All.First(r => r.Action == 29711);
                var (on, cap) = rule.Resolve(s, null);
                var changed = Toggle("限制自愈血量上限（所有职业共用）", ref on);
                if (on)
                {
                    changed |= ImGui.SliderInt("自愈血量上限", ref cap, 50, 100, "%d%%");
                    if (!s.Defensives) Hint("需要同时开启「职业减伤」，这条上限才生效。");
                }
                if (ImGui.SmallButton("重置自愈上限")) edited |= rule.Reset(Config, job);
                else if (changed) { rule.Set(Config, job, on, cap); edited = true; }
            }
            else Percent("自愈血线", ref s.HealHp);
            Toggle("遭遇星遁天诛时自愈", ref s.HealOnNinja);
            Toggle("防御中跳过自愈", ref s.SkipHealGuard);
            Toggle("不死救赎期间保留自愈", ref s.SkipHealWalking);
            if (s.SkipHealWalking) Integer("结束前提前恢复", ref s.HealAdvance, 0, 10000, "%d 毫秒");
            Toggle("为自动自愈暂缓战技和魔法", ref s.HoldGcd);
            if (s.HoldGcd) Hint(s.Recuperate
                ? "含护盾血量低于 50%、魔力至少 2000 且符合自愈条件时生效。能力技不受影响。"
                : "自动自愈已关闭，不会暂缓战技和魔法。");
            Section("军用圣灵药");
            Toggle("自动使用军用圣灵药", ref s.Elixir);
            Percent("军用圣灵药体力线", ref s.ElixirHp, 0);
            Percent("军用圣灵药魔力线", ref s.ElixirMp, 0);
            Hint("自愈消耗魔力。军用圣灵药需要停下读条，体力或魔力满足其中一项即可，设为 0 跳过该项。");
        }
        else if (survivalGroup == 3)
        {
            Section("自己中崩破");
            Toggle("自动使用护盾", ref s.Shields);
            IdList("禁用的护盾技能", s.DisabledShields);
            Section("队友中崩破");
            Toggle("骑士自动卫护 10 米内的队友", ref s.Guardian);
            Toggle("记录敌方武士上一次斩铁剑时间", ref s.TrackGauge);
            Integer("敌方武士与队友间距", ref s.SamuraiRange, 1, 40, "%d 米");
            Toggle("仅卫护名单内的队友", ref s.ListedOnly);
            if (s.ListedOnly) People("Protect", s.Protected);
        }
        else if (survivalGroup == 4)
        {
            Section("黑魔法师   ·   减益反制");
            Toggle("自动反制", ref s.Counter);
            Toggle("跳过防御目标", ref s.SkipGuarded);
            Integer("反制距离", ref s.CounterRange, 1, 30, "%d 米");
            Integer("同目标再次反制间隔", ref s.Reapply, 0, 120, "%d 秒");
            JobSet("触发职业", s.CounterJobs);
            IdList("触发状态", s.CounterStatuses, true);
            IdList("反制技能优先级", s.Responses);
        }
        else if (survivalGroup == 5)
        {
            Section("减伤与治疗   ·   所有职业共用");
            Toggle("启用职业减伤", ref s.Defensives);
            Integer("连续职业减伤间隔", ref Config.Rotation.DefenceInterval, 0, 10000, "%d 毫秒");
            Section("当前选择的职业");
            JobPicker("职业", ref defenseJob);
            var options = Config.Rotation.Jobs.GetValueOrDefault(defenseJob);
            foreach (var row in PvpDefense.All.Where(r => r.Action != 29711 && r.Applies(defenseJob)))
            {
                ImGui.PushID((int)row.Action);
                var (on, percent) = row.Resolve(s, options);
                var changed = ImGui.Checkbox(Name(row.Action), ref on);
                ImGui.SameLine(190 * scale);
                ImGui.SetNextItemWidth(MathF.Max(100, ImGui.GetContentRegionAvail().X - 70 * scale));
                changed |= ImGui.SliderInt("##threshold", ref percent, 0, 100, "%d%%");
                ImGui.SameLine();
                if (ImGui.SmallButton("重置")) edited |= row.Reset(Config, defenseJob);
                else if (changed)
                {
                    row.Set(Config, defenseJob, on, percent);
                    edited = true;
                }
                ImGui.PopID();
            }
            Hint("这里的技能和血线只用于所选职业。自愈上限在「自愈药品」中设置。");
        }
    }

    private void DrawFinishSettings()
    {
        var f = Config.Finish;
        if (finishGroup < 0) finishGroup = job switch { 30 => 1, 39 => 2, 20 or 22 or 41 => 3, 23 or 31 or 38 => 4, _ => 0 };
        GroupPicker("FinishGroup", ref finishGroup, "武士", "忍者", "钐镰客", "猛击", "锐眼与魔弹", "通用筛选");
        switch (finishGroup)
        {
            case 0:
                Section("武士   ·   斩铁剑");
                Choice("斩铁剑模式", ref f.Samurai, ["关闭", "单斩", "多斩"]);
                Integer("斩铁剑距离", ref f.SamuraiRange, 1, 20, "%d 米");
                if (f.Samurai == PvpSamurai.Multi)
                {
                    Integer("命中崩破人数", ref f.Minimum, 2, 48, "%d 人");
                    Integer("计算半径", ref f.Radius, 1, 10, "%d 米");
                    Toggle("允许未中崩破的目标作为中心", ref f.UnmarkedCenter);
                }
                Toggle("出手时选中斩铁剑目标", ref f.SelectSamurai);
                Toggle("斩铁剑后尝试接猛击", ref f.ChainSmite);
                break;
            case 1:
                Section("忍者   ·   星遁天诛");
                Toggle("自动使用星遁天诛", ref f.Ninja);
                Toggle("只检查当前目标", ref f.CurrentOnly);
                Toggle("出手时选中星遁目标", ref f.SelectNinja);
                Integer("星遁距离", ref f.NinjaRange, 1, 20, "%d 米");
                Percent("星遁血量上限", ref f.NinjaHp, 1, 50);
                Percent("星遁血量下限", ref f.NinjaFloor, 0, f.NinjaHp - 1);
                Integer("稳定命中延迟", ref f.Delay, 0, 2000, "%d 毫秒");
                break;
            case 2:
                Section("钐镰客   ·   完人");
                Toggle("自动使用完人", ref f.Reaper);
                Percent("完人血线", ref f.ReaperHp, 1, 25);
                Integer("完人距离", ref f.ReaperRange, 1, 25, "%d 米");
                break;
            case 3:
                Section("近战职能   ·   猛击");
                Toggle("自动使用猛击", ref f.Smite);
                Toggle("使用极限技时暂停猛击", ref f.PauseDuringLb);
                Toggle("在脚下绘制猛击范围", ref f.DrawSmite);
                Integer("猛击距离", ref f.SmiteRange, 1, 10, "%d 米");
                Toggle("按预计伤害判断猛击", ref f.PredictSmite);
                if (f.PredictSmite)
                {
                    Toggle("计入队友正在读条的伤害", ref f.Allied);
                    if (f.Allied)
                    {
                        Integer("预计伤害时间窗", ref f.AlliedMs, 100, 3000, "%d 毫秒");
                        Percent("计入比例", ref f.AlliedPercent, 0);
                    }
                }
                else
                {
                    Toggle("按剩余血量比例判断", ref f.SmitePercentage);
                    if (f.SmitePercentage) Percent("猛击血线", ref f.SmitePercent);
                    else Integer("猛击体力上限", ref f.SmiteHp, 1, 100000);
                }
                break;
            case 4:
                Section("远程斩杀   ·   两个技能共用");
                Integer("搜索距离上限", ref f.RangedRange, 1, 50, "%d 米");
                Hint("开启的技能按单次斩杀判断，机工连招和通用极限技会让出对应技能。");
                Section("远程职能");
                Toggle("自动使用锐眼追击", ref f.Eagle);
                Toggle("按预计伤害判断锐眼", ref f.PredictEagle);
                if (!f.PredictEagle) Integer("锐眼体力上限", ref f.EagleHp, 1, 100000);
                Section("机工士");
                Toggle("自动使用魔弹射手", ref f.Marksman);
                Toggle("按预计伤害判断魔弹", ref f.PredictMarksman);
                if (!f.PredictMarksman) Integer("魔弹体力上限", ref f.MarksmanHp, 1, 100000);
                if (ImGui.Button("配置机工连招")) SelectPage(PvpPage.Machinist);
                break;
            case 5:
                Section("所有职业斩杀共用");
                Toggle("排除无敌或无法命中的目标", ref f.ExcludeProtected);
                Hint("独立斩杀优先于同名职业循环技能和通用极限技。实际施放仍受当前技能、距离、障碍与冷却限制。");
                break;
        }
    }
}
