namespace Cirreum.Coordination.Redis;

using Cirreum.Coordination;
using Microsoft.Extensions.Logging;
using StackExchange.Redis;
using System.Threading.Channels;

/// <summary>
/// Redis-backed <see cref="ISignalBroadcaster"/> over Redis pub/sub (<see cref="ISubscriber"/>). Publishes
/// to <c>cirreum:coordination:signal:{channel}</c> — or <c>cirreum:coordination:{scope}:signal:{channel}</c>
/// when a <see cref="CoordinationScope"/> is registered, so applications and environments sharing an
/// instance never hear each other's signals — with native pub/sub semantics: at-most-once, unbuffered, to
/// currently-connected subscribers only, matching the contract's live-signal (not durable message) charter.
/// Signals reach every instance sharing the connection (unlike the single-instance in-memory broadcaster).
/// Blind: it owns no connection configuration, resolving the application-provided
/// <see cref="IConnectionMultiplexer"/> from DI.
/// </summary>
/// <remarks>
/// Each subscription drains through its own sequential pump (a single-reader queue fed from the Redis
/// callback): the handler runs one signal at a time, in arrival order, off the Redis callback thread. When the
/// subscription connection is restored, <c>onReconnected</c> is queued on the same pump, so it never runs at the
/// same time as the handler. A failed handler or callback is logged and never tears down the subscription.
/// </remarks>
internal sealed partial class RedisSignalBroadcaster(
	IConnectionMultiplexer connection,
	CoordinationScope? scope = null,
	ILogger<RedisSignalBroadcaster>? logger = null
) : ISignalBroadcaster {

	private readonly string _channelPrefix = RedisCoordinationKeySpace.RootFor(scope) + "signal:";

	/// <inheritdoc />
	public async ValueTask PublishAsync(
		string channel,
		ReadOnlyMemory<byte> payload,
		CancellationToken cancellationToken = default) {

		ArgumentException.ThrowIfNullOrWhiteSpace(channel);
		cancellationToken.ThrowIfCancellationRequested();

		await connection
			.GetSubscriber()
			.PublishAsync(this.ToRedisChannel(channel), payload)
			.ConfigureAwait(false);
	}

	/// <inheritdoc />
	public async ValueTask SubscribeAsync(
		string channel,
		Func<ReadOnlyMemory<byte>, CancellationToken, ValueTask> handler,
		Func<CancellationToken, ValueTask>? onReconnected,
		CancellationToken cancellationToken = default) {

		ArgumentException.ThrowIfNullOrWhiteSpace(channel);
		ArgumentNullException.ThrowIfNull(handler);
		cancellationToken.ThrowIfCancellationRequested();

		// The pump starts before the Redis subscribe so no signal can arrive without a drain in place; it
		// then lives for the application's lifetime, matching the contract's no-unsubscribe model.
		// A null item marks a restored connection.
		var queue = Channel.CreateUnbounded<byte[]?>(new UnboundedChannelOptions { SingleReader = true });
		_ = this.PumpAsync(channel, queue.Reader, handler, onReconnected);

		if (onReconnected is not null) {
			// Raised once the connection is usable again; the client subscribes again on its own when it reconnects.
			connection.ConnectionRestored += (_, e) => {
				if (e.ConnectionType == ConnectionType.Subscription) {
					queue.Writer.TryWrite(null);
				}
			};
		}

		await connection
			.GetSubscriber()
			.SubscribeAsync(
				this.ToRedisChannel(channel),
				(_, value) => queue.Writer.TryWrite((byte[]?)value ?? []))
			.ConfigureAwait(false);
	}

	private async Task PumpAsync(
		string channel,
		ChannelReader<byte[]?> reader,
		Func<ReadOnlyMemory<byte>, CancellationToken, ValueTask> handler,
		Func<CancellationToken, ValueTask>? onReconnected) {

		await foreach (var payload in reader.ReadAllAsync().ConfigureAwait(false)) {
			try {
				if (payload is null) {
					await onReconnected!(CancellationToken.None).ConfigureAwait(false);
				} else {
					await handler(payload, CancellationToken.None).ConfigureAwait(false);
				}
			} catch (Exception e) {
				// The subscription must outlive a failed handler.
				if (logger is not null) {
					if (payload is null) {
						LogReconnectedFailed(logger, e, channel);
					} else {
						LogHandlerFailed(logger, e, channel);
					}
				}
			}
		}
	}

	private RedisChannel ToRedisChannel(string channel) => RedisChannel.Literal(this._channelPrefix + channel);

	[LoggerMessage(EventId = 1, Level = LogLevel.Error, Message = "A handler for signals on channel '{Channel}' failed.")]
	private static partial void LogHandlerFailed(ILogger logger, Exception exception, string channel);

	[LoggerMessage(EventId = 2, Level = LogLevel.Error, Message = "The reconnection callback for signals on channel '{Channel}' failed.")]
	private static partial void LogReconnectedFailed(ILogger logger, Exception exception, string channel);

}
