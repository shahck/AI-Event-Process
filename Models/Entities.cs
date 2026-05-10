using System.ComponentModel.DataAnnotations;
using System.ComponentModel.DataAnnotations.Schema;

namespace AIEventProcessor.API.Models;

public class Device
{
    [Key]
    public int Id { get; set; }

    [Required]
    [MaxLength(100)]
    public string DeviceId { get; set; } = string.Empty;

    public DateTime FirstSeenAt { get; set; } = DateTime.UtcNow;

    public DateTime LastSeenAt { get; set; } = DateTime.UtcNow;

    // Navigation
    public ICollection<Event> Events { get; set; } = new List<Event>();
}

public class Event
{
    [Key]
    public long Id { get; set; }

    [Required]
    [MaxLength(100)]
    public string DeviceId { get; set; } = string.Empty;

    [Required]
    public DateTime Timestamp { get; set; }

    public double Temperature { get; set; }

    [Required]
    [MaxLength(50)]
    public string Status { get; set; } = string.Empty;

    /// <summary>
    /// Stored as JSONB in PostgreSQL for flexible schema
    /// </summary>
    [Column(TypeName = "jsonb")]
    public string Metadata { get; set; } = "{}";

    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;

    // FK to Device (denormalized DeviceId kept for fast indexed queries)
    public int DeviceEntityId { get; set; }
    public Device? DeviceEntity { get; set; }
}
