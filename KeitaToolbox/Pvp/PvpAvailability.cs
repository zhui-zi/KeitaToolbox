using System;
using System.Linq;

namespace KeitaToolbox;

internal enum PvpPage
{
    Overview, Marks, Targets, Survival, Finish, Machinist, Limit, Rotation, Assist, Radar, Focus, Battlefield, Experimental, General,
}

// Runtime restrictions never replace or modify the saved profile.
internal readonly record struct PvpAvailability(bool Restricted)
{
    private static readonly PvpPage[] All = Enum.GetValues<PvpPage>();
    private static readonly PvpPage[] Compatible = [PvpPage.Marks, PvpPage.Radar, PvpPage.Experimental];
    private static readonly string[] Names =
        ["总览", "标记预警", "选敌集火", "生存反制", "职业斩杀", "机工连招", "极限技",
            "职业循环", "技能协同", "雷达地图", "焦点监控", "战场工具", "实验模块", "全局设置"];

    internal static readonly string CompatibilityNotice = $"FFXIVPVPAuto 已加载，PvP 仅保留{string.Join("、", Compatible.Select(Name))}。";
    internal ReadOnlySpan<PvpPage> Pages => Restricted ? Compatible : All;
    internal static string Name(PvpPage page) => Names[(int)page];
    internal string PageList => string.Join("、", (Restricted ? Compatible : All).Select(Name));
    internal bool Allows(PvpPage page) => Restricted ? Array.IndexOf(Compatible, page) >= 0 : Enum.IsDefined(page);
    internal PvpPage Resolve(PvpPage page) => Allows(page) ? page : Pages[0];

    internal bool TryGetPage(string value, out PvpPage page)
    {
        if (!Enum.TryParse(value, true, out page)) page = (PvpPage)Array.IndexOf(Names, value);
        return Allows(page);
    }

    internal bool AllowsCommand(string verb) => !Restricted || verb is "page" or "help" or "pause" or "packet" or "发包";

    internal int CountEnabledPages(Configuration config)
    {
        var count = 0;
        foreach (var page in Pages)
            if (IsEnabled(page, config)) count++;
        return count;
    }

    internal bool IsEnabled(PvpPage page, Configuration config)
    {
        if (!Allows(page)) return false;
        var c = config.Pvp;
        var d = c.Display;
        return page switch
        {
            PvpPage.Marks => c.Marks.Active,
            PvpPage.Targets => c.Targets.Enabled || c.Marks.Cluster,
            PvpPage.Survival => c.Survival.Active,
            PvpPage.Finish => c.Finish.Active || c.Finish.DrawSmite,
            PvpPage.Machinist => config.MachinistTrigger.Enabled,
            PvpPage.Limit => c.Limit.Enabled || c.Limit.Hud || d.Timer ||
                c.Limit.ManualOptimization && (c.Limit.OptimizeKnight || c.Limit.OptimizeWarrior),
            PvpPage.Rotation => c.Rotation.Active,
            PvpPage.Assist => c.Assist.Aoe || c.Assist.Sync,
            PvpPage.Radar => d.RadarActive,
            PvpPage.Focus => d.Focus || d.Custom,
            PvpPage.Battlefield => d.Score || d.Dancer || d.Dragoon || d.DancerWarning || d.Monitor ||
                config.Features.FrontlineRemoteInteraction,
            PvpPage.Experimental => c.Experimental.Active,
            _ => false,
        };
    }

    internal bool AllowsAutomation(PvpSettings settings, bool hasConflict) =>
        !Restricted && settings.AllowsAutomation(hasConflict);

    internal bool NeedsOutside(PvpDisplay display) => display.RadarOutside || !Restricted && display.Focus && display.FocusOutside;

    internal bool NeedsScan(PvpSettings settings, bool combatWork) =>
        settings.Marks.Active || settings.Display.RadarActive || settings.Experimental.Dancer.Enabled ||
        !Restricted && (combatWork || settings.Marks.Cluster || settings.Display.Active || settings.Limit.Hud ||
                        settings.Rotation.NeedsDisplayScan || settings.Finish.DrawSmite);
}
