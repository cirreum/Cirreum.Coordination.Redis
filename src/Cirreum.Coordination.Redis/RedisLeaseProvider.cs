namespace Cirreum.Coordination.Redis;

using Cirreum.Coordination;
using StackExchange.Redis;

/// <summary>
/// Redis-backed <see cref="ILeaseProvider"/>. A lease is a key holding the holder's token, set with
/// <c>SET NX PX</c> so one holder has it at a time and Redis drops it at its deadline. The fencing number lives in a
/// second key with the same hash tag, so both are changed by one script, also on a cluster. The number is the higher
/// of the last number + 1 and the server's time in milliseconds, so it keeps rising when that key has expired.
/// Renewing and releasing compare the token in a script, so only the holder can do either. Keys carry the registered
/// <see cref="CoordinationScope"/> when one is present.
/// </summary>
internal sealed class RedisLeaseProvider(IConnectionMultiplexer connection, CoordinationScope? scope = null) : ILeaseProvider {

	// The fencing key outlives the lease, so the numbers keep rising between takings close together; after it expires,
	// the server's time is higher than any number it held.
	private const long FencingKeyMilliseconds = 24 * 60 * 60 * 1000;

	private const string AcquireScript =
		"""
		if not redis.call('SET', KEYS[1], ARGV[1], 'NX', 'PX', ARGV[2]) then
			return false
		end
		local last = tonumber(redis.call('GET', KEYS[2]) or '0')
		local time = redis.call('TIME')
		local now = tonumber(time[1]) * 1000 + math.floor(tonumber(time[2]) / 1000)
		local number = math.max(last + 1, now)
		redis.call('SET', KEYS[2], string.format('%.0f', number), 'PX', ARGV[3])
		return string.format('%.0f', number)
		""";

	private const string RenewScript =
		"""
		if redis.call('GET', KEYS[1]) == ARGV[1] then
			return redis.call('PEXPIRE', KEYS[1], ARGV[2])
		end
		return 0
		""";

	private const string ReleaseScript =
		"""
		if redis.call('GET', KEYS[1]) == ARGV[1] then
			return redis.call('DEL', KEYS[1])
		end
		return 0
		""";

	private readonly string _keyPrefix = RedisCoordinationKeySpace.RootFor(scope) + "lease:";

	/// <inheritdoc />
	public async ValueTask<Lease?> TryAcquireAsync(string name, TimeSpan duration, CancellationToken cancellationToken = default) {
		ArgumentException.ThrowIfNullOrWhiteSpace(name);
		var milliseconds = ToMilliseconds(duration);
		cancellationToken.ThrowIfCancellationRequested();

		var token = Guid.NewGuid().ToString("N");
		var result = await connection.GetDatabase()
			.ScriptEvaluateAsync(
				AcquireScript,
				[this.LeaseKey(name), this.FencingKey(name)],
				[token, milliseconds, Math.Max(milliseconds, FencingKeyMilliseconds)])
			.ConfigureAwait(false);

		if (result.IsNull) {
			return null;
		}
		return new Lease(name, token, long.Parse((string)result!, System.Globalization.CultureInfo.InvariantCulture));
	}

	/// <inheritdoc />
	public async ValueTask<bool> TryRenewAsync(Lease lease, TimeSpan duration, CancellationToken cancellationToken = default) {
		ArgumentNullException.ThrowIfNull(lease);
		var milliseconds = ToMilliseconds(duration);
		cancellationToken.ThrowIfCancellationRequested();

		var result = await connection.GetDatabase()
			.ScriptEvaluateAsync(RenewScript, [this.LeaseKey(lease.Name)], [lease.Token, milliseconds])
			.ConfigureAwait(false);
		return (long)result == 1;
	}

	/// <inheritdoc />
	public async ValueTask ReleaseAsync(Lease lease, CancellationToken cancellationToken = default) {
		ArgumentNullException.ThrowIfNull(lease);
		cancellationToken.ThrowIfCancellationRequested();

		await connection.GetDatabase()
			.ScriptEvaluateAsync(ReleaseScript, [this.LeaseKey(lease.Name)], [lease.Token])
			.ConfigureAwait(false);
	}

	// Both keys begin with the same text, braces included, so they share a hash tag and a cluster slot.
	internal RedisKey LeaseKey(string name) => this._keyPrefix + "{" + name + "}";

	internal RedisKey FencingKey(string name) => this._keyPrefix + "{" + name + "}:fencing";

	private static long ToMilliseconds(TimeSpan duration) {
		if (duration <= TimeSpan.Zero) {
			throw new ArgumentOutOfRangeException(nameof(duration), duration, "The lease duration must be positive.");
		}
		return (long)Math.Ceiling(duration.TotalMilliseconds);
	}

}
