namespace Cirreum.Coordination.Redis;

using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Diagnostics.HealthChecks;
using StackExchange.Redis;

/// <summary>
/// Pings the Redis connection the coordination backend uses. Reports <see cref="HealthStatus.Degraded"/>, never
/// <see cref="HealthStatus.Unhealthy"/>, when Redis cannot be reached: the application still runs, without
/// coordination across its instances.
/// </summary>
internal sealed class RedisCoordinationHealthCheck(IServiceProvider services) : IHealthCheck {

	/// <inheritdoc />
	public async Task<HealthCheckResult> CheckHealthAsync(HealthCheckContext context, CancellationToken cancellationToken = default) {

		var chosen = services.GetService<RedisCoordinationConnection>();
		if (chosen is null) {
			return HealthCheckResult.Unhealthy("The Redis coordination backend was not chosen: call UseRedis().");
		}

		try {
			var connection = chosen.ConnectionKey is null
				? services.GetRequiredService<IConnectionMultiplexer>()
				: services.GetRequiredKeyedService<IConnectionMultiplexer>(chosen.ConnectionKey);
			var elapsed = await connection.GetDatabase().PingAsync().WaitAsync(cancellationToken).ConfigureAwait(false);
			return HealthCheckResult.Healthy(
				$"Redis answered in {elapsed.TotalMilliseconds:0.#} ms.",
				new Dictionary<string, object> { ["ping_ms"] = elapsed.TotalMilliseconds });
		} catch (Exception e) when (!cancellationToken.IsCancellationRequested) {
			return HealthCheckResult.Degraded("Redis cannot be reached, so coordination covers this instance only.", e);
		}
	}

}
