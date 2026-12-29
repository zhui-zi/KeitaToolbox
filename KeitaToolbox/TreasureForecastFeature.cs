using System;
using System.Collections.Generic;
using System.Numerics;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using Dalamud.Bindings.ImGui;
using Dalamud.Hooking;
using Dalamud.Interface.ImGuiNotification;
using FFXIVClientStructs.FFXIV.Client.Game.InstanceContent;
using FFXIVClientStructs.FFXIV.Client.Network;
using FFXIVClientStructs.FFXIV.Client.System.String;
using FFXIVClientStructs.FFXIV.Client.UI;
using FFXIVClientStructs.FFXIV.Client.UI.Shell;

namespace KeitaToolbox;

internal sealed unsafe class TreasureForecastFeature : IDisposable
{
    private const int MaxHistoryEntries = 30;
    private const int SapiSpeakFlagsAsyncAndPurge = 3; // SVSFlagsAsync (1) | SVSFPurgeBeforeSpeak (2)

    private delegate void OnReceivePacketDelegate(PacketDispatcher* dispatcher, uint targetId, nint packetPtr);
    private delegate void ApplyMapEffectDelegate(ContentDirector* director, uint index, ushort state, ushort timelineIndex);

    private readonly record struct ForecastHistoryEntry(
        DateTime Timestamp,
        TreasureForecastResult Result);

    private readonly object historyLock = new();
    private readonly List<ForecastHistoryEntry> history = [];
    private readonly object sapiLock = new();
    private readonly HypnoslotMapEffectTracker hypnoslotTracker = new();
    private readonly Hook<ApplyMapEffectDelegate>? mapEffectHook;
    private readonly Hook<OnReceivePacketDelegate>? receivePacketHook;

    private object? sapiVoice;
    private bool sapiUnavailable;
    private TreasureForecastResult? lastResult;
    private long lastEmittedAtMs;
    private int disposeState;

    public bool IsMapEffectHookActive => mapEffectHook is { IsEnabled: true };
    public bool IsReceivePacketHookActive => receivePacketHook is { IsEnabled: true };

    public TreasureForecastFeature()
    {
        try
        {
            var mapEffectAddress = (nint)ContentDirector.MemberFunctionPointers.ApplyMapEffect;
            if (mapEffectAddress != nint.Zero)
            {
                mapEffectHook = Plugin.Interop.HookFromAddress<ApplyMapEffectDelegate>(
                    mapEffectAddress,
                    ApplyMapEffectDetour);
                mapEffectHook.Enable();
            }
            else
            {
                Plugin.Log.Warning("[TreasureForecast] ContentDirector.ApplyMapEffect address is null.");
            }
        }
        catch (Exception ex)
        {
            Plugin.Log.Error(ex, "[TreasureForecast] Failed to hook ContentDirector.ApplyMapEffect.");
        }

        try
        {
            var receivePacketAddress = ResolveOnReceivePacketAddress();
            if (receivePacketAddress != nint.Zero)
            {
                receivePacketHook = Plugin.Interop.HookFromAddress<OnReceivePacketDelegate>(
                    receivePacketAddress,
                    OnReceivePacketDetour);
                receivePacketHook.Enable();
            }
            else
            {
                Plugin.Log.Warning("[TreasureForecast] OnReceivePacket address is null.");
            }
        }
        catch (Exception ex)
        {
            Plugin.Log.Error(ex, "[TreasureForecast] Failed to hook OnReceivePacket.");
        }

        Plugin.ClientState.TerritoryChanged += OnTerritoryChanged;
        Plugin.Log.Information(
            "[TreasureForecast] Initialized (ReceivePacket={ReceiveActive}, MapEffect={MapEffectActive}).",
            IsReceivePacketHookActive,
            IsMapEffectHookActive);
    }

