using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Dalamud.Bindings.ImGui;
using Dalamud.Game.ClientState.Objects.SubKinds;

namespace KeitaToolbox;

internal sealed unsafe partial class PvpFeature
{
    private int experimentalGroup;

    private void DrawExperimentalSettings()
    {
        var e = Config.Experimental;
        GroupPicker("ExperimentalGroup", ref experimentalGroup, "舞者与移速", "移动与判定", "目标与显示", "网络诊断");
        Hint("实验模块会直接修改客户端行为，默认全部关闭。顶部「全部暂停」也会暂停这里的功能。");
        Hint("同一功能只应由一个插件负责。FFXIVPVPAuto、NekoHackBox 等仍开启同名功能时，目标圈、移速或补丁可能叠加，请先关闭其中一边。");
        switch (experimentalGroup)
        {
            case 0: DrawExperimentalDancerAndSpeed(e); break;
            case 1: DrawExperimentalMovement(e); break;
            case 2: DrawExperimentalTargets(e); break;
            default: DrawExperimentalNetwork(e); break;
        }
    }

    private void DrawExperimentalDancerAndSpeed(PvpExperimentalSettings e)
    {
        Section("舞者极限技前移");
        Toggle("舞者LB秒魅惑（自动前移脉冲）", ref e.Dancer.Enabled);
        if (e.Dancer.Enabled)
        {
            Decimal("前移距离（米）", ref e.Dancer.TargetDistanceMeters, 0.1f, 5, "%.3f 米");
            Hint("本人舞者极限技被游戏受理后，沿起手朝向短距离前移。默认 0.100 米，最长 2 秒；连续 250 毫秒没有向前有效位移会提前停止。");
            Hint("释放极限技时不要手动位移或转向。实际停止位置会受帧率、阻挡和移速影响。");
            if (experimentalDancerMoverUnavailable)
                Plugin.DrawColoredWrapped(warning, "移动辅助无法初始化，当前不能主动前移。请查看运行记录确认当前版本接口。");
            else
            {
                var status = experimentalDancerPulsing ? "正在前移" : DancerStopName(experimentalDancerStop);
                Plugin.DrawWrapped($"状态：{status} · 已触发 {experimentalDancerStarts} 次");
            }
            if (experimentalDancerHasObservation)
            {
                Hint($"最近一次：最大前向位移 {experimentalDancerMaxForward:F3} 米，最大水平位移 {experimentalDancerMaxHorizontal:F3} 米，耗时 {experimentalDancerElapsedMs} 毫秒。");
                if (ImGui.SmallButton("清除舞者观测")) ResetExperimentalDancerDiagnostics();
            }
            else Hint("尚未收到本人舞者极限技。位移只记录客户端观测值，不等同于服务端确认命中或魅惑。");
        }

        Section("龙骑士冲天加速");
        Toggle("冲天期间自动提高移速", ref e.DragoonSpeed);
        if (e.DragoonSpeed)
        {
            Decimal("冲天期间移速倍率", ref e.DragoonMultiplier, 1, 3, "%.2f 倍");
            Hint("仅在本人为龙骑士且持有冲天状态 3180 时生效；状态结束、死亡、切图或全局暂停时停止加成。");
            DrawExperimentalSpeedWarning();
        }

        Section("自身移速倍率");
        Toggle("提高本地玩家移动速度", ref e.SpeedEnabled);
        if (e.SpeedEnabled)
        {
            Decimal("移速倍率", ref e.SpeedFactor, 1, 3, "%.2f 倍");
            Hint("只调整本人移速；切图、死亡或全局暂停时取消。与冲天加速或高级工具的移速同时启用时取较高倍率，不叠加。");
            DrawExperimentalSpeedWarning();
        }
    }

    private void DrawExperimentalSpeedWarning()
    {
        if (advancedTools == null || !advancedTools.PvPSpeedHookAvailable)
            Plugin.DrawColoredWrapped(warning, "游戏当前版本没有可用的移速读取接口。");
        else if (experimentalSpeedOffset == 0 && nextExperimentalSpeedOffsetScan != 0)
            Plugin.DrawColoredWrapped(warning, "无法确认当前版本的移速数据位置，已停用移速调整。");
    }

