namespace KeitaToolbox;

internal readonly record struct PortraitTarget(int GearsetId, byte ClassJob, byte BannerIndex);
internal readonly record struct PortraitVisibility(bool HatHidden, bool VisorToggled);

internal enum PortraitSyncStep
{
    None,
    SaveCurrentGearset,
    ReapplyPlate,
    SendPortrait,
}

internal sealed class PortraitSyncPolicy
{
    private const int SettleMs = 600;
    private const int SwitchMs = 900;
    private const int StableMs = 200;
    private const int AppearanceGuardMs = 1800;
    private const int TimeoutMs = 12000;
    private const int MaxSendAttempts = 3;

    private enum Trigger { Switch, Save, Visibility, Recommended, Plate }

    private PortraitTarget? observed;
    private PortraitVisibility visibility;
    private bool applyingPlate;
    private bool ignorePlate;
    private bool restoringGearset;
    private long ignoreAppearanceUntil;
    private Trigger trigger;
    private bool needsSave;
    private bool canReapply;
    private long dueAt;
    private long expiresAt;
    private uint? sampledChecksum;
    private int sendAttempts;

    public PortraitTarget? Pending { get; private set; }
    public bool IsRecommendation => trigger == Trigger.Recommended;

    public bool UpdatesPortrait(PortraitSettings settings) => trigger switch
    {
        Trigger.Switch => settings.UpdatePortraitOnGearsetSwitch,
        Trigger.Plate => settings.SyncAfterGlamourPlate,
        _ => settings.UpdatePortraitOnGearsetUpdate,
    };

    public void Reset()
    {
        observed = null;
        restoringGearset = false;
        applyingPlate = ignorePlate = false;
        ignoreAppearanceUntil = 0;
        Cancel();
    }

    public void Suspend(long now)
    {
        // Keep the previous slot for switch detection across transient empty frames.
        applyingPlate = false;
        ignoreAppearanceUntil = now + AppearanceGuardMs;
        if (Pending != null && !needsSave)
            DeferPortrait(now);
        else
            Cancel();
    }

    public void Cancel()
    {
        Pending = null;
        sampledChecksum = null;
    }

    public void GearsetSaved(PortraitTarget target, long now) =>
        Schedule(target, Trigger.Save, now);

    public void RecommendedGearEquipped(PortraitTarget target, long now) =>
        Schedule(target, Trigger.Recommended, now);

    public void Observe(
        PortraitTarget target,
        PortraitVisibility currentVisibility,
        bool applying,
        bool busy,
        PortraitSettings settings,
        long now)
    {
        if (observed != target)
        {
            var switched = observed is { } previous && previous.GearsetId != target.GearsetId;
            observed = target;
            visibility = currentVisibility;
            applyingPlate = ignorePlate = applying;
            restoringGearset = switched && Pending != target;
            ignoreAppearanceUntil = now + AppearanceGuardMs;
            // An explicit save can arrive before the first frame of a new set.
            if (Pending != target)
            {
                Cancel();
                if (switched && settings.UpdatePortraitOnGearsetSwitch)
                    Schedule(target, Trigger.Switch, now);
            }
        }

        var changed = visibility != currentVisibility;
        visibility = currentVisibility;
        if (now >= ignoreAppearanceUntil && Pending == null && !applyingPlate)
            restoringGearset = false;
        if (applying && !applyingPlate)
            ignorePlate = busy || now < ignoreAppearanceUntil ||
                          (Pending != null && trigger == Trigger.Switch);
        var finishedPlate = applyingPlate && !applying;
        applyingPlate = applying;

        if (busy || applying)
        {
            if (busy)
            {
                ignorePlate = true;
                ignoreAppearanceUntil = now + AppearanceGuardMs;
            }
            if (Pending != null)
            {
                if (needsSave)
                    Delay(now, SettleMs);
                else
                    DeferPortrait(now);
            }
            return;
        }

        if (finishedPlate)
        {
            if (!ignorePlate && settings.SyncAfterGlamourPlate)
                Schedule(target, Trigger.Plate, now);
            else if (Pending != null)
                Delay(now, SettleMs);
            else if (ignorePlate && restoringGearset && settings.UpdatePortraitOnGearsetSwitch)
                Schedule(target, Trigger.Switch, now);
            ignoreAppearanceUntil = now + AppearanceGuardMs;
        }
        else if (changed && now < ignoreAppearanceUntil)
        {
            if (restoringGearset && Pending == null && settings.UpdatePortraitOnGearsetSwitch)
                Schedule(target, Trigger.Switch, now);
        }
        else if (changed && settings.SyncHeadgearChanges && (Pending == null || trigger == Trigger.Visibility))
        {
            Schedule(target, Trigger.Visibility, now);
        }
    }