    public void Dispose()
    {
        if (Interlocked.Exchange(ref disposeState, 1) != 0)
            return;

        Plugin.ClientState.TerritoryChanged -= OnTerritoryChanged;
        receivePacketHook?.Dispose();
        mapEffectHook?.Dispose();
        hypnoslotTracker.Reset();

        lock (sapiLock)
        {
            if (sapiVoice != null)
            {
                try
                {
                    if (OperatingSystem.IsWindows())
                        Marshal.ReleaseComObject(sapiVoice);
                }
                catch
                {
                    // Ignore COM cleanup errors during plugin unload.
                }
                finally
                {
                    sapiVoice = null;
                }
            }
        }

        Plugin.Log.Information("[TreasureForecast] Disposed.");
    }

    private void OnTerritoryChanged(uint _) => hypnoslotTracker.Reset();

    private static nint ResolveOnReceivePacketAddress()
    {
        var vtable = PacketDispatcher.StaticVirtualTablePointer;
        if (vtable != null && vtable->OnReceivePacket != null)
            return (nint)vtable->OnReceivePacket;

        return nint.Zero;
    }

    private void ApplyMapEffectDetour(
        ContentDirector* director,
        uint index,
        ushort state,
        ushort timelineIndex)
    {
        mapEffectHook!.Original(director, index, state, timelineIndex);

        if (disposeState != 0 || !Plugin.Config.Features.TreasureForecast)
            return;

        try
        {
            var settings = Plugin.Config.TreasureForecast;
            if (!settings.PredictHypnoslot)
                return;

            var territoryId = (ushort)Plugin.ClientState.TerritoryType;
            if (territoryId != TreasureForecastPolicy.HypnoslotTerritoryId)
                return;

            var flags = TreasureForecastPolicy.CombineMapEffectFlags(state, timelineIndex);
            if (settings.DebugLogging)
            {
                Plugin.Log.Information(
                    "[TreasureForecast] MapEffect index=0x{Index:X2} state=0x{State:X4} timeline=0x{Timeline:X4} flags=0x{Flags:X8}.",
                    index,
                    state,
                    timelineIndex,
                    flags);
            }

            if (hypnoslotTracker.TryProcess(index, flags, Environment.TickCount64, out var result))
                EmitResult(result, isTest: false);
        }
        catch (Exception ex)
        {
            Plugin.Log.Warning(ex, "[TreasureForecast] Failed to inspect MapEffect.");
        }
    }

    private void OnReceivePacketDetour(PacketDispatcher* dispatcher, uint targetId, nint packetPtr)
    {
        receivePacketHook!.Original(dispatcher, targetId, packetPtr);

        if (disposeState != 0 || packetPtr == nint.Zero || !Plugin.Config.Features.TreasureForecast)
            return;

        try
        {
            var settings = Plugin.Config.TreasureForecast;
            if (!settings.PredictGate && !settings.PredictWheel)
                return;

            var territoryId = (ushort)Plugin.ClientState.TerritoryType;
            if (settings.OnlyInTreasureTerritory && !TreasureForecastPolicy.IsTreasureTerritory(territoryId))
                return;

            var span = new ReadOnlySpan<byte>((void*)packetPtr, 80);
            if (TreasureForecastPolicy.TryParseRawPacket(
                    span,
                    territoryId,
                    settings.PredictGate,
                    settings.PredictWheel,
                    out var result))
            {
                if (settings.DebugLogging)
                {
                    Plugin.Log.Information(
                        "[TreasureForecast] Matched raw packet: {Kind} ({Dungeon}, round={Round}) hex={Hex}",
                        result.Kind,
                        result.DungeonName,
                        result.Round,
                        Convert.ToHexString(span));
                }

                EmitResult(result, isTest: false);
            }
        }
        catch (Exception ex)
        {
            Plugin.Log.Warning(ex, "[TreasureForecast] Failed to inspect raw network packet.");
        }
    }

