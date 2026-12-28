using System;
using System.IO;
using System.Linq;
using System.Numerics;
using System.Runtime.InteropServices;
using System.Text;
using Dalamud.Hooking;
using FFXIVClientStructs.FFXIV.Application.Network;
using FFXIVClientStructs.FFXIV.Client.Game;
using FFXIVClientStructs.FFXIV.Client.System.Framework;
using FFXIVClientStructs.FFXIV.Client.UI.Agent;
using OmenTools.Info.Game.Packets.Abstractions;
using OmenTools.Info.Game.Packets.Upstream;
using OmenTools.OmenService;
using SheetAction = Lumina.Excel.Sheets.Action;

namespace KeitaToolbox;

internal sealed unsafe partial class PvpFeature
{
    private const long MaximumZoneCapturePackets = 200000;
    private delegate bool ExperimentalZoneSendPacketDelegate(ZoneClient* client, nint packet, uint a3, uint a4, bool priority);

    [StructLayout(LayoutKind.Explicit, Size = (int)PvpPacketRules.MaximumLengthOverride)]
    private struct ExperimentalPacketBuffer : IUpstreamPacket
    {
        [FieldOffset(0)]
        public fixed byte Data[(int)PvpPacketRules.MaximumLengthOverride];

        public readonly string Log() => "PvP forged action packet";

        public void Send() => GamePacketManager.Instance().SendPackt(this);
    }

    private readonly PvpPacketHistory experimentalPacketHistory = new();
    private GamePacketManager.PreSendPacketDelegate? experimentalSampleReceiver, experimentalZoneFallbackReceiver;
    private bool experimentalSampleRegistered, experimentalZoneFallbackRegistered;
    private Hook<ExperimentalZoneSendPacketDelegate>? experimentalZoneHook;
    private bool experimentalZoneHookAttempted, experimentalZoneFaulted;
    private string experimentalPacketError = "", experimentalZoneError = "";
    private long nextExperimentalZoneFallbackRetry;
    private StreamWriter? experimentalZoneWriter;
    private string experimentalZonePath = "";
    private long experimentalZoneCount;
    private PvpPacketState experimentalLastPacketState = PvpPacketState.Disabled;

    private void UpdateExperimentalPacketRuntime(long now, bool blocked)
    {
        var cfg = Config.Experimental.Packet;
        var wantSamples = !blocked && cfg.Enabled && cfg.CaptureRealPackets;
        ReconcileExperimentalSampleCapture(wantSamples, now);

        var zone = Config.Experimental.ZoneCapture;
        if (!zone.Enabled)
        {
            experimentalZoneFaulted = false;
            experimentalZoneError = "";
        }
        var wantZone = !blocked && zone.Enabled && !experimentalZoneFaulted &&
                       (zone.AllTerritories || Plugin.ClientState.TerritoryType == 1359) &&
                       experimentalZoneCount < MaximumZoneCapturePackets;
        if (wantZone) EnsureExperimentalZoneCapture(now);
        SetExperimentalZoneCaptureEnabled(wantZone);
        if (!wantZone) CloseExperimentalZoneWriter();
        if (blocked) experimentalLastPacketState = PvpPacketState.Disabled;
    }

    private void DisposeExperimentalPacketRuntime()
    {
        UnregisterExperimentalSampleCapture();
        UnregisterExperimentalZoneFallback();
        DisposeExperimentalHook(ref experimentalZoneHook);
        experimentalZoneHookAttempted = false;
        CloseExperimentalZoneWriter();
        experimentalPacketHistory.Reset();
        experimentalSampleReceiver = experimentalZoneFallbackReceiver = null;
    }

    private void ReconcileExperimentalSampleCapture(bool want, long now)
    {
        if (want && !experimentalSampleRegistered)
        {
            try
            {
                experimentalSampleReceiver ??= OnExperimentalPacketPreSend;
                experimentalSampleRegistered = GamePacketManager.Instance().RegPreSendPacket(experimentalSampleReceiver);
                if (experimentalSampleRegistered) experimentalPacketError = "";
            }
            catch (Exception ex)
            {
                experimentalPacketError = ex.GetType().Name;
                Plugin.Log.Warning(ex, "PvP real packet sample capture is unavailable.");
            }
        }
        else if (!want) UnregisterExperimentalSampleCapture();
    }

    private void UnregisterExperimentalSampleCapture()
    {
        if (!experimentalSampleRegistered) return;
        try
        {
            if (experimentalSampleReceiver != null) GamePacketManager.Instance().Unreg(experimentalSampleReceiver);
        }
        catch (Exception) { }
        experimentalSampleRegistered = false;
    }