    public bool IsDue(PortraitTarget target, long now)
    {
        if (Pending == null)
            return false;
        if (Pending != target || now >= expiresAt)
        {
            Cancel();
            return false;
        }

        return now >= dueAt;
    }

    public PortraitSyncStep Next(
        PortraitTarget target,
        PortraitSettings settings,
        long now,
        uint equippedChecksum,
        uint? portraitChecksum,
        bool visibilityDiffers,
        bool plateAvailable)
    {
        if (!IsDue(target, now))
            return PortraitSyncStep.None;

        if (sampledChecksum != equippedChecksum)
        {
            sampledChecksum = equippedChecksum;
            dueAt = now + StableMs;
            return PortraitSyncStep.None;
        }

        if (needsSave)
        {
            var save = trigger switch
            {
                Trigger.Recommended => settings.SyncRecommendedGear,
                Trigger.Visibility => settings.SyncHeadgearChanges && visibilityDiffers,
                Trigger.Plate => settings.SyncAfterGlamourPlate,
                _ => false,
            };
            if (save)
                return PortraitSyncStep.SaveCurrentGearset;
            Cancel();
            return PortraitSyncStep.None;
        }

        if (portraitChecksum == null && target.BannerIndex != 0)
        {
            // A linked banner can load later than its gearset. Keep the original deadline.
            Delay(now, SettleMs);
            return PortraitSyncStep.None;
        }

        if (portraitChecksum != null && portraitChecksum != equippedChecksum)
        {
            if (canReapply && settings.ReequipLinkedGlamourPlate && plateAvailable)
                return PortraitSyncStep.ReapplyPlate;

            if (UpdatesPortrait(settings))
                return PortraitSyncStep.SendPortrait;
        }

        Cancel();
        return PortraitSyncStep.None;
    }

    public void Saved(long now)
    {
        needsSave = false;
        Delay(now, SettleMs);
    }

    public void Reapplied(long now)
    {
        canReapply = false;
        ignoreAppearanceUntil = now + AppearanceGuardMs;
        Delay(now, SwitchMs);
    }

    public bool RetrySend(long now)
    {
        if (++sendAttempts >= MaxSendAttempts || now + SettleMs + StableMs >= expiresAt)
        {
            Cancel();
            return false;
        }
        Delay(now, SettleMs);
        return true;
    }

    private void Schedule(PortraitTarget target, Trigger reason, long now)
    {
        Pending = target;
        trigger = reason;
        restoringGearset = reason == Trigger.Switch;
        needsSave = reason is Trigger.Recommended or Trigger.Visibility or Trigger.Plate;
        canReapply = reason is Trigger.Save or Trigger.Recommended or Trigger.Visibility;
        sendAttempts = 0;
        expiresAt = now + TimeoutMs;
        Delay(now, reason is Trigger.Switch or Trigger.Recommended ? SwitchMs : SettleMs);
    }

    private void DeferPortrait(long now)
    {
        // Only a portrait check may survive a duty or zone transition.
        canReapply = false;
        expiresAt = now + TimeoutMs;
        Delay(now, SwitchMs);
    }

    private void Delay(long now, int milliseconds)
    {
        sampledChecksum = null;
        dueAt = now + milliseconds;
    }
}
