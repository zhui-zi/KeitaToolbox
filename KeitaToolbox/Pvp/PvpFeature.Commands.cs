using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Numerics;
using Dalamud.Plugin.Ipc;
using Newtonsoft.Json;
using Newtonsoft.Json.Converters;

namespace KeitaToolbox;

internal sealed unsafe partial class PvpFeature
{
    private PvpPage selectedPage;
    private PvpPage Page => Access.Resolve(selectedPage);
    private const string PresetApi = "PvpAutoLb.Presets.";
    private ICallGateProvider<int>? presetApi, presetVersion;
    private ICallGateProvider<string, int, bool>? presetApply;
    private string ipcState = "";
    private static readonly JsonSerializerSettings RuleFormat = new()
    {
        TypeNameHandling = TypeNameHandling.None, MaxDepth = 8,
        MetadataPropertyHandling = MetadataPropertyHandling.Ignore,
        Converters = [new StringEnumConverter()],
    };
    private static readonly string[] OrderNames =
        ["体型最大", "体型最小", "体力最高", "体力最低", "血量比例最高", "血量比例最低", "体力上限最高", "体力上限最低",
         "最近", "最远", "治疗职业", "防护职业", "输出职业", "集火人数最多"];
    private static readonly string[] ModeNames = ["关闭", "自动选敌", "手动选敌", "教学"];
    private static string ModeName(PvpRunMode mode) => ModeNames[(int)mode];
    internal void SelectPage(PvpPage value) => selectedPage = Access.Resolve(value);

    internal void SelectCommandSettings(string? command)
    {
        if (command is "/ktb pvp target" or "/ktb pvp 集火")
        {
            targetGroup = command == "/ktb pvp target" ? 1 : 2;
            SelectPage(PvpPage.Targets);
        }
        else
            SelectPage(PvpPage.Overview);
        scrollToTop = true;
    }

    private static void Print(string text) => Plugin.Chat.Print("[Keita PvP] " + text);

    private void SetMode(PvpRunMode mode)
    {
        requests.Clear();
        Config.Rotation.Mode = mode;
        runLog.Record(PvpLevel.Info, "循环", ModeName(mode));
        stopped = false;
        recommendation = 0;
        if (Config.Rotation.Toast) Plugin.Toasts.ShowNormal("PvP 循环 · " + ModeName(mode));
        Plugin.Config.Save();
    }

    private void Cycle()
    {
        if (Access.Restricted) return;
        var r = Config.Rotation;
        var now = stopped ? PvpRunMode.Off : r.Mode;
        var mode = r.Cycle switch
        {
            1 => now == PvpRunMode.Auto ? PvpRunMode.Off : PvpRunMode.Auto,
            2 => now == PvpRunMode.Manual ? PvpRunMode.Off : PvpRunMode.Manual,
            3 => now == PvpRunMode.Teach ? PvpRunMode.Off : PvpRunMode.Teach,
            4 => now == PvpRunMode.Manual ? PvpRunMode.Off :
                now == PvpRunMode.Auto ? PvpRunMode.Manual : PvpRunMode.Auto,
            _ => (PvpRunMode)(((int)now + 1) % 4),
        };
        SetMode(mode);
    }

    private static void CycleTarget()
    {
        var opt = Config.Targets;
        opt.Index = (opt.Index + 1) % opt.Orders.Count;
        Plugin.Config.Save();
    }

