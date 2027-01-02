using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace KeitaToolbox;

internal sealed class PvpPluginConflicts
{
    private string[] pendingIds = [];
    internal (string Id, string Name)[] Detected { get; private set; } = [];
    internal string Names { get; private set; } = "";
    internal string PendingNames { get; private set; } = "";
    internal bool IgnoreOnce;
    internal bool HasConflict => pendingIds.Length != 0 && !IgnoreOnce;
    internal PvpAvailability Access { get; private set; }

    private static bool IsPvpAuto(string id) => string.Equals(id, "FFXIVPVPAuto", StringComparison.OrdinalIgnoreCase);
    internal static bool CanIgnore(string id) => id is "PvpAutoLb" or "PvPSolver" or "RotationSolver" or "RotationSolverReborn";
    internal static bool IsKnown(string id) => IsPvpAuto(id) || CanIgnore(id);

    internal void Update(IEnumerable<(string Id, string Name)> loaded, IReadOnlySet<string>? ignoredIds = null)
    {
        var known = loaded.Where(p => IsKnown(p.Id)).ToArray();
        var access = new PvpAvailability(known.Any(p => IsPvpAuto(p.Id)));
        if (Access != access) IgnoreOnce = false;
        Access = access;
        Detected = known.Where(p => CanIgnore(p.Id)).DistinctBy(p => p.Id)
            .OrderBy(p => p.Id, StringComparer.Ordinal)
            .Select(p => (p.Id, string.IsNullOrWhiteSpace(p.Name) ? p.Id : p.Name)).ToArray();
        Names = string.Join("、", Detected.Select(p => p.Name));
        ApplyIgnores(ignoredIds);
    }

    internal void ApplyIgnores(IReadOnlySet<string>? ignoredIds)
    {
        var pending = Detected.Where(p => ignoredIds?.Contains(p.Id) != true).ToArray();
        var current = pending.Select(p => p.Id).ToArray();
        if (!pendingIds.SequenceEqual(current)) IgnoreOnce = false;
        pendingIds = current;
        PendingNames = string.Join("、", pending.Select(p => p.Name));
    }

    internal void SetAlwaysIgnored(HashSet<string> ignoredIds, string id, bool enabled)
    {
        if (!CanIgnore(id)) return;
        var keepTemporary = enabled && IgnoreOnce;
        if (enabled) ignoredIds.Add(id);
        else ignoredIds.Remove(id);
        ApplyIgnores(ignoredIds);
        if (keepTemporary && pendingIds.Length != 0) IgnoreOnce = true;
    }
}

internal struct PvpRetry
{
    private long retryAt;
    internal readonly bool Due(long now) => now >= retryAt;
    internal void Failed(long now) => retryAt = now + 30000;
    internal void Reset() => retryAt = 0;
}

// Reconcile on the framework thread. A detached callback can still be in flight.
internal sealed class PvpObservationSubscription(Func<bool> register, Action unregister)
{
    private PvpRetry retry;
    private bool registered;
    private volatile bool active;
    internal bool Active => active;
    internal Exception? Failure { get; private set; }

    internal Exception? Set(bool wanted, long now, bool force = false)
    {
        active = wanted && registered;
        if (wanted == registered)
        {
            if (registered)
            {
                retry.Reset();
                Failure = null;
            }
            return null;
        }
        if (!force && !retry.Due(now)) return null;
        try
        {
            if (!wanted) unregister();
            else if (!register()) throw new InvalidOperationException("Observation callback registration failed.");
            active = registered = wanted;
            retry.Reset();
            Failure = null;
            return null;
        }
        catch (Exception ex)
        {
            retry.Failed(now);
            return Failure = ex;
        }
    }
}

internal static class PvpRuntimeSafety
{
    internal static bool CanObserve(bool accepted, bool submitting, bool frameworkThread, bool unloading) =>
        accepted && !submitting && frameworkThread && !unloading;

    internal static bool UniqueTextMatch(ReadOnlySpan<nint> matches, nint start, int size, int length) =>
        matches.Length == 1 && start > 0 && length > 0 && size >= length && start <= nint.MaxValue - (size - 1) &&
        matches[0] >= start && matches[0] - start <= size - length;
}

// Only the framework thread manages native subscriptions. Callbacks never hold this lock during a hook change.
internal sealed class PvpZoneLog(Func<string, TextWriter> open, long maximum) : IDisposable
{
    private readonly object sync = new();
    private TextWriter? writer;
    private string path = "";
    private long count;
    private Exception? failure;
    private volatile bool active;
    private uint territory;
    private bool disposed;

    internal bool Active => active;

    internal (string Path, long Count, Exception? Failure) Snapshot()
    {
        lock (sync) return (path, count, failure);
    }

    internal bool Update(bool enabled, bool allowed, uint zone)
    {
        lock (sync)
        {
            if (disposed) return false;
            if (!enabled) failure = null;
            territory = zone;
            active = enabled && allowed && zone != 0 && failure == null && count < maximum;
            if (!active) Close();
            return active;
        }
    }

    internal void Record(ReadOnlySpan<byte> bytes, uint a3, uint a4, bool priority, int? opcode)
    {
        lock (sync)
        {
            if (!active) return;
            try
            {
                var now = DateTime.Now;
                if (path.Length == 0)
                    path = $"zone-{now:yyyyMMdd-HHmmssfff}-{Environment.ProcessId}-{Guid.NewGuid():N}.log";
                writer ??= open(path);
                var op = opcode ?? PvpPacketRules.ReadZoneOpcode(bytes);
                writer.WriteLine(PvpPacketRules.FormatZoneLine(now, territory, op, bytes, a3, a4, priority));
                if (++count >= maximum) Close();
            }
            catch (Exception ex)
            {
                failure = ex;
                Close();
            }
        }
    }

    internal void Fault(Exception ex)
    {
        lock (sync)
        {
            if (!active) return;
            failure ??= ex;
            Close();
        }
    }

    internal void Reset(bool newFile)
    {
        lock (sync)
        {
            if (newFile)
            {
                CloseWriter();
                path = "";
                if (failure != null) active = false;
            }
            count = 0;
        }
    }

    private void Close()
    {
        active = false;
        CloseWriter();
    }

    private void CloseWriter()
    {
        var current = writer;
        writer = null;
        try { current?.Dispose(); }
        catch (Exception ex) { failure ??= ex; }
    }

    public void Dispose()
    {
        lock (sync)
        {
            disposed = true;
            Close();
        }
    }
}
