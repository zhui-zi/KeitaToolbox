using System;
using System.Buffers.Binary;
using System.IO;
using System.Numerics;
using System.Runtime.InteropServices;
using System.Text;
using Dalamud.Hooking;
using FFXIVClientStructs.FFXIV.Application.Network;
using FFXIVClientStructs.FFXIV.Client.Game;
using FFXIVClientStructs.FFXIV.Client.System.Framework;
using OmenTools.Info.Game.Packets.Abstractions;
using OmenTools.Info.Game.Packets.Upstream;
using OmenTools.OmenService;
using SheetAction = Lumina.Excel.Sheets.Action;

namespace KeitaToolbox;

internal sealed unsafe partial class PvpFeature
{
    private const long MaximumZoneCapturePackets = 200000;
    [return: MarshalAs(UnmanagedType.U1)]
    private delegate bool ExperimentalZoneSendPacketDelegate(ZoneClient* client, nint packet, uint a3, uint a4,
        [MarshalAs(UnmanagedType.U1)] bool priority);

    [StructLayout(LayoutKind.Explicit, Size = (int)PvpPacketRules.MaximumLengthOverride)]
    private struct ExperimentalPacketBuffer : IUpstreamPacket
    {
        [FieldOffset(0)]
        public fixed byte Data[(int)PvpPacketRules.MaximumLengthOverride];

        public readonly string Log() => "PvP forged action packet";

        public void Send() => GamePacketManager.Instance().SendPackt(this);
    }

    private readonly PvpPacketHistory experimentalPacketHistory = new();
    private readonly PvpPacketSequencer experimentalPacketSequencer = new();
    private readonly PvpPacketSubmitGate experimentalPacketGate = new();
    private PvpObservationSubscription? experimentalSamples, experimentalZoneFallback;
    private Hook<ExperimentalZoneSendPacketDelegate>? experimentalZoneHook;
    private bool experimentalZoneHookAttempted;
    private volatile bool experimentalZoneHookFailed;
    private volatile string experimentalPacketError = "";
    private Exception? reportedZoneFailure;
    private readonly PvpZoneLog experimentalZoneLog = CreateExperimentalZoneLog();

    private static string ZoneLogDirectory => Path.Combine(Plugin.PluginInterface.ConfigDirectory.FullName, "PvP", "PacketLogs");

    private static PvpZoneLog CreateExperimentalZoneLog()
    {
        var directory = ZoneLogDirectory;
        return new PvpZoneLog(fileName =>
        {
            Directory.CreateDirectory(directory);
            return new StreamWriter(new FileStream(Path.Combine(directory, fileName), FileMode.Append,
                FileAccess.Write, FileShare.Read), new UTF8Encoding(false)) { AutoFlush = true };
        }, MaximumZoneCapturePackets);
    }

    private static PvpObservationSubscription ObservePackets(GamePacketManager.PreSendPacketDelegate handler) =>
        new(() => GamePacketManager.Instance().RegPreSendPacket(handler), () => GamePacketManager.Instance().Unreg(handler));

    private void UpdateExperimentalPacketRuntime(long now, bool blocked, bool alive)
    {
        var cfg = Config.Experimental.Packet;
        SetExperimentalSampleCapture(!blocked && alive && cfg.Enabled && cfg.CaptureRealPackets, now);
        var zone = Config.Experimental.ZoneCapture;
        var territoryId = Plugin.ClientState.TerritoryType;
        var allowed = !blocked && (alive || experimentalZoneLog.Active) && (zone.AllTerritories || territoryId == 1359);
        var wantZone = experimentalZoneLog.Update(zone.Enabled, allowed, territoryId);
        if (wantZone) EnsureExperimentalZoneCapture();
        SetExperimentalZoneCaptureEnabled(wantZone, now);
        var failure = experimentalZoneLog.Snapshot().Failure;
        if (failure != null && failure != reportedZoneFailure)
            Plugin.Log.Error(failure, "Zone packet capture stopped after an error.");
        reportedZoneFailure = failure;
    }

    private void SetExperimentalSampleCapture(bool enabled, long now)
    {
        if (enabled) experimentalSamples ??= ObservePackets(OnExperimentalPacketPreSend);
        if (experimentalSamples?.Set(enabled, now) is { } error)
            Plugin.Log.Warning(error, "PvP sample observation could not change state.");
    }

