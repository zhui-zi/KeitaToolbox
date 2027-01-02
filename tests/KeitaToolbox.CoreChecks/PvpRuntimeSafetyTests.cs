using System.Collections.Concurrent;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace KeitaToolbox.CoreChecks;

[TestClass]
public sealed class PvpRuntimeSafetyTests
{
    [TestMethod]
    public void IgnoringPluginConflictsOnlyLiftsTheAutomaticPause()
    {
        var settings = new PvpSettings { PauseWithOtherPlugins = true };
        var plugins = new PvpPluginConflicts();
        plugins.Update([("PvPSolver", "Solver")]);
        Assert.IsTrue(settings.IsPaused(plugins.HasConflict));
        Assert.IsFalse(settings.AllowsAutomation(plugins.HasConflict));

        plugins.IgnoreOnce = true;
        Assert.IsFalse(settings.IsPaused(plugins.HasConflict));
        Assert.IsTrue(settings.AllowsAutomation(plugins.HasConflict));
        Assert.IsTrue(settings.PauseWithOtherPlugins);
        Assert.AreEqual("Solver", plugins.Names);

        settings.Paused = true;
        Assert.IsTrue(settings.IsPaused(plugins.HasConflict));
        Assert.IsFalse(settings.AllowsAutomation(plugins.HasConflict));
        settings.Paused = false;
        settings.Rotation.Mode = PvpRunMode.Teach;
        Assert.IsFalse(settings.AllowsAutomation(plugins.HasConflict));
        plugins.IgnoreOnce = false;
        Assert.IsTrue(settings.IsPaused(plugins.HasConflict));
    }

    [TestMethod]
    public void IgnoreTracksTheCurrentPluginIdsAcrossScans()
    {
        var plugins = new PvpPluginConflicts();
        plugins.Update([("PvpAutoLb", "LB"), ("RotationSolver", "Rotation")]);
        plugins.IgnoreOnce = true;
        plugins.Update([("RotationSolver", "Rotation"), ("Unrelated", "Other"), ("PvpAutoLb", "LB")]);
        Assert.IsFalse(plugins.HasConflict);
        Assert.AreEqual("LB、Rotation", plugins.Names);

        plugins.Update([("PvpAutoLb", "LB"), ("RotationSolverReborn", "Rotation")]);
        Assert.IsTrue(plugins.HasConflict);
        plugins.IgnoreOnce = true;
        plugins.Update([]);
        Assert.IsFalse(plugins.IgnoreOnce);
        Assert.IsFalse(plugins.HasConflict);
        plugins.Update([("PvpAutoLb", "LB"), ("RotationSolverReborn", "Rotation")]);
        Assert.IsTrue(plugins.HasConflict);
        plugins.IgnoreOnce = true;
        plugins.Update([("PvpAutoLb", "LB"), ("RotationSolverReborn", "Rotation"), ("FFXIVPVPAuto", "Auto")]);
        Assert.IsTrue(plugins.HasConflict);
    }

    [TestMethod]
    public void SavedIgnoresApplyByPluginIdAndCanBeRevokedImmediately()
    {
        var settings = new PvpSettings { PauseWithOtherPlugins = true };
        var plugins = new PvpPluginConflicts();
        var saved = settings.IgnoredPluginIds;
        plugins.Update([("RotationSolver", "Rotation")], saved);
        plugins.SetAlwaysIgnored(saved, "RotationSolver", true);
        Assert.IsFalse(settings.IsPaused(plugins.HasConflict));
        Assert.IsTrue(settings.PauseWithOtherPlugins);
        Assert.IsFalse(plugins.IgnoreOnce);

        plugins.Update([], saved);
        plugins.Update([("RotationSolver", "Renamed"), ("RotationSolverReborn", "Rotation")], saved);
        Assert.AreEqual("Rotation", plugins.PendingNames);
        Assert.IsTrue(settings.IsPaused(plugins.HasConflict));
        plugins.SetAlwaysIgnored(saved, "RotationSolverReborn", true);
        Assert.IsTrue(settings.AllowsAutomation(plugins.HasConflict));
        settings.Paused = true;
        Assert.IsFalse(settings.AllowsAutomation(plugins.HasConflict));
        settings.Paused = false;
        settings.Rotation.Mode = PvpRunMode.Teach;
        Assert.IsFalse(settings.AllowsAutomation(plugins.HasConflict));

        plugins.SetAlwaysIgnored(saved, "RotationSolver", false);
        Assert.AreEqual("Renamed", plugins.PendingNames);
        Assert.IsTrue(settings.IsPaused(plugins.HasConflict));
    }

