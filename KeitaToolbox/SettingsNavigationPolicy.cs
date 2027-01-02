using System;
using System.Collections.Generic;
using System.Linq;

namespace KeitaToolbox;

internal enum SettingsPageId
{
    Overview,
    DutyAndParty,
    CharacterAndServices,
    ItemCollection,
    OccultCrescent,
    Pvp,
    GoldSaucer,
    Combat,
    Movement,
    Appearance,
    Integrations,
    SystemAndAbout,
}

internal enum SettingsNavGroup
{
    Top,
    DailyAndSocial,
    Gameplay,
    CombatAndMovement,
    InterfaceAndSystem,
}

internal sealed record SettingsPageDescriptor(
    SettingsPageId Id,
    SettingsNavGroup Group,
    string NavLabel,
    string[] Tabs);

internal sealed record SettingsSearchEntry(
    string CardId,
    SettingsPageId Page,
    int TabIndex,
    string Title,
    string Subtitle,
    string? Command,
    string Keywords,
    params string[] AlternateCommands);

internal sealed record SettingsSearchMatch(
    SettingsSearchEntry Entry,
    string Breadcrumb,
    int Score);

internal sealed record CommandReferenceEntry(
    string Category,
    string Command,
    string Description,
    PvpPage? RequiredPvpPage = null)
{
    internal bool IsAvailable(PvpAvailability access) => RequiredPvpPage is not { } page || access.Allows(page);
}

internal static class SettingsNavigationPolicy
{
    internal static readonly (SettingsNavGroup Group, string Label)[] Groups =
    [
        (SettingsNavGroup.DailyAndSocial, "日常与社交"),
        (SettingsNavGroup.Gameplay, "玩法专题"),
        (SettingsNavGroup.CombatAndMovement, "战斗与移动"),
        (SettingsNavGroup.InterfaceAndSystem, "界面与系统"),
    ];

    internal static readonly SettingsPageDescriptor[] Pages =
    [
        new(
            SettingsPageId.Overview,
            SettingsNavGroup.Top,
            "总览",
            []),
        new(
            SettingsPageId.DutyAndParty,
            SettingsNavGroup.DailyAndSocial,
            "副本与组队",
            ["副本流程", "组队与社交", "挖宝预测"]),
        new(
            SettingsPageId.CharacterAndServices,
            SettingsNavGroup.DailyAndSocial,
            "角色与服务",
            ["装备与外观", "虚空服务"]),
        new(
            SettingsPageId.ItemCollection,
            SettingsNavGroup.DailyAndSocial,
            "物品收录",
            []),
        new(
            SettingsPageId.OccultCrescent,
            SettingsNavGroup.Gameplay,
            "新月岛",
            []),
        new(
            SettingsPageId.Pvp,
            SettingsNavGroup.Gameplay,
            "PvP 与战场",
            []),
        new(
            SettingsPageId.GoldSaucer,
            SettingsNavGroup.Gameplay,
            "金碟游乐场",
            []),
        new(
            SettingsPageId.Combat,
            SettingsNavGroup.CombatAndMovement,
            "战斗辅助",
            ["技能与团辅", "生存与状态"]),
        new(
            SettingsPageId.Movement,
            SettingsNavGroup.CombatAndMovement,
            "移动与传送",
            ["移动控制", "探索与传送"]),
        new(
            SettingsPageId.Appearance,
            SettingsNavGroup.InterfaceAndSystem,
            "界面与外观",
            ["主题模糊", "悬浮窗与入口"]),
        new(
            SettingsPageId.Integrations,
            SettingsNavGroup.InterfaceAndSystem,
            "插件联动",
            ["验证与启动", "联动切换"]),
        new(
            SettingsPageId.SystemAndAbout,
            SettingsNavGroup.InterfaceAndSystem,
            "系统与关于",
            ["系统与诊断", "命令速查", "关于"]),
    ];