    private void SuspendExperimentalPacketRuntime(long now)
    {
        experimentalZoneLog.Update(enabled: true, allowed: false, zone: 0);
        SetExperimentalSampleCapture(false, now);
        SetExperimentalZoneCaptureEnabled(false, now);
    }

    private void ResetExperimentalPacketState()
    {
        experimentalPacketSequencer.Reset();
        experimentalPacketGate.Reset();
    }

    private void ConfirmExperimentalPacketAction(uint actionId) =>
        experimentalPacketGate.ConfirmAction(actionId);

    private bool IsExperimentalPacketLocked(long now) =>
        experimentalPacketGate.IsAnimationLocked(now);

    private bool IsExperimentalPacketActionInFlight(uint actionId, long now) =>
        experimentalPacketGate.IsActionInFlight(actionId, now);

    private void DisposeExperimentalPacketRuntime()
    {
        experimentalZoneLog.Dispose();
        var now = Environment.TickCount64;
        if (experimentalSamples?.Set(false, now, force: true) is { } sampleError)
            Plugin.Log.Warning(sampleError, "PvP sample observation could not detach.");
        if (experimentalZoneFallback?.Set(false, now, force: true) is { } zoneError)
            Plugin.Log.Warning(zoneError, "Zone observation could not detach.");
        if (!experimentalZoneHookFailed) DisposeExperimentalHook(experimentalZoneHook);
        experimentalPacketHistory.Reset();
        ResetExperimentalPacketState();
    }

    private void EnsureExperimentalZoneCapture()
    {
        if (experimentalZoneHookAttempted) return;
        experimentalZoneHookAttempted = true;
        try
        {
            var address = (nint)ZoneClient.MemberFunctionPointers.SendPacket;
            if (address == 0) throw new InvalidOperationException("ZoneClient.SendPacket address unavailable.");
            experimentalZoneHook = Plugin.Interop.HookFromAddress<ExperimentalZoneSendPacketDelegate>(address, OnExperimentalZoneSendPacket);
        }
        catch (Exception ex)
        {
            experimentalZoneHookFailed = true;
            Plugin.Log.Warning(ex, "Direct zone packet observation unavailable.");
        }
    }

    private void SetExperimentalZoneCaptureEnabled(bool enabled, long now)
    {
        if (experimentalZoneHook != null && !experimentalZoneHookFailed)
        {
            try
            {
                if (enabled && !experimentalZoneHook.IsEnabled) experimentalZoneHook.Enable();
                else if (!enabled && experimentalZoneHook.IsEnabled) experimentalZoneHook.Disable();
            }
            catch (Exception ex)
            {
                experimentalZoneHookFailed = true;
                DisposeExperimentalHook(experimentalZoneHook);
                Plugin.Log.Warning(ex, "Direct zone packet observation could not change state.");
            }
        }
        var fallback = enabled && experimentalZoneHookFailed;
        if (fallback) experimentalZoneFallback ??= ObservePackets(OnExperimentalZoneFallbackPreSend);
        if (experimentalZoneFallback?.Set(fallback, now) is { } error)
            Plugin.Log.Warning(error, "Zone fallback observation could not change state.");
    }

    private bool OnExperimentalZoneSendPacket(ZoneClient* client, nint packet, uint a3, uint a4, bool priority)
    {
        var original = experimentalZoneHook!.OriginalDisposeSafe;
        if (!experimentalZoneHookFailed) CaptureExperimentalZonePacket(packet, a3, a4, priority, null);
        return original(client, packet, a3, a4, priority);
    }

    private void OnExperimentalZoneFallbackPreSend(ref bool isPrevented, int opcode, ref nint packet, ref bool isPrioritize)
    {
        if (experimentalZoneFallback is { Active: true })
            CaptureExperimentalZonePacket(packet, 0, 0, isPrioritize, opcode);
    }

