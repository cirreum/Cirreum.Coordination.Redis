# Cirreum.Coordination.Redis 2.0.0-preview.1 — Redis coordination on .NET 11, with leases

The first preview of Cirreum.Coordination.Redis 2.0.0: the package's move to .NET 11 and to `Cirreum.Coordination` 2.0.

## What's in this preview

**Targets `net11.0`,** on `Cirreum.Coordination` 2.0.0-preview.1. `net10.0` applications stay on 1.x.

**Leases on Redis.** `UseRedis()` backs `ILeaseProvider`. Each taking gets a higher fencing number, which keeps
rising across restarts, so storage can refuse a write from a holder that outlived its lease. The scripts are tested
against a real Redis, including forty takers racing for one lease.

**Missed signals.** `onReconnected` is called after the subscription connection is restored, so a subscriber can
reload what it keeps. It never runs at the same time as the handler.

**An opt-in health check.** `UseRedis(healthCheck: true)` adds one that reports *Degraded*, not *Unhealthy*, when Redis
cannot be reached.

**Failing handlers are logged.** They were silently dropped.

## Compatibility

Breaking: see [MIGRATION-v2.md](MIGRATION-v2.md). This is a prerelease; the 2.0.0 surface may still change before GA.

## See also

- [MIGRATION-v2.md](MIGRATION-v2.md)
- [CHANGELOG.md](CHANGELOG.md) — `[Unreleased]` collects every 2.0.0 change across the previews.
