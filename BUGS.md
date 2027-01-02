# PvP rotation regressions

- A single unreachable enemy could discard a usable action. Auto now evaluates alternate destinations before lowering the skill priority. Manual and teaching modes do not use this fallback.
- Analysis suppressed Blazing Shot even when a tool could not fire. A ready shot is now retained until an adjusted, usable tool is found. Negative Overheat application durations are normalized before both consumers read them.
- The low-HP reserve used to block weaponskills and spells even with Recuperate off. It now follows the automatic healing policy and does not reserve in training.