    internal static readonly SettingsSearchEntry[] SearchCatalog =
    [
        // Duty & Party
        new("duty.commence", SettingsPageId.DutyAndParty, 0, "自动开始任务", "按白名单自动确认匹配进入副本", null, "自动确认 排本 进本 commence duty"),
        new("duty.treasure_open", SettingsPageId.DutyAndParty, 0, "自动开箱", "副本脱战后自动开启附近宝箱并返回原位", null, "宝箱 摸箱 treasure chest"),
        new("duty.auto_leave", SettingsPageId.DutyAndParty, 0, "自动退出任务", "通关后按延迟或白名单自动退本", null, "退本 导随 leave duty mentor"),
        new("duty.announcement", SettingsPageId.DutyAndParty, 0, "通关招募回显", "通关后在聊天栏或游戏浮窗显示招募留言", null, "招募信息 自由留言 回显 浮窗 echo toast announce"),
        new("party.auto_invite", SettingsPageId.DutyAndParty, 1, "自动邀请入队", "监听指定频道关键词并自动发送组队邀请", "/ktb autoinvite toggle", "组队 邀请 111 invite party", "/ktb autoinvite on", "/ktb autoinvite off"),
        new("party.pf_filter", SettingsPageId.DutyAndParty, 1, "招募板任务过滤", "按关键词屏蔽不需要的招募板条目", null, "招募板 屏蔽 过滤 party finder pf"),
        new("party.refuse_trade", SettingsPageId.DutyAndParty, 1, "按条件自动拒绝交易", "自动拒绝非好友/非队友的交易并执行附加命令", null, "拒绝交易 交易保护 trade refuse"),
        new("party.alias", SettingsPageId.DutyAndParty, 1, "小队姓名伪装", "自定义本机小队列表与头顶显示的队员别名", null, "打码 匿名 假名 隐私 alias name"),
        new("duty.treasure_forecast", SettingsPageId.DutyAndParty, 2, "挖宝选门 / 转盘预测", "宝物库选门、转盘与巡梦金库老虎机实时预测播报与语音", null, "挖宝 宝物库 选门 转盘 老虎机 巡梦金库 tts forecast g17 g18"),

        // Character & Services
        new("char.map_gearset", SettingsPageId.CharacterAndServices, 0, "按地图自动切换装备套装", "进入指定地图后自动切换到对应的套装", null, "换装 套装 切职业 gearset map"),
        new("char.portrait_sync", SettingsPageId.CharacterAndServices, 0, "肖像与装备套装同步", "按实际穿着更新当前套装的即时肖像", null, "自动更新肖像 投影 幻化 换装 全面同步 portrait glamour gearset"),
        new("char.plate_viewer", SettingsPageId.CharacterAndServices, 0, "冒险者铭牌查看器", "查看任意角色铭牌设计、肖像与资料并复制预设", "/ktb plate", "铭牌 肖像查看 plate adventurer"),
        new("void.gear_retainer", SettingsPageId.CharacterAndServices, 1, "虚空修理与传唤铃", "随时打开虚空修理工与虚空传唤铃", "/ktb repair", "虚空 修理 雇员 传唤铃 void", "/ktb bell"),
        new("void.storage_shop", SettingsPageId.CharacterAndServices, 1, "储物与商店服务", "快速打开部队储物柜与图莱尤拉 4 级双色宝石商店", "/ktb chest", "部队箱 储物柜 双色宝石 商店 void", "/ktb bicolor"),
        new("void.aetheryte", SettingsPageId.CharacterAndServices, 1, "虚空水晶共鸣", "查看并解锁当前地图的大水晶与城内以太之光", "/ktb void", "水晶 共鸣 以太之光 aetheryte void"),
        new("void.aether_current", SettingsPageId.CharacterAndServices, 1, "风脉解锁", "查看并解锁当前地图的风脉泉", "/ktb void", "风脉 飞行 解锁 aether current"),

        // Item Collection
        new("collection.browser", SettingsPageId.ItemCollection, 0, "物品收录浏览器", "追踪武器阶段、装备、坐骑、宠物、乐谱、幻卡与图鉴收录进度", null, "收集 坐骑 宠物 乐谱 幻卡 武器 肝武 鱼类 图鉴 collection"),

        // Occult Crescent
        new("occult.pot", SettingsPageId.OccultCrescent, 0, "新月岛 · 魔法罐助手", "魔法罐倒计时、在线追踪、地图标记、全自动挖罐、战斗辅助与货币兑换", "/ktb", "魔法罐 撒娇罐 挖罐 新月岛 南征 北征 史官 固定剂 occult pot bocchi"),

        // PvP
        new("pvp.suite", SettingsPageId.Pvp, 0, "PvP 与战场助手", "标记预警、选敌、生存反制、职业循环、斩杀、极限技、雷达与实验模块", "/ktb pvp help", "战场 纷争前线 水晶冲突 斩铁剑 雷达 极限技 舞者 pvp frontline lb", "/ktb pvp target", "/ktb pvp 集火"),
        new("pvp.machinist", SettingsPageId.Pvp, 0, "机工士连招斩杀", "PvP 机工士自动计算连招与预判掉血斩杀及 QT 面板", "/ktb pvp help", "机工 机工士 连招 斩杀 魔弹射手 锐眼追击 mch machinist qt"),
        new("pvp.battlefield_points", SettingsPageId.Pvp, 0, "战场点位交互 / 远程摸点", "尘封秘岩与大草原快速摸点及 PvP 远程交互距离加成", "/ktb bf", "摸点 远程摸点 大草原 尘封秘岩 战场 bf battlefield"),

        // Gold Saucer
        new("gs.out_on_a_limb", SettingsPageId.GoldSaucer, 0, "自动游玩孤树无援", "自动选择最高难度砍树并持续重开刷金碟币", null, "砍树 金碟 孤树无援 mgp limb"),
        new("gs.fashion_report", SettingsPageId.GoldSaucer, 0, "时尚品鉴助手", "在时尚品鉴界面旁显示候选装备与染剂统计", null, "时尚品鉴 暖暖 染剂 fashion report"),

        // Combat
        new("combat.action_range", SettingsPageId.Combat, 0, "技能距离与强制位移", "延长技能与突进距离，以及自动防击退处理方式", null, "技能距离 突进 防击退 击退 range knockback"),
        new("combat.party_buffs", SettingsPageId.Combat, 0, "团辅管理", "自动移除指定队友团辅，或检测并播报队友提前点掉团辅", null, "团辅 点掉 监控 statusoff buff"),
        new("combat.instant_return", SettingsPageId.Combat, 1, "即刻返回", "通过按钮或命令立即执行返回指令", "/ktb return", "返回 回城 return"),
        new("combat.survival", SettingsPageId.Combat, 1, "生存与紧急操作", "副本内原地复活与触发无敌命令", "/ktb invincible", "原地复活 无敌 生存 resurrect invincible"),
        new("combat.status_resistance", SettingsPageId.Combat, 1, "异常状态与强制移动", "无视魅惑恐惧与滑冰状态屏蔽", null, "魅惑 恐惧 滑冰 强制移动 异常状态 charm fear status"),

        // Movement
        new("move.control", SettingsPageId.Movement, 0, "移动控制", "分场景移动速度倍率、动作期间移动、防坠落、跳跃限制免疫与即刻冲刺", null, "移速 加速 防坠落 冲刺 跳跃 speed nofall sprint jump"),
        new("move.exploration", SettingsPageId.Movement, 1, "位置与探索", "本地飞行模式与 Z 轴高度偏移（含死宫特供模式）", null, "飞行 飞天 z轴 偏移 死宫 flight zoffset"),
        new("move.teleport", SettingsPageId.Movement, 1, "位置传送", "传送到鼠标选点位置或当前地图旗标位置", "/ktb mouse", "传送 瞬移 鼠标 旗标 teleport", "/ktb flag"),

        // Appearance
        new("ui.window_blur", SettingsPageId.Appearance, 0, "全局主题模糊", "ComputeShader 高斯磨砂玻璃效果、卫月主题适配与排除名单", "/ktb blur", "模糊 磨砂 玻璃 透明 主题 毛玻璃 blur glass frosted theme", "/ktb blur on", "/ktb blur off", "/ktb blur settings"),
        new("ui.floating_button", SettingsPageId.Appearance, 1, "工具箱常驻悬浮按钮", "在屏幕显示插件图标按钮，左键开关设置、右键拖动位置", "/ktb", "悬浮按钮 图标 入口 button"),
        new("ui.floating_dock", SettingsPageId.Appearance, 1, "悬浮窗收纳（基本情报栏）", "将各插件悬浮图标统一收纳进游戏基本情报栏托盘", "/ktb dock", "悬浮窗 收纳 托盘 基本情报栏 dtr dock", "/ktb dock settings"),

        // Integrations
        new("int.verification", SettingsPageId.Integrations, 0, "插件验证监控", "统一监控已加载插件验证到期时间，支持状态点与到期提醒", null, "验证 到期 提醒 discord 监控 verification"),
        new("int.aeassist", SettingsPageId.Integrations, 0, "AEAssist 启动自动化", "游戏启动后自动加载并验证 AEAssist V3 / AEAssist4", null, "aeassist ae4 启动 自动加载 验证"),
        new("int.bmrai", SettingsPageId.Integrations, 1, "BossMod Reborn 联动", "自动按职业调整 bmrai 目标距离，并在离岛时清理 BOCCHI 遗留 AI", null, "bmr bmrai bossmod bocchi 距离"),
        new("int.plugin_switcher", SettingsPageId.Integrations, 1, "PvP 与地图插件切换", "进入或离开 PvP 及指定地图时自动启用/禁用其他插件", null, "插件切换 自动启停 地图规则 switcher pvp"),

        // System & About
        new("sys.ime", SettingsPageId.SystemAndAbout, 0, "中文输入法残留清理", "未输入文字时自动清理 Windows 中文输入法残留组字", null, "输入法 乱码 组字 清理 ime"),
        new("sys.heartbeat", SettingsPageId.SystemAndAbout, 0, "保持心电图", "持续保持在线状态显示，支持副本内自动暂停", null, "心电图 在线 防掉线 heartbeat"),
        new("sys.diagnostics", SettingsPageId.SystemAndAbout, 0, "诊断与调试日志", "开启高级工具详细调试日志便于排查问题", null, "日志 诊断 排查 debug log"),
        new("sys.commands", SettingsPageId.SystemAndAbout, 1, "常用命令速查", "查看并一键复制常用 /ktb 聊天栏命令", "/ktb", "命令 指令 帮助 command help ktb", "/keitatoolbox"),
        new("sys.about", SettingsPageId.SystemAndAbout, 2, "关于与许可", "查看当前版本、GitHub 项目主页、免责声明与开源许可", null, "版本 关于 许可 开源 github license about"),
    ];