    private void DrawExperimentalMovement(PvpExperimentalSettings e)
    {
        var dash = e.Dash;
        Section("无视距离、地形与墙体位移");
        Toggle("启用位移判定绕过", ref dash.Enabled);
        if (dash.Enabled)
        {
            Toggle("全部位移技能（Action 表的 AffectsPosition）", ref dash.EnableAllActions);
            Toggle("全局无视距离和视线（旧版，影响所有动作）", ref dash.GlobalRangeBypass);
            Toggle("无视信标墙体遮挡（二段位移穿墙）", ref dash.IgnoreBeaconWalls);
            Toggle("解除二段位移灰键（高差或超距）", ref dash.UnlockUsability);
            Hint("单独允许下列技能忽略距离、高差和遮挡。服务器仍可能拒绝或修正越界位移。");
            foreach (var id in new[] { PvpDashSettings.RegressPvP, PvpDashSettings.RetrogradePvP,
                         PvpDashSettings.BetweenTheLines, PvpDashSettings.RegressPvE })
            {
                var selected = dash.Actions.Contains(id);
                if (ImGui.Checkbox($"{Name(id)} · {id}##Dash{id}", ref selected))
                {
                    if (selected) dash.Actions.Add(id); else dash.Actions.Remove(id);
                    edited = true;
                }
            }
            if (experimentalRangeError.Length > 0) Plugin.DrawColoredWrapped(warning, $"范围与视线钩子不可用：{experimentalRangeError}");
            if (dash.IgnoreBeaconWalls && experimentalBeaconError.Length > 0)
                Plugin.DrawColoredWrapped(warning, $"信标墙体钩子不可用：{experimentalBeaconError}");
            if (dash.UnlockUsability && experimentalRequirementsError.Length > 0)
                Plugin.DrawColoredWrapped(warning, $"动作条件钩子不可用：{experimentalRequirementsError}");
            Hint("全局无视距离/视线与其它范围修改插件可能叠加；不要同时开启重复功能。");
        }

        Section("绕过动作期间的移动限制");
        Toggle("LB无后摇（持续绕过动作移动限制）", ref e.MoveForbiddenBypass);
        Hint("该底层函数没有动作 ID，影响可能超出极限技。舞者极限技前移期间也会临时使用同一通道。");
        if (e.MoveForbiddenBypass && (advancedTools == null || !advancedTools.PvPMoveBypassHookAvailable))
            Plugin.DrawColoredWrapped(warning, "当前版本没有可用的动作移动限制钩子。");

        Section("掉落无伤");
        Toggle("避免坠落伤害", ref e.NoFall);
        Hint("仅处理客户端可消除的坠落伤害。对他人看到的跳跃或下落表现可能有影响；无地面或直接判死的区域不适用。");
        if (e.NoFall && (advancedTools == null || !advancedTools.PvPNoFallHookAvailable))
            Plugin.DrawColoredWrapped(warning, "当前版本没有可用的坠落判定钩子。");

        Section("技能无视目标遮挡");
        Toggle("忽略客户端的目标遮挡结果", ref e.IgnoreTargetBlocked);
        Hint("绕过客户端返回的目标遮挡状态 562，让技能继续交给游戏判断。服务端仍会校验真实视线；该修改影响所有使用同一判断的动作。");
        if (e.IgnoreTargetBlocked && experimentalTargetBlockedError.Length > 0)
            Plugin.DrawColoredWrapped(warning, $"目标遮挡补丁不可用：{experimentalTargetBlockedError}");
    }

    private void DrawExperimentalTargets(PvpExperimentalSettings e)
    {
        var h = e.Hitbox;
        Section("扩大目标圈");
        Toggle("启用目标圈半径调整", ref h.Enabled);
        if (h.Enabled)
        {
            Decimal("增加半径", ref h.HitboxAdjust, 0, 5, "%.2f 米");
            Toggle("仅在 PvP 区域生效", ref h.OnlyInPvP);
            Toggle("仅对敌对目标生效", ref h.OnlyEnemies);
            Hint("默认全场景对当前选中目标增加半径；为 0 时不改原值。关闭模块、全局暂停或切图停用时立即恢复原半径。");
            Hint("请勿与其他插件的同名目标圈扩大功能同时开启，增幅会叠加。超出服务端容差时技能可能被拒绝。");
            if (h.HitboxAdjust > 0 && experimentalRadiusError.Length > 0)
                Plugin.DrawColoredWrapped(warning, $"目标圈钩子不可用：{experimentalRadiusError}");
        }

        Section("本地选中敌人不显示");
        Toggle("仅隐藏向其他玩家上报的选中目标", ref e.HideEnemyTarget);
        Hint("本机的拦截计数无法确认服务器记录或其他玩家看到的目标。");
        if (e.HideEnemyTarget)
        {
            if (experimentalHideError.Length > 0)
                Plugin.DrawColoredWrapped(warning, $"目标选择事件钩子不可用：{experimentalHideError}");
            else if (experimentalHideTarget is not { Active: true })
                Plugin.DrawColoredWrapped(warning, "目标选择回调尚未注册，当前未拦截目标选择。");
            else Plugin.DrawWrapped($"已在本机拦截 {experimentalHideIntercepts} 次敌方目标选择。");
        }
    }

