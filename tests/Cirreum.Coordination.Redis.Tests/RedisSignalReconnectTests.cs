namespace Cirreum.Coordination.Redis.Tests;

using Microsoft.Extensions.Logging;
using StackExchange.Redis;
using System.Net;

public sealed class RedisSignalReconnectTests {

	private readonly IConnectionMultiplexer _connection = Substitute.For<IConnectionMultiplexer>();
	private readonly ISubscriber _subscriber = Substitute.For<ISubscriber>();
	private Action<RedisChannel, RedisValue>? _callback;

	public RedisSignalReconnectTests() {
		this._connection.GetSubscriber(Arg.Any<object?>()).Returns(this._subscriber);
		this._subscriber
			.SubscribeAsync(Arg.Any<RedisChannel>(), Arg.Do<Action<RedisChannel, RedisValue>>(a => this._callback = a), Arg.Any<CommandFlags>())
			.Returns(Task.CompletedTask);
	}

	private void Restore(ConnectionType type) {
		var args = new ConnectionFailedEventArgs(
			this._connection, new DnsEndPoint("redis", 6379), type, ConnectionFailureType.SocketFailure, new IOException("socket closed"), "redis");
		this._connection.ConnectionRestored += Raise.EventWith(this._connection, args);
	}

	[Fact]
	public async Task A_restored_subscription_connection_calls_onReconnected() {
		var broadcaster = new RedisSignalBroadcaster(this._connection);
		var reconnected = new TaskCompletionSource();

		await broadcaster.SubscribeAsync("auth-events", (_, _) => ValueTask.CompletedTask, _ => {
			reconnected.TrySetResult();
			return ValueTask.CompletedTask;
		});
		this.Restore(ConnectionType.Subscription);

		await reconnected.Task.WaitAsync(TimeSpan.FromSeconds(5));
	}

	[Fact]
	public async Task A_restored_interactive_connection_does_not_call_onReconnected() {
		var broadcaster = new RedisSignalBroadcaster(this._connection);
		var calls = 0;
		var handled = new TaskCompletionSource();

		await broadcaster.SubscribeAsync("auth-events", (_, _) => {
			handled.TrySetResult();
			return ValueTask.CompletedTask;
		}, _ => {
			Interlocked.Increment(ref calls);
			return ValueTask.CompletedTask;
		});
		this.Restore(ConnectionType.Interactive);
		this._callback!(default, "x"u8.ToArray());
		await handled.Task.WaitAsync(TimeSpan.FromSeconds(5));

		calls.Should().Be(0);
	}

	[Fact]
	public async Task onReconnected_waits_for_the_handler_that_is_running() {
		var broadcaster = new RedisSignalBroadcaster(this._connection);
		var release = new TaskCompletionSource();
		var order = new List<string>();
		var reconnected = new TaskCompletionSource();

		await broadcaster.SubscribeAsync("auth-events", async (_, _) => {
			await release.Task;
			lock (order) { order.Add("handler"); }
		}, _ => {
			lock (order) { order.Add("reconnected"); }
			reconnected.TrySetResult();
			return ValueTask.CompletedTask;
		});
		this._callback!(default, "x"u8.ToArray());
		this.Restore(ConnectionType.Subscription);
		await Task.Delay(100);
		lock (order) { order.Should().BeEmpty(); }

		release.SetResult();
		await reconnected.Task.WaitAsync(TimeSpan.FromSeconds(5));

		order.Should().Equal("handler", "reconnected");
	}

	[Fact]
	public async Task A_failed_handler_is_logged() {
		var logger = Substitute.For<ILogger<RedisSignalBroadcaster>>();
		logger.IsEnabled(Arg.Any<LogLevel>()).Returns(true);
		var broadcaster = new RedisSignalBroadcaster(this._connection, null, logger);
		var failure = new InvalidOperationException("handler fault");
		var handled = new TaskCompletionSource();

		await broadcaster.SubscribeAsync("auth-events", (_, _) => {
			handled.TrySetResult();
			throw failure;
		});
		this._callback!(default, "x"u8.ToArray());
		await handled.Task.WaitAsync(TimeSpan.FromSeconds(5));
		await Task.Delay(100);

		logger.Received(1).Log(
			LogLevel.Error,
			Arg.Any<EventId>(),
			Arg.Any<object>(),
			failure,
			Arg.Any<Func<object, Exception?, string>>());
	}

}
