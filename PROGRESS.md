# Development Status

## PvP rotation

- Auto retries unreachable targets per skill. Machinist tool priority, Overheat timing and the automatic Recuperate reserve have offline regression coverage. Live PvP verification is pending.

## PvP compatibility

- FFXIVPVPAuto limits the PvP suite to Marks, Radar, and Experimental while loaded. Unloading restores access without changing the saved profile.
- Five `PvpAvailabilityTests` pass for access transitions, pause precedence, command and search visibility, and scan eligibility. Live loading and unloading with the matching toolbox build remains unverified.
