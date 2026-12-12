using Microsoft.EntityFrameworkCore;
using UptimeDaddy.API.Models;

namespace UptimeDaddy.API.Data;

// Id is the stable resource owner key used by the original monitors, boards and Discord tables.
// Only an AccountLink may identify a human. A team never gets an interactive account.
public sealed class Workspace
{
    public long Id { get; set; }
    public string Name { get; set; } = "";
    public bool Personal { get; set; }
    public DateTime? ClosedAt { get; set; }
}

public sealed class AccountLink
{
    public Guid Subject { get; set; }
    public long ActorId { get; set; }
    public long LastWorkspaceId { get; set; }
    public string Email { get; set; } = "";
    public string Name { get; set; } = "";
}
public sealed class Membership
{
    public long WorkspaceId { get; set; }
    public long ActorId { get; set; }
    public string Role { get; set; } = "viewer";
    public bool CanPublish { get; set; }
}
public sealed class TeamInvite
{
    public string Hash { get; set; } = "";
    public long WorkspaceId { get; set; }
    public long CreatedBy { get; set; }
    public string Role { get; set; } = "viewer";
    public bool CanPublish { get; set; }
    public DateTime Expires { get; set; }
}
public sealed class AccountMigration
{
    public long Id { get; set; }
    public Guid? Applicant { get; set; }
    public long? OriginalId { get; set; }
    public string RequestedEmail { get; set; } = "";
    public string? TicketHash { get; set; }
    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
    public DateTime? Expires { get; set; }
    public string Status { get; set; } = "pending";
    public Guid? ReviewedBy { get; set; }
    public DateTime? DecisionAt { get; set; }
}
public sealed class Handover
{
    public long Id { get; set; }
    public long SourceId { get; set; }
    public long TargetId { get; set; }
    public long RequestedBy { get; set; }
    public long? DecidedBy { get; set; }
    public DateTime RequestedAt { get; set; } = DateTime.UtcNow;
    public DateTime? DecidedAt { get; set; }
    public long[] MonitorIds { get; set; } = [];
    public long[] BoardIds { get; set; } = [];
    public long[] DetachIds { get; set; } = [];
    public string Status { get; set; } = "pending";
    public bool Copy { get; set; }
}
public sealed class BoardProfile
{
    public long BoardId { get; set; }
    public string Title { get; set; } = "";
    public string Color { get; set; } = "#086751";
    public string? Logo { get; set; }
    public string? Domain { get; set; }
    public string? Challenge { get; set; }
    public DateTime? VerifiedAt { get; set; }
    public Dictionary<long,string> Groups { get; set; } = new();
}
public sealed class Subscription
{
    public long Id { get; set; }
    public long BoardId { get; set; }
    public long MonitorId { get; set; }
    public string Email { get; set; } = "";
    public string Confirmation { get; set; } = "";
    public DateTime RequestedAt { get; set; }
    public bool Verified { get; set; }
}
public sealed class SubscriberMail
{
    public long Id { get; set; }
    public long SubscriptionId { get; set; }
    public string EventId { get; set; } = "";
    public string Title { get; set; } = "";
    public string Message { get; set; } = "";
    public int Attempts { get; set; }
    public DateTime RetryAt { get; set; }
    public DateTime? SentAt { get; set; }
}

public partial class AppDbContext
{
    public DbSet<Workspace> Workspaces => Set<Workspace>();
    public DbSet<Membership> Memberships => Set<Membership>();
    public DbSet<AccountLink> AccountLinks => Set<AccountLink>();
    public DbSet<AccountMigration> AccountMigrations => Set<AccountMigration>();
    public DbSet<TeamInvite> TeamInvites => Set<TeamInvite>();
    public DbSet<Handover> Handovers => Set<Handover>();
    public DbSet<BoardProfile> BoardProfiles => Set<BoardProfile>();
    public DbSet<Subscription> Subscriptions => Set<Subscription>();
    public DbSet<SubscriberMail> SubscriberMails => Set<SubscriberMail>();
    partial void ConfigureOperations(ModelBuilder modelBuilder);

    private static void ConfigurePlatform(ModelBuilder model)
    {
        model.Entity<Workspace>().Property(w => w.Id).ValueGeneratedNever();
        model.Entity<Workspace>().HasOne<User>().WithOne().HasForeignKey<Workspace>(w => w.Id);
        model.Entity<AccountLink>().HasKey(l => l.Subject);
        model.Entity<AccountLink>().HasIndex(l => l.ActorId).IsUnique();
        model.Entity<AccountLink>().HasOne<User>().WithOne().HasForeignKey<AccountLink>(l => l.ActorId);
        model.Entity<Membership>().HasKey(m => new {m.WorkspaceId, m.ActorId});
        model.Entity<Membership>().HasOne<Workspace>().WithMany().HasForeignKey(m => m.WorkspaceId);
        model.Entity<Membership>().HasOne<User>().WithMany().HasForeignKey(m => m.ActorId);
        model.Entity<Membership>().HasIndex(m => m.ActorId);
        model.Entity<TeamInvite>().HasKey(x=>x.Hash);
        model.Entity<TeamInvite>().HasOne<Workspace>().WithMany().HasForeignKey(x=>x.WorkspaceId);
        model.Entity<AccountMigration>().HasIndex(x=>x.TicketHash).IsUnique();
        model.Entity<AccountMigration>().HasIndex(x=>x.Applicant);
        model.Entity<BoardProfile>().HasKey(x=>x.BoardId);
        model.Entity<BoardProfile>().HasIndex(x=>x.Domain).IsUnique().HasFilter("\"VerifiedAt\" IS NOT NULL");
        model.Entity<BoardProfile>().HasOne<DashboardBoard>().WithOne().HasForeignKey<BoardProfile>(x=>x.BoardId);
        model.Entity<BoardProfile>().Property(x=>x.Groups).HasConversion(
            d=>System.Text.Json.JsonSerializer.Serialize(d, (System.Text.Json.JsonSerializerOptions?)null),
            j=>System.Text.Json.JsonSerializer.Deserialize<Dictionary<long,string>>(j,(System.Text.Json.JsonSerializerOptions?)null)!);
        model.Entity<Subscription>().HasIndex(x=>new{x.BoardId,x.MonitorId,x.Email}).IsUnique();
        model.Entity<Subscription>().HasOne<DashboardBoard>().WithMany().HasForeignKey(x=>x.BoardId);
        model.Entity<Subscription>().HasOne<SiteMonitor>().WithMany().HasForeignKey(x=>x.MonitorId);
        model.Entity<SubscriberMail>().HasIndex(x=>new{x.SubscriptionId,x.EventId}).IsUnique();
        model.Entity<SubscriberMail>().HasOne<Subscription>().WithMany().HasForeignKey(x=>x.SubscriptionId);
    }
}
