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

    private static int ExperimentalOpcode(bool location)
    {
        try { return location ? UpstreamOpcode.UseActionLocationOpcode : UpstreamOpcode.UseActionOpcode; }
        catch (Exception) { return 0; }
    }

    private PvpPacketState EvaluateExperimentalPacket(uint actionId, bool location, out int opcode, bool checkAction = true)
    {
        var cfg = Config.Experimental.Packet;
        opcode = 0;
        if (ExperimentalBlocked) return PvpPacketState.Disabled;
        if (cfg.Enabled && !PvpPacketRules.IsSafeLength(cfg.PacketLengthOverride)) return PvpPacketState.InvalidLength;
        opcode = ExperimentalOpcode(location);
        return PvpPacketRules.Evaluate(cfg.Enabled, ExperimentalInGame(), !checkAction || ExperimentalActionValid(actionId),
            checkAction && cfg.Blacklist.Contains(actionId), opcode, ExperimentalNetworkReady());
    }

    private PvpPacketAttempt SendExperimentalPacket(uint actionId, ulong targetId, Vector3? location)
    {
        var cfg = Config.Experimental.Packet;
        var isLocation = location.HasValue;
        var state = EvaluateExperimentalPacket(actionId, isLocation, out var opcode);
        if (state != PvpPacketState.Ready) return new(state);
        var attempt = new PvpPacketAttempt(PvpPacketState.NetworkUnready);
        try
        {
            var manager = ActionManager.Instance();
            if (manager == null) return attempt;
            var sender = GamePacketManager.Instance();
            var player = Plugin.ObjectTable.LocalPlayer!;
            var normalizedTarget = targetId == 0 ? PvpPacketRules.NoTargetId : targetId;
            Vector3? targetPosition = null;
            if (!isLocation && normalizedTarget != PvpPacketRules.NoTargetId && normalizedTarget != player.GameObjectId &&
                Plugin.ObjectTable.SearchById(normalizedTarget) is { } target) targetPosition = target.Position;
            var rotation = PvpPacketRules.ResolveRotation(player.Position, player.Rotation, normalizedTarget,
                isLocation ? location : targetPosition, isLocation);
            PvpPacketSample sample = default;
            ExperimentalPacketBuffer Prepare(ushort sequence)
            {
                var packet = new ExperimentalPacketBuffer();
                byte* ptr = packet.Data;
                var span = new Span<byte>(ptr, (int)PvpPacketRules.MaximumLengthOverride);
                PvpPacketRules.BuildActionPacket(span, opcode, actionId, normalizedTarget, rotation, isLocation,
                    location ?? default, sequence, cfg.PacketLengthOverride);
                sample = PvpPacketRules.ParseSample(span, isLocation, opcode);
                return packet;
            }

            attempt = experimentalPacketSequencer.Dispatch(manager->LastUsedActionSequence, Prepare, sender.SendPackt);
            if (attempt.Error == null)
            {
                experimentalPacketHistory.RecordSynthetic(sample);
                cfg.LastActionId = actionId;
                cfg.LastTargetId = normalizedTarget;
            }
        }
        catch (Exception ex) { attempt = attempt with { Error = ex }; }
        experimentalPacketError = attempt.Error?.GetType().Name ?? "";
        if (attempt.Error != null) Plugin.Log.Warning(attempt.Error, "PvP packet error at stage {State}.", attempt.State);
        return attempt;
    }

    private bool AwaitExperimentalEffect(PvpActionSnapshot move, ulong targetId, Vector3? location)
    {
        var cfg = Config.Experimental.Packet;
        if (!cfg.Enabled || !cfg.UseForAutomation || ExperimentalBlocked || events is not { IsEnabled: true }) return false;
        var attempt = SendExperimentalPacket(move.Action, targetId, location);
        return experimentalPacketGate.TrackAttempt(attempt, move);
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
        var attempt = SendExperimentalPacket(actionId, targetId, null);
        Print(AttemptText(attempt));
        if (!attempt.Invoked) return;
        Plugin.Config.Save();
        if (noCurrent) Print("当前没有选中目标，本次未指定目标；需要指定自身时加 self。");
    }

    private static string AttemptText(PvpPacketAttempt attempt) =>
        StateText(attempt.State) + (attempt.Error is { } error ? $"（{error.GetType().Name}）" : "");

    private static string StateText(PvpPacketState state) => state switch
    {
        PvpPacketState.Ready => "可发包",
        PvpPacketState.InvalidLength => "长度设置过小或超出上限，已阻止发送",
        PvpPacketState.InvalidAction => "动作 ID 无效或不是 PvP 技能",
        PvpPacketState.Blacklisted => "该技能在发包黑名单中，自动化时使用原生释放",
        PvpPacketState.Disabled => "发包模块未启用或已暂停",
        PvpPacketState.NotInGame => "未进入可用区域（未登录、切图或区域未加载）",
        PvpPacketState.OpcodeMissing => "动作包编号不可用，未调用发包接口",
        PvpPacketState.NetworkUnready => "发包准备失败，未调用发包接口",
        PvpPacketState.Unconfirmed => "已调用发包接口，发送结果和技能生效情况尚未确认。",
        _ => "未知状态",
    };
}