    private void EnsureExperimentalZoneCapture(long now)
    {
        if (experimentalZoneHook != null || experimentalZoneFallbackRegistered) return;
        if (!experimentalZoneHookAttempted)
        {
            experimentalZoneHookAttempted = true;
            try
            {
                var address = (nint)ZoneClient.MemberFunctionPointers.SendPacket;
                if (address == 0) throw new InvalidOperationException("ZoneClient.SendPacket address unavailable.");
                experimentalZoneHook = Plugin.Interop.HookFromAddress<ExperimentalZoneSendPacketDelegate>(address, OnExperimentalZoneSendPacket);
                experimentalZoneError = "";
                return;
            }
            catch (Exception ex)
            {
                experimentalZoneError = ex.GetType().Name;
                Plugin.Log.Warning(ex, "Direct zone packet capture hook unavailable; using OmenTools pre-send observation.");
            }
        }
        if (experimentalZoneHook == null && now >= nextExperimentalZoneFallbackRetry)
        {
            nextExperimentalZoneFallbackRetry = now + 30000;
            try
            {
                experimentalZoneFallbackReceiver ??= OnExperimentalZoneFallbackPreSend;
                experimentalZoneFallbackRegistered = GamePacketManager.Instance().RegPreSendPacket(experimentalZoneFallbackReceiver);
                if (experimentalZoneFallbackRegistered) experimentalZoneError = "";
            }
            catch (Exception ex)
            {
                experimentalZoneError = ex.GetType().Name;
                Plugin.Log.Warning(ex, "Zone packet capture observation is unavailable.");
            }
        }
    }

    private void SetExperimentalZoneCaptureEnabled(bool enabled)
    {
        if (experimentalZoneHook != null)
        {
            try
            {
                if (enabled && !experimentalZoneHook.IsEnabled) experimentalZoneHook.Enable();
                else if (!enabled && experimentalZoneHook.IsEnabled) experimentalZoneHook.Disable();
            }
            catch (Exception ex)
            {
                DisposeExperimentalHook(ref experimentalZoneHook);
                experimentalZoneError = ex.GetType().Name;
                Plugin.Log.Warning(ex, "Direct zone packet capture hook failed; using OmenTools pre-send observation.");
            }
        }
    }

    private void UnregisterExperimentalZoneFallback()
    {
        if (!experimentalZoneFallbackRegistered) return;
        try
        {
            if (experimentalZoneFallbackReceiver != null)
                GamePacketManager.Instance().Unreg(experimentalZoneFallbackReceiver);
        }
        catch (Exception) { }
        experimentalZoneFallbackRegistered = false;
    }

    private bool OnExperimentalZoneSendPacket(ZoneClient* client, nint packet, uint a3, uint a4, bool priority)
    {
        try
        {
            if (ExperimentalZoneCaptureWanted()) CaptureExperimentalZonePacket(packet, a3, a4, priority, null);
        }
        catch (Exception ex) { FaultExperimentalZone(ex); }
        return experimentalZoneHook!.Original(client, packet, a3, a4, priority);
    }

    private void OnExperimentalZoneFallbackPreSend(ref bool isPrevented, int opcode, ref nint packet, ref bool isPrioritize)
    {
        try
        {
            if (ExperimentalZoneCaptureWanted()) CaptureExperimentalZonePacket(packet, 0, 0, isPrioritize, opcode);
        }
        catch (Exception ex) { FaultExperimentalZone(ex); }
    }

    private void OnExperimentalPacketPreSend(ref bool isPrevented, int opcode, ref nint packet, ref bool isPrioritize)
    {
        try
        {
            var cfg = Config.Experimental.Packet;
            if (!cfg.Enabled || !cfg.CaptureRealPackets || ExperimentalBlocked || packet == 0) return;
            var location = opcode == UpstreamOpcode.UseActionLocationOpcode;
            if (opcode != UpstreamOpcode.UseActionOpcode && !location) return;
            var bytes = new ReadOnlySpan<byte>((void*)packet, PvpPacketRules.SampleBytes);
            experimentalPacketHistory.RecordReal(PvpPacketRules.ParseSample(bytes, location, opcode));
        }
        catch (Exception ex)
        {
            if (experimentalPacketError.Length == 0) Plugin.Log.Warning(ex, "PvP real packet sample parse failed.");
            experimentalPacketError = ex.GetType().Name;
        }
    }

    private bool ExperimentalZoneCaptureWanted()
    {
        var cfg = Config.Experimental.ZoneCapture;
        return cfg.Enabled && !ExperimentalBlocked && !experimentalZoneFaulted &&
               (cfg.AllTerritories || Plugin.ClientState.TerritoryType == 1359) &&
               experimentalZoneCount < MaximumZoneCapturePackets;
    }

