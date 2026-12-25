using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage.ValueConversion;
using TelemetryHub.Core.Models;

namespace TelemetryHub.Infrastructure.Data;

public sealed class TelemetryDbContext(DbContextOptions<TelemetryDbContext> options) : DbContext(options)
{
    public DbSet<Device> Devices => Set<Device>();
    public DbSet<TelemetryReading> Readings => Set<TelemetryReading>();
    public DbSet<AlertRule> AlertRules => Set<AlertRule>();
    public DbSet<AlertEvent> Alerts => Set<AlertEvent>();
    public DbSet<TelemetryConnection> Connections => Set<TelemetryConnection>();

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        modelBuilder.Entity<Device>(entity =>
        {
            entity.HasKey(d => d.Id);
            entity.Property(d => d.Name).HasMaxLength(128).IsRequired();
            entity.Property(d => d.Plant).HasMaxLength(64).IsRequired();
            entity.Property(d => d.Cell).HasMaxLength(64).IsRequired();
            entity.Property(d => d.Protocol).HasMaxLength(32).IsRequired();
        });

        modelBuilder.Entity<TelemetryReading>(entity =>
        {
            entity.HasKey(r => r.Id);
            entity.HasIndex(r => new { r.DeviceId, r.Metric, r.TimestampUtc });
            entity.HasOne<Device>()
                .WithMany(d => d.Readings)
                .HasForeignKey(r => r.DeviceId)
                .OnDelete(DeleteBehavior.Cascade);
        });

        modelBuilder.Entity<AlertRule>(entity =>
        {
            entity.HasKey(r => r.Id);
            entity.HasIndex(r => new { r.DeviceId, r.Metric });
            entity.HasOne<Device>()
                .WithMany(d => d.AlertRules)
                .HasForeignKey(r => r.DeviceId)
                .OnDelete(DeleteBehavior.Cascade);
        });

        modelBuilder.Entity<AlertEvent>(entity =>
        {
            entity.HasKey(a => a.Id);
            entity.HasIndex(a => new { a.DeviceId, a.Metric, a.TriggeredUtc });
            entity.HasIndex(a => a.Acknowledged);
            entity.HasOne<Device>()
                .WithMany(d => d.Alerts)
                .HasForeignKey(a => a.DeviceId)
                .OnDelete(DeleteBehavior.Cascade);
        });

        modelBuilder.Entity<TelemetryConnection>(entity =>
        {
            entity.HasKey(c => c.Id);
            entity.Property(c => c.Name).HasMaxLength(128).IsRequired();
            entity.Property(c => c.DeviceId).HasMaxLength(64).IsRequired();
            entity.Property(c => c.Plant).HasMaxLength(64).IsRequired();
            entity.Property(c => c.Cell).HasMaxLength(64).IsRequired();
            entity.Property(c => c.Protocol).HasConversion<string>().HasMaxLength(32).IsRequired();
            entity.Property(c => c.ConfigJson).IsRequired();
        });

        // SQLite cannot ORDER BY DateTimeOffset natively; store UTC ticks as integer binary.
        if (Database.ProviderName == "Microsoft.EntityFrameworkCore.Sqlite")
        {
            var converter = new DateTimeOffsetToBinaryConverter();
            foreach (var entityType in modelBuilder.Model.GetEntityTypes())
            {
                var props = entityType.ClrType.GetProperties()
                    .Where(p => p.PropertyType == typeof(DateTimeOffset) || p.PropertyType == typeof(DateTimeOffset?));
                foreach (var prop in props)
                {
                    modelBuilder.Entity(entityType.Name).Property(prop.Name).HasConversion(converter);
                }
            }
        }
    }
}