    internal void HandleCommand(string command)
    {
        var words = command.Split(' ', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries);
        if (words.Length == 0) { open(); return; }
        var verb = words[0].ToLowerInvariant();
        if (!Access.AllowsCommand(verb)) { Print(PvpAvailability.CompatibilityNotice); return; }
        var value = words.Length > 1 ? words[1].ToLowerInvariant() : "";
        var s = Config.Survival;
        var f = Config.Finish;
        var d = Config.Display;
        var mch = Plugin.Config.MachinistTrigger;
        switch (verb)
        {
            case "page":
                if (!Access.TryGetPage(value, out var item)) { Print("可用分类：" + Access.PageList); return; }
                SelectPage(item);
                open();
                return;
            case "help" when Access.Restricted:
                Print(PvpAvailability.CompatibilityNotice);
                Print("打开设置  page 分类名　全部暂停或恢复  pause [on|off]　发包自测  packet 动作ID [目标ID|self]");
                return;
            case "help":
                Print("打开设置  page 分类名　运行记录  log　极限技面板  hud　预设与统计  lb config");
                Print("循环  auto / manual / teach / off / cycle　切换选敌顺序  target　全部暂停或恢复  pause");
                Print("标记  集火 / 焦点+ / 焦点- / 焦点清　选点  aoe 技能编号　地面自测  synctest 技能编号 [距离] [高度]");
                Print("循环指令  doactions 技能名-秒数 / toggleactions 技能名 / nextaction / forward / back　极限技选向  lbopt");
                Print("机工状态  mchacrdiag　导出本地诊断  mchacrdiag export");
                Print("发包自测  packet 动作ID [目标ID|self]　实验模块设置  page Experimental");
                Print("开关后可加 on 或 off　单斩 多斩 星遁 镰刀 猛击 锐眼 魔弹 保护 多焦点 ccskills mchacr mchqt lb guard purify heal sync");
                return;
            case "log": case "console": showLog = !showLog; return;
            case "packet": case "发包": HandleExperimentalPacketCommand(words); return;
            case "lb" when value is "log" or "console": showLog = !showLog; return;
            case "lb" when value is "config" or "settings": SelectPage(PvpPage.Limit); open(); return;
            case "cycle": Cycle(); return;
            case "off": SetMode(PvpRunMode.Off); return;
            case "manual": SetMode(PvpRunMode.Manual); return;
            case "auto": SetMode(PvpRunMode.Auto); return;
            case "teach": SetMode(PvpRunMode.Teach); return;
            case "target": CycleTarget(); Print(OrderNames[(int)Config.Targets.Order]); return;
            case "mark": case "jf": case "集火": RequestCluster(); return;
            case "焦点+": case "focus+": FocusCurrent(true); return;
            case "焦点-": case "focus-": FocusCurrent(false); return;
            case "焦点清": case "clear": ClearFocus(); return;
            case "mchacrdiag":
                Print(machinist == null ? "机工连招不可用" :
                    value == "export" ? machinist.ExportDiagnostics() : machinist.Status);
                return;
            case "aoe": case "synctest": QueueArea(words, verb == "synctest"); return;
            case "lbopt": case "forward": case "back": case "doactions": case "nextaction":
                QueueRequest(verb, string.Join(' ', words.Skip(1)));
                return;
            case "toggleactions":
                var action = FindAction(string.Join(' ', words.Skip(1)));
                if (action == 0)
                { Print("请指定本职业的 PvP 技能名或技能编号。"); return; }
                var restored = Config.Rotation.ToggleAction(job, action);
                Print($"{Name(action)} 已{(restored ? "恢复" : "从循环禁用")}。");
                Plugin.Config.Save();
                return;
        }
        if (value is not ("" or "on" or "off") || words.Length > 2)
        {
            Print("可用参数为 on 或 off。输入 /ktb pvp help 查看命令。");
            return;
        }
        bool Flip(bool previous) => value == "on" || value == "" && !previous;
        bool next;
        switch (verb)
        {
            case "pause": next = Config.Paused = Flip(Config.Paused); break;
            case "mchacr": next = mch.Enabled = Flip(mch.Enabled); break;
            case "mchqt": next = mch.ShowPanel = Flip(mch.ShowPanel); break;
            case "ccskills": next = d.Monitor = Flip(d.Monitor); break;
            case "保护": next = s.Shields = Flip(s.Shields); break;
            case "单斩": case "多斩":
                var mode = verb == "单斩" ? PvpSamurai.Single : PvpSamurai.Multi;
                next = Flip(f.Samurai == mode);
                if (next) f.Samurai = mode;
                else if (f.Samurai == mode) f.Samurai = PvpSamurai.Off;
                break;
            case "多焦点": next = d.Focus = Flip(d.Focus); break;
            case "星遁": next = f.Ninja = Flip(f.Ninja); break;
            case "镰刀": next = f.Reaper = Flip(f.Reaper); break;
            case "猛击": next = f.Smite = Flip(f.Smite); break;
            case "锐眼": next = f.Eagle = Flip(f.Eagle); break;
            case "魔弹": next = f.Marksman = Flip(f.Marksman); break;
            case "lb": next = Config.Limit.Enabled = Flip(Config.Limit.Enabled); break;
            case "hud": next = Config.Limit.Hud = Flip(Config.Limit.Hud); break;
            case "guard": next = s.Guard = Flip(s.Guard); break;
            case "purify": next = s.Purify = Flip(s.Purify); break;
            case "heal": next = s.Recuperate = Flip(s.Recuperate); break;
            case "sync": next = Config.Assist.Sync = Flip(Config.Assist.Sync); break;
            default: Print("未识别的命令。输入 /ktb pvp help 查看可用命令。"); return;
        }
        Print($"{verb} 已{(next ? "开启" : "关闭")}。");
        Plugin.Config.Save();
    }

