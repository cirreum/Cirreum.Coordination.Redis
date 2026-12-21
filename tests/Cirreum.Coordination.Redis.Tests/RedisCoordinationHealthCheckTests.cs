namespace Cirreum.Coordination.Redis.Tests;

using Cirreum.Coordination;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Diagnostics.HealthChecks;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using StackExchange.Redis;

public sealed class RedisCoordinationHealthCheckTests {

	private static IConnectionMultiplexer Connection(Func<Task<TimeSpan>> ping) {
		var database = Substitute.For<IDatabase>();
		database.PingAsync(Arg.Any<CommandFlags>()).Returns(_ => ping());
		var connection = Substitute.For<IConnectionMultiplexer>();
		connection.GetDatabase(Arg.Any<int>(), Arg.Any<object?>()).Returns(database);
		return connection;
	}

	private static async Task<HealthReportEntry> Check(Action<IServiceCollection> configure) {
		var services = new ServiceCollection();
		services.AddSingleton(typeof(ILogger<>), typeof(NullLogger<>));
		configure(services);
		services.AddHealthChecks();
		await using var provider = services.BuildServiceProvider();
		var report = await provider.GetRequiredService<HealthCheckService>().CheckHealthAsync();
		return report.Entries[RedisCoordinationBuilderExtensions.HealthCheckName];
	}

	[Fact]
	public async Task Reachable_redis_is_healthy_with_the_ping_time() {
		var connection = Connection(() => Task.FromResult(TimeSpan.FromMilliseconds(3)));

		var entry = await Check(s => {
			s.AddSingleton(connection);
			s.AddCoordination(c => c.UseRedis(healthCheck: true));
		});

		entry.Status.Should().Be(HealthStatus.Healthy);
		entry.Data["ping_ms"].Should().Be(3.0);
	}

	[Fact]
	public async Task Unreachable_redis_is_degraded_not_unhealthy() {
		var failure = new TimeoutException("No connection is available");
		var connection = Connection(() => Task.FromException<TimeSpan>(failure));

		var entry = await Check(s => {
			s.AddSingleton(connection);
			s.AddCoordination(c => c.UseRedis(healthCheck: true));
		});

		entry.Status.Should().Be(HealthStatus.Degraded);
		entry.Exception.Should().BeSameAs(failure);
	}

	[Fact]
	public async Task The_connection_key_given_to_UseRedis_is_the_one_checked() {
		var unkeyed = Connection(() => Task.FromException<TimeSpan>(new InvalidOperationException("wrong connection")));
		var keyed = Connection(() => Task.FromResult(TimeSpan.FromMilliseconds(1)));

		var entry = await Check(s => {
			s.AddSingleton(unkeyed);
			s.AddKeyedSingleton("coordination", keyed);
			s.AddCoordination(c => c.UseRedis("coordination", healthCheck: true));
		});

		entry.Status.Should().Be(HealthStatus.Healthy);
	}

	[Fact]
	public async Task The_health_check_is_off_by_default() {
		var services = new ServiceCollection();
		services.AddSingleton(typeof(ILogger<>), typeof(NullLogger<>));
		services.AddSingleton(Connection(() => Task.FromResult(TimeSpan.Zero)));
		services.AddOptions();
		services.AddCoordination(c => c.UseRedis());
		services.AddHealthChecks();
		await using var provider = services.BuildServiceProvider();

		var report = await provider.GetRequiredService<HealthCheckService>().CheckHealthAsync();

		report.Entries.Should().BeEmpty();
	}

	[Fact]
	public async Task Asking_twice_adds_one_health_check() {
		var services = new ServiceCollection();
		services.AddSingleton(typeof(ILogger<>), typeof(NullLogger<>));
		services.AddSingleton(Connection(() => Task.FromResult(TimeSpan.Zero)));
		services.AddCoordination(c => c.UseRedis(healthCheck: true));
		services.AddCoordination(c => c.UseRedis(healthCheck: true));
		await using var provider = services.BuildServiceProvider();

		var report = await provider.GetRequiredService<HealthCheckService>().CheckHealthAsync();

		report.Entries.Keys.Should().Equal(RedisCoordinationBuilderExtensions.HealthCheckName);
	}

}