    private void DrawExperimentalNetwork(PvpExperimentalSettings e)
    {
        var p = e.Packet;
        Section("技能发包释放");
        Toggle("启用技能发包释放", ref p.Enabled);
        if (p.Enabled)
        {
            Toggle("自动化技能改走发包（关闭时保持游戏原生释放）", ref p.UseForAutomation);
            Toggle("抓取真实上行动作包", ref p.CaptureRealPackets);
            var declared = (int)p.PacketLengthOverride;
            if (ImGui.SliderInt("包体长度字段（0=自动）", ref declared, 0, 1024, "%d"))
            {
                p.PacketLengthOverride = (uint)Math.Clamp(declared, 0, 1024);
                edited = true;
            }
            Hint("自动长度默认写入 48 字节（与 OmenTools UseAction 包体一致）。若抓到的真实包长度字段不同，可用上方数值校准（48 至 1024）。");
            Hint("自动化在发包前检查失败或无法观察技能生效时使用游戏原生释放。调用发包接口后等待对应技能生效，结果不明时不会立即补发。");
            if (!PvpPacketRules.IsSafeLength(p.PacketLengthOverride))
                Plugin.DrawColoredWrapped(warning, "长度字段过短，已停止发送。请检查设置。");
            if (experimentalSamples?.Failure is { } sampleError && p.CaptureRealPackets)
                Plugin.DrawColoredWrapped(warning, $"样本抓取不可用（{sampleError.GetType().Name}）。");
            var state = EvaluateExperimentalPacket(0, false, out _, checkAction: false);
            Plugin.DrawWrapped($"当前状态：{StateText(state)}" +
                (experimentalPacketError.Length > 0 ? $"（{experimentalPacketError}）" : ""));

            if (Fold("手动测试发包", true))
            {
                var actionText = inputs.GetValueOrDefault("PacketAction", "");
                ImGui.SetNextItemWidth(150 * scale);
                if (ImGui.InputTextWithHint("##PacketAction", "动作 ID", ref actionText, 10)) inputs["PacketAction"] = actionText;
                ImGui.SameLine();
                ImGui.TextDisabled(uint.TryParse(actionText, out var parsedAction) ? Name(parsedAction) : "");
                Toggle("目标用当前选中目标", ref p.UseCurrentTarget);
                if (p.UseCurrentTarget)
                    Hint(Plugin.Targets.Target is { } target ? $"当前目标：{target.Name} · {target.GameObjectId}" : "当前没有选中目标，将按无目标发送。");
                else
                {
                    var targetText = inputs.GetValueOrDefault("PacketTarget", "0");
                    ImGui.SetNextItemWidth(170 * scale);
                    if (ImGui.InputText("目标 ID（0=无目标）", ref targetText, 24)) inputs["PacketTarget"] = targetText;
                    ImGui.SameLine();
                    if (ImGui.SmallButton("填入自身") && Plugin.ObjectTable.LocalPlayer is { Address: not 0 } local)
                        inputs["PacketTarget"] = local.GameObjectId.ToString();
                }
                if (ImGui.Button("发送测试包"))
                {
                    ulong manualTarget = PvpPacketRules.NoTargetId;
                    var targetValid = true;
                    if (p.UseCurrentTarget)
                    {
                        if (Plugin.Targets.Target is { Address: not 0 } current) manualTarget = current.GameObjectId;
                    }
                    else if (ulong.TryParse(inputs.GetValueOrDefault("PacketTarget", "0"), out var explicitTarget))
                    {
                        manualTarget = explicitTarget == 0 ? PvpPacketRules.NoTargetId : explicitTarget;
                    }
                    else targetValid = false;

                    if (!uint.TryParse(actionText, out var manualAction) || manualAction == 0) Notice("请输入有效的动作 ID。");
                    else if (!targetValid) Notice("目标 ID 无效；可填写 0 或使用当前选中目标。");
                    else
                    {
                        var attempt = SendExperimentalPacket(manualAction, manualTarget, null);
                        edited |= attempt.Invoked;
                        Notice(AttemptText(attempt));
                    }
                }
                Hint("也可使用 /ktb pvp packet <动作ID> [目标ID|self]。");
            }

            if (Fold("发包黑名单", true))
            {
                var blackInput = inputs.GetValueOrDefault("PacketBlacklist", "");
                ImGui.SetNextItemWidth(130 * scale);
                if (ImGui.InputTextWithHint("##PacketBlacklist", "技能 ID", ref blackInput, 10)) inputs["PacketBlacklist"] = blackInput;
                ImGui.SameLine();
                if (ImGui.SmallButton("添加") && uint.TryParse(blackInput, out var blackId) && blackId > 0)
                { edited |= p.Blacklist.Add(blackId); inputs["PacketBlacklist"] = ""; }
                if (p.LastActionId != 0)
                {
                    ImGui.SameLine();
                    if (ImGui.SmallButton("把上次发包的技能加入")) edited |= p.Blacklist.Add(p.LastActionId);
                }
                if (p.Blacklist.Count == 0) Hint("黑名单为空。名单内的技能不会走发包，自动回退游戏原生释放链路。");
                else
                {
                    foreach (var id in p.Blacklist.OrderBy(x => x).ToArray())
                    {
                        ImGui.PushID((int)id);
                        if (ImGui.SmallButton("移除")) edited |= p.Blacklist.Remove(id);
                        ImGui.SameLine();
                        ImGui.TextUnformatted($"{Name(id)} · {id}");
                        ImGui.PopID();
                    }
                    if (ImGui.SmallButton("清空黑名单")) { p.Blacklist.Clear(); edited = true; }
                }
            }

            var samples = experimentalPacketHistory.Snapshot();
            Plugin.DrawWrapped($"真实包 {samples.RealCount} 个 / 伪造包 {samples.SyntheticCount} 个");
            if (samples.Real.HasValue) DrawExperimentalPacketSample("真实包", samples.Real.Value);
            else if (p.CaptureRealPackets) Hint("暂无真实包样本：按一次技能热键，或确认抓取已启用。");
            if (samples.Synthetic.HasValue) DrawExperimentalPacketSample("伪造包", samples.Synthetic.Value);
            else Hint("暂无伪造包样本：启用自动化发包后触发一次动作，或发送测试包。");
            if (ImGui.SmallButton("清空样本")) experimentalPacketHistory.Reset();
        }

        ImGui.Spacing();
        var z = e.ZoneCapture;
        Section("出站包抓取");
        Toggle("启用抓取", ref z.Enabled);
        if (z.Enabled)
        {
            Toggle("所有区域都抓取（关闭则只抓取区域 1359）", ref z.AllTerritories);
            Hint($"只观察，不拦截或修改包。每行记录时间、区域、opcode、参数和出站包前 {PvpPacketRules.ZoneHeaderBytes} 至 {PvpPacketRules.ZoneDumpBytes} 字节的十六进制数据，最多记录 {MaximumZoneCapturePackets} 个包。");
            Hint("日志可能包含包头以外的部分数据，请勿公开分享。");
            if (Plugin.ClientState.TerritoryType != 1359 && !z.AllTerritories)
                Hint("当前区域不在抓取范围；开启「所有区域都抓取」可在当前区域记录。");
            var log = experimentalZoneLog.Snapshot();
            if (log.Failure != null)
                Plugin.DrawColoredWrapped(warning, $"抓取已因异常停止，关闭再重新勾选启用可恢复（{log.Failure.GetType().Name}）。");
            else if (log.Count >= MaximumZoneCapturePackets)
                Hint("已达到抓取上限，重置计数或换新文件后继续。");
            else
            {
                var mode = !experimentalZoneHookFailed && experimentalZoneHook is { IsEnabled: true } ? "ZoneClient.SendPacket 钩子" :
                    experimentalZoneFallback is { Active: true } ? "OmenTools 预发送观察" : "等待初始化";
                Plugin.DrawWrapped($"捕获通道：{mode} · 已抓包数：{log.Count}");
                if (experimentalZoneFallback?.Failure is { } zoneError)
                    Plugin.DrawColoredWrapped(warning, $"抓取通道问题：{zoneError.GetType().Name}");
            }
            Plugin.DrawWrapped("日志文件：" + (log.Path.Length > 0 ? Path.Combine(ZoneLogDirectory, log.Path) : "首次收到包时创建"));
            if (ImGui.SmallButton("重置计数")) experimentalZoneLog.Reset(newFile: false);
            ImGui.SameLine();
            if (ImGui.SmallButton("换新文件")) experimentalZoneLog.Reset(newFile: true);
        }
    }

    private void DrawExperimentalPacketSample(string label, PvpPacketSample sample)
    {
        ImGui.Spacing();
        Plugin.DrawWrapped($"{label} · {sample.Kind} · opcode {sample.Opcode}");
        Hint($"0x08 长度 {sample.LengthField} · 0x20 {sample.DwordAt0x20} · 0x24 {sample.DwordAt0x24} · 0x26 {sample.WordAt0x26} · 0x28 {sample.WordAt0x28} · 0x30 {sample.QwordAt0x30}");
        Plugin.DrawDisabledWrapped(sample.Hex);
    }

    private static string DancerStopName(string reason) => reason switch
    {
        "None" => "等待本人舞者极限技",
        "DistanceReached" => "已到达设定距离",
        "NoProgress" => "连续 250 毫秒无有效前进，提前停止",
        "TimedOut" => "达到 2 秒总时限",
        "InvalidData" => "位置或朝向无效，已停止",
        "Canceled" => "已取消或执行条件失效",
        "RuntimeUnavailable" => "移动辅助初始化失败",
        _ => reason,
    };
}