    private static readonly SettingsSearchEntry CompatiblePvp = new("pvp.suite", SettingsPageId.Pvp, 0,
        "PvP 与战场助手", "标记预警、雷达地图与实验模块", "/ktb pvp help", "战场 纷争前线 水晶冲突 pvp frontline FFXIVPVPAuto");

    internal static readonly CommandReferenceEntry[] CommandReferences =
    [
        new("常规入口", "/ktb", "打开或切换到 Keita 工具箱主设置窗口（完整命令：/keitatoolbox）"),
        new("外观与界面", "/ktb blur", "快速切换全局 ComputeShader 主题模糊开关"),
        new("外观与界面", "/ktb blur on", "开启全局主题模糊"),
        new("外观与界面", "/ktb blur off", "关闭全局主题模糊"),
        new("外观与界面", "/ktb blur settings", "直接打开「界面与外观 → 主题模糊」设置"),
        new("外观与界面", "/ktb dock", "展开或收起基本情报栏悬浮窗收纳托盘"),
        new("外观与界面", "/ktb dock settings", "直接打开「界面与外观 → 悬浮窗与入口」设置"),
        new("副本与社交", "/ktb autoinvite toggle", "切换自动邀请入队的临时运行开关（亦支持 on / off）"),
        new("角色与虚空", "/ktb plate", "打开冒险者铭牌查看器窗口"),
        new("角色与虚空", "/ktb void", "直接跳转到「角色与服务 → 虚空服务」页面"),
        new("角色与虚空", "/ktb repair", "调用虚空修理工（需周围存在 NPC）"),
        new("角色与虚空", "/ktb bell", "调用虚空传唤铃"),
        new("角色与虚空", "/ktb chest", "打开部队储物柜"),
        new("角色与虚空", "/ktb bicolor", "打开当前地图的 4 级双色宝石商店"),
        new("PvP 与战场", "/ktb pvp help", "在聊天栏查看当前可用的 PvP 子命令"),
        new("PvP 与战场", "/ktb pvp target", "切换到下一个预设 PvP 选敌策略", PvpPage.Targets),
        new("PvP 与战场", "/ktb pvp 集火", "立即标记最佳敌群集火中心", PvpPage.Targets),
        new("PvP 与战场", "/ktb bf", "打开独立战场点位交互窗口（支持 /ktb bf all 触摸全部）", PvpPage.Battlefield),
        new("战斗与移动", "/ktb return", "立即执行即刻返回指令（需启用即刻返回）"),
        new("战斗与移动", "/ktb invincible", "立即触发无敌指令"),
        new("战斗与移动", "/ktb mouse", "传送到当前鼠标指向位置"),
        new("战斗与移动", "/ktb flag", "传送到当前地图旗标位置"),
    ];