    private void CaptureExperimentalZonePacket(nint packet, uint a3, uint a4, bool priority, int? opcode)
    {
        if (packet == 0 || !ExperimentalZoneCaptureWanted()) return;
        var buffer = new byte[PvpPacketRules.ZoneDumpBytes];
        Marshal.Copy(packet, buffer, 0, buffer.Length);
        ReadOnlySpan<byte> bytes = buffer;
        var op = opcode ?? PvpPacketRules.ReadZoneOpcode(bytes);
        var line = PvpPacketRules.FormatZoneLine(DateTime.Now, Plugin.ClientState.TerritoryType, op, bytes, a3, a4, priority);
        var writer = EnsureExperimentalZoneWriter();
        if (writer == null) return;
        writer.WriteLine(line);
        experimentalZoneCount++;
        if (experimentalZoneCount >= MaximumZoneCapturePackets) CloseExperimentalZoneWriter();
    }

    private StreamWriter? EnsureExperimentalZoneWriter()
    {
        if (experimentalZoneWriter != null) return experimentalZoneWriter;
        try
        {
            var directory = Path.Combine(Plugin.PluginInterface.ConfigDirectory.FullName, "PvP", "PacketLogs");
            Directory.CreateDirectory(directory);
            if (experimentalZonePath.Length == 0)
                experimentalZonePath = Path.Combine(directory, $"zone-{DateTime.Now:yyyyMMdd-HHmmssfff}-{Environment.ProcessId}.log");
            var mode = File.Exists(experimentalZonePath) ? FileMode.Append : FileMode.CreateNew;
            experimentalZoneWriter = new StreamWriter(new FileStream(experimentalZonePath, mode, FileAccess.Write, FileShare.Read),
                new UTF8Encoding(false)) { AutoFlush = true };
            return experimentalZoneWriter;
        }
        catch (Exception ex)
        {
            FaultExperimentalZone(ex);
            return null;
        }
    }

    private void CloseExperimentalZoneWriter()
    {
        try { experimentalZoneWriter?.Dispose(); } catch (Exception) { }
        experimentalZoneWriter = null;
    }

    private void FaultExperimentalZone(Exception ex)
    {
        if (!experimentalZoneFaulted)
        {
            experimentalZoneError = ex.GetType().Name;
            Plugin.Log.Error(ex, "Zone packet capture stopped after an error.");
        }
        experimentalZoneFaulted = true;
        CloseExperimentalZoneWriter();
        try { if (experimentalZoneHook is { IsEnabled: true }) experimentalZoneHook.Disable(); } catch (Exception) { }
        UnregisterExperimentalZoneFallback();
    }

    private void StartNewExperimentalZoneFile()
    {
        CloseExperimentalZoneWriter();
        experimentalZonePath = "";
        experimentalZoneCount = 0;
    }

    private bool ExperimentalActionValid(uint actionId)
    {
        try
        {
            return actionId != 0 && Plugin.Data.GetExcelSheet<SheetAction>().TryGetRow(actionId, out var row) &&
                   row.IsPvP && row.ActionCategory.RowId is 2 or 3 or 4 or 15;
        }
        catch (Exception) { return false; }
    }

    private bool ExperimentalInGame() => Plugin.ClientState.IsLoggedIn && !InTransition &&
        Plugin.ClientState.TerritoryType != 0 && Plugin.ObjectTable.LocalPlayer is { Address: not 0 };

    private static bool ExperimentalNetworkReady()
    {
        try
        {
            var framework = Framework.Instance();
            return framework != null && framework->NetworkModuleProxy != null;
        }
        catch (Exception) { return false; }
    }

    private bool TryExperimentalOpcodes(bool location, out int opcode)
    {
        opcode = 0;
        try
        {
            opcode = location ? UpstreamOpcode.UseActionLocationOpcode : UpstreamOpcode.UseActionOpcode;
            return opcode > 0;
        }
        catch (Exception) { return false; }
    }

    private PvpPacketState EvaluateExperimentalPacket(uint actionId, bool location, bool checkAction = true)
    {
        var cfg = Config.Experimental.Packet;
        if (ExperimentalBlocked) return PvpPacketState.Disabled;
        TryExperimentalOpcodes(location, out var opcode);
        return PvpPacketRules.Evaluate(cfg.Enabled, ExperimentalInGame(), !checkAction || ExperimentalActionValid(actionId),
            cfg.Blacklist.Contains(actionId), opcode, ExperimentalNetworkReady());
    }

