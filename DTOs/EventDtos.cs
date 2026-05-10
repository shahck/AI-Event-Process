using System.ComponentModel.DataAnnotations;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace AIEventProcessor.API.DTOs;

// ── Inbound ──────────────────────────────────────────────────────────────────

public class EventRequest
{
    [Required]
    [StringLength(100, MinimumLength = 1)]
    public string DeviceId { get; set; } = string.Empty;

    [Required]
    public DateTime Timestamp { get; set; }

    [Range(-273.15, 10_000)]
    public double Temperature { get; set; }

    [Required]
    [StringLength(50, MinimumLength = 1)]
    public string Status { get; set; } = string.Empty;

    public JsonObject? Metadata { get; set; }
}

public class BulkEventRequest
{
    [Required]
    [MinLength(1)]
    [MaxLength(10_000)]
    public List<EventRequest> Events { get; set; } = new();
}

// ── Outbound ─────────────────────────────────────────────────────────────────

public class EventResponse
{
    public long Id { get; set; }
    public string DeviceId { get; set; } = string.Empty;
    public DateTime Timestamp { get; set; }
    public double Temperature { get; set; }
    public string Status { get; set; } = string.Empty;
    public JsonDocument? Metadata { get; set; }
    public DateTime CreatedAt { get; set; }
}

public class DeviceSummary
{
    public string DeviceId { get; set; } = string.Empty;
    public int EventCount { get; set; }
    public double AverageTemperature { get; set; }
    public double MaxTemperature { get; set; }
    public double MinTemperature { get; set; }
}

public class BulkInsertResult
{
    public int Accepted { get; set; }
    public int Inserted { get; set; }
    public long ElapsedMs { get; set; }
}

// ── Query filters ─────────────────────────────────────────────────────────────

public class EventQueryParams
{
    public string? DeviceId { get; set; }
    public DateTime? From { get; set; }
    public DateTime? To { get; set; }
    public string? Status { get; set; }

    [Range(1, 10_000)]
    public int PageSize { get; set; } = 100;

    [Range(1, int.MaxValue)]
    public int Page { get; set; } = 1;
}
