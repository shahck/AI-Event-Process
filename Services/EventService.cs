using System.Diagnostics;
using System.Text.Json;
using AIEventProcessor.API.Data;
using AIEventProcessor.API.DTOs;
using AIEventProcessor.API.Models;
using EFCore.BulkExtensions;
using Microsoft.EntityFrameworkCore;

namespace AIEventProcessor.API.Services;

public class EventService : IEventService
{
    private readonly AppDbContext _db;
    private readonly ILogger<EventService> _logger;

    // How many rows to insert per round-trip to Postgres
    private const int BulkBatchSize = 1_000;

    public EventService(AppDbContext db, ILogger<EventService> logger)
    {
        _db = db;
        _logger = logger;
    }

    // ── Single event ingest ───────────────────────────────────────────────────

    public async Task<EventResponse> IngestEventAsync(EventRequest request, CancellationToken ct = default)
    {
        var deviceEntityId = await UpsertDeviceAsync(request.DeviceId, ct);

        var ev = MapToEntity(request, deviceEntityId);

        _db.Events.Add(ev);
        await _db.SaveChangesAsync(ct);

        _logger.LogInformation("Ingested single event for device {DeviceId}", request.DeviceId);

        return MapToResponse(ev);
    }

    // ── Bulk ingest ───────────────────────────────────────────────────────────
    // Strategy:
    //   1. Collect distinct deviceIds → bulk-upsert Devices in one query.
    //   2. Load the resulting Device PKs into a dictionary.
    //   3. Map all EventRequests to Event entities (no DB round-trip per row).
    //   4. BulkInsert in chunks of BulkBatchSize to stay within memory limits.
    //
    // This avoids N+1 queries completely and keeps allocations bounded.

    public async Task<BulkInsertResult> IngestBulkAsync(
        IReadOnlyList<EventRequest> requests, CancellationToken ct = default)
    {
        var sw = Stopwatch.StartNew();

        // 1. Upsert all distinct devices in one statement
        var distinctDeviceIds = requests
            .Select(r => r.DeviceId)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();

        var now = DateTime.UtcNow;
        var devicesToUpsert = distinctDeviceIds.Select(id => new Device
        {
            DeviceId = id,
            FirstSeenAt = now,
            LastSeenAt = now
        }).ToList();

        // ON CONFLICT (DeviceId) DO UPDATE LastSeenAt; fills PKs back into objects
        var upsertConfig = new BulkConfig
        {
            SetOutputIdentity = true,
            PropertiesToIncludeOnUpdate = new List<string> { nameof(Device.LastSeenAt) }
        };
        await _db.BulkInsertOrUpdateAsync(devicesToUpsert, upsertConfig, cancellationToken: ct);

        // 2. Build deviceId → PK lookup (no extra SELECT needed)
        var deviceIdToPk = devicesToUpsert.ToDictionary(
            d => d.DeviceId, d => d.Id, StringComparer.OrdinalIgnoreCase);

        // 3. Map all events in memory (pure CPU, zero I/O)
        var events = requests
            .Select(r => MapToEntity(r, deviceIdToPk[r.DeviceId]))
            .ToList();

        // 4. Stream into Postgres in fixed-size chunks
        var inserted = 0;
        for (var offset = 0; offset < events.Count; offset += BulkBatchSize)
        {
            var chunk = events.Skip(offset).Take(BulkBatchSize).ToList();
            var insertConfig = new BulkConfig();
            await _db.BulkInsertAsync(chunk, insertConfig, cancellationToken: ct);
            inserted += chunk.Count;
        }

        sw.Stop();
        _logger.LogInformation(
            "Bulk ingested {Count} events in {Ms}ms", inserted, sw.ElapsedMilliseconds);

        return new BulkInsertResult
        {
            Accepted = requests.Count,
            Inserted = inserted,
            ElapsedMs = sw.ElapsedMilliseconds
        };
    }

    // ── Query events ──────────────────────────────────────────────────────────

