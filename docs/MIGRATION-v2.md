# Cirreum.Coordination.Redis v1 → v2 Migration

## Why v2

v2 is the package's move to .NET 11 and to `Cirreum.Coordination` 2.0, which adds leases and tells subscribers when
signals may have been missed.

## Breaking Changes — Find/Replace Table

| Removed or changed | Replace with |
|---|---|
| `net10.0` | `net11.0`. A `net10.0` application stays on 1.x. |
| `Cirreum.Coordination` 1.x | 2.0: follow its v2 migration guide. |

## New Capabilities

- `ILeaseProvider` on Redis, with fencing numbers. `UseRedis()` registers it.
- `onReconnected` on `SubscribeAsync`, called after the subscription connection is restored.
- `UseRedis(healthCheck: true)` adds a health check, which reports *Degraded* when Redis cannot be reached.
- A failing signal handler is logged.

## Migration Walkthrough

1. **Target `net11.0`** and use the .NET 11 SDK.
2. **Follow the `Cirreum.Coordination` v2 migration guide.**
3. **If you restrict the coordination identity with an access policy,** it already covers leases: their keys sit under
   the same scope, at `cirreum:coordination:{scope}:lease:`.
4. **Optionally add the health check.**

## What Didn't Change

- `UseRedis()` and `UseRedis(connectionKey)`, scoping, and the keys and channels of claims, counters and signals.

## Downstream Package Impact

None beyond the move to `net11.0`.
