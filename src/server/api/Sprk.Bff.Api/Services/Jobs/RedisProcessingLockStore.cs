using Microsoft.Extensions.Options;
using Sprk.Bff.Api.Configuration;
using StackExchange.Redis;

namespace Sprk.Bff.Api.Services.Jobs;

/// <summary>
/// <see cref="IProcessingLockStore"/> over the BFF's existing Redis connection (ADR-009), the approach of
/// <c>Infrastructure/Scheduling/RedisScheduledJobLease</c>: no new store or package.
/// </summary>
/// <remarks>
/// <para><b>Keys</b> are Redis strings, prefixed with <see cref="RedisOptions.InstanceName"/> like every raw-Redis key the BFF writes. The
/// take is <c>SET NX PX</c>; replace and remove compare the value inside a Redis transaction, never in a script (the managed cache grants no
/// scripting).</para>
/// <para><b>Failures</b> surface as <see cref="ProcessingLockUnavailableException"/>. A command that timed out may still have been carried
/// out; the caller of <see cref="TakeAsync"/> deals with that.</para>
/// </remarks>
public sealed class RedisProcessingLockStore : IProcessingLockStore
{
    private readonly IConnectionMultiplexer _redis;
    private readonly string _keyPrefix;

    public RedisProcessingLockStore(IConnectionMultiplexer redis, IOptions<RedisOptions> redisOptions)
    {
        _redis = redis ?? throw new ArgumentNullException(nameof(redis));
        ArgumentNullException.ThrowIfNull(redisOptions);
        _keyPrefix = redisOptions.Value.InstanceName ?? string.Empty;
    }

    /// <inheritdoc />
    public Task<string?> ReadAsync(string key) =>
        RunAsync(key, "read", async (db, redisKey) => (string?)await db.StringGetAsync(redisKey).ConfigureAwait(false));

    /// <inheritdoc />
    public Task<bool> TakeAsync(string key, string value, TimeSpan duration) =>
        RunAsync(key, "take", (db, redisKey) => db.LockTakeAsync(redisKey, value, duration));

    /// <inheritdoc />
    public Task<bool> ReplaceAsync(string key, string expected, string value, TimeSpan duration) =>
        RunAsync(key, "replace", async (db, redisKey) =>
        {
            var transaction = db.CreateTransaction();
            transaction.AddCondition(Condition.StringEqual(redisKey, expected));
            // keepTtl: false explicitly, as RedisScheduledJobLease does: it pins the overload, and the lock gets a fresh expiry.
            var write = transaction.StringSetAsync(redisKey, value, expiry: duration, keepTtl: false);

            // False when the condition failed: the lock expired, or somebody else wrote it first.
            return await transaction.ExecuteAsync().ConfigureAwait(false) && await write.ConfigureAwait(false);
        });

    /// <inheritdoc />
    public Task<bool> RemoveAsync(string key, string expected) =>
        RunAsync(key, "release", (db, redisKey) => db.LockReleaseAsync(redisKey, expected));

    private async Task<T> RunAsync<T>(string key, string action, Func<IDatabase, RedisKey, Task<T>> command)
    {
        if (!_redis.IsConnected)
        {
            throw new ProcessingLockUnavailableException($"Redis is not connected; cannot {action} the processing lock '{key}'.");
        }

        try
        {
            return await command(_redis.GetDatabase(), _keyPrefix + key).ConfigureAwait(false);
        }
        catch (Exception ex) when (IsStoreFailure(ex))
        {
            throw new ProcessingLockUnavailableException($"Redis could not {action} the processing lock '{key}': {ex.Message}", ex);
        }
    }

    /// <summary>The scheduler lease's classification, plus the two that are neither a <see cref="RedisException"/> nor a time-out: a command
    /// the client refused, and one it cancelled because the connection was closed (no caller token reaches these commands).</summary>
    private static bool IsStoreFailure(Exception ex) =>
        ex is RedisException or RedisCommandException or TimeoutException or ObjectDisposedException or OperationCanceledException;
}
