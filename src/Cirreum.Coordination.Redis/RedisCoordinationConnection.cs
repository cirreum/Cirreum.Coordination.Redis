namespace Cirreum.Coordination.Redis;

/// <summary>
/// Records which connection <c>UseRedis()</c> chose, so the health check uses the same one.
/// </summary>
/// <param name="ConnectionKey">The service key of the keyed connection, or <see langword="null"/> for the unkeyed one.</param>
internal sealed record RedisCoordinationConnection(string? ConnectionKey);
