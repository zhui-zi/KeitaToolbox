using System;
using System.Numerics;
using Dalamud.Bindings.ImGui;
using Dalamud.Interface.Textures;
using LuminaAction = Lumina.Excel.Sheets.Action;

namespace KeitaToolbox;

internal sealed partial class MachinistTriggerFeature
{
    private static readonly MchSkill[] SkillOrder =
    [
        MchSkill.EagleEye, MchSkill.Drill, MchSkill.Bioblaster, MchSkill.AirAnchor,
        MchSkill.ChainSaw, MchSkill.Scattergun, MchSkill.FullMetal, MchSkill.BlazingShot,
        MchSkill.BlastCharge, MchSkill.Analysis, MchSkill.Marksman,
    ];

    private bool showPanelSkills;
    private bool revealSettings;

    private static string SkillName(MchSkill skill) => skill switch
    {
        MchSkill.EagleEye => "锐眼追击",
        MchSkill.Drill => "钻头",
        MchSkill.Bioblaster => "毒菌冲击",
        MchSkill.AirAnchor => "空气锚",
        MchSkill.ChainSaw => "回转飞锯",
        MchSkill.Scattergun => "霰弹枪",
        MchSkill.FullMetal => "全金属爆发",
        MchSkill.BlazingShot => "烈焰弹",
        MchSkill.BlastCharge => "蓄力冲击",
        MchSkill.Analysis => "分析",
        MchSkill.Marksman => "魔弹射手",
        _ => skill.ToString(),
    };

    internal void DrawSettings()
    {
        if (revealSettings)
        {
            PluginUi.RequestCardReveal("pvp.machinist");
            revealSettings = false;
        }

        using var card = PluginUi.BeginFeatureCard(
            "pvp.machinist",
            "机工士连招斩杀",
            "自动计算连招与外部掉血预判斩杀",
            enabled: Plugin.Config.MachinistTrigger.Enabled,
            defaultOpen: true);
        if (!card.IsOpen)
            return;

        ImGui.PushID("MachinistTrigger");
        try
        {
            DrawControls(panel: false);
            Plugin.DrawHelp("预计能击倒目标时自动使用勾选的技能。关闭 QT 悬浮窗后仍会运行，点击“暂停”即可停止。");
            var finish = Plugin.Config.Pvp.Finish;
            if (finish.Marksman || finish.Eagle)
            {
                var reserved = finish.Marksman && finish.Eagle ? "魔弹射手和锐眼追击" :
                    finish.Marksman ? "魔弹射手" : "锐眼追击";
                PluginUi.DrawStatusBanner(
                    StatusTone.Warning,
                    $"对局中{reserved}由「职业斩杀」单独判断。关闭对应的单技能开关后，机工连招才会使用该技能。");
            }
            PluginUi.DrawSectionHeader("允许自动使用的技能");
            var columns = ImGui.GetContentRegionAvail().X - PluginUi.CurrentRightInset >= ImGui.GetFontSize() * 30 ? 3 : 2;
            if (ImGui.BeginTable("Skills", columns, ImGuiTableFlags.SizingStretchSame, new Vector2(-PluginUi.CurrentRightInset, 0f)))
            {
                try
                {
                    foreach (var skill in SkillOrder)
                    {
                        ImGui.TableNextColumn();
                        DrawSkillToggle(skill, panel: false);
                    }
                }
                finally
                {
                    ImGui.EndTable();
                }
            }

            if (ImGui.TreeNode("高级参数"))
            {
                DrawAdvancedSettings();
                ImGui.TreePop();
            }
            if (ImGui.TreeNode("判断详情与诊断"))
            {
                var settings = Plugin.Config.MachinistTrigger;
                Plugin.DrawWrapped(detailText);
                DrawToggle("记录出手日志", settings.ShowLogs, value => settings.ShowLogs = value);
                ImGui.SameLine();
                DrawToggle("保存本地分析日志", settings.SaveLogs, value => settings.SaveLogs = value);
                if (ImGui.Button("导出本地诊断数据"))
                    ExportDiagnostics();
                if (exportResult.Length != 0)
                    Plugin.DrawWrapped(exportResult);
                ImGui.TreePop();
            }
        }
        finally
        {
            ImGui.PopID();
        }
    }

    private void DrawPanel()
    {
        var settings = Plugin.Config.MachinistTrigger;
        if (!settings.ShowPanel || !Plugin.PvpAccess.Allows(PvpPage.Machinist))
            return;

        var open = true;
        var style = ImGui.GetStyle();
        var width = ImGui.CalcTextSize("自动选中预判掉血快速扫描").X +
                    3 * (ImGui.GetFrameHeight() + style.ItemInnerSpacing.X) +
                    2 * (style.ItemSpacing.X + style.WindowPadding.X) + 8f;
        ImGui.SetNextWindowSize(new Vector2(width, 0f));
        var visible = ImGui.Begin("QT · 机工斩杀###KtbMachinistQT", ref open, ImGuiWindowFlags.AlwaysAutoResize);
        try
        {
            if (visible)
            {
                DrawControls(panel: true);
                if (showPanelSkills)
                {
                    for (var i = 0; i < SkillOrder.Length; i++)
                    {
                        if (i % 6 != 0)
                            ImGui.SameLine();
                        DrawSkillToggle(SkillOrder[i], panel: true);
                    }
                }
            }
        }
        finally
        {
            ImGui.End();
        }

        if (!open)
        {
            settings.ShowPanel = false;
            Plugin.Config.Save();
        }
    }