    internal static SettingsPageDescriptor GetPage(SettingsPageId id)
    {
        foreach (var page in Pages)
        {
            if (page.Id == id)
                return page;
        }

        throw new ArgumentOutOfRangeException(nameof(id), id, null);
    }

    internal static string FormatBreadcrumb(SettingsPageId pageId, int tabIndex)
    {
        var page = GetPage(pageId);
        if (tabIndex >= 0 && tabIndex < page.Tabs.Length)
            return $"{page.NavLabel} → {page.Tabs[tabIndex]}";

        return page.NavLabel;
    }

    internal static string FormatFeatureToggleLabel(string label)
    {
        var trimmed = (label ?? string.Empty).Trim();
        if (trimmed.Length == 0)
            return "启用";

        return trimmed.StartsWith("启用", StringComparison.Ordinal)
            ? trimmed
            : $"启用{trimmed}";
    }

    internal static string ExtractExecutableCommand(string text)
    {
        var trimmed = (text ?? string.Empty).Trim();
        var noteStart = trimmed.IndexOf('（');
        if (noteStart > 0)
            trimmed = trimmed[..noteStart].Trim();
        return trimmed;
    }

    internal static IReadOnlyList<SettingsSearchMatch> Search(string? query, PvpAvailability pvp = default)
    {
        if (string.IsNullOrWhiteSpace(query))
            return [];

        var tokens = query.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
        if (tokens.Length == 0)
            return [];

        var matches = new List<(SettingsSearchMatch Match, int Order)>();
        for (var i = 0; i < SearchCatalog.Length; i++)
        {
            var entry = SearchCatalog[i];
            if (pvp.Restricted && entry.Page == SettingsPageId.Pvp)
            {
                if (entry.CardId != CompatiblePvp.CardId) continue;
                entry = CompatiblePvp;
            }
            var breadcrumb = FormatBreadcrumb(entry.Page, entry.TabIndex);
            var score = EvaluateEntry(entry, breadcrumb, tokens, entry.Command);
            foreach (var command in entry.AlternateCommands)
            {
                var alternateScore = EvaluateEntry(entry, breadcrumb, tokens, command);
                if (alternateScore <= score)
                    continue;

                score = alternateScore;
                entry = entry with { Command = command };
            }
            if (score > 0)
                matches.Add((new SettingsSearchMatch(entry, breadcrumb, score), i));
        }

        return matches
            .OrderByDescending(item => item.Match.Score)
            .ThenBy(item => item.Order)
            .Select(item => item.Match)
            .ToArray();
    }

