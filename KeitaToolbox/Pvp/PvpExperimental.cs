using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.Numerics;
using Newtonsoft.Json;

namespace KeitaToolbox;

[Serializable]
public sealed class PvpExperimentalSettings
{
    public PvpDancerAssistSettings Dancer = new();
    public bool DragoonSpeed, SpeedEnabled;
    public float DragoonMultiplier = 1.1f, SpeedFactor = 1.1f;
    public bool MoveForbiddenBypass, NoFall, IgnoreTargetBlocked, HideEnemyTarget;
    public PvpDashSettings Dash = new();
    public PvpHitboxSettings Hitbox = new();
    public PvpPacketSettings Packet = new();
    public PvpZoneCaptureSettings ZoneCapture = new();

    internal bool Active => Dancer.Enabled || DragoonSpeed || SpeedEnabled || MoveForbiddenBypass || NoFall ||
                            IgnoreTargetBlocked || HideEnemyTarget || Dash.Active || Hitbox.Enabled ||
                            Packet.Enabled || ZoneCapture.Enabled;

    internal void Normalize()
    {
        Dancer ??= new();
        Dash ??= new();
        Hitbox ??= new();
        Packet ??= new();
        ZoneCapture ??= new();
        Dancer.TargetDistanceMeters = PvpSettings.Clamp(Dancer.TargetDistanceMeters, 0.1f, 5, 0.1f);
        DragoonMultiplier = PvpSettings.Clamp(DragoonMultiplier, 1, 3, 1.1f);
        SpeedFactor = PvpSettings.Clamp(SpeedFactor, 1, 3, 1.1f);
        Dash.Normalize();
        Hitbox.Normalize();
        Packet.Normalize();
    }
}

[Serializable]
public sealed class PvpDancerAssistSettings
{
    public bool Enabled;
    public float TargetDistanceMeters = 0.1f;
}

[Serializable]
public sealed class PvpDashSettings
{
    public const uint RegressPvP = 29551, RetrogradePvP = 41507, RegressPvE = 24403, BetweenTheLines = 7419;
    public bool Enabled, EnableAllActions, GlobalRangeBypass;
    public bool IgnoreBeaconWalls = true, UnlockUsability = true;
    [JsonProperty(ObjectCreationHandling = ObjectCreationHandling.Replace)]
    public HashSet<uint> Actions = [RegressPvP, RetrogradePvP, RegressPvE, BetweenTheLines];

    internal bool Active => Enabled && (GlobalRangeBypass || EnableAllActions || Actions.Count > 0);

    internal void Normalize()
    {
        Actions ??= [];
        Actions.Remove(0);
    }
}

[Serializable]
public sealed class PvpHitboxSettings
{
    public bool Enabled, OnlyInPvP, OnlyEnemies;
    public float HitboxAdjust;

    internal void Normalize() => HitboxAdjust = PvpHitboxRules.NormalizeAdjust(HitboxAdjust);
}

[Serializable]
public sealed class PvpPacketSettings
{
    public bool Enabled, UseForAutomation, CaptureRealPackets = true, UseCurrentTarget = true;
    public uint PacketLengthOverride, LastActionId;
    public ulong LastTargetId;
    [JsonProperty(ObjectCreationHandling = ObjectCreationHandling.Replace)]
    public HashSet<uint> Blacklist = [];

    internal void Normalize()
    {
        if (PacketLengthOverride > PvpPacketRules.MaximumLengthOverride) PacketLengthOverride = PvpPacketRules.MaximumLengthOverride;
        Blacklist ??= [];
        Blacklist.Remove(0);
    }
}

[Serializable]
public sealed class PvpZoneCaptureSettings
{
    public bool Enabled, AllTerritories;
}

internal enum PvpPacketState
{
    Ready, InvalidAction, Blacklisted, Disabled, NotInGame, OpcodeMissing, NetworkUnready, InvalidLength,
}

internal readonly record struct PvpPacketSample(bool IsLocation, int Opcode, uint LengthField,
    uint DwordAt0x20, uint DwordAt0x24, ushort WordAt0x26, ushort WordAt0x28, ulong QwordAt0x30, string Hex)
{
    internal string Kind => IsLocation ? "UseActionLocation" : "UseAction";
}

