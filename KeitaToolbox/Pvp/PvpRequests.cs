using System;
using System.Collections.Generic;
using System.Globalization;
using System.Numerics;

namespace KeitaToolbox;

internal readonly record struct PvpRequest(uint Id, long Until, uint Target, bool Optimize = false, bool NextAction = false);

internal sealed class PvpRequests
{
    private readonly List<PvpRequest> pending = new(8);
    internal bool Active => pending.Count != 0;

    internal static uint Movement(uint job, bool back) => (job, back) switch
    {
        (22, true) => 29494,
        (22, false) => 29493,
        (34, false) => 29532,
        (27, false) => 29667,
        _ => 0,
    };

    internal static bool Parse(string command, out string action, out int ms)
    {
        action = "";
        ms = 0;
        var split = command.LastIndexOf('-');
        if (split <= 0 || !double.TryParse(command.AsSpan(split + 1), NumberStyles.AllowDecimalPoint,
                CultureInfo.InvariantCulture, out var seconds) || !double.IsFinite(seconds) ||
            seconds < 0.1 || seconds > 30) return false;
        action = command[..split].Trim();
        ms = (int)Math.Round(seconds * 1000);
        return action.Length > 0;
    }

    internal bool Add(PvpRequest item)
    {
        if (item.NextAction != (item.Id == 0) || item.NextAction && item.Optimize) return false;
        var index = pending.FindIndex(x => x.Id == item.Id);
        if (index >= 0) pending[index] = item;
        else if (pending.Count < 8) pending.Add(item);
        else return false;
        return true;
    }

    internal PvpRequest? First(long now, PvpRunMode mode)
    {
        for (var i = pending.Count - 1; i >= 0; --i)
            if (now >= pending[i].Until || mode == PvpRunMode.Teach || mode == PvpRunMode.Off && !pending[i].Optimize)
                pending.RemoveAt(i);
        return Active ? pending[0] : null;
    }

    internal PvpIntent? Next(PvpCombat combat, out uint? requestId)
    {
        requestId = null;
        foreach (var item in pending)
        {
            if (combat.Requested(item) is not { } move) continue;
            requestId = item.Id;
            return move;
        }
        return null;
    }

    internal void Complete(uint id) => pending.RemoveAll(x => x.Id == id);
    internal void Clear() => pending.Clear();
}

internal sealed partial class PvpCombat
{
    internal PvpIntent? Requested(PvpRequest request)
    {
        if (Now >= request.Until || ActionLocked || Mode == PvpRunMode.Teach) return null;
        if (request.NextAction) return Rotate();
        var id = request.Optimize ? request.Id : Adjust(request.Id);
        if (id == 0) return null;
        var shape = Describe(id);
        if (shape.Id == 0) return null;
        if (request.Optimize)
        {
            var l = Settings.Limit;
            if (id != 0 && l.DirectionAction(Self.Job) == id)
            {
                var aim = PvpLimitBreak.Decide(Self, Enemies, Allies, shape, l, Current,
                    u => Ready(new(id, u, "极限技选向")), true);
                if (aim is { } best)
                    return Check(new(id, best.Target, "极限技选向", Select: true, Restore: true, Limit: true, Hits: best.Hits));
            }
            return null;
        }
        var rotation = Settings.Rotation;
        var job = rotation.Jobs.GetValueOrDefault(Self.Job);
        if (Mode == PvpRunMode.Off || shape.Gcd && HoldGcd || shape.RequiresStillness && Moving ||
            rotation.Disabled.Contains(request.Id) || rotation.Disabled.Contains(id) ||
            job?.DisabledSkills.Contains(request.Id) == true || job?.DisabledSkills.Contains(id) == true ||
            PvpRotation.RequiresSwap(id) && Adjust(PvpRotation.Button(id)) != id)
            return null;
        var target = request.Target == 0 ? Selected : Units.GetValueOrDefault(request.Target);
        if (id == 29513 && shape.Ground)
        {
            if (target is not { Available: true } || !Visible(target)) return null;
            return Check(new(id, target, "指令插入", target.Position));
        }
        if (shape.Hostile || shape.Ground && shape.Range > 0 && shape.EnemyArea)
        {
            if (target is not { Available: true, Enemy: true } ||
                Settings.Targets.AvoidChiten && target.Chiten ||
                !Settings.Rotation.IgnoreImmune.Contains(Self.Job) && target.Immune ||
                target.Guard && !PvpRotation.IgnoresGuard(id)) return null;
        }
        else if (!(shape.Friendly || shape.Ground && shape.Range > 0) ||
            target is not { Available: true, Enemy: false }) target = Self;
        Vector3? point = shape.Ground ? target.Position : null;
        return Check(new(id, target, "指令插入", point));
    }
}
