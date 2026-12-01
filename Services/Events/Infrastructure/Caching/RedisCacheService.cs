using System.Net.Sockets;
using Events.Application.Caching;
using Microsoft.Extensions.Logging;
using StackExchange.Redis;

namespace Events.Infrastructure.Caching;

public sealed class RedisCacheService(
    Func<IConnectionMultiplexer> getConnection,
    ILogger<RedisCacheService> logger) : ICacheService
{
    private async Task<IDatabase> GetDatabaseAsync(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        // Initial synchronous DI connection creation must not block request cancellation.
        var connection = await Task.Run(getConnection, cancellationToken).WaitAsync(cancellationToken);
        cancellationToken.ThrowIfCancellationRequested();
        return connection.GetDatabase();
    }

    public async Task<string?> GetAsync(string key, CancellationToken cancellationToken = default)
    {
        try
        {
            var database = await GetDatabaseAsync(cancellationToken);
            var value = await database.StringGetAsync(key).WaitAsync(cancellationToken);
            return value.IsNull ? null : value.ToString();
        }
        catch (Exception exception) when (exception is RedisException or RedisTimeoutException or SocketException)
        {
            logger.LogWarning(exception, "Redis read failed; treating the request as a cache miss.");
            return null;
        }
    }

    public async Task SetAsync(string key, string value, TimeSpan timeToLive, CancellationToken cancellationToken = default)
    {
        ArgumentOutOfRangeException.ThrowIfLessThanOrEqual(timeToLive, TimeSpan.Zero);

        try
        {
            var database = await GetDatabaseAsync(cancellationToken);
            await database.StringSetAsync(
                key, value, timeToLive, keepTtl: false, when: When.Always, flags: CommandFlags.None)
                .WaitAsync(cancellationToken);
        }
        catch (Exception exception) when (exception is RedisException or RedisTimeoutException or SocketException)
        {
            logger.LogWarning(exception, "Redis write failed; skipping cache update.");
        }
    }

    public async Task RemoveAsync(string key, CancellationToken cancellationToken = default)
    {
        try
        {
            var database = await GetDatabaseAsync(cancellationToken);
            await database.KeyDeleteAsync(key).WaitAsync(cancellationToken);
        }
        catch (Exception exception) when (exception is RedisException or RedisTimeoutException or SocketException)
        {
            logger.LogWarning(exception, "Redis delete failed; skipping cache invalidation.");
        }
    }
}