internal static class PvpHitboxRules
{
    internal const float MinimumAdjust = 0, MaximumAdjust = 5, DefaultAdjust = 0;

    internal static float NormalizeAdjust(float value) =>
        float.IsFinite(value) ? Math.Clamp(value, MinimumAdjust, MaximumAdjust) : DefaultAdjust;

    internal static bool IsScopeEligible(bool onlyInPvP, bool isPvP, bool onlyEnemies, bool? isOpponent) =>
        (!onlyInPvP || isPvP) && (!onlyEnemies || isOpponent == true);

    internal static bool ShouldApply(bool gateActive, nint objectAddress, nint currentTargetAddress, float normalizedAdjust) =>
        gateActive && objectAddress != 0 && objectAddress == currentTargetAddress && normalizedAdjust > 0;

    internal static float ComputeRadius(float originalRadius, bool gateActive, nint objectAddress, nint currentTargetAddress, float rawAdjust)
    {
        var adjust = NormalizeAdjust(rawAdjust);
        return ShouldApply(gateActive, objectAddress, currentTargetAddress, adjust) ? originalRadius + adjust : originalRadius;
    }
}

internal static class PvpExperimentalPolicy
{
    internal static float SelectSpeedMultiplier(bool globalEnabled, float globalValue, bool dragoonEnabled,
        bool isDragoon, bool hasSkyHigh, float dragoonValue)
    {
        var selected = 1f;
        if (globalEnabled) selected = MathF.Max(selected, PvpSettings.Clamp(globalValue, 1, 3, 1.1f));
        if (dragoonEnabled && isDragoon && hasSkyHigh)
            selected = MathF.Max(selected, PvpSettings.Clamp(dragoonValue, 1, 3, 1.1f));
        return selected;
    }

    internal static bool IsManagedDashAction(uint actionId, bool affectsPosition, PvpDashSettings settings) =>
        settings.Actions.Contains(actionId) || settings.EnableAllActions && affectsPosition;

    internal static uint ResolveRangeAndLos(uint original, uint actionId, bool affectsPosition, PvpDashSettings settings) =>
        settings.GlobalRangeBypass || IsManagedDashAction(actionId, affectsPosition, settings) ? 0 : original;

    internal static long ResolveRequirements(long original, uint actionId, bool affectsPosition, PvpDashSettings settings) =>
        settings.UnlockUsability && IsManagedDashAction(actionId, affectsPosition, settings) ? 0 : original;

    internal static bool BeaconWallsVisible(bool original, PvpDashSettings settings) =>
        settings.Enabled && settings.IgnoreBeaconWalls || original;

    internal static bool IsDancerLimitBreak(uint job, uint actionId) => job == 38 && actionId == 29432;
}

internal static class PvpDancerPulseRules
{
    internal const int MaximumWindowMs = 2000, NoProgressTimeoutMs = 250;
    internal const float DefaultTargetDistance = 0.1f, MinimumTargetDistance = 0.1f, MaximumTargetDistance = 5;

    internal static float ForwardProgress(Vector3 origin, Vector3 forward, Vector3 position)
    {
        var offset = position - origin;
        return offset.X * forward.X + offset.Z * forward.Z;
    }

    internal static float HorizontalDistance(Vector3 origin, Vector3 position)
    {
        var dx = position.X - origin.X;
        var dz = position.Z - origin.Z;
        return MathF.Sqrt(dx * dx + dz * dz);
    }

    internal static string? StopReason(float furthestForward, float targetDistance, long startedAt,
        long lastProgressAt, long now)
    {
        if (!float.IsFinite(furthestForward) || !float.IsFinite(targetDistance) || now < startedAt ||
            lastProgressAt < startedAt || lastProgressAt > now) return "InvalidData";
        if (furthestForward >= targetDistance - 0.0001f) return "DistanceReached";
        if (now - lastProgressAt >= NoProgressTimeoutMs) return "NoProgress";
        if (now - startedAt >= MaximumWindowMs) return "TimedOut";
        return null;
    }
}

