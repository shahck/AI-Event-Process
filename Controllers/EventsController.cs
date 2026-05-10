using AIEventProcessor.API.DTOs;
using AIEventProcessor.API.Services;
using Microsoft.AspNetCore.Mvc;

namespace AIEventProcessor.API.Controllers;

[ApiController]
[Route("api/events")]
[Produces("application/json")]
public class EventsController : ControllerBase
{
    private readonly IEventService _eventService;
    private readonly ILogger<EventsController> _logger;

    public EventsController(IEventService eventService, ILogger<EventsController> logger)
    {
        _eventService = eventService;
        _logger = logger;
    }

    /// <summary>
    /// Ingest a single device event.
    /// </summary>
    [HttpPost]
    [ProducesResponseType(typeof(EventResponse), StatusCodes.Status201Created)]
    [ProducesResponseType(typeof(ValidationProblemDetails), StatusCodes.Status400BadRequest)]
    public async Task<IActionResult> IngestEvent(
        [FromBody] EventRequest request,
        CancellationToken ct)
    {
        var result = await _eventService.IngestEventAsync(request, ct);
        return CreatedAtAction(nameof(GetEvents), new { deviceId = result.DeviceId }, result);
    }

    /// <summary>
    /// Ingest up to 10,000 events in a single optimised bulk operation.
    /// </summary>
    [HttpPost("bulk")]
    [ProducesResponseType(typeof(BulkInsertResult), StatusCodes.Status202Accepted)]
    [ProducesResponseType(typeof(ValidationProblemDetails), StatusCodes.Status400BadRequest)]
    public async Task<IActionResult> IngestBulk(
        [FromBody] BulkEventRequest request,
        CancellationToken ct)
    {
        if (request.Events.Count == 0)
            return BadRequest(new { error = "Events list must not be empty." });

        if (request.Events.Count > 10_000)
            return BadRequest(new { error = "Maximum 10,000 events per bulk request." });

        var result = await _eventService.IngestBulkAsync(request.Events, ct);
        return Accepted(result);
    }

    /// <summary>
    /// Query events with optional filters: deviceId, date range, status.
    /// Supports pagination via page / pageSize.
    /// </summary>
    [HttpGet]
    [ProducesResponseType(typeof(IReadOnlyList<EventResponse>), StatusCodes.Status200OK)]
    public async Task<IActionResult> GetEvents(
        [FromQuery] EventQueryParams query,
        CancellationToken ct)
    {
        var events = await _eventService.QueryEventsAsync(query, ct);
        return Ok(events);
    }

    /// <summary>
    /// Return per-device aggregated summary: avg / max / min temperature and event count.
    /// </summary>
    [HttpGet("summary")]
    [ProducesResponseType(typeof(IReadOnlyList<DeviceSummary>), StatusCodes.Status200OK)]
    public async Task<IActionResult> GetSummary(CancellationToken ct)
    {
        var summary = await _eventService.GetSummaryAsync(ct);
        return Ok(summary);
    }
}
