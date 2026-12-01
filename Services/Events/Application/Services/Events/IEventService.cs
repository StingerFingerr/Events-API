using Events.Application.DTOs.Events.Incoming;
using Events.Application.DTOs.Events.Results;

namespace Events.Application.Services.Events;

public interface IEventService
{
    Task<EventDto> GetEventById(Guid id, CancellationToken cancellationToken = default);
    Task<List<EventDto>> GetTopEvents(CancellationToken cancellationToken = default);
    Task<EventDto> CreateEvent(CreateEventDto eventData, CancellationToken cancellationToken = default);
    Task<EventDto> UpdateEvent(Guid id, CreateEventDto eventData, CancellationToken cancellationToken = default);
    Task<EventDto> UpdateEvent(Guid id, string newTitle, CancellationToken cancellationToken = default);
    Task DeleteEvent(Guid id, CancellationToken cancellationToken = default);
    Task<PaginatedResult<EventDto>> GetEventsByFilters(GetEventsByFiltersDto filters, CancellationToken cancellationToken = default);
}
