namespace KeitaToolbox;

internal sealed unsafe partial class AdvancedToolsFeature
{
    private volatile bool pvpSpeedActive, pvpMoveBypassActive, pvpNoFallActive;
    private nint pvpSpeedContainer;
    private float pvpSpeedMultiplier = 1;

    internal bool PvPSpeedHookAvailable => speedHook != null;
    internal bool PvPMoveBypassHookAvailable => skillPostActionMoveHook != null;
    internal bool PvPNoFallHookAvailable => noFallHook != null;

    internal void SetPvpNativeRequests(bool speedActive, nint speedContainer, float speedMultiplier,
        bool moveBypass, bool noFall)
    {
        speedActive = speedActive && speedHook != null && speedContainer != 0;
        speedMultiplier = PvpSettings.Clamp(speedMultiplier, 1, 3, 1.1f);
        moveBypass = moveBypass && skillPostActionMoveHook != null;
        noFall = noFall && noFallHook != null;
        if (pvpSpeedActive == speedActive && pvpSpeedContainer == speedContainer &&
            pvpSpeedMultiplier.Equals(speedMultiplier) && pvpMoveBypassActive == moveBypass &&
            pvpNoFallActive == noFall) return;
        if (!speedActive) pvpSpeedActive = false;
        pvpSpeedContainer = speedActive ? speedContainer : 0;
        pvpSpeedMultiplier = speedMultiplier;
        pvpSpeedActive = speedActive;
        pvpMoveBypassActive = moveBypass;
        pvpNoFallActive = noFall;
        UpdateHookStates();
    }

    internal void ClearPvpNativeRequests() =>
        SetPvpNativeRequests(false, 0, 1, false, false);

    internal bool PvpMoveBypassActive => pvpMoveBypassActive;
}