    private void EmitResult(TreasureForecastResult result, bool isTest)
    {
        var nowMs = Environment.TickCount64;
        if (!isTest && !TreasureForecastPolicy.ShouldEmit(result, lastResult, nowMs, lastEmittedAtMs))
            return;

        if (!isTest)
        {
            lastResult = result;
            lastEmittedAtMs = nowMs;
        }

        lock (historyLock)
        {
            history.Insert(0, new ForecastHistoryEntry(DateTime.Now, result));
            if (history.Count > MaxHistoryEntries)
                history.RemoveRange(MaxHistoryEntries, history.Count - MaxHistoryEntries);
        }

        var settings = Plugin.Config.TreasureForecast;
        var localMessage = TreasureForecastPolicy.FormatLocalMessage(result);

        if (settings.SendToLocalChat)
            Plugin.Chat.Print(localMessage);

        if (settings.SendToPartyChat)
        {
            if (Plugin.PartyList.Length > 0)
            {
                var partyMessage = TreasureForecastPolicy.FormatPartyMessage(
                    result,
                    settings.PartyChatPrefix,
                    settings.PartyChatSoundEffect);
                if (!SendGameChatCommand($"/p {partyMessage}"))
                    Plugin.Log.Warning("[TreasureForecast] Failed to send party broadcast: {Message}", partyMessage);
            }
            else if (isTest)
            {
                Plugin.Chat.Print("[挖宝预测] 当前未在小队中，已跳过小队频道测试播报。");
            }
        }

        if (settings.ShowToast)
        {
            if (result.IsSuccess)
                Plugin.Toasts.ShowNormal(localMessage);
            else
                Plugin.Toasts.ShowError(localMessage);
        }

        if (settings.ShowNotification)
        {
            Plugin.Notifications.AddNotification(new Notification
            {
                Title = $"挖宝预测 · {result.DungeonName}",
                Content = result.Summary,
                Type = result.IsSuccess ? NotificationType.Success : NotificationType.Warning,
            });
        }

        if (settings.EnableTts)
            Speak(result.TtsText);
    }

    private void Speak(string text)
    {
        var normalized = TreasureForecastPolicy.SanitizeText(text);
        if (normalized.Length == 0)
            return;

        var settings = Plugin.Config.TreasureForecast;
        switch (settings.TtsMode)
        {
            case TreasureForecastTtsMode.Auto:
                if (IsEdgeTtsAvailable())
                    SendGameChatCommand($"/edgetts speak {normalized}");
                else
                    SpeakWithSystemSapi(normalized, settings.SapiVolume, settings.SapiRate);
                break;
            case TreasureForecastTtsMode.SystemSapi:
                SpeakWithSystemSapi(normalized, settings.SapiVolume, settings.SapiRate);
                break;
            case TreasureForecastTtsMode.EdgeTts:
                SendGameChatCommand($"/edgetts speak {normalized}");
                break;
            case TreasureForecastTtsMode.CustomCommand:
                var command = TreasureForecastPolicy.FormatCustomTtsCommand(settings.CustomTtsCommand, normalized);
                if (command.Length > 0)
                    SendGameChatCommand(command);
                break;
        }
    }

    private static bool IsEdgeTtsAvailable()
    {
        try
        {
            return Plugin.CommandManager.Commands.ContainsKey("/edgetts");
        }
        catch
        {
            return false;
        }
    }

    internal void SpeakAlert(string text)
    {
        if (IsEdgeTtsAvailable() && SendGameChatCommand($"/edgetts speak {text}"))
            return;
        SpeakWithSystemSapi(text, 100, 0);
    }

