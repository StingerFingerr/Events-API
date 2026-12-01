using DotNet.Testcontainers.Builders;
using DotNet.Testcontainers.Containers;
using Events.Infrastructure.Caching;
using Microsoft.Extensions.Logging.Abstractions;
using StackExchange.Redis;

namespace Integration_tests;

public sealed class RedisCacheIntegrationTests : IAsyncLifetime
{
    private readonly IContainer container = new ContainerBuilder("redis:7.2-alpine")
        .WithPortBinding(6379, true)
        .WithWaitStrategy(Wait.ForUnixContainer().UntilCommandIsCompleted("redis-cli", "ping"))
        .Build();
    private ConnectionMultiplexer connection = null!;
    private RedisCacheService cache = null!;

    public async Task InitializeAsync()
    {
        await container.StartAsync();
        connection = await ConnectionMultiplexer.ConnectAsync(
            $"{container.Hostname}:{container.GetMappedPublicPort(6379)}");
        cache = new RedisCacheService(() => connection, NullLogger<RedisCacheService>.Instance);
    }

    public async Task DisposeAsync()
    {
        connection?.Dispose();
        await container.DisposeAsync();
    }

    [Fact]
    public async Task SetGetTtlRemove_UsesRealRedis()
    {
        var key = $"test:{Guid.NewGuid()}";
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        var ttl = TimeSpan.FromSeconds(20);
        await cache.SetAsync(key, "value", ttl, timeout.Token);

        Assert.Equal("value", await cache.GetAsync(key, timeout.Token));
        var remaining = await connection.GetDatabase().KeyTimeToLiveAsync(key);
        Assert.NotNull(remaining);
        Assert.InRange(remaining.Value, TimeSpan.FromMilliseconds(1), ttl);

        await cache.RemoveAsync(key, timeout.Token);
        Assert.Null(await cache.GetAsync(key, timeout.Token));
        Assert.False(await connection.GetDatabase().KeyExistsAsync(key));
    }

    [Fact]
    public async Task ExpiredEntry_ReturnsCacheMiss()
    {
        var key = $"test:{Guid.NewGuid()}";
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        await cache.SetAsync(key, "short-lived", TimeSpan.FromMilliseconds(200), timeout.Token);
        while (await cache.GetAsync(key, timeout.Token) is not null)
            await Task.Delay(50, timeout.Token);

        Assert.False(await connection.GetDatabase().KeyExistsAsync(key));
    }
}