    [TestMethod]
    public void TemporaryAndSavedIgnoresRemainIndependent()
    {
        var plugins = new PvpPluginConflicts();
        var saved = new HashSet<string>();
        plugins.Update([("PvpAutoLb", "LB"), ("PvPSolver", "Solver")], saved);
        plugins.IgnoreOnce = true;
        plugins.SetAlwaysIgnored(saved, "PvpAutoLb", true);
        Assert.IsTrue(plugins.IgnoreOnce);
        Assert.IsFalse(plugins.HasConflict);
        plugins.Update([("PvPSolver", "Solver")], saved);
        Assert.IsFalse(plugins.HasConflict);
        plugins.Update([("PvpAutoLb", "LB"), ("PvPSolver", "Solver"), ("FFXIVPVPAuto", "Auto")], saved);
        Assert.IsTrue(plugins.HasConflict);
        Assert.IsFalse(plugins.IgnoreOnce);
        Assert.IsTrue(saved.SetEquals(["PvpAutoLb"]));
        plugins.Update([], saved);
        plugins.SetAlwaysIgnored(saved, "PvpAutoLb", false);
        plugins.Update([("PvpAutoLb", "LB")], saved);
        Assert.IsTrue(plugins.HasConflict);
    }

    [TestMethod]
    public void OnlyAcceptedFrameworkActionsAreObservedOnce()
    {
        Assert.IsFalse(PvpRuntimeSafety.CanObserve(false, false, true, false));
        Assert.IsFalse(PvpRuntimeSafety.CanObserve(true, false, false, false));
        Assert.IsFalse(PvpRuntimeSafety.CanObserve(true, false, true, true));
        var nestedCallback = PvpRuntimeSafety.CanObserve(true, true, true, false);
        var afterSubmit = PvpRuntimeSafety.CanObserve(true, false, true, false);
        Assert.IsFalse(nestedCallback);
        Assert.IsTrue(afterSubmit);
    }

    [TestMethod]
    public void NativeValidationRejectsAmbiguousTruncatedAndInvalidRanges()
    {
        Assert.IsFalse(PvpRuntimeSafety.UniqueTextMatch([], 100, 20, 6));
        Assert.IsFalse(PvpRuntimeSafety.UniqueTextMatch([101, 110], 100, 20, 6));
        Assert.IsFalse(PvpRuntimeSafety.UniqueTextMatch([99], 100, 20, 6));
        Assert.IsFalse(PvpRuntimeSafety.UniqueTextMatch([115], 100, 20, 6));
        Assert.IsFalse(PvpRuntimeSafety.UniqueTextMatch([100], 100, 5, 6));
        Assert.IsFalse(PvpRuntimeSafety.UniqueTextMatch([100], 100, 20, 0));
        Assert.IsFalse(PvpRuntimeSafety.UniqueTextMatch([0], 0, 20, 6));
        Assert.IsFalse(PvpRuntimeSafety.UniqueTextMatch([nint.MaxValue], nint.MaxValue, 20, 6));
        Assert.IsTrue(PvpRuntimeSafety.UniqueTextMatch([100], 100, 20, 6));
        Assert.IsTrue(PvpRuntimeSafety.UniqueTextMatch([114], 100, 20, 6));
    }

    [TestMethod]
    public void UnsafeLengthsAreRejectedAndTruncatedSamplesAreZeroFilled()
    {
        foreach (var value in new uint[] { 1, 15, 16, 31, 47 })
        {
            Assert.IsFalse(PvpPacketRules.IsSafeLength(value));
            Assert.ThrowsExactly<ArgumentOutOfRangeException>(() => PvpPacketRules.ResolveDeclaredLength(value));
        }
        Assert.IsFalse(PvpPacketRules.IsSafeLength(1025));
        Assert.IsTrue(PvpPacketRules.IsSafeLength(0));
        Assert.IsTrue(PvpPacketRules.IsSafeLength(48));
        Assert.IsTrue(PvpPacketRules.IsSafeLength(1024));
        var sample = PvpPacketRules.ParseSample([1, 2], false, 0);
        Assert.AreEqual(0UL, sample.QwordAt0x30);
        Assert.AreEqual("0102" + new string('0', 108), sample.Hex);
    }