    public async Task<IReadOnlyList<EventResponse>> QueryEventsAsync(
        EventQueryParams query, CancellationToken ct = default)
    {
        // AsNoTracking: read-only query – skip change-tracker overhead
        var q = _db.Events.AsNoTracking().AsQueryable();

        if (!string.IsNullOrWhiteSpace(query.DeviceId))
            q = q.Where(e => e.DeviceId == query.DeviceId);

        if (query.From.HasValue)
            q = q.Where(e => e.Timestamp >= query.From.Value);

        if (query.To.HasValue)
            q = q.Where(e => e.Timestamp <= query.To.Value);

        if (!string.IsNullOrWhiteSpace(query.Status))
            q = q.Where(e => e.Status == query.Status);

        var events = await q
            .OrderByDescending(e => e.Timestamp)
            .Skip((query.Page - 1) * query.PageSize)
            .Take(query.PageSize)
            .ToListAsync(ct);

        return events.Select(MapToResponse).ToList();
    }

    // ── Summary ───────────────────────────────────────────────────────────────

    public async Task<IReadOnlyList<DeviceSummary>> GetSummaryAsync(CancellationToken ct = default)
    {
        // Single aggregation query; EF Core translates this to one SQL GROUP BY
        var summaries = await _db.Events
            .AsNoTracking()
            .GroupBy(e => e.DeviceId)
            .Select(g => new DeviceSummary
            {
                DeviceId           = g.Key,
                EventCount         = g.Count(),
                AverageTemperature = g.Average(e => e.Temperature),
                MaxTemperature     = g.Max(e => e.Temperature),
                MinTemperature     = g.Min(e => e.Temperature)
            })
            .ToListAsync(ct);

        return summaries;
    }

    // ── Helpers ───────────────────────────────────────────────────────────────

    /// <summary>
    /// Insert device if new, otherwise update LastSeenAt. Returns the PK.
    /// Uses an atomic UPSERT to be safe under concurrent requests.
    /// </summary>
    private async Task<int> UpsertDeviceAsync(string deviceId, CancellationToken ct)
    {
        // Try to find existing device first (common case)
        var existing = await _db.Devices
            .AsNoTracking()
            .Where(d => d.DeviceId == deviceId)
            .Select(d => new { d.Id })
            .FirstOrDefaultAsync(ct);

        if (existing is not null)
        {
            // Update LastSeenAt without loading the full entity
            await _db.Devices
                .Where(d => d.DeviceId == deviceId)
                .ExecuteUpdateAsync(s => s.SetProperty(d => d.LastSeenAt, DateTime.UtcNow), ct);

            return existing.Id;
        }

        // Race condition guard: two parallel requests for a brand-new device
        // The unique index on DeviceId ensures only one INSERT wins.
        var strategy = _db.Database.CreateExecutionStrategy();
        return await strategy.ExecuteAsync(async () =>
        {
            var device = new Device
            {
                DeviceId    = deviceId,
                FirstSeenAt = DateTime.UtcNow,
                LastSeenAt  = DateTime.UtcNow
            };

            try
            {
                _db.Devices.Add(device);
                await _db.SaveChangesAsync(ct);
                return device.Id;
            }
            catch (DbUpdateException)
            {
                // Another request already inserted this device; fetch its PK
                _db.Entry(device).State = EntityState.Detached;
                return await _db.Devices
                    .AsNoTracking()
                    .Where(d => d.DeviceId == deviceId)
                    .Select(d => d.Id)
                    .FirstAsync(ct);
            }
        });
    }

    private static Event MapToEntity(EventRequest r, int deviceEntityId) => new()
    {
        DeviceId       = r.DeviceId,
        Timestamp      = r.Timestamp.ToUniversalTime(),
        Temperature    = r.Temperature,
        Status         = r.Status,
        Metadata       = r.Metadata?.ToJsonString() ?? "{}",
        CreatedAt      = DateTime.UtcNow,
        DeviceEntityId = deviceEntityId
    };

    private static EventResponse MapToResponse(Event e) => new()
    {
        Id          = e.Id,
        DeviceId    = e.DeviceId,
        Timestamp   = e.Timestamp,
        Temperature = e.Temperature,
        Status      = e.Status,
        Metadata    = string.IsNullOrEmpty(e.Metadata) || e.Metadata == "{}"
                          ? null
                          : JsonDocument.Parse(e.Metadata),
        CreatedAt   = e.CreatedAt
    };
}
