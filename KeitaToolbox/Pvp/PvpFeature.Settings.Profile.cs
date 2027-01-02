using System;
using System.IO;
using System.Linq;
using Dalamud.Bindings.ImGui;

namespace KeitaToolbox;

internal sealed unsafe partial class PvpFeature
{
    private string[]? backups;
    private int profileIndex;
    private PvpProfile? preview;
    private string pendingProfileName = "";

    private static string ProfileFolder => Path.Combine(Plugin.PluginInterface.ConfigDirectory.FullName, "PvP");

    private void RefreshProfiles()
    {
        backups = Directory.Exists(ProfileFolder)
            ? Directory.GetFiles(ProfileFolder, "Profile-*.json").OrderDescending().Take(100).ToArray()
            : [];
        profileIndex = 0;
        preview = null;
    }

    private void DrawProfiles()
    {
        if (!Fold("备份与恢复")) return;
        Hint("仅包含 PvP 设置和机工连招，包含自定义宏与角色名单。备份保存在本机，每次新建一个文件。");
        try
        {
            if (backups == null) RefreshProfiles();
            if (ImGui.Button("新建备份"))
            {
                Directory.CreateDirectory(ProfileFolder);
                var name = $"Profile-{DateTime.Now:yyyyMMdd-HHmmss-fff}.json";
                new PvpProfile(Config, Plugin.Config.MachinistTrigger).Write(Path.Combine(ProfileFolder, name));
                RefreshProfiles();
                Notice("已备份到 " + name);
            }
            ImGui.SameLine();
            if (ImGui.Button("刷新")) RefreshProfiles();
            if (ImGui.IsItemHovered()) ImGui.SetTooltip(ProfileFolder);
            ImGui.SameLine();
            if (ImGui.Button("恢复默认设置"))
            {
                preview = new(new() { Paused = true }, new());
                pendingProfileName = "默认设置";
            }
            if (backups is { Length: > 0 })
            {
                if (Pick("本机备份", ref profileIndex, backups.Select(p => Path.GetFileNameWithoutExtension(p)[8..]).ToArray(), false))
                    preview = null;
                if (ImGui.Button("预览恢复"))
                {
                    pendingProfileName = Path.GetFileName(backups[profileIndex]);
                    preview = PvpProfile.Read(backups[profileIndex]);
                }
            }
            if (preview == null) return;
            var restored = preview.Pvp;
            var alerts = restored.Marks;
            var macros = new[] { alerts.Dancer, alerts.Knight, alerts.Rear }.Count(a => a.Send);
            Plugin.DrawColoredWrapped(warning, $"将用{pendingProfileName}替换当前 PvP 和机工连招设置。恢复后保持暂停。");
            Hint($"循环{ModeName(restored.Rotation.Mode)}    机工连招{(preview.Machinist.Enabled ? "开启" : "关闭")}    启用的预警宏 {macros} 条");
            if (restored.Experimental.Active || restored.Experimental.Dash.Enabled)
                Plugin.DrawColoredWrapped(warning, "备份中已开启实验模块。恢复运行前请核对移动、目标和网络设置。");
            else Hint("备份中的实验模块均已关闭。");
            if (ImGui.Button("确认替换"))
            {
                Plugin.Config.Pvp = restored;
                conflicts.IgnoreOnce = false;
                conflicts.ApplyIgnores(restored.IgnoredPluginIds);
                Plugin.Config.MachinistTrigger = preview.Machinist;
                Plugin.Config.Save();
                preview = null;
                stopped = false;
                recommendation = 0;
                requests.Clear();
                inputs.Clear();
                Notice("已恢复，当前暂停。请核对设置后再恢复运行。");
            }
            ImGui.SameLine();
            if (ImGui.Button("取消替换")) preview = null;
        }
        catch (Exception ex)
        {
            preview = null;
            backups ??= [];
            Notice("备份操作失败，当前设置已保留。");
            Plugin.Log.Warning(ex, "PvP profile operation failed.");
        }
    }
}