    private void SpeakWithSystemSapi(string text, int volume, int rate)
    {
        if (!OperatingSystem.IsWindows() || sapiUnavailable)
            return;

        var clampedVolume = Math.Clamp(volume, 0, 100);
        var clampedRate = Math.Clamp(rate, -10, 10);

        _ = Task.Run(() =>
        {
            if (disposeState != 0)
                return;

            lock (sapiLock)
            {
                if (disposeState != 0 || sapiUnavailable)
                    return;

                try
                {
                    if (sapiVoice == null)
                    {
                        var voiceType = Type.GetTypeFromProgID("SAPI.SpVoice");
                        if (voiceType == null)
                        {
                            sapiUnavailable = true;
                            Plugin.Log.Warning("[TreasureForecast] Windows SAPI.SpVoice COM type is unavailable.");
                            return;
                        }

                        sapiVoice = Activator.CreateInstance(voiceType);
                        if (sapiVoice == null)
                        {
                            sapiUnavailable = true;
                            return;
                        }
                    }

                    var type = sapiVoice.GetType();
                    type.InvokeMember("Volume", BindingFlags.SetProperty, null, sapiVoice, [clampedVolume]);
                    type.InvokeMember("Rate", BindingFlags.SetProperty, null, sapiVoice, [clampedRate]);
                    type.InvokeMember(
                        "Speak",
                        BindingFlags.InvokeMethod,
                        null,
                        sapiVoice,
                        [text, SapiSpeakFlagsAsyncAndPurge]);
                }
                catch (Exception ex)
                {
                    Plugin.Log.Warning(ex, "[TreasureForecast] Windows SAPI speech playback failed.");
                }
            }
        });
    }

    internal static bool SendGameChatCommand(string command, bool nativeOnly = false)
    {
        try
        {
            if (!nativeOnly && Plugin.CommandManager.ProcessCommand(command))
                return true;

            var shell = RaptureShellModule.Instance();
            var ui = UIModule.Instance();
            if (shell == null || ui == null)
                return false;

            var text = Utf8String.FromString(command);
            if (text == null)
                return false;

            try
            {
                shell->ExecuteCommandInner(text, ui);
                return true;
            }
            finally
            {
                text->Dtor(true);
            }
        }
        catch (Exception ex)
        {
            Plugin.Log.Error(ex, "Failed to submit game chat command.");
            return false;
        }
    }

