# PvP decisions

- Keep the preferred enemy separate from each action's destination. Only Auto retries a failed direct attack, using the existing selection policy and native checks. This preserves priority, manual targeting and support behavior without persisting a different target.
- Treat a signed 5–10 second Overheat application as a duration, not an expiration. Do not take the absolute value of arbitrary status timers: small negative values can be expired effects.