    private static int EvaluateEntry(SettingsSearchEntry entry, string breadcrumb, string[] tokens, string? command)
    {
        var totalScore = 0;

        foreach (var token in tokens)
        {
            var tokenScore = 0;
            if (entry.Title.Equals(token, StringComparison.OrdinalIgnoreCase))
                tokenScore = Math.Max(tokenScore, 120);
            else if (entry.Title.StartsWith(token, StringComparison.OrdinalIgnoreCase))
                tokenScore = Math.Max(tokenScore, 95);
            else if (entry.Title.Contains(token, StringComparison.OrdinalIgnoreCase))
                tokenScore = Math.Max(tokenScore, 80);

            if (!string.IsNullOrEmpty(command))
            {
                if (command.Equals(token, StringComparison.OrdinalIgnoreCase))
                    tokenScore = Math.Max(tokenScore, 110);
                else if (command.Contains(token, StringComparison.OrdinalIgnoreCase))
                    tokenScore = Math.Max(tokenScore, 70);
            }

            if (entry.Keywords.Contains(token, StringComparison.OrdinalIgnoreCase))
                tokenScore = Math.Max(tokenScore, 55);

            if (entry.Subtitle.Contains(token, StringComparison.OrdinalIgnoreCase))
                tokenScore = Math.Max(tokenScore, 40);

            if (breadcrumb.Contains(token, StringComparison.OrdinalIgnoreCase))
                tokenScore = Math.Max(tokenScore, 30);

            if (tokenScore == 0)
                return 0;

            totalScore += tokenScore;
        }

        return totalScore;
    }
}
