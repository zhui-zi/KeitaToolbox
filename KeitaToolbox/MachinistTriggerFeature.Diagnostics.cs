using System;
using System.Collections.Generic;
using System.IO;
using System.Threading;
using System.Threading.Tasks;

namespace KeitaToolbox;

internal sealed partial class MachinistTriggerFeature
{
    private readonly Queue<string> diagnostics = new();
    private string exportResult = string.Empty;
    private long refreshDetails;
    private uint lastTarget;

    private void Describe(in Decision decision)
    {
        var now = Environment.TickCount64;
        if (lastTarget == decision.Target.EntityId && now < refreshDetails)
            return;
        lastTarget = decision.Target.EntityId;
        refreshDetails = now + 100;
        var plan = decision.Plan;
        var chain = (plan.AnalysisBefore == 1 ? "分析 → " : "") + SkillName(plan.First);
        if (plan.Second is { } second)
            chain += (plan.AnalysisBefore == 2 ? " → 分析" : "") + $" → {SkillName(second)}";
        if (plan.Third is { } third)
            chain += (plan.AnalysisBefore == 3 ? " → 分析" : "") + $" → {SkillName(third)}";
        detailText = $"{decision.Target.Name.TextValue} · {chain}\n" +
                     $"预计伤害 {plan.Damage} / 所需 {plan.Required} · 预计命中 {plan.HitMs} ms\n" +
                     $"护盾 {decision.Snapshot.Shield} · 回血预留 {plan.Regen} · 外部伤害 {plan.AlliedCredit}";
    }

    private void Record(MachinistTriggerSettings settings, in Decision decision, PvpActionResult result)
    {
        var plan = decision.Plan;
        var accepted = result == PvpActionResult.Pending ? "Pending" : (result == PvpActionResult.Accepted).ToString();
        var line = $"{DateTimeOffset.Now:O} zone={territory} job={decision.Snapshot.Job} " +
                   $"hp={decision.Snapshot.Hp} shield={decision.Snapshot.Shield} action={(uint)plan.Next} " +
                   $"damage={plan.Damage} required={plan.Required} regen={plan.Regen} allied={plan.AlliedCredit} " +
                   $"hitMs={plan.HitMs} accepted={accepted}";
        if (diagnostics.Count >= 256)
            diagnostics.Dequeue();
        diagnostics.Enqueue(line);
        if (settings.ShowLogs)
            Plugin.Log.Debug("Machinist trigger: {Decision}", line);
        if (settings.SaveLogs)
        {
            var file = Path.Combine(Plugin.PluginInterface.ConfigDirectory.FullName, $"Machinist-{DateTime.Now:yyyyMMdd}.log");
            _ = AppendLog(file, line);
        }
    }

    private static readonly SemaphoreSlim LogGate = new(1, 1);

    private static async Task AppendLog(string path, string line)
    {
        try
        {
            await LogGate.WaitAsync().ConfigureAwait(false);
            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(path)!);
                await File.AppendAllTextAsync(path, line + Environment.NewLine).ConfigureAwait(false);
            }
            finally { LogGate.Release(); }
        }
        catch (Exception ex)
        {
            Plugin.Log.Warning(ex, "Failed to append Machinist trigger data.");
        }
    }

    internal string ExportDiagnostics()
    {
        try
        {
            var directory = Plugin.PluginInterface.ConfigDirectory;
            directory.Create();
            var file = Path.Combine(directory.FullName, $"Machinist-{DateTime.Now:yyyyMMdd-HHmmss-fff}.txt");
            File.WriteAllLines(file, [statusText, detailText, .. diagnostics]);
            exportResult = $"已保存至 {file}";
        }
        catch (Exception ex)
        {
            exportResult = "导出失败，请查看插件日志。";
            Plugin.Log.Warning(ex, "Failed to export Machinist trigger data.");
        }
        return exportResult;
    }
}
