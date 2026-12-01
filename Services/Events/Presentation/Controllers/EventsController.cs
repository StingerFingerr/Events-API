using Events.Application.Services.Events;
using Events.Application.DTOs.Events.Incoming;
using Events.Application.DTOs.Events.Results;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Authorization;

namespace Events.Presentation.Controllers;

[ApiController]
[Route("events")]
[Route("api/events")]
[Produces("application/json")]
public class EventsController(IEventService eventService) : ControllerBase
{
    [HttpGet("top")]
    [ProducesResponseType(typeof(List<EventDto>), StatusCodes.Status200OK)]
    public async Task<IActionResult> GetTopEvents(CancellationToken cancellationToken = default) => Ok(await eventService.GetTopEvents(cancellationToken));

    [HttpGet("{id:guid}")]
    [ProducesResponseType(typeof(EventDto), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status404NotFound)]
    public async Task<IActionResult> GetEvent(Guid id, CancellationToken cancellationToken = default)
    {
        var eventFound = await eventService.GetEventById(id, cancellationToken);
        return Ok(eventFound);
    }

    [HttpGet]
    [ProducesResponseType<List<EventDto>>(StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status400BadRequest)]
    public async Task<IActionResult> GetEvents([FromQuery] GetEventsByFiltersDto filters, CancellationToken cancellationToken = default)
    {
        var eventsByFilters = await eventService.GetEventsByFilters(filters, cancellationToken);
        return Ok(eventsByFilters);
    }

    [Authorize(Roles = "Admin")]
    [HttpPost]
    [ProducesResponseType(typeof(EventDto), StatusCodes.Status201Created)]
    [ProducesResponseType(typeof(string), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status409Conflict)]
    public async Task<IActionResult> PostEvent([FromBody] CreateEventDto eventData, CancellationToken cancellationToken = default)
    {
        var createdEvent = await eventService.CreateEvent(eventData, cancellationToken);
        return CreatedAtAction(
            nameof(GetEvent),
            new { id = createdEvent.Id },
            createdEvent);
    }

    [Authorize(Roles = "Admin")]
    [HttpPatch("{id:guid}")]
    [ProducesResponseType(typeof(EventDto), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status404NotFound)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status409Conflict)]
    public async Task<IActionResult> PatchEvent(Guid id, [FromBody] UpdateTitleDto dto, CancellationToken cancellationToken = default)
    {
        var updatedEvent = await eventService.UpdateEvent(id, dto.Title, cancellationToken);
        return Ok(updatedEvent);
    }

    [Authorize(Roles = "Admin")]
    [HttpPut("{id:guid}")]
    [ProducesResponseType(typeof(EventDto), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status404NotFound)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status409Conflict)]
    public async Task<IActionResult> PutEvent(Guid id, CreateEventDto newEventData, CancellationToken cancellationToken = default)
    {
        var updatedEvent = await eventService.UpdateEvent(id, newEventData, cancellationToken);
        return Ok(updatedEvent);
    }

    [Authorize(Roles = "Admin")]
    [HttpDelete("{id:guid}")]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status404NotFound)]
    public async Task<IActionResult> DeleteEvent(Guid id, CancellationToken cancellationToken = default)
    {
        await eventService.DeleteEvent(id, cancellationToken);
        return NoContent();
    }
}