internal static class PvpPacketRules
{
    internal const int SampleBytes = 56, ZoneHeaderBytes = 32, ZoneDumpBytes = 64;
    internal const uint DefaultDeclaredLength = 48, MinimumLengthOverride = 48, MaximumLengthOverride = 1024, NoTargetId = 0xE0000000;
    internal const int DeclaredLengthOffset = 8, ActionIdOffset = 32,
        SequenceOffset = 38, RotationOffset = 40, TargetOffset = 48;
    private const byte ActionKind = 1;

    internal static ushort NextSequence(ushort lastUsed) => unchecked((ushort)(lastUsed + 1));

    internal static float ResolveRotation(Vector3 playerPosition, float playerRotation, ulong targetId, Vector3? targetPosition,
        bool isLocation = false)
    {
        if (!isLocation && targetId is 0 or NoTargetId || !targetPosition.HasValue) return playerRotation;
        var dx = targetPosition.Value.X - playerPosition.X;
        var dz = targetPosition.Value.Z - playerPosition.Z;
        return dx * dx + dz * dz > 0.0001f ? MathF.Atan2(dx, dz) : playerRotation;
    }

    internal static ushort EncodeRotation(float rotation) => (ushort)Math.Clamp((rotation + MathF.PI) * 10430.22f, 0f, 65535f);

    internal static bool IsSafeLength(uint lengthOverride) =>
        lengthOverride is 0 or >= MinimumLengthOverride and <= MaximumLengthOverride;

    internal static uint ResolveDeclaredLength(uint lengthOverride)
    {
        if (lengthOverride is > 0 and < MinimumLengthOverride) throw new ArgumentOutOfRangeException(nameof(lengthOverride));
        return lengthOverride == 0 ? DefaultDeclaredLength : Math.Min(lengthOverride, MaximumLengthOverride);
    }

    internal static int ResolveZoneDumpLength(uint declaredLength) =>
        (int)Math.Clamp(declaredLength, ZoneHeaderBytes, ZoneDumpBytes);

    internal static void BuildActionPacket(Span<byte> destination, int opcode, uint actionId, ulong targetId,
        float rotation, bool location, Vector3 point, ushort sequence, uint lengthOverride)
    {
        if (destination.Length < SampleBytes) throw new ArgumentException("Packet buffer is too small.", nameof(destination));
        destination.Clear();
        BinaryPrimitives.WriteInt32LittleEndian(destination[0..], opcode);
        BinaryPrimitives.WriteUInt32LittleEndian(destination[DeclaredLengthOffset..], ResolveDeclaredLength(lengthOverride));
        BinaryPrimitives.WriteUInt32LittleEndian(destination[ActionIdOffset..], actionId);
        destination[37] = ActionKind;
        BinaryPrimitives.WriteUInt16LittleEndian(destination[SequenceOffset..], sequence);
        var encoded = EncodeRotation(rotation);
        BinaryPrimitives.WriteUInt16LittleEndian(destination[RotationOffset..], encoded);
        if (location)
        {
            BinaryPrimitives.WriteUInt32LittleEndian(destination[44..], BitConverter.SingleToUInt32Bits(point.X));
            BinaryPrimitives.WriteUInt32LittleEndian(destination[48..], BitConverter.SingleToUInt32Bits(point.Y));
            BinaryPrimitives.WriteUInt32LittleEndian(destination[52..], BitConverter.SingleToUInt32Bits(point.Z));
        }
        else
        {
            BinaryPrimitives.WriteUInt16LittleEndian(destination[42..], encoded);
            BinaryPrimitives.WriteUInt64LittleEndian(destination[TargetOffset..], targetId == 0 ? NoTargetId : targetId);
        }
    }

    internal static PvpPacketSample ParseSample(ReadOnlySpan<byte> packet, bool isLocation, int opcode)
    {
        Span<byte> bytes = stackalloc byte[SampleBytes];
        bytes.Clear();
        packet[..Math.Min(packet.Length, SampleBytes)].CopyTo(bytes);
        return new(isLocation, opcode, BinaryPrimitives.ReadUInt32LittleEndian(bytes[DeclaredLengthOffset..]),
            BinaryPrimitives.ReadUInt32LittleEndian(bytes[0x20..]), BinaryPrimitives.ReadUInt32LittleEndian(bytes[0x24..]),
            BinaryPrimitives.ReadUInt16LittleEndian(bytes[0x26..]), BinaryPrimitives.ReadUInt16LittleEndian(bytes[0x28..]),
            BinaryPrimitives.ReadUInt64LittleEndian(bytes[0x30..]), Convert.ToHexString(bytes));
    }

