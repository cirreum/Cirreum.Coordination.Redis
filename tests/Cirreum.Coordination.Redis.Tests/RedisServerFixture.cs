namespace Cirreum.Coordination.Redis.Tests;

using StackExchange.Redis;
using System.Diagnostics;
using System.Net;
using System.Net.Sockets;

/// <summary>
/// A real Redis server for the live tests: the one <c>REDIS_TEST_CONNECTION</c> names, or a <c>redis:8-alpine</c>
/// container started on a free port with Docker and removed afterwards.
/// </summary>
public sealed class RedisServerFixture : IAsyncLifetime {

	private string? _container;

	public string Configuration { get; private set; } = "";

	public async Task InitializeAsync() {
		var configured = Environment.GetEnvironmentVariable("REDIS_TEST_CONNECTION");
		if (!string.IsNullOrWhiteSpace(configured)) {
			this.Configuration = configured;
			return;
		}

		var port = FreePort();
		this._container = (await Docker($"run -d --rm -p 127.0.0.1:{port}:6379 redis:8-alpine")).Trim();
		this.Configuration = $"127.0.0.1:{port},allowAdmin=true,abortConnect=false";

		var deadline = DateTime.UtcNow.AddSeconds(30);
		while (true) {
			try {
				await using var probe = await ConnectionMultiplexer.ConnectAsync(this.Configuration);
				await probe.GetDatabase().PingAsync();
				return;
			} catch (Exception) when (DateTime.UtcNow < deadline) {
				await Task.Delay(250);
			}
		}
	}

	public Task<ConnectionMultiplexer> ConnectAsync() => ConnectionMultiplexer.ConnectAsync(this.Configuration);

	public async Task DisposeAsync() {
		if (this._container is not null) {
			await Docker($"rm -f {this._container}");
		}
	}

	private static async Task<string> Docker(string arguments) {
		using var process = Process.Start(new ProcessStartInfo("docker", arguments) {
			RedirectStandardOutput = true,
			RedirectStandardError = true,
			UseShellExecute = false
		}) ?? throw new InvalidOperationException("Docker could not be started. Set REDIS_TEST_CONNECTION or install Docker.");
		var output = await process.StandardOutput.ReadToEndAsync();
		var error = await process.StandardError.ReadToEndAsync();
		await process.WaitForExitAsync();
		if (process.ExitCode != 0) {
			throw new InvalidOperationException(
				$"docker {arguments} failed: {error}. Set REDIS_TEST_CONNECTION or start Docker.");
		}
		return output;
	}

	private static int FreePort() {
		using var listener = new TcpListener(IPAddress.Loopback, 0);
		listener.Start();
		return ((IPEndPoint)listener.LocalEndpoint).Port;
	}

}
