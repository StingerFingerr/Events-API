using System.Text.Json;
using Events.Application.Caching;
using Events.Application.DTOs.Events;
using Events.Application.DTOs.Events.Results;
using Events.Application.Repositories.Events;
using Events.Application.Services.Events;
using Events.Domain.Exceptions;
using Events.Domain.Models;
using Events.Infrastructure.Caching;
using Events.Infrastructure.DataAccess;
using Events.Infrastructure.Repositories.Events;
using Events.Presentation.Controllers;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using StackExchange.Redis;

namespace Test;

public class EventsCacheAsideTests
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Controller_ForwardsCancellationThroughServiceToCacheAndRepository(bool top)
    {
        using var cancellation = new CancellationTokenSource();
        var token = cancellation.Token;
        var item = CreateEvent();
        var key = top ? CacheKeys.Top10 : CacheKeys.Event(item.Id);
        var strictCache = new Mock<ICacheService>(MockBehavior.Strict);
        strictCache.Setup(x => x.GetAsync(key, token)).ReturnsAsync((string?)null);
        strictCache.Setup(x => x.SetAsync(key, It.IsAny<string>(), It.IsAny<TimeSpan>(), token))
            .Returns(Task.CompletedTask);
        if (top)
            repository.Setup(x => x.GetTopEventsAsync(token)).ReturnsAsync([item]);
        else
            repository.Setup(x => x.GetByIdAsync(item.Id, token)).ReturnsAsync(item);
        var controller = new EventsController(new EventsService(repository.Object, strictCache.Object, new CacheOptions()));

        if (top) await controller.GetTopEvents(token);
        else await controller.GetEvent(item.Id, token);

        strictCache.VerifyAll();
        repository.VerifyAll();
    }

    [Fact]
    public async Task CacheMiss_UsesSeparateConfiguredTtls()
    {
        var item = CreateEvent();
        repository.Setup(x => x.GetByIdAsync(item.Id, default)).ReturnsAsync(item);
        repository.Setup(x => x.GetTopEventsAsync(default)).ReturnsAsync([item]);
        var options = new CacheOptions { EventTtlSeconds = 45, Top10TtlSeconds = 120 };
        var service = new EventsService(repository.Object, cache.Object, options);

        await service.GetEventById(item.Id);
        await service.GetTopEvents();

        cache.Verify(x => x.SetAsync($"event:{item.Id}", It.IsAny<string>(), TimeSpan.FromSeconds(45)), Times.Once);
        cache.Verify(x => x.SetAsync("events:top10", It.IsAny<string>(), TimeSpan.FromSeconds(120)), Times.Once);
    }

    [Theory]
    [InlineData(0, 300)]
    [InlineData(-1, 300)]
    [InlineData(300, 0)]
    [InlineData(300, -1)]
    public void InvalidTtl_IsRejected(int eventTtl, int topTtl)
    {
        var options = new CacheOptions { EventTtlSeconds = eventTtl, Top10TtlSeconds = topTtl };
        Assert.Throws<InvalidOperationException>(options.Validate);
    }

    private readonly Mock<IEventRepository> repository = new(MockBehavior.Strict);
    private readonly Mock<ICacheService> cache = new();

    private static Event CreateEvent(int total = 100, int sold = 0)
    {
        var item = Event.Create(Guid.NewGuid(), "Test event", DateTime.UtcNow.AddDays(1),
            DateTime.UtcNow.AddDays(2), total);
        if (sold > 0)
            Assert.True(item.TryReserveSeats(sold));
        return item;
    }

    [Fact]
    public async Task GetById_CacheHitDoesNotReadDatabase()
    {
        var dto = CreateEvent().AsDto();
        cache.Setup(x => x.GetAsync($"event:{dto.Id}")).ReturnsAsync(JsonSerializer.Serialize(dto));

        Assert.Equal(dto, await new EventsService(repository.Object, cache.Object, new Events.Application.Caching.CacheOptions()).GetEventById(dto.Id));
        repository.VerifyNoOtherCalls();
        cache.Verify(x => x.SetAsync(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<TimeSpan>()), Times.Never);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("invalid json")]
    public async Task GetById_CacheMissReadsDatabaseAndStoresDtoWithTtl(string? payload)
    {
        var item = CreateEvent();
        var key = $"event:{item.Id}";
        cache.Setup(x => x.GetAsync(key)).ReturnsAsync(payload);
        repository.Setup(x => x.GetByIdAsync(item.Id, default)).ReturnsAsync(item);
        var service = new EventsService(repository.Object, cache.Object, new Events.Application.Caching.CacheOptions());

        Assert.Equal(item.AsDto(), await service.GetEventById(item.Id));
        repository.Verify(x => x.GetByIdAsync(item.Id, default), Times.Once);
        repository.VerifyNoOtherCalls();
        cache.Verify(x => x.SetAsync(key, JsonSerializer.Serialize(item.AsDto()), TimeSpan.FromMinutes(5)), Times.Once);
    }

    [Fact]
    public async Task GetById_NotFoundIsNotCached()
    {
        var id = Guid.NewGuid();
        repository.Setup(x => x.GetByIdAsync(id, default)).ReturnsAsync((Event?)null);

        await Assert.ThrowsAsync<NotFoundException>(() =>
            new EventsService(repository.Object, cache.Object, new Events.Application.Caching.CacheOptions()).GetEventById(id));
        cache.Verify(x => x.SetAsync(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<TimeSpan>()), Times.Never);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Top_CacheHitDoesNotReadDatabase(bool empty)
    {
        var expected = empty ? new List<EventDto>() : new List<EventDto> { CreateEvent().AsDto() };
        cache.Setup(x => x.GetAsync("events:top10")).ReturnsAsync(JsonSerializer.Serialize(expected));

        var result = await new EventsService(repository.Object, cache.Object, new Events.Application.Caching.CacheOptions()).GetTopEvents();

        Assert.Equal(expected, result);
        repository.VerifyNoOtherCalls();
        cache.Verify(x => x.GetAsync("events:top10"), Times.Once);
        cache.VerifyNoOtherCalls();
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Top_CacheMissStoresResultIncludingEmptyList(bool empty)
    {
        var items = empty ? new List<Event>() : new List<Event> { CreateEvent() };
        repository.Setup(x => x.GetTopEventsAsync(default)).ReturnsAsync(items);
        var service = new EventsService(repository.Object, cache.Object, new Events.Application.Caching.CacheOptions());

        var result = await service.GetTopEvents();

        Assert.Equal(items.Select(x => x.AsDto()), result);
        repository.Verify(x => x.GetTopEventsAsync(default), Times.Once);
        repository.VerifyNoOtherCalls();
        cache.Verify(x => x.SetAsync("events:top10", JsonSerializer.Serialize(result), TimeSpan.FromMinutes(10)), Times.Once);
        var controller = new EventsController(service);
        Assert.IsType<List<EventDto>>(Assert.IsType<OkObjectResult>(await controller.GetTopEvents()).Value);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task FirstRead_PopulatesCache_SecondReadDoesNotCallRepository(bool top)
    {
        var item = CreateEvent();
        var key = top ? "events:top10" : $"event:{item.Id}";
        string? stored = null;
        cache.Setup(x => x.GetAsync(key)).ReturnsAsync(() => stored);
        cache.Setup(x => x.SetAsync(key, It.IsAny<string>(), It.IsAny<TimeSpan>()))
            .Callback<string, string, TimeSpan, CancellationToken>((_, value, _, _) => stored = value)
            .Returns(Task.CompletedTask);
        if (top)
            repository.Setup(x => x.GetTopEventsAsync(default)).ReturnsAsync([item]);
        else
            repository.Setup(x => x.GetByIdAsync(item.Id, default)).ReturnsAsync(item);
        var service = new EventsService(repository.Object, cache.Object, new CacheOptions());

        if (top)
        {
            Assert.Equal(await service.GetTopEvents(), await service.GetTopEvents());
            repository.Verify(x => x.GetTopEventsAsync(default), Times.Once);
        }
        else
        {
            Assert.Equal(await service.GetEventById(item.Id), await service.GetEventById(item.Id));
            repository.Verify(x => x.GetByIdAsync(item.Id, default), Times.Once);
        }

        repository.VerifyNoOtherCalls();
        cache.Verify(x => x.GetAsync(key), Times.Exactly(2));
        cache.Verify(x => x.SetAsync(key, It.IsAny<string>(), TimeSpan.FromMinutes(top ? 10 : 5)), Times.Once);
        cache.VerifyNoOtherCalls();
    }

    [Fact]
    public async Task RedisUnavailable_BothReadsReturnDatabaseResults()
    {
        var item = CreateEvent();
        repository.Setup(x => x.GetByIdAsync(item.Id, default)).ReturnsAsync(item);
        repository.Setup(x => x.GetTopEventsAsync(default)).ReturnsAsync([item]);
        var unavailableCache = new RedisCacheService(
            () => throw new RedisConnectionException(ConnectionFailureType.UnableToConnect,
                CommandFlags.None, "Offline", null, CommandStatus.Unknown),
            NullLogger<RedisCacheService>.Instance);
        var service = new EventsService(repository.Object, unavailableCache, new Events.Application.Caching.CacheOptions());

        Assert.Equal(item.AsDto(), await service.GetEventById(item.Id));
        Assert.Equal(item.AsDto(), Assert.Single(await service.GetTopEvents()));
    }

    [Fact]
    public async Task TopRepository_OrdersByFractionRatherThanSoldCountAndLimitsToTen()
    {
        var options = new DbContextOptionsBuilder<EventsDbContext>()
            .UseInMemoryDatabase(Guid.NewGuid().ToString()).Options;
        await using var context = new EventsDbContext(options);
        var highest = CreateEvent(10, 9);
        var next = CreateEvent(1000, 800);
        var heldOnly = CreateEvent(10);
        Assert.True(heldOnly.TryHoldSeats(10));
        context.Events.AddRange(highest, next, heldOnly);
        context.Events.AddRange(Enumerable.Range(1, 10).Select(i => CreateEvent(100, i)));
        await context.SaveChangesAsync();
        context.ChangeTracker.Clear();

        var result = await new EventRepository(context).GetTopEventsAsync();

        Assert.Equal(10, result.Count);
        Assert.Equal(highest.Id, result[0].Id);
        Assert.Equal(next.Id, result[1].Id);
        Assert.DoesNotContain(result, x => x.Id == heldOnly.Id);
        Assert.Equal(Enumerable.Range(3, 8).Reverse(), result.Skip(2).Select(x => x.TotalSeats - x.AvailableSeats));
        Assert.Empty(context.ChangeTracker.Entries());
    }
}
