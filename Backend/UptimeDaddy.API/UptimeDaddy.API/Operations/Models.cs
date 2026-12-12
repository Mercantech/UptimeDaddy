using Microsoft.EntityFrameworkCore;
using System.ComponentModel.DataAnnotations;
using System.ComponentModel.DataAnnotations.Schema;
using System.Text.Json.Serialization;
using UptimeDaddy.API.Operations;

namespace UptimeDaddy.API.Data
{
    public partial class AppDbContext
    {
        public DbSet<Incident> Incidents => Set<Incident>();
        public DbSet<IncidentEntry> IncidentEntries => Set<IncidentEntry>();
        public DbSet<IncidentImpact> IncidentImpacts => Set<IncidentImpact>();
        public DbSet<MaintenanceWindow> MaintenanceWindows => Set<MaintenanceWindow>();
        public DbSet<OperationsSettings> OperationsSettings => Set<OperationsSettings>();
        public DbSet<PushDevice> PushDevices => Set<PushDevice>();
        public DbSet<AlertDelivery> AlertDeliveries => Set<AlertDelivery>();

        partial void ConfigureOperations(ModelBuilder modelBuilder)
        {
            modelBuilder.Entity<Incident>().HasIndex(x => new { x.WorkspaceId, x.ClosedAt, x.StartedAt });
            modelBuilder.Entity<IncidentImpact>().HasIndex(x => new { x.PathId, x.RecoveredAt });
            modelBuilder.Entity<IncidentImpact>().HasIndex(x => x.MonitorId);
            modelBuilder.Entity<IncidentEntry>().HasIndex(x => new { x.IncidentId, x.CreatedAt });
            modelBuilder.Entity<MaintenanceWindow>().HasIndex(x => new { x.WorkspaceId, x.MonitorId, x.EndsAt });
            modelBuilder.Entity<AlertDelivery>().HasIndex(x => new { x.State, x.DueAt });
            modelBuilder.Entity<AlertDelivery>().HasIndex(x => new { x.WorkspaceId, x.IncidentId });
            modelBuilder.Entity<AlertDelivery>().HasIndex(x => x.DeliveryKey).IsUnique();
            modelBuilder.Entity<PushDevice>().HasIndex(x => x.Fingerprint).IsUnique();
        }
    }
}

namespace UptimeDaddy.API.Operations
{
    [Table("ops_incidents")]
    public sealed class Incident
    {
        public long Id { get; set; }
        public long WorkspaceId { get; set; }
        public string Title { get; set; } = "";
        public int Severity { get; set; } = 2;
        public long? OwnerId { get; set; }
        public long? HandoverTo { get; set; }
        public long? LastDutyId { get; set; }
        public DateTime StartedAt { get; set; }
        public DateTime AlertAt { get; set; }
        public DateTime? RecoveredAt { get; set; }
        public DateTime? ClosedAt { get; set; }
        public bool Published { get; set; }
        public string Cause { get; set; } = "";
        public string Prevention { get; set; } = "";
        [ConcurrencyCheck] public int Version { get; set; }
        public List<IncidentImpact> Impacts { get; set; } = [];
        public List<IncidentEntry> Entries { get; set; } = [];
        [JsonIgnore] public List<AlertDelivery> Deliveries { get; set; } = [];

        public void Record(string message, long? actorId = null, bool publish = false, DateTime? at = null, long? pathId = null)
        {
            Version++;
            Published |= publish;
            Entries.Add(new IncidentEntry { Message = message, ActorId = actorId, IsPublic = publish,
                CreatedAt = at ?? DateTime.UtcNow, PathId = pathId });
        }
        public void CancelPending(bool includeHandovers = false)
        {
            foreach (var task in Deliveries.Where(d => d.State == "pending" && (d.Kind == "alarm" || includeHandovers && d.Kind == "handover")))
            {
                task.State = "cancelled";
                task.Version++;
            }
        }
    }

    [Table("ops_impacts")]
    public sealed class IncidentImpact
    {
        public long Id { get; set; }
        public long IncidentId { get; set; }
        public long MonitorId { get; set; }
        public long PathId { get; set; }
        public string Label { get; set; } = "";
        public DateTime StartedAt { get; set; }
        public DateTime? RecoveredAt { get; set; }
    }

    [Table("ops_timeline")]
    public sealed class IncidentEntry
    {
        public long Id { get; set; }
        public long IncidentId { get; set; }
        public long? PathId { get; set; }
        public long? ActorId { get; set; }
        public string Message { get; set; } = "";
        public bool IsPublic { get; set; }
        public DateTime CreatedAt { get; set; }
    }

    [Table("ops_maintenance")]
    public sealed class MaintenanceWindow
    {
        public long Id { get; set; }
        public long WorkspaceId { get; set; }
        public long? MonitorId { get; set; }
        public DateTime StartsAt { get; set; }
        public DateTime EndsAt { get; set; }
        public DateTime? CancelledAt { get; set; }
        public DateTime? OverrunAt { get; set; }
        public DateTime? RestoredAt { get; set; }
        public DateTime? EvaluatedAt { get; set; }
        public bool WaitingForData { get; set; }
        public string Title { get; set; } = "";
        public string Description { get; set; } = "";
        public string TimeZone { get; set; } = "Europe/Copenhagen";
        [ConcurrencyCheck] public int Version { get; set; }
    }

    [Table("ops_settings")]
    public sealed class OperationsSettings
    {
        [Key, DatabaseGenerated(DatabaseGeneratedOption.None)] public long WorkspaceId { get; set; }
        public string Policy { get; set; } = "{}";
        public string? ProtectedWebhook { get; set; }
        [ConcurrencyCheck] public int Version { get; set; }
    }

    [Table("ops_devices")]
    public sealed class PushDevice
    {
        public long Id { get; set; }
        public long ActorId { get; set; }
        public string Fingerprint { get; set; } = "";
        public string ProtectedSubscription { get; set; } = "";
    }

    [Table("ops_deliveries")]
    public sealed class AlertDelivery
    {
        public long Id { get; set; }
        public long WorkspaceId { get; set; }
        public long? IncidentId { get; set; }
        public string DeliveryKey { get; set; } = Guid.NewGuid().ToString("N");
        public string Kind { get; set; } = "alarm";
        public string Channel { get; set; } = "step";
        public string Recipient { get; set; } = "";
        public string Message { get; set; } = "";
        public DateTime DueAt { get; set; }
        public DateTime Deadline { get; set; }
        public DateTime? SentAt { get; set; }
        public string State { get; set; } = "pending";
        public string? Failure { get; set; }
        public int Attempts { get; set; }
        [ConcurrencyCheck] public int Version { get; set; }
    }
}
