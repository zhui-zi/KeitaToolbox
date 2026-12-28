using System;
using System.Numerics;
using Dalamud.Bindings.ImGui;

namespace KeitaToolbox;

internal sealed unsafe partial class PvpFeature
{
    private readonly PvpHistory runLog = new();
    private static readonly string[] Levels = ["全部", "跟踪", "调试", "信息", "警告", "错误"];
    private string logText = "";
    private int logLevel;
    private bool showLog, resetTotals;

    private void DrawRunLog()
    {
        if (!BeginLog()) return;
        try
        {
            ImGui.SetNextItemWidth(120 * scale);
            Pick("级别", ref logLevel, Levels, false);
            ImGui.SameLine();
            ImGui.SetNextItemWidth(MathF.Max(130, ImGui.GetContentRegionAvail().X - 100 * scale));
            ImGui.InputText("筛选", ref logText, 80);
            var rows = runLog.Filter(logLevel, logText);
            if (ImGui.Button("复制筛选结果")) ImGui.SetClipboardText(string.Join(Environment.NewLine, rows));
            ImGui.SameLine();
            if (ImGui.Button("清空记录")) runLog.Clear();
            ImGui.SameLine();
            ImGui.TextDisabled($"{rows.Count} 条 · 最多保留 {PvpHistory.Capacity} 条");
            if (ImGui.BeginChild("PvPLogLines", Vector2.Zero, false, ImGuiWindowFlags.HorizontalScrollbar))
            {
                ImGui.PushStyleVar(ImGuiStyleVar.ItemSpacing, new Vector2(4, 4));
                if (rows.Count == 0) ImGui.TextDisabled("没有匹配的记录。");
                else
                {
                    var line = ImGui.GetTextLineHeightWithSpacing();
                    var first = Math.Clamp((int)(ImGui.GetScrollY() / line) - 1, 0, rows.Count);
                    var end = Math.Min(rows.Count, first + (int)(ImGui.GetWindowHeight() / line) + 4);
                    if (first > 0) ImGui.Dummy(new Vector2(0, first * line - 4));
                    for (var i = first; i < end; i++) ImGui.TextUnformatted(rows[rows.Count - 1 - i]);
                    if (end < rows.Count) ImGui.Dummy(new Vector2(0, (rows.Count - end) * line - 4));
                }
                ImGui.PopStyleVar();
            }
            ImGui.EndChild();
        }
        finally { ImGui.End(); }
    }

    private bool BeginLog()
    {
        ImGui.SetNextWindowSize(new Vector2(670, 400) * scale, ImGuiCond.FirstUseEver);
        if (ImGui.Begin("PvP 运行记录###KtbPvpLog", ref showLog, ImGuiWindowFlags.NoFocusOnAppearing)) return true;
        ImGui.End();
        return false;
    }

    private void DrawStatActions(PvpLbSettings l)
    {
        ImGui.TextUnformatted($"本次释放 {sessionFires} 次    预计覆盖 {sessionAffected} 人    目标随后倒地 {sessionDefeats} 次");
        if (ImGui.SmallButton("清零本次"))
        {
            sessionDefeats = sessionFires = sessionAffected = 0;
            watched.Clear();
        }
        ImGui.SameLine();
        if (ImGui.SmallButton("清零累计")) resetTotals = true;
        ImGui.SameLine();
        if (ImGui.SmallButton("查看运行记录")) showLog = true;
        if (!resetTotals) return;
        Plugin.DrawColoredWrapped(warning, "确认将累计释放、覆盖和倒地数全部清零？");
        if (ImGui.Button("确认清零"))
        {
            l.Uses = l.Affected = l.Defeated = 0;
            edited = true;
            resetTotals = false;
        }
        ImGui.SameLine();
        if (ImGui.Button("保留累计数据")) resetTotals = false;
    }
}