    private uint FindAction(string name)
    {
        if (uint.TryParse(name, out var id)) return Shape(id).Id == 0 ? 0 : id;
        if (name.Length == 0 || !PvpRotation.Jobs.TryGetValue(job, out var rotation)) return 0;
        foreach (var skill in rotation.Actions.Concat(PvpDefense.All.Where(a => a.Applies(job)).Select(a => a.Action))
                     .Concat([29054u, 29055u, 29056u, 29057u, 29711u, 29494u, 29513u]))
            if (string.Equals(name, Name(skill), StringComparison.OrdinalIgnoreCase)) return skill;
        return 0;
    }

    private void QueueRequest(string verb, string value)
    {
        var optimize = verb == "lbopt";
        var l = Config.Limit;
        if (!AllowsAutomation || matchEnded || !inPvp && !training || InTransition || Occupied ||
            !optimize && (!actionable || combat.Mode is not (PvpRunMode.Auto or PvpRunMode.Manual)))
        { Print("请在可行动时使用。循环指令需要自动或手动模式，暂停和教学期间无法施放。"); return; }
        var ms = 1500;
        uint id;
        if (optimize)
        {
            id = l.DirectionAction(job);
            if (!inPvp || id == 0) { Print("请在对局中启用战士或暗黑骑士的极限技选向。"); return; }
        }
        else if (verb == "nextaction")
        {
            var start = Environment.TickCount64;
            requests.First(start, combat.Mode);
            if (!requests.Add(new(0, start + 600, 0, NextAction: true))) Print("临时技能已满，请稍后再试。");
            return;
        }
        else if (verb == "doactions")
        {
            if (!PvpRequests.Parse(value, out var name, out ms) || (id = FindAction(name)) == 0)
            { Print("用法 /ktb pvp doactions 技能名-秒数，时间范围 0.1 至 30 秒。"); return; }
        }
        else id = PvpRequests.Movement(job, verb == "back");
        if (id == 0 || !IsAllowedAction(id) || !optimize &&
            (!PvpRotation.Jobs.TryGetValue(job, out var rotation) ||
             !rotation.Contains(id) && id is not (29054 or 29055 or 29056 or 29057 or 29711 or 29494 or 29513) &&
             !PvpDefense.All.Any(a => a.Action == id && a.Applies(job))))
        { Print("当前职业不支持该循环指令或技能。"); return; }
        var now = Environment.TickCount64;
        var target = Plugin.Targets.Target?.EntityId ?? 0;
        requests.First(now, combat.Mode);
        if (!requests.Add(new(id, now + ms, target, optimize))) Print("临时技能已满，请稍后再试。");
        else if (Config.Rotation.Toast) Plugin.Toasts.ShowNormal($"等待施放 {Name(id)} · {ms / 1000f:0.0} 秒");
    }

