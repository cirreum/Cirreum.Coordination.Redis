namespace Cirreum.Coordination.Redis.Tests;

using StackExchange.Redis;

/// <summary>
/// Covers what only a real Redis can show: that the claims, counters and lease scripts are atomic and expire.
/// </summary>
public sealed class LiveRedisTests(RedisServerFixture redis) : IClassFixture<RedisServerFixture>, IAsyncLifetime {

	private ConnectionMultiplexer _first = null!;
	private ConnectionMultiplexer _second = null!;
	private readonly CoordinationScope _scope = new($"test-{Guid.NewGuid():N}");

	public async Task InitializeAsync() {
		this._first = await redis.ConnectAsync();
		this._second = await redis.ConnectAsync();
	}

	public async Task DisposeAsync() {
		await this._first.DisposeAsync();
		await this._second.DisposeAsync();
	}

	private RedisLeaseProvider Leases(ConnectionMultiplexer connection) => new(connection, this._scope);

	[Fact]
	public async Task Concurrent_claims_admit_exactly_one() {
		var guards = new[] { new RedisReplayGuard(this._first, this._scope), new RedisReplayGuard(this._second, this._scope) };

		var results = await Task.WhenAll(Enumerable.Range(0, 40)
			.Select(i => guards[i % 2].TryClaimAsync("nonce-1", TimeSpan.FromMinutes(1)).AsTask()));

		results.Count(r => r).Should().Be(1);
	}

	[Fact]
	public async Task An_expired_claim_can_be_claimed_again() {
		var guard = new RedisReplayGuard(this._first, this._scope);

		(await guard.TryClaimAsync("nonce-2", TimeSpan.FromMilliseconds(200))).Should().BeTrue();
		await Task.Delay(500);

		(await guard.TryClaimAsync("nonce-2", TimeSpan.FromMinutes(1))).Should().BeTrue();
	}

	[Fact]
	public async Task The_throttle_enforces_its_limit_across_connections() {
		var throttles = new[] { new RedisRequestThrottle(this._first, this._scope), new RedisRequestThrottle(this._second, this._scope) };

		var outcomes = await Task.WhenAll(Enumerable.Range(0, 20)
			.Select(i => throttles[i % 2].RecordAsync("client-1", TimeSpan.FromMinutes(1), 5).AsTask()));

		outcomes.Count(o => o.Allowed).Should().Be(5);
		outcomes.Where(o => !o.Allowed).Should().OnlyContain(o => o.RetryAfter > TimeSpan.Zero);
	}

	[Fact]
	public async Task Concurrent_acquires_give_the_lease_to_exactly_one() {
		var providers = new[] { this.Leases(this._first), this.Leases(this._second) };

		var leases = await Task.WhenAll(Enumerable.Range(0, 40)
			.Select(i => providers[i % 2].TryAcquireAsync("job", TimeSpan.FromMinutes(1)).AsTask()));

		leases.Count(l => l is not null).Should().Be(1);
	}

	[Fact]
	public async Task Only_the_holder_renews_and_releases() {
		var provider = this.Leases(this._first);
		var lease = (await provider.TryAcquireAsync("job", TimeSpan.FromSeconds(30)))!;
		var impostor = lease with { Token = "someone-else" };

		(await provider.TryRenewAsync(impostor, TimeSpan.FromSeconds(30))).Should().BeFalse();
		await provider.ReleaseAsync(impostor);
		(await provider.TryAcquireAsync("job", TimeSpan.FromSeconds(30))).Should().BeNull();

		(await provider.TryRenewAsync(lease, TimeSpan.FromSeconds(30))).Should().BeTrue();
		await provider.ReleaseAsync(lease);
		(await provider.TryAcquireAsync("job", TimeSpan.FromSeconds(30))).Should().NotBeNull();
	}

	[Fact]
	public async Task An_expired_lease_cannot_be_renewed_and_goes_to_the_next_holder_with_a_higher_number() {
		var provider = this.Leases(this._first);
		var first = (await provider.TryAcquireAsync("job", TimeSpan.FromMilliseconds(200)))!;
		await Task.Delay(500);

		var renewed = await provider.TryRenewAsync(first, TimeSpan.FromSeconds(30));
		var next = await this.Leases(this._second).TryAcquireAsync("job", TimeSpan.FromSeconds(30));

		renewed.Should().BeFalse();
		next!.FencingNumber.Should().BeGreaterThan(first.FencingNumber);
	}

	[Fact]
	public async Task Fencing_numbers_keep_rising_when_taken_quickly_and_after_their_key_expires() {
		var provider = this.Leases(this._first);
		var numbers = new List<long>();
		for (var i = 0; i < 20; i++) {
			var lease = (await provider.TryAcquireAsync("job", TimeSpan.FromSeconds(30)))!;
			numbers.Add(lease.FencingNumber);
			await provider.ReleaseAsync(lease);
		}
		await this._first.GetDatabase().KeyDeleteAsync(provider.FencingKey("job"));
		var afterExpiry = (await provider.TryAcquireAsync("job", TimeSpan.FromSeconds(30)))!;
		var serverTime = await this._first.GetServers()[0].TimeAsync();

		numbers.Should().BeInAscendingOrder().And.OnlyHaveUniqueItems();
		afterExpiry.FencingNumber.Should().BeGreaterThan(numbers[^1]);
		afterExpiry.FencingNumber.Should().BeCloseTo(new DateTimeOffset(serverTime).ToUnixTimeMilliseconds(), 5_000);
	}

	[Fact]
	public void The_lease_and_its_fencing_number_are_in_one_cluster_slot() {
		var provider = this.Leases(this._first);

		this._first.HashSlot(provider.FencingKey("job")).Should().Be(this._first.HashSlot(provider.LeaseKey("job")));
	}

	[Fact]
	public async Task A_signal_reaches_a_subscriber_on_another_connection() {
		var received = new TaskCompletionSource<string>();
		await new RedisSignalBroadcaster(this._second, this._scope).SubscribeAsync("events", (payload, _) => {
			received.TrySetResult(System.Text.Encoding.UTF8.GetString(payload.Span));
			return ValueTask.CompletedTask;
		});

		await new RedisSignalBroadcaster(this._first, this._scope).PublishAsync("events", "hello"u8.ToArray());

		(await received.Task.WaitAsync(TimeSpan.FromSeconds(5))).Should().Be("hello");
	}

	[Fact]
	public async Task A_dropped_subscription_connection_calls_onReconnected_and_signals_flow_again() {
		var reconnected = new TaskCompletionSource();
		var received = new TaskCompletionSource();
		await new RedisSignalBroadcaster(this._second, this._scope).SubscribeAsync(
			"events",
			(_, _) => {
				received.TrySetResult();
				return ValueTask.CompletedTask;
			},
			_ => {
				reconnected.TrySetResult();
				return ValueTask.CompletedTask;
			});

		await this._first.GetServers()[0].ExecuteAsync("CLIENT", "KILL", "TYPE", "pubsub");
		await reconnected.Task.WaitAsync(TimeSpan.FromSeconds(20));
		var publisher = new RedisSignalBroadcaster(this._first, this._scope);
		var deadline = DateTime.UtcNow.AddSeconds(10);
		while (!received.Task.IsCompleted && DateTime.UtcNow < deadline) {
			await publisher.PublishAsync("events", "again"u8.ToArray());
			await Task.Delay(100);
		}

		received.Task.IsCompleted.Should().BeTrue();
	}

}
