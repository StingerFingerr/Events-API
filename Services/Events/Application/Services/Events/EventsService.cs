using Events.Application.DTOs.Events;
using System.ComponentModel.DataAnnotations;
using Events.Domain.Consts;
using Events.Application.DTOs.Events.Incoming;
using Events.Application.DTOs.Events.Results;
using Events.Domain.Exceptions;
using Events.Domain.Models;
using Events.Application.Repositories.Events;
using Events.Application.Caching;
using System.Text.Json;

namespace Events.Application.Services.Events;

public class EventsService(IEventRepository eventRepository, ICacheService cache, CacheOptions cacheOptions) : IEventService
{

    public async Task<EventDto> GetEventById(Guid id, CancellationToken cancellationToken = default)
    {
        var key = CacheKeys.Event(id);
        var cached = await ReadCacheAsync<EventDto>(key, cancellationToken);
        if (cached is not null)
            return cached;

        var eventData = await eventRepository.GetByIdAsync(id, cancellationToken)
            ?? throw new NotFoundException(ErrorsMessages.EventNotFound);
        var result = eventData.AsDto();
        await cache.SetAsync(key, JsonSerializer.Serialize(result), TimeSpan.FromSeconds(cacheOptions.EventTtlSeconds), cancellationToken);
        return result;
    }

    public async Task<List<EventDto>> GetTopEvents(CancellationToken cancellationToken = default)
    {
        const string key = CacheKeys.Top10;
        var cached = await ReadCacheAsync<List<EventDto>>(key, cancellationToken);
        if (cached is not null)
            return cached;

        var events = await eventRepository.GetTopEventsAsync(cancellationToken);
        var result = events.Select(e => e.AsDto()).ToList();
        await cache.SetAsync(key, JsonSerializer.Serialize(result), TimeSpan.FromSeconds(cacheOptions.Top10TtlSeconds), cancellationToken);
        return result;
    }

    private async Task<T?> ReadCacheAsync<T>(string key, CancellationToken cancellationToken) where T : class
    {
        var value = await cache.GetAsync(key, cancellationToken);
        if (value is null)
            return null;

        try
        {
            return JsonSerializer.Deserialize<T>(value);
        }
        catch (JsonException)
        {
            // An invalid cached payload must not prevent reading the source of truth.
            await cache.RemoveAsync(key, cancellationToken);
            return null;
        }
    }

    public async Task<EventDto> CreateEvent(CreateEventDto eventData, CancellationToken cancellationToken = default)
    {
        eventData = NormalizeDates(eventData);
        if (ValidateEventDto(eventData, out var errorMessage))
            throw new ValidationException(errorMessage);

        if (await eventRepository.ExistsByTitleAsync(eventData.Title, cancellationToken))
            throw new ConflictException(ErrorsMessages.EventAlreadyExists);

        var newEvent = Event.Create(Guid.NewGuid(), eventData.Title, eventData.Description, eventData.StartAt,
            eventData.EndAt, eventData.TotalSeats);

        await eventRepository.AddAsync(newEvent, cancellationToken);
        await cache.RemoveAsync(CacheKeys.Top10, cancellationToken);
        return newEvent.AsDto();
    }

    public async Task<EventDto> UpdateEvent(Guid id, CreateEventDto eventData, CancellationToken cancellationToken = default)
    {
        eventData = NormalizeDates(eventData);
        if (ValidateEventDto(eventData, out var errorMessage))
            throw new ValidationException(errorMessage);

        var eventFound = await eventRepository.GetByIdAsync(id, cancellationToken);
        if (eventFound is not null)
        {
            if (!eventFound.TryUpdateCapacity(eventData.TotalSeats))
                throw new ValidationException(ErrorsMessages.EventCapacityCannotBeLessThanReservedSeats);

            eventFound.Title = eventData.Title;
            eventFound.StartAt = eventData.StartAt;
            eventFound.EndAt = eventData.EndAt;
            eventFound.Description = eventData.Description;
            await eventRepository.SaveChangesAsync(cancellationToken);
            await cache.RemoveAsync(CacheKeys.Event(id), cancellationToken);
            await cache.RemoveAsync(CacheKeys.Top10, cancellationToken);
            return eventFound.AsDto();
        }

        throw new NotFoundException(ErrorsMessages.EventNotFound);
    }