    internal static PvpPacketState Evaluate(bool enabled, bool inGame, bool validAction, bool blacklisted,
        int opcode, bool networkReady)
    {
        if (!enabled) return PvpPacketState.Disabled;
        if (!validAction) return PvpPacketState.InvalidAction;
        if (blacklisted) return PvpPacketState.Blacklisted;
        if (!inGame) return PvpPacketState.NotInGame;
        if (opcode <= 0) return PvpPacketState.OpcodeMissing;
        if (!networkReady) return PvpPacketState.NetworkUnready;
        return PvpPacketState.Ready;
    }

    internal static ushort ReadZoneOpcode(ReadOnlySpan<byte> packet) =>
        packet.Length >= 2 ? BinaryPrimitives.ReadUInt16LittleEndian(packet[..2]) : (ushort)0;

    internal static string FormatZoneLine(DateTime timestamp, uint territory, int opcode, ReadOnlySpan<byte> packet,
        uint argument3, uint argument4, bool prioritized)
    {
        var count = Math.Min(packet.Length, ZoneDumpBytes);
        return $"{timestamp:yyyy-MM-dd HH:mm:ss.fff}|{territory}|0x{opcode:X4}|0x{argument3:X8},0x{argument4:X8},{prioritized}|{Convert.ToHexString(packet[..count])}";
    }
}

internal sealed class PvpPacketHistory
{
    private readonly object sync = new();
    private PvpPacketSample? lastReal, lastSynthetic;
    private int realCount, syntheticCount;

    internal void RecordReal(PvpPacketSample sample)
    {
        lock (sync) { lastReal = sample; if (realCount < int.MaxValue) realCount++; }
    }

    internal void RecordSynthetic(PvpPacketSample sample)
    {
        lock (sync) { lastSynthetic = sample; if (syntheticCount < int.MaxValue) syntheticCount++; }
    }

    internal (PvpPacketSample? Real, PvpPacketSample? Synthetic, int RealCount, int SyntheticCount) Snapshot()
    {
        lock (sync) return (lastReal, lastSynthetic, realCount, syntheticCount);
    }

    internal void Reset()
    {
        lock (sync) { lastReal = lastSynthetic = null; realCount = syntheticCount = 0; }
    }
}

internal sealed class PvpPacketSequencer
{
    private bool initialized;
    private ushort lastSent;

    internal ushort Next(ushort gameLastUsed)
    {
        var baseline = gameLastUsed;
        if (initialized && unchecked((short)(gameLastUsed - lastSent)) <= 0) baseline = lastSent;
        lastSent = PvpPacketRules.NextSequence(baseline);
        initialized = true;
        return lastSent;
    }

    internal void Reset()
    {
        initialized = false;
        lastSent = 0;
    }
}

internal sealed class PvpPacketSubmitGate
{
    internal const int AnimationLockMs = 600, DefaultInFlightMs = 1000;
    private long animationLockUntil;
    private readonly Dictionary<uint, long> inFlight = [];

    internal bool IsAnimationLocked(long now) => now < animationLockUntil;

    internal bool IsActionInFlight(uint actionId, long now)
    {
        if (!inFlight.TryGetValue(actionId, out var until)) return false;
        if (now < until) return true;
        inFlight.Remove(actionId);
        return false;
    }

    internal void RecordSubmitted(uint actionId, long now, int inFlightMs = DefaultInFlightMs)
    {
        animationLockUntil = Math.Max(animationLockUntil, now + AnimationLockMs);
        inFlight[actionId] = now + Math.Clamp(inFlightMs, AnimationLockMs, 2000);
        if (inFlight.Count > 32) Prune(now);
    }

    internal void ConfirmAction(uint actionId) => inFlight.Remove(actionId);

    internal void Reset()
    {
        animationLockUntil = 0;
        inFlight.Clear();
    }

    private void Prune(long now)
    {
        foreach (var key in new List<uint>(inFlight.Keys))
            if (inFlight[key] <= now) inFlight.Remove(key);
    }
}