    [TestMethod]
    public void ObserversRetryOnlyAfterTheirOwnFailuresAndDetachImmediately()
    {
        var attempts = 0;
        var removed = 0;
        var first = new PvpObservationSubscription(() => ++attempts > 1, () => removed++);
        var other = new PvpObservationSubscription(() => true, () => removed++);
        Assert.IsNull(first.Set(false, 0));
        Assert.IsNotNull(first.Set(true, 1));
        Assert.IsFalse(first.Active);
        Assert.IsNull(other.Set(true, 1));
        Assert.IsTrue(other.Active);
        for (var now = 2; now <= 30000; now += 11) Assert.IsNull(first.Set(true, now));
        Assert.AreEqual(1, attempts);
        Assert.IsNull(first.Set(true, 30001));
        Assert.IsTrue(first.Active);
        Assert.IsNull(first.Failure);
        Assert.IsNull(first.Set(true, 30002));
        Assert.AreEqual(2, attempts);
        Assert.IsNull(first.Set(false, 30002));
        Assert.IsFalse(first.Active);
        Assert.IsNull(first.Set(false, 30003));
        Assert.AreEqual(1, removed);
        Assert.IsNull(first.Set(true, 30003));
        Assert.IsTrue(first.Active);
        Assert.AreEqual(3, attempts);
    }

    [TestMethod]
    public void ThrowingObserverCanRecoverAndUnloadForcesDetach()
    {
        var ready = false;
        var detached = 0;
        var observer = new PvpObservationSubscription(() => ready ? true : throw new IOException(),
            () => { if (++detached == 1) throw new IOException(); });
        Assert.IsInstanceOfType<IOException>(observer.Set(true, 10));
        ready = true;
        Assert.IsNull(observer.Set(true, 30009));
        Assert.IsFalse(observer.Active);
        Assert.IsNull(observer.Set(true, 30010));
        Assert.IsTrue(observer.Active);
        Assert.IsInstanceOfType<IOException>(observer.Set(false, 30011));
        Assert.IsFalse(observer.Active);
        Assert.IsNull(observer.Set(false, 30012));
        Assert.AreEqual(1, detached);
        Assert.IsNull(observer.Set(false, 30013, force: true));
        Assert.AreEqual(2, detached);
        Assert.IsNull(observer.Failure);
    }

    [TestMethod]
    public void ZoneLogResumesAfterPauseHonorsLimitAndNeverReopensAfterDisposal()
    {
        var files = new List<string>();
        var log = new PvpZoneLog(path => { files.Add(path); return new StringWriter(); }, 2);
        Assert.IsFalse(log.Update(true, false, 1));
        Assert.IsFalse(log.Update(true, true, 0));
        log.Record([], 0, 0, false, null);
        Assert.AreEqual(0, files.Count);
        Assert.IsTrue(log.Update(true, true, 1));
        log.Record([], 0, 0, false, null);
        Assert.IsFalse(log.Update(true, false, 1));
        Assert.IsTrue(log.Update(true, true, 2));
        log.Record([], 0, 0, false, null);
        Assert.IsFalse(log.Active);
        log.Record([], 0, 0, false, null);
        Assert.AreEqual(2L, log.Snapshot().Count);
        Assert.AreEqual(2, files.Count);
        Assert.AreEqual(files[0], files[1]);
        Assert.IsFalse(log.Update(true, true, 1));
        log.Reset(newFile: false);
        Assert.IsTrue(log.Update(true, true, 1));
        log.Record([], 0, 0, false, null);
        Assert.AreEqual(files[0], files[2]);
        log.Reset(newFile: true);
        log.Record([], 0, 0, false, null);
        Assert.AreNotEqual(files[0], files[3]);
        log.Dispose();
        log.Dispose();
        Assert.IsFalse(log.Update(true, true, 1));
        log.Record([], 0, 0, false, null);
        Assert.AreEqual(4, files.Count);
        Assert.IsNull(log.Snapshot().Failure);
    }

    [TestMethod]
    public void SuspendingAnObservationStopsLateCallbacksEvenWhenDetachFails()
    {
        var attempts = 0;
        using var log = new PvpZoneLog(_ => new StringWriter(), 10);
        var fallback = new PvpObservationSubscription(() => true,
            () => { if (++attempts == 1) throw new IOException(); });
        Assert.IsTrue(log.Update(true, true, 1));
        Assert.IsNull(fallback.Set(true, 0));
        log.Record([], 0, 0, false, null);
        Assert.IsFalse(log.Update(enabled: true, allowed: false, zone: 0));
        Assert.IsInstanceOfType<IOException>(fallback.Set(false, 1));
        Assert.IsFalse(fallback.Active);
        log.Record([], 0, 0, false, null);
        Assert.AreEqual(1L, log.Snapshot().Count);
        Assert.IsNull(fallback.Set(false, 30001));
        Assert.AreEqual(2, attempts);
        Assert.IsNull(fallback.Failure);
    }

