namespace Cirreum.Coordination.Redis.Tests;

using StackExchange.Redis;

public sealed class RedisLeaseProviderTests {

	private static (RedisLeaseProvider provider, IDatabase database) Build(CoordinationScope? scope = null) {
		var database = Substitute.For<IDatabase>();
		var connection = Substitute.For<IConnectionMultiplexer>();
		connection.GetDatabase(Arg.Any<int>(), Arg.Any<object?>()).Returns(database);
		return (new RedisLeaseProvider(connection, scope), database);
	}

	private static void ScriptReturns(IDatabase database, RedisResult result)
		=> database
			.ScriptEvaluateAsync(Arg.Any<string>(), Arg.Any<RedisKey[]?>(), Arg.Any<RedisValue[]?>(), Arg.Any<CommandFlags>())
			.Returns(result);

	[Fact]
	public async Task Acquiring_returns_the_lease_with_the_number_the_script_gave() {
		var (provider, database) = Build();
		RedisValue[]? sent = null;
		database
			.ScriptEvaluateAsync(Arg.Any<string>(), Arg.Any<RedisKey[]?>(), Arg.Do<RedisValue[]?>(v => sent = v), Arg.Any<CommandFlags>())
			.Returns(RedisResult.Create((RedisValue)"1734567890123"));

		var lease = await provider.TryAcquireAsync("nightly", TimeSpan.FromSeconds(30));

		lease.Should().NotBeNull();
		lease!.Name.Should().Be("nightly");
		lease.FencingNumber.Should().Be(1734567890123);
		sent![0].ToString().Should().Be(lease.Token);
		((long)sent[1]).Should().Be(30_000);
	}

	[Fact]
	public async Task Acquiring_a_lease_someone_holds_returns_null() {
		var (provider, database) = Build();
		ScriptReturns(database, RedisResult.Create(RedisValue.Null));

		var lease = await provider.TryAcquireAsync("nightly", TimeSpan.FromSeconds(30));

		lease.Should().BeNull();
	}

	[Fact]
	public async Task The_lease_and_its_fencing_number_share_a_hash_tag() {
		var (provider, database) = Build(CoordinationScope.For("MyApp", "Production"));
		RedisKey[]? keys = null;
		database
			.ScriptEvaluateAsync(Arg.Any<string>(), Arg.Do<RedisKey[]?>(k => keys = k), Arg.Any<RedisValue[]?>(), Arg.Any<CommandFlags>())
			.Returns(RedisResult.Create(RedisValue.Null));

		await provider.TryAcquireAsync("nightly", TimeSpan.FromSeconds(30));

		keys!.Select(k => k.ToString()).Should().Equal(
			"cirreum:coordination:MyApp:Production:lease:{nightly}",
			"cirreum:coordination:MyApp:Production:lease:{nightly}:fencing");
	}

	[Theory]
	[InlineData(1, true)]
	[InlineData(0, false)]
	public async Task Renewing_reports_whether_the_token_still_held_the_lease(long scriptResult, bool renewed) {
		var (provider, database) = Build();
		RedisValue[]? sent = null;
		database
			.ScriptEvaluateAsync(Arg.Any<string>(), Arg.Any<RedisKey[]?>(), Arg.Do<RedisValue[]?>(v => sent = v), Arg.Any<CommandFlags>())
			.Returns(RedisResult.Create((RedisValue)scriptResult));
		var lease = new Lease("nightly", "token-1", 1);

		var result = await provider.TryRenewAsync(lease, TimeSpan.FromSeconds(10));

		result.Should().Be(renewed);
		sent![0].ToString().Should().Be("token-1");
	}

	[Fact]
	public async Task Releasing_sends_the_token_of_the_lease() {
		var (provider, database) = Build();
		RedisValue[]? sent = null;
		database
			.ScriptEvaluateAsync(Arg.Any<string>(), Arg.Any<RedisKey[]?>(), Arg.Do<RedisValue[]?>(v => sent = v), Arg.Any<CommandFlags>())
			.Returns(RedisResult.Create((RedisValue)1));

		await provider.ReleaseAsync(new Lease("nightly", "token-1", 1));

		sent!.Should().ContainSingle().Which.ToString().Should().Be("token-1");
	}

	[Theory]
	[InlineData(0)]
	[InlineData(-1)]
	public async Task A_duration_that_is_not_positive_is_refused_without_touching_redis(int seconds) {
		var (provider, database) = Build();

		var act = async () => await provider.TryAcquireAsync("nightly", TimeSpan.FromSeconds(seconds));

		await act.Should().ThrowAsync<ArgumentOutOfRangeException>();
		database.ReceivedCalls().Should().BeEmpty();
	}

	[Fact]
	public async Task A_cancelled_token_is_honored_without_touching_redis() {
		var (provider, database) = Build();

		var act = async () => await provider.TryAcquireAsync("nightly", TimeSpan.FromSeconds(30), new CancellationToken(canceled: true));

		await act.Should().ThrowAsync<OperationCanceledException>();
		database.ReceivedCalls().Should().BeEmpty();
	}

}
