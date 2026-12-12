using Microsoft.EntityFrameworkCore;
using UptimeDaddy.API.Models;

namespace UptimeDaddy.API.Data;

public partial class AppDbContext
{
    private static void ConfigureChecks(ModelBuilder modelBuilder)
    {
        var path = modelBuilder.Entity<MonitorPath>();
        path.HasIndex(x => new { x.MonitorId, x.Path }).IsUnique(false)
            .HasDatabaseName("ix_monitor_paths_monitor_id_path");
        path.Property(x => x.CheckType).HasDefaultValue("http");
        path.Property(x => x.CheckOptions).HasDefaultValue("{}");
        path.Property(x => x.ConfigVersion).HasDefaultValue(1L).IsConcurrencyToken();
        path.Property(x => x.HeartbeatDueAt).IsConcurrencyToken();
        path.HasIndex(x => x.HeartbeatHash).IsUnique().HasFilter("heartbeat_hash IS NOT NULL");
        path.HasIndex(x => x.HeartbeatDueAt).HasFilter("heartbeat_due_at IS NOT NULL");
        modelBuilder.Entity<Measurement>().HasIndex(x => x.SampleId).IsUnique().HasFilter("sample_id IS NOT NULL");
    }
}