    public void DrawSettings()
    {
        var settings = Plugin.Config.TreasureForecast;
        var scale = PluginUi.Scale;

        using var card = PluginUi.BeginFeatureCard(
            "duty.treasure_forecast",
            "挖宝选门 / 转盘结果预测",
            "宝物库选门、转盘与巡梦金库实时预测与语音播报",
            enabled: Plugin.Config.Features.TreasureForecast,
            defaultOpen: true);
        if (!card.IsOpen)
            return;

        Plugin.DrawFeatureToggle(
            "挖宝选门 / 转盘结果预测",
            Plugin.Config.Features.TreasureForecast,
            value => Plugin.Config.Features.TreasureForecast = value);
        Plugin.DrawHelp(
            "在宝物库选门、转盘或巡梦金库老虎机动画播放前，实时解析服务端下发的结果并播报。\n" +
            "支持：G8 水城、G10 运河/深层/神殿、G12 梦羽宝境/宝殿、G14 惊奇百宝城、G15 育体宝殿、G17 加加财富天坑、G18 巡梦金库（详细三格图案与变动）。");

        DrawHookStatus();

        PluginUi.DrawSectionHeader("预测项目");

        DrawCheckbox("选门结果预测（开门成功 / 退场）", settings.PredictGate, v => settings.PredictGate = v);
        DrawCheckbox("转盘结果预测（G10 / G12 / G15 魔物与退场）", settings.PredictWheel, v => settings.PredictWheel = v);
        DrawCheckbox("巡梦金库老虎机详细预测（G18 三格图案 / 变动）", settings.PredictHypnoslot, v => settings.PredictHypnoslot = v);
        DrawCheckbox("仅在已知宝物库地图内解析网络包", settings.OnlyInTreasureTerritory, v => settings.OnlyInTreasureTerritory = v);
        Plugin.DrawHelp("建议开启，可避免在非宝物库地图产生额外扫描开销。");

        PluginUi.DrawSectionHeader("播报方式");

        DrawCheckbox("本地聊天栏输出", settings.SendToLocalChat, v => settings.SendToLocalChat = v);
        DrawCheckbox("小队频道播报（/p）", settings.SendToPartyChat, v => settings.SendToPartyChat = v);
        Plugin.DrawHelp("开启后，在组队状态下会自动将预测结果发送到小队频道（单人时自动跳过）。");

        if (settings.SendToPartyChat)
        {
            ImGui.Indent();
            var prefix = settings.PartyChatPrefix;
            ImGui.SetNextItemWidth(220f * scale);
            if (ImGui.InputText("小队播报前缀", ref prefix, 32))
            {
                settings.PartyChatPrefix = prefix;
                Plugin.Config.Save();
            }

            var soundEffect = settings.PartyChatSoundEffect;
            var currentSoundLabel = soundEffect == 0 ? "无提示音" : $"<se.{soundEffect}>";
            ImGui.SetNextItemWidth(160f * scale);
            if (ImGui.BeginCombo("小队提示音", currentSoundLabel))
            {
                try
                {
                    for (var i = 0; i <= 16; i++)
                    {
                        var label = i == 0 ? "无提示音" : $"<se.{i}>";
                        if (ImGui.Selectable(label, soundEffect == i))
                        {
                            settings.PartyChatSoundEffect = i;
                            Plugin.Config.Save();
                        }
                    }
                }
                finally
                {
                    ImGui.EndCombo();
                }
            }

            var sample = TreasureForecastPolicy.CreateHypnoslotRollResult(
                HypnoslotSymbol.TripleDiamond,
                HypnoslotSymbol.Chest,
                HypnoslotSymbol.TripleDiamond);
            Plugin.DrawDisabledWrapped(
                $"小队预览：/p {TreasureForecastPolicy.FormatPartyMessage(sample, settings.PartyChatPrefix, settings.PartyChatSoundEffect)}");
            ImGui.Unindent();
        }

        DrawCheckbox("游戏浮窗提示（Toast）", settings.ShowToast, v => settings.ShowToast = v);
        DrawCheckbox("Dalamud 通知提醒", settings.ShowNotification, v => settings.ShowNotification = v);

        PluginUi.DrawSectionHeader("TTS 语音播报");

        DrawCheckbox("启用 TTS 语音播报", settings.EnableTts, v => settings.EnableTts = v);

        if (settings.EnableTts)
        {
            ImGui.Indent();
            var mode = settings.TtsMode;
            ImGui.SetNextItemWidth(300f * scale);
            if (ImGui.BeginCombo("语音引擎", GetTtsModeLabel(mode)))
            {
                try
                {
                    foreach (var candidate in Enum.GetValues<TreasureForecastTtsMode>())
                    {
                        if (ImGui.Selectable(GetTtsModeLabel(candidate), candidate == mode))
                        {
                            settings.TtsMode = candidate;
                            Plugin.Config.Save();
                        }
                    }
                }
                finally
                {
                    ImGui.EndCombo();
                }
            }

            if (mode == TreasureForecastTtsMode.Auto)
            {
                var edgeDetected = IsEdgeTtsAvailable();
                Plugin.DrawDisabledWrapped(
                    edgeDetected
                        ? "当前状态：已检测到 /edgetts 命令，自动模式将使用 EdgeTTS 播报。"
                        : "当前状态：未检测到 /edgetts 命令，自动模式将使用 Windows 系统语音（SAPI）播报。");
            }

            if (mode is TreasureForecastTtsMode.Auto or TreasureForecastTtsMode.SystemSapi)
            {
                var volume = settings.SapiVolume;
                ImGui.SetNextItemWidth(220f * scale);
                if (ImGui.SliderInt("系统语音音量", ref volume, 0, 100))
                {
                    settings.SapiVolume = Math.Clamp(volume, 0, 100);
                    Plugin.Config.Save();
                }

                var rate = settings.SapiRate;
                ImGui.SetNextItemWidth(220f * scale);
                if (ImGui.SliderInt("系统语音语速", ref rate, -10, 10))
                {
                    settings.SapiRate = Math.Clamp(rate, -10, 10);
                    Plugin.Config.Save();
                }
            }

            if (mode == TreasureForecastTtsMode.CustomCommand)
            {
                var customCommand = settings.CustomTtsCommand;
                ImGui.SetNextItemWidth(300f * scale);
                if (ImGui.InputText("自定义命令模板", ref customCommand, 128))
                {
                    settings.CustomTtsCommand = customCommand;
                    Plugin.Config.Save();
                }
                Plugin.DrawHelp("使用 {text} 作为播报文本占位符，例如：/edgetts speak {text} 或 /tts {text}。");
            }

            ImGui.Unindent();
        }

        PluginUi.DrawSectionHeader("测试与诊断");
        if (ImGui.Button("测试巡梦金库播报"))
        {
            var sample = TreasureForecastPolicy.CreateHypnoslotRollResult(
                HypnoslotSymbol.TripleDiamond,
                HypnoslotSymbol.Chest,
                HypnoslotSymbol.TripleDiamond);
            EmitResult(sample, isTest: true);
        }

        ImGui.SameLine();
        if (ImGui.Button("测试选门播报"))
        {
            var sample = TreasureForecastPolicy.CreateGateResult("G17 加加财富天坑", 3, true);
            EmitResult(sample, isTest: true);
        }

        ImGui.SameLine();
        if (ImGui.Button("仅测试语音"))
            Speak("三钻，宝箱，三钻");

        ImGui.SameLine();
        if (ImGui.Button("清空记录"))
        {
            lock (historyLock)
                history.Clear();
        }

        DrawCheckbox("记录调试日志", settings.DebugLogging, v => settings.DebugLogging = v);

        PluginUi.DrawSectionHeader("最近预测记录");
        DrawHistoryList();
    }

