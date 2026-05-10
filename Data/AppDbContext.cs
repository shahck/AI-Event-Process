using AIEventProcessor.API.Models;
using Microsoft.EntityFrameworkCore;

namespace AIEventProcessor.API.Data;

public class AppDbContext : DbContext
{
    public AppDbContext(DbContextOptions<AppDbContext> options) : base(options) { }

    public DbSet<Device> Devices => Set<Device>();
    public DbSet<Event> Events => Set<Event>();

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        base.OnModelCreating(modelBuilder);

        // ── Device ────────────────────────────────────────────────────────────
        modelBuilder.Entity<Device>(e =>
        {
            e.ToTable("Devices");

            // Unique constraint on the logical deviceId string
            e.HasIndex(d => d.DeviceId)
             .IsUnique()
             .HasDatabaseName("IX_Devices_DeviceId");
        });

        // ── Event ─────────────────────────────────────────────────────────────
        modelBuilder.Entity<Event>(e =>
        {
            e.ToTable("Events");

            // Composite index used by the two hottest query patterns:
            //   - filter by deviceId + timestamp range
            //   - filter by deviceId + status
            e.HasIndex(ev => new { ev.DeviceId, ev.Timestamp })
             .HasDatabaseName("IX_Events_DeviceId_Timestamp");

            e.HasIndex(ev => ev.Status)
             .HasDatabaseName("IX_Events_Status");

            // Metadata stored as JSONB (PostgreSQL) - supports GIN indexing if needed later
            e.Property(ev => ev.Metadata)
             .HasColumnType("jsonb")
             .HasDefaultValue("{}");

            // Relation: many Events → one Device
            e.HasOne(ev => ev.DeviceEntity)
             .WithMany(d => d.Events)
             .HasForeignKey(ev => ev.DeviceEntityId)
             .OnDelete(DeleteBehavior.Cascade);
        });
    }
}