    private void DrawControls(bool panel)
    {
        var settings = Plugin.Config.MachinistTrigger;
        if (ImGui.Button(settings.Enabled ? "暂停###Run" : "启动###Run"))
        {
            settings.Enabled = !settings.Enabled;
            Plugin.Config.Save();
        }
        ImGui.SameLine();
        if (panel)
        {
            if (ImGui.Button(showPanelSkills ? "收起技能###Skills" : "技能###Skills"))
                showPanelSkills = !showPanelSkills;
            ImGui.SameLine();
            if (ImGui.Button("设置"))
            {
                revealSettings = true;
                openSettings();
            }
        }
        else
        {
            DrawToggle("显示 QT 悬浮窗", settings.ShowPanel, value => settings.ShowPanel = value);
        }

        DrawToggle("自动选中", settings.AutoTarget, value => settings.AutoTarget = value);
        if (ImGui.IsItemHovered())
            ImGui.SetTooltip("等待技能冷却时也会选中计划中的目标。");
        ImGui.SameLine();
        DrawToggle("预判掉血", settings.PredictAllies, value => settings.PredictAllies = value);
        if (ImGui.IsItemHovered())
            ImGui.SetTooltip("根据近期掉血和队友读条预估技能命中时的血量。");
        ImGui.SameLine();
        DrawToggle("快速扫描", settings.FastScan, value => settings.FastScan = value);
        if (ImGui.IsItemHovered())
            ImGui.SetTooltip("每帧检查斩杀机会。");

        Plugin.DrawWrapped(statusText);
        if (nextSkill is { } next)
            ImGui.TextUnformatted($"下一技能  {SkillName(next)}");
    }

    private static void DrawToggle(string label, bool value, Action<bool> setter)
    {
        if (!ImGui.Checkbox(label, ref value))
            return;
        setter(value);
        Plugin.Config.Save();
    }

    private static void DrawSkillToggle(MchSkill skill, bool panel)
    {
        var disabled = Plugin.Config.MachinistTrigger.DisabledSkills;
        var enabled = !disabled.Contains(skill);
        var name = SkillName(skill);
        var size = panel ? ImGui.GetFontSize() * 2 : ImGui.GetFrameHeight();
        var pos = ImGui.GetCursorScreenPos();
        var end = pos + new Vector2(size);
        var clicked = ImGui.InvisibleButton($"##Skill{(uint)skill}", new Vector2(size));
        var draw = ImGui.GetWindowDrawList();
        if (Plugin.Data.GetExcelSheet<LuminaAction>().TryGetRow((uint)skill, out var action) &&
            Plugin.TextureProvider.GetFromGameIcon(new GameIconLookup((uint)action.Icon))
                .TryGetWrap(out var texture, out _) && texture != null)
        {
            draw.AddImage(texture.Handle, pos, end, Vector2.Zero, Vector2.One, enabled ? 0xffffffff : 0xff666666);
        }
        else
        {
            draw.AddText(pos, ImGui.GetColorU32(enabled ? ImGuiCol.Text : ImGuiCol.TextDisabled), name[..1]);
        }

        if (ImGui.IsItemHovered())
        {
            draw.AddRect(pos, end, ImGui.GetColorU32(Plugin.GetThemeAccentColor()));
            ImGui.SetTooltip($"{name} · 点击{(enabled ? "禁用" : "启用")}");
        }
        if (!panel)
        {
            ImGui.SameLine();
            clicked |= ImGui.Checkbox(name, ref enabled);
        }

        if (!clicked)
            return;
        if (!disabled.Remove(skill))
            disabled.Add(skill);
        Plugin.Config.Save();
    }

    private static void DrawAdvancedSettings()
    {
        var settings = Plugin.Config.MachinistTrigger;
        var attacks = settings.MaxAttacks;
        var horizon = settings.HorizonSeconds;
        var margin = settings.Margin;
        var alliedHorizon = settings.AlliedHorizonSeconds;
        var credit = settings.CreditPercent;

        var changed = ImGui.SliderInt("最多攻击次数", ref attacks, 1, 3);
        changed |= ImGui.SliderFloat("攻击命中窗口", ref horizon, 0.5f, 5f, "%.1f 秒");
        if (ImGui.IsItemHovered())
            ImGui.SetTooltip("分析的准备时间另计。缩短窗口不会加快技能命中。");
        changed |= ImGui.SliderInt("额外伤害余量", ref margin, 0, 10000, "%d HP");
        ImGui.BeginDisabled(!settings.PredictAllies);
        changed |= ImGui.SliderFloat("外部伤害预测窗口", ref alliedHorizon, 0.1f, 3f, "%.1f 秒");
        changed |= ImGui.SliderInt("预估伤害计入比例", ref credit, 0, 100, "%d%%");
        ImGui.EndDisabled();
        if (!settings.PredictAllies)
            Plugin.DrawDisabledWrapped("开启“预判掉血”后可调整外部伤害预测。");

        if (!changed)
            return;
        settings.MaxAttacks = attacks;
        settings.HorizonSeconds = horizon;
        settings.Margin = margin;
        settings.AlliedHorizonSeconds = alliedHorizon;
        settings.CreditPercent = credit;
        settings.Sanitize();
        Plugin.Config.Save();
    }
}