    private void OnExperimentalPacketPreSend(ref bool isPrevented, int opcode, ref nint packet, ref bool isPrioritize)
    {
        try
        {
            if (experimentalSamples is not { Active: true } || packet == 0) return;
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

    private void CaptureExperimentalZonePacket(nint packet, uint a3, uint a4, bool priority, int? opcode)
    {
        if (packet == 0 || !experimentalZoneLog.Active) return;
        try
        {
            var header = new ReadOnlySpan<byte>((void*)packet, PvpPacketRules.ZoneHeaderBytes);
            var declared = BinaryPrimitives.ReadUInt32LittleEndian(header[PvpPacketRules.DeclaredLengthOffset..]);
            var dump = new ReadOnlySpan<byte>((void*)packet, PvpPacketRules.ResolveZoneDumpLength(declared));
            experimentalZoneLog.Record(dump, a3, a4, priority, opcode);
        }
        catch (Exception ex) { experimentalZoneLog.Fault(ex); }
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
        if (cfg.Enabled && !PvpPacketRules.IsSafeLength(cfg.PacketLengthOverride)) return PvpPacketState.InvalidLength;
        TryExperimentalOpcodes(location, out var opcode);
        return PvpPacketRules.Evaluate(cfg.Enabled, ExperimentalInGame(), !checkAction || ExperimentalActionValid(actionId),
            checkAction && cfg.Blacklist.Contains(actionId), opcode, ExperimentalNetworkReady());
    }

    private bool SendExperimentalPacket(uint actionId, ulong targetId, Vector3? location, out PvpPacketState state)
    {
        var cfg = Config.Experimental.Packet;
        var isLocation = location.HasValue;
        state = EvaluateExperimentalPacket(actionId, isLocation);
        if (state != PvpPacketState.Ready) return false;
        try
        {
            TryExperimentalOpcodes(isLocation, out var opcode);
            var player = Plugin.ObjectTable.LocalPlayer!;
            var normalizedTarget = targetId == 0 ? PvpPacketRules.NoTargetId : targetId;
            Vector3? targetPosition = null;
            if (!isLocation && normalizedTarget != PvpPacketRules.NoTargetId && normalizedTarget != player.GameObjectId &&
                Plugin.ObjectTable.SearchById(normalizedTarget) is { } target) targetPosition = target.Position;
            var rotation = PvpPacketRules.ResolveRotation(player.Position, player.Rotation, normalizedTarget,
                isLocation ? location : targetPosition, isLocation);
            var manager = ActionManager.Instance();
            var sequence = experimentalPacketSequencer.Next(manager == null ? (ushort)0 : manager->LastUsedActionSequence);
            var packet = new ExperimentalPacketBuffer();
            byte* ptr = packet.Data;
            var span = new Span<byte>(ptr, (int)PvpPacketRules.MaximumLengthOverride);
            PvpPacketRules.BuildActionPacket(span, opcode, actionId, normalizedTarget, rotation, isLocation,
                location ?? default, sequence, cfg.PacketLengthOverride);
            var sample = PvpPacketRules.ParseSample(span, isLocation, opcode);
            GamePacketManager.Instance().SendPackt(packet);
            if (manager != null) manager->LastUsedActionSequence = sequence;
            experimentalPacketHistory.RecordSynthetic(sample);
            cfg.LastActionId = actionId;
            cfg.LastTargetId = normalizedTarget;
            experimentalPacketError = "";
            return true;
        }
        catch (Exception ex)
        {
            experimentalPacketError = ex.GetType().Name;
            state = PvpPacketState.NetworkUnready;
            Plugin.Log.Warning(ex, "PvP forged action packet failed; the action was not considered submitted.");
            return false;
        }
    }

    private bool TrySendExperimentalAutomated(uint actionId, ulong targetId, Vector3? location, long now, out bool sent)
    {
        sent = false;
        var cfg = Config.Experimental.Packet;
        if (!cfg.Enabled || !cfg.UseForAutomation || ExperimentalBlocked) return false;
        if (experimentalPacketGate.IsAnimationLocked(now) || experimentalPacketGate.IsActionInFlight(actionId, now))
            return true;
        if (!SendExperimentalPacket(actionId, targetId, location, out _)) return false;
        experimentalPacketGate.RecordSubmitted(actionId, now);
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
        PvpPacketState.InvalidLength => "长度设置过小或超出上限，已阻止发送",
        PvpPacketState.InvalidAction => "动作 ID 无效或不是 PvP 技能",
        PvpPacketState.Blacklisted => "该技能在发包黑名单中，已回退游戏原生释放链路",
        PvpPacketState.Disabled => "发包模块未启用或已暂停",
        PvpPacketState.NotInGame => "未进入可用区域（未登录、切图或区域未加载）",
        PvpPacketState.OpcodeMissing => "UseAction opcode 未扫描到，发包会被静默丢弃",
        PvpPacketState.NetworkUnready => "网络模块未初始化或发包失败",
        _ => "未知状态",
    };
}