    private void DrawHookStatus()
    {
        var receiveOk = IsReceivePacketHookActive;
        var mapEffectOk = IsMapEffectHookActive;
        var tone = receiveOk && mapEffectOk ? StatusTone.Success : StatusTone.Warning;
        var status = receiveOk && mapEffectOk
            ? "网络监听状态：正常（选门 / 转盘 / 巡梦金库已就绪）"
            : $"网络监听状态：部分就绪（选门/转盘={(receiveOk ? "正常" : "不可用")}，巡梦金库={(mapEffectOk ? "正常" : "不可用")}）";
        PluginUi.DrawStatusBanner(tone, status);
    }

    private void DrawHistoryList()
    {
        List<ForecastHistoryEntry> snapshot;
        lock (historyLock)
            snapshot = [.. history];

        if (snapshot.Count == 0)
        {
            Plugin.DrawDisabledWrapped("暂无预测记录。进入宝物库触发选门、转盘或巡梦金库老虎机后将显示在此处。");
            return;
        }

        if (!ImGui.BeginChild("TreasureForecastHistory", new Vector2(-PluginUi.CurrentRightInset, 175f * PluginUi.Scale), true))
        {
            ImGui.EndChild();
            return;
        }

        try
        {
            foreach (var entry in snapshot)
            {
                var color = entry.Result.IsSuccess
                    ? PluginUi.SuccessColor
                    : PluginUi.DangerColor;
                ImGui.TextColored(
                    color,
                    $"[{entry.Timestamp:HH:mm:ss}] {entry.Result.DungeonName} - {entry.Result.Summary}");
            }
        }
        finally
        {
            ImGui.EndChild();
        }
    }

    private static void DrawCheckbox(string label, bool current, Action<bool> setter)
    {
        var value = current;
        if (!ImGui.Checkbox(label, ref value))
            return;

        setter(value);
        Plugin.Config.Save();
    }

    private static string GetTtsModeLabel(TreasureForecastTtsMode mode) => mode switch
    {
        TreasureForecastTtsMode.Auto => "自动（EdgeTTS 优先，无插件时用系统语音）",
        TreasureForecastTtsMode.SystemSapi => "Windows 系统语音（SAPI，无需插件）",
        TreasureForecastTtsMode.EdgeTts => "EdgeTTS 插件（/edgetts speak）",
        TreasureForecastTtsMode.CustomCommand => "自定义聊天命令",
        _ => mode.ToString(),
    };
}
