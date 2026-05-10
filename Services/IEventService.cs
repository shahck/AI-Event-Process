using AIEventProcessor.API.DTOs;

namespace AIEventProcessor.API.Services;

public interface IEventService
{
    Task<EventResponse> IngestEventAsync(EventRequest request, CancellationToken ct = default);
    Task<BulkInsertResult> IngestBulkAsync(IReadOnlyList<EventRequest> requests, CancellationToken ct = default);
    Task<IReadOnlyList<EventResponse>> QueryEventsAsync(EventQueryParams query, CancellationToken ct = default);
    Task<IReadOnlyList<DeviceSummary>> GetSummaryAsync(CancellationToken ct = default);
}