    public async Task<EventDto> UpdateEvent(Guid id, string newTitle, CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(newTitle) || newTitle.Length < 5)
            throw new ValidationException(ErrorsMessages.EventTitleIsShort);

        if (await eventRepository.ExistsByTitleAsync(newTitle, cancellationToken))
            throw new ConflictException(ErrorsMessages.EventAlreadyExists);

        var eventFound = await eventRepository.GetByIdAsync(id, cancellationToken);
        if (eventFound is not null)
        {
            eventFound.Title = newTitle;
            await eventRepository.SaveChangesAsync(cancellationToken);
            await cache.RemoveAsync(CacheKeys.Event(id), cancellationToken);
            await cache.RemoveAsync(CacheKeys.Top10, cancellationToken);
            return eventFound.AsDto();
        }

        throw new NotFoundException(ErrorsMessages.EventNotFound);
    }

    public async Task DeleteEvent(Guid id, CancellationToken cancellationToken = default)
    {
        var eventFound = await eventRepository.GetByIdAsync(id, cancellationToken) ?? throw new NotFoundException(ErrorsMessages.EventNotFound);
        if (eventFound.HeldSeats > 0 || eventFound.AvailableSeats != eventFound.TotalSeats)
            throw new ConflictException("Cannot delete an event with reserved seats.");
        await eventRepository.RemoveAsync(eventFound, cancellationToken);
        await cache.RemoveAsync(CacheKeys.Event(id), cancellationToken);
        await cache.RemoveAsync(CacheKeys.Top10, cancellationToken);
    }

    public async Task<PaginatedResult<EventDto>> GetEventsByFilters(GetEventsByFiltersDto filters, CancellationToken cancellationToken = default)
    {
        if (filters.Page < 1 || filters.PageSize < 1)
            throw new ValidationException("Pagination parameters must be greater than or equal to 1.");

        var (events, totalItems) = await eventRepository.GetByFiltersAsync(filters, cancellationToken);
        var items = events.Select(e => e.AsDto()).ToList();
        var totalPages = (int)Math.Ceiling((double)totalItems / filters.PageSize);

        return new PaginatedResult<EventDto>(items, filters.Page, filters.PageSize, totalItems, totalPages);
    }

    private static CreateEventDto NormalizeDates(CreateEventDto eventData) => eventData with
    {
        StartAt = ToUtc(eventData.StartAt, nameof(eventData.StartAt)),
        EndAt = ToUtc(eventData.EndAt, nameof(eventData.EndAt))
    };

    private static DateTime ToUtc(DateTime value, string field)
    {
        if (value.Kind == DateTimeKind.Unspecified)
            throw new ValidationException($"{field} must include a time zone: use Z or an explicit offset such as +03:00.");

        return value.ToUniversalTime();
    }

    private static bool ValidateEventDto(CreateEventDto eventData, out string errorMessage)
    {
        if (string.IsNullOrWhiteSpace(eventData.Title) || eventData.Title.Length < 5)
        {
            errorMessage = ErrorsMessages.EventTitleIsShort;
            return true;
        }

        if (eventData.StartAt < DateTime.UtcNow)
        {
            errorMessage = ErrorsMessages.CannotCreateEventInThePast;
            return true;
        }

        if (eventData.StartAt >= eventData.EndAt)
        {
            errorMessage = ErrorsMessages.CannotCreateEventWithStartLaterThenEnd;
            return true;
        }

        if (eventData.TotalSeats <= 0)
        {
            errorMessage = ErrorsMessages.EventTotalSeatsMustBePositive;
            return true;
        }

        errorMessage = string.Empty;
        return false;
    }
}