    [TestMethod]
    public void ZoneLogFaultStopsCallbacksUntilExplicitRestart()
    {
        var attempts = 0;
        using var log = new PvpZoneLog(_ => ++attempts == 1 ? throw new IOException() : new StringWriter(), 10);
        Assert.IsTrue(log.Update(true, true, 1));
        log.Record([], 0, 0, false, null);
        Assert.IsFalse(log.Active);
        Assert.IsInstanceOfType<IOException>(log.Snapshot().Failure);
        log.Reset(newFile: true);
        Assert.IsFalse(log.Update(true, true, 1));
        log.Record([], 0, 0, false, null);
        Assert.AreEqual(1, attempts);
        Assert.IsFalse(log.Update(false, true, 1));
        Assert.IsNull(log.Snapshot().Failure);
        Assert.IsTrue(log.Update(true, true, 1));
        log.Record([], 0, 0, false, null);
        Assert.AreEqual(2, attempts);
        Assert.AreEqual(1L, log.Snapshot().Count);
    }

    private sealed class BrokenWriter(bool onWrite) : StringWriter
    {
        public override void WriteLine(string? value)
        {
            if (onWrite) throw new IOException("write");
            base.WriteLine(value);
        }

        protected override void Dispose(bool disposing)
        {
            base.Dispose(disposing);
            if (disposing) throw new IOException("close");
        }
    }

    [TestMethod]
    public void ZoneLogPreservesFirstFailureWhenWriteAndCloseBothFail()
    {
        using var write = new PvpZoneLog(_ => new BrokenWriter(true), 10);
        Assert.IsTrue(write.Update(true, true, 1));
        write.Record([], 0, 0, false, null);
        Assert.IsFalse(write.Active);
        Assert.AreEqual("write", write.Snapshot().Failure?.Message);
        Assert.AreEqual(0L, write.Snapshot().Count);
        using var close = new PvpZoneLog(_ => new BrokenWriter(false), 10);
        Assert.IsTrue(close.Update(true, true, 1));
        close.Record([], 0, 0, false, null);
        close.Reset(newFile: true);
        Assert.IsFalse(close.Active);
        Assert.AreEqual("close", close.Snapshot().Failure?.Message);
        Assert.IsFalse(close.Update(true, true, 1));
    }

    [TestMethod]
    public void ConcurrentWritersAndFileRotationPreserveEveryHeader()
    {
        var files = new ConcurrentDictionary<string, StringWriter>();
        using var log = new PvpZoneLog(name => files.GetOrAdd(name, _ => new StringWriter()), 100000);
        Assert.IsTrue(log.Update(true, true, 123));
        var bytes = new byte[64];
        const int entries = 5000;
        Parallel.For(0, entries, i =>
        {
            if (i % 17 == 0) log.Reset(newFile: true);
            if (i % 11 == 0) log.Snapshot();
            if (log.Active) log.Record(bytes, (uint)i, 0, false, null);
        });
        Assert.IsFalse(log.Update(false, false, 123));
        Assert.IsNull(log.Snapshot().Failure);
        var lines = files.Values.SelectMany(w => w.ToString().Split(Environment.NewLine,
            StringSplitOptions.RemoveEmptyEntries)).ToArray();
        Assert.AreEqual(entries, lines.Length);
        var ids = lines.Select(line => line.Split('|')[3]).Distinct().Count();
        Assert.AreEqual(entries, ids);
        Assert.IsTrue(lines.All(line => line.Split('|')[4].Length == 2 * PvpPacketRules.ZoneDumpBytes));
    }

    [TestMethod]
    public void ConcurrentLimitAndShutdownDoNotLoseCountOrReopen()
    {
        var opens = 0;
        var log = new PvpZoneLog(_ => { opens++; return new StringWriter(); }, 100);
        Assert.IsTrue(log.Update(true, true, 1));
        Parallel.For(0, 2000, _ => log.Record([], 0, 0, false, null));
        Assert.AreEqual(100L, log.Snapshot().Count);
        Assert.IsFalse(log.Active);
        log.Reset(newFile: true);
        Assert.IsTrue(log.Update(true, true, 1));
        Parallel.Invoke(log.Dispose, () =>
        {
            for (var i = 0; i < 1000; i++) log.Record([], 0, 0, false, null);
        });
        Assert.IsFalse(log.Active);
        Assert.IsTrue(opens is 1 or 2);
        Assert.IsNull(log.Snapshot().Failure);
    }
}