    private bool SendExperimentalPacket(uint actionId, ulong targetId, Vector3? location, out PvpPacketState state)
    {
        var cfg = Config.Experimental.Packet;
        var isLocation = location.HasValue;
        state = EvaluateExperimentalPacket(actionId, isLocation);
        experimentalLastPacketState = state;
        if (state != PvpPacketState.Ready) return false;
        try
        {
            TryExperimentalOpcodes(isLocation, out var opcode);
            var player = Plugin.ObjectTable.LocalPlayer!;
            var normalizedTarget = targetId == 0 ? PvpPacketRules.NoTargetId : targetId;
            Vector3? targetPosition = null;
            if (!isLocation && normalizedTarget != PvpPacketRules.NoTargetId && targetId != player.GameObjectId && targetId <= uint.MaxValue &&
                Plugin.ObjectTable.SearchById((uint)targetId) is { } target) targetPosition = target.Position;
            var rotation = PvpPacketRules.ResolveRotation(player.Position, player.Rotation, normalizedTarget,
                isLocation ? location : targetPosition);
            var manager = ActionManager.Instance();
            var sequence = PvpPacketRules.NextSequence(manager == null ? (ushort)0 : manager->LastUsedActionSequence);
            var packet = new ExperimentalPacketBuffer();
            byte* ptr = packet.Data;
            var span = new Span<byte>(ptr, (int)PvpPacketRules.MaximumLengthOverride);
            PvpPacketRules.BuildActionPacket(span, opcode, actionId, normalizedTarget, rotation, isLocation,
                location ?? default, sequence, cfg.PacketLengthOverride);
            var sample = PvpPacketRules.ParseSample(span, isLocation, opcode);
            GamePacketManager.Instance().SendPackt(packet);
            experimentalPacketHistory.RecordSynthetic(sample);
            cfg.LastActionId = actionId;
            cfg.LastTargetId = normalizedTarget;
            experimentalPacketError = "";
            return true;
        }
        catch (Exception ex)
        {
            experimentalPacketError = ex.GetType().Name;
            experimentalLastPacketState = state = PvpPacketState.NetworkUnready;
            Plugin.Log.Warning(ex, "PvP forged action packet failed; the action was not considered submitted.");
            return false;
        }
    }

    private bool TrySendExperimentalAutomated(uint actionId, ulong targetId, Vector3? location, out bool sent)
    {
        sent = false;
        var cfg = Config.Experimental.Packet;
        if (!cfg.Enabled || !cfg.UseForAutomation || ExperimentalBlocked) return false;
        if (!SendExperimentalPacket(actionId, targetId, location, out _)) return false;
        sent = true;
        return true;
    }

    private void HandleExperimentalPacketCommand(string[] words)
    {
        if (words.Length is < 2 or > 3 || !uint.TryParse(words[1], out var actionId) || actionId == 0)
        {
            Print("用法 /ktb pvp packet <动作ID> [目标ID|self]。省略目标时使用当前目标或按无目标发出。");
            return;
        }
        var player = Plugin.ObjectTable.LocalPlayer;
        ulong targetId;
        var noCurrent = false;
        if (words.Length == 3 && words[2].Equals("self", StringComparison.OrdinalIgnoreCase))
        {
            if (player is not { Address: not 0 }) { Print("当前没有可用角色，无法按 self 发包。"); return; }
            targetId = player.GameObjectId;
        }
        else if (words.Length == 3 && ulong.TryParse(words[2], out var explicitTarget))
            targetId = explicitTarget == 0 ? PvpPacketRules.NoTargetId : explicitTarget;
        else if (words.Length == 2)
        {
            if (Plugin.Targets.Target is { Address: not 0 } current) targetId = current.GameObjectId;
            else { targetId = PvpPacketRules.NoTargetId; noCurrent = true; }
        }
        else { Print("目标须为数字 ID 或 self。"); return; }
        if (!SendExperimentalPacket(actionId, targetId, null, out var state))
        {
            Print(StateText(state) + (experimentalPacketError.Length > 0 ? $"（{experimentalPacketError}）" : ""));
            return;
        }
        Plugin.Config.Save();
        Print("测试包已发出（仅代表已交给网络层，不代表服务器接受）。");
        if (noCurrent) Print("当前没有选中目标，本次按无目标发出；需要指定自身时加 self。");
    }

    private static string StateText(PvpPacketState state) => state switch
    {
        PvpPacketState.Ready => "可发包",
        PvpPacketState.InvalidAction => "动作 ID 无效或不是 PvP 技能",
        PvpPacketState.Blacklisted => "该技能在发包黑名单中，已回退游戏原生释放链路",
        PvpPacketState.Disabled => "发包模块未启用或已暂停",
        PvpPacketState.NotInGame => "未进入可用区域（未登录、切图或区域未加载）",
        PvpPacketState.OpcodeMissing => "UseAction opcode 未扫描到，发包会被静默丢弃",
        PvpPacketState.NetworkUnready => "网络模块未初始化或发包失败",
        _ => "未知状态",
    };
}
