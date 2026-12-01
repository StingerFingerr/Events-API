using Events.Infrastructure.Caching;
using Microsoft.Extensions.Logging;
using Moq;
using StackExchange.Redis;

namespace Test;

public class RedisCacheServiceTests
{
    [Fact]
    public async Task Cancellation_StopsWaitingForInitialConnection()
    {
        using var cancellation = new CancellationTokenSource();
        using var release = new ManualResetEventSlim();
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var finished = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var connection = new Mock<IConnectionMultiplexer>();
        var cache = new RedisCacheService(() =>
        {
            started.TrySetResult();
            release.Wait();
            finished.TrySetResult();
            return connection.Object;
        }, logger.Object);
        var request = cache.GetAsync("key", cancellation.Token);
        try
        {
            await started.Task.WaitAsync(TimeSpan.FromSeconds(5));
            cancellation.Cancel();
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => request.WaitAsync(TimeSpan.FromSeconds(2)));
            VerifyWarnings(0);
        }
        finally
        {
            release.Set();
            await finished.Task.WaitAsync(TimeSpan.FromSeconds(5));
        }
    }

    [Theory]
    [InlineData("get")]
    [InlineData("set")]
    [InlineData("remove")]
    public async Task Cancellation_StopsWaitingForPendingRedisCommand(string operation)
    {
        using var cancellation = new CancellationTokenSource();
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var pendingRead = new TaskCompletionSource<RedisValue>(TaskCreationOptions.RunContinuationsAsynchronously);
        var pendingWrite = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        database.Setup(x => x.StringGetAsync("key", CommandFlags.None))
            .Callback(() => started.TrySetResult()).Returns(pendingRead.Task);
        database.Setup(x => x.StringSetAsync("key", "value", TimeSpan.FromSeconds(30), false, When.Always, CommandFlags.None))
            .Callback(() => started.TrySetResult()).Returns(pendingWrite.Task);
        database.Setup(x => x.KeyDeleteAsync("key", CommandFlags.None))
            .Callback(() => started.TrySetResult()).Returns(pendingWrite.Task);
        var cache = CreateCache();
        Task request = operation switch
        {
            "get" => cache.GetAsync("key", cancellation.Token),
            "set" => cache.SetAsync("key", "value", TimeSpan.FromSeconds(30), cancellation.Token),
            _ => cache.RemoveAsync("key", cancellation.Token)
        };
        try
        {
            await started.Task.WaitAsync(TimeSpan.FromSeconds(5));
            cancellation.Cancel();
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => request.WaitAsync(TimeSpan.FromSeconds(2)));
            VerifyWarnings(0);
        }
        finally
        {
            pendingRead.TrySetResult(RedisValue.Null);
            pendingWrite.TrySetResult(true);
        }
    }

    [Fact]
    public async Task AlreadyCancelled_DoesNotResolveConnection()
    {
        var cache = new RedisCacheService(() => throw new InvalidOperationException("Must not connect"), logger.Object);
        var token = new CancellationToken(true);
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => cache.GetAsync("key", token));
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => cache.SetAsync("key", "value", TimeSpan.FromSeconds(1), token));
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => cache.RemoveAsync("key", token));
        VerifyWarnings(0);
    }

    private readonly Mock<IDatabase> database = new(MockBehavior.Strict);
    private readonly Mock<ILogger<RedisCacheService>> logger = new();

    private RedisCacheService CreateCache()
    {
        var connection = new Mock<IConnectionMultiplexer>();
        connection.Setup(x => x.GetDatabase(-1, null)).Returns(database.Object);
        return new RedisCacheService(() => connection.Object, logger.Object);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("cached value")]
    public async Task Get_ReturnsValueOrCacheMiss(string? value)
    {
        database.Setup(x => x.StringGetAsync("event:1", CommandFlags.None))
            .ReturnsAsync((RedisValue)value);

        Assert.Equal(value, await CreateCache().GetAsync("event:1"));
    }

    [Fact]
    public async Task ReadFailure_ReturnsCacheMissAndLogsWarning()
    {
        database.Setup(x => x.StringGetAsync("event:1", CommandFlags.None))
            .ThrowsAsync(new RedisTimeoutException(CommandFlags.None, "Redis unavailable", CommandStatus.Unknown));

        Assert.Null(await CreateCache().GetAsync("event:1"));
        VerifyWarnings(1);
    }

    [Fact]
    public async Task InitialConnectionFailure_DoesNotEscapeAnyOperation()
    {
        var cache = new RedisCacheService(
            () => throw new RedisConnectionException(ConnectionFailureType.UnableToConnect, CommandFlags.None, "Offline", null, CommandStatus.Unknown),
            logger.Object);

        Assert.Null(await cache.GetAsync("event:1"));
        await cache.SetAsync("event:1", "value", TimeSpan.FromMinutes(1));
        await cache.RemoveAsync("event:1");
        VerifyWarnings(3);
    }

    [Fact]
    public async Task RemoveFailure_IsLoggedAndSuppressed()
    {
        database.Setup(x => x.KeyDeleteAsync("event:1", CommandFlags.None))
            .ThrowsAsync(new RedisTimeoutException(CommandFlags.None, "Redis unavailable", CommandStatus.Unknown));

        await CreateCache().RemoveAsync("event:1");
        VerifyWarnings(1);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Set_UsesRequestedTtlAndSuppressesRedisFailure(bool unavailable)
    {
        var ttl = TimeSpan.FromMinutes(5);
        var setup = database.Setup(x => x.StringSetAsync(
            "event:1", "value", ttl, false, When.Always, CommandFlags.None));
        if (unavailable)
            setup.ThrowsAsync(new RedisTimeoutException(CommandFlags.None, "Redis unavailable", CommandStatus.Unknown));
        else
            setup.ReturnsAsync(true);

        await CreateCache().SetAsync("event:1", "value", ttl);

        database.Verify(x => x.StringSetAsync(
            "event:1", "value", ttl, false, When.Always, CommandFlags.None), Times.Once);
        VerifyWarnings(unavailable ? 1 : 0);
    }

    private void VerifyWarnings(int count) => logger.Verify(x => x.Log(
        LogLevel.Warning,
        It.IsAny<EventId>(),
        It.IsAny<It.IsAnyType>(),
        It.IsAny<Exception>(),
        It.IsAny<Func<It.IsAnyType, Exception?, string>>()), Times.Exactly(count));
}