    private void QueueArea(string[] args, bool test)
    {
        var opt = Config.Assist;
        if (!active || !actionable || !AllowsAutomation || combat.Mode == PvpRunMode.Teach ||
            args.Length < 2 || !uint.TryParse(args[1], out var id) || !IsAllowedAction(id) ||
            !test && (!opt.Aoe || !Shape(id).EnemyArea || !opt.AreaActions.ContainsKey(id)) ||
            test && (!opt.Sync || !Shape(id).Ground || !opt.Actions.Contains(id) && !opt.Mappings.ContainsValue(id)))
        {
            Print("请在可行动的 PvP 区域使用已启用并加入列表的本职业技能。教学模式无法主动施放。");
            return;
        }
        Vector3? point = null;
        if (test)
        {
            var range = Shape(id).Range;
            var distance = MathF.Min(5, range);
            var height = 0f;
            if (args.Length > 2 && !float.TryParse(args[2], CultureInfo.InvariantCulture, out distance) ||
                args.Length > 3 && !float.TryParse(args[3], CultureInfo.InvariantCulture, out height) ||
                !float.IsFinite(distance) || !float.IsFinite(height) || distance < 0 || distance > range ||
                MathF.Abs(height) > opt.MaxHeight)
            { Print("距离或高度无效。"); return; }
            var f = combat.Self.Forward;
            var p = combat.Self.Position;
            point = opt.Placement(p, p, p + new Vector3(f.X * distance, 0, f.Y * distance), id, range, Floor);
            if (!point.HasValue) { Print("未找到地面落点。"); return; }
            point += Vector3.UnitY * height;
            if (MathF.Abs(point.Value.Y - p.Y) > opt.MaxHeight) { Print("高度超出限制。"); return; }
        }
        testPoint = point;
        pendingArea = id;
        areaDeadline = Environment.TickCount64 + 1200;
    }

    private static bool ApplyPresets(string json, int version)
    {
        if (string.IsNullOrWhiteSpace(json) || json.Length > 65536 || version < 0) return false;
        try
        {
            var rules = JsonConvert.DeserializeObject<Dictionary<uint, PvpLbRule>>(json, RuleFormat);
            if (rules == null || !Config.Limit.Apply(rules, version)) return false;
            Plugin.Config.Save();
            return true;
        }
        catch (JsonException) { return false; }
    }

    private bool ApplyIpcPresets(string json, int version)
    {
        var framework = Plugin.Framework;
        if (framework.IsFrameworkUnloading) return false;
        bool Apply() => !framework.IsFrameworkUnloading && !Access.Restricted && presetApply != null &&
            Config.Limit.AcceptPresets && ApplyPresets(json, version);
        try
        {
            if (framework.IsInFrameworkUpdateThread) return Apply();
            using var timeout = new System.Threading.CancellationTokenSource(TimeSpan.FromSeconds(2));
            var token = timeout.Token;
            return framework.RunOnTick(() => !token.IsCancellationRequested && Apply(), cancellationToken: token)
                .WaitAsync(token).GetAwaiter().GetResult();
        }
        catch (OperationCanceledException) { return false; }
        catch (Exception ex)
        {
            Plugin.Log.Warning(ex, "Could not apply PvP limit break presets.");
            return false;
        }
    }

    internal void UpdateIpc()
    {
        if (Access.Restricted || !Config.Limit.AcceptPresets) { if (presetApi != null) ReleaseIpc(); return; }
        var pi = Plugin.PluginInterface;
        if (pi.InstalledPlugins.Any(p => p.IsLoaded && p.InternalName == "PvpAutoLb"))
        {
            ReleaseIpc();
            ipcState = "原插件运行中，已让出接口。";
            return;
        }
        if (presetApi != null) return;
        try
        {
            if (pi.GetIpcSubscriber<int>(PresetApi + "ApiVersion").HasFunction ||
                pi.GetIpcSubscriber<int>(PresetApi + "GetVersion").HasFunction ||
                pi.GetIpcSubscriber<string, int, bool>(PresetApi + "Apply").HasFunction)
            {
                ipcState = "预设接口已被占用。";
                return;
            }
            presetApi = pi.GetIpcProvider<int>(PresetApi + "ApiVersion");
            presetApi.RegisterFunc(() => 1);
            presetVersion = pi.GetIpcProvider<int>(PresetApi + "GetVersion");
            presetVersion.RegisterFunc(() => Config.Limit.PresetVersion);
            presetApply = pi.GetIpcProvider<string, int, bool>(PresetApi + "Apply");
            presetApply.RegisterFunc(ApplyIpcPresets);
            ipcState = "已接入 PvpAutoLb 预设接口。";
        }
        catch (Exception ex)
        {
            ReleaseIpc();
            ipcState = "接口注册失败。";
            Plugin.Log.Warning(ex, "Could not register LB preset IPC.");
        }
    }

    private void ReleaseIpc()
    {
        presetApply?.UnregisterFunc();
        presetVersion?.UnregisterFunc();
        presetApi?.UnregisterFunc();
        presetApply = null;
        presetVersion = presetApi = null;
    }
}
