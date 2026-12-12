using System;
using Microsoft.EntityFrameworkCore.Migrations;
using Npgsql.EntityFrameworkCore.PostgreSQL.Metadata;

#nullable disable

namespace UptimeDaddy.API.Migrations
{
    /// <inheritdoc />
    public partial class UptimeWorkspaces : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "ix_monitor_paths_monitor_id_path_unique",
                table: "monitor_paths");

            migrationBuilder.AddColumn<string>(
                name: "check_options",
                table: "monitor_paths",
                type: "text",
                nullable: false,
                defaultValue: "{}");

            migrationBuilder.AddColumn<string>(
                name: "check_type",
                table: "monitor_paths",
                type: "text",
                nullable: false,
                defaultValue: "http");

            migrationBuilder.AddColumn<long>(
                name: "config_version",
                table: "monitor_paths",
                type: "bigint",
                nullable: false,
                defaultValue: 1L);

            migrationBuilder.AddColumn<DateTime>(
                name: "heartbeat_due_at",
                table: "monitor_paths",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "heartbeat_hash",
                table: "monitor_paths",
                type: "text",
                nullable: true);

            migrationBuilder.AddColumn<DateTime>(
                name: "last_heartbeat_at",
                table: "monitor_paths",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.AddColumn<long>(
                name: "config_version",
                table: "measurements",
                type: "bigint",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "error_reason",
                table: "measurements",
                type: "text",
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "interval_seconds",
                table: "measurements",
                type: "integer",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "observation",
                table: "measurements",
                type: "text",
                nullable: true);

            migrationBuilder.AddColumn<Guid>(
                name: "sample_id",
                table: "measurements",
                type: "uuid",
                nullable: true);

            migrationBuilder.AddColumn<bool>(
                name: "succeeded",
                table: "measurements",
                type: "boolean",
                nullable: true);

            migrationBuilder.CreateTable(
                name: "AccountLinks",
                columns: table => new
                {
                    Subject = table.Column<Guid>(type: "uuid", nullable: false),
                    ActorId = table.Column<long>(type: "bigint", nullable: false),
                    LastWorkspaceId = table.Column<long>(type: "bigint", nullable: false),
                    Email = table.Column<string>(type: "text", nullable: false),
                    Name = table.Column<string>(type: "text", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_AccountLinks", x => x.Subject);
                    table.ForeignKey(
                        name: "FK_AccountLinks_accounts_ActorId",
                        column: x => x.ActorId,
                        principalTable: "accounts",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "AccountMigrations",
                columns: table => new
                {
                    Id = table.Column<long>(type: "bigint", nullable: false)
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                    Applicant = table.Column<Guid>(type: "uuid", nullable: true),
                    OriginalId = table.Column<long>(type: "bigint", nullable: true),
                    RequestedEmail = table.Column<string>(type: "text", nullable: false),
                    TicketHash = table.Column<string>(type: "text", nullable: true),
                    CreatedAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    Expires = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    Status = table.Column<string>(type: "text", nullable: false),
                    ReviewedBy = table.Column<Guid>(type: "uuid", nullable: true),
                    DecisionAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_AccountMigrations", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "BoardProfiles",
                columns: table => new
                {
                    BoardId = table.Column<long>(type: "bigint", nullable: false),
                    Title = table.Column<string>(type: "text", nullable: false),
                    Color = table.Column<string>(type: "text", nullable: false),
                    Logo = table.Column<string>(type: "text", nullable: true),
                    Domain = table.Column<string>(type: "text", nullable: true),
                    Challenge = table.Column<string>(type: "text", nullable: true),
                    VerifiedAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    Groups = table.Column<string>(type: "text", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_BoardProfiles", x => x.BoardId);
                    table.ForeignKey(
                        name: "FK_BoardProfiles_dashboard_boards_BoardId",
                        column: x => x.BoardId,
                        principalTable: "dashboard_boards",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "Handovers",
                columns: table => new
                {
                    Id = table.Column<long>(type: "bigint", nullable: false)
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                    SourceId = table.Column<long>(type: "bigint", nullable: false),
                    TargetId = table.Column<long>(type: "bigint", nullable: false),
                    RequestedBy = table.Column<long>(type: "bigint", nullable: false),
                    DecidedBy = table.Column<long>(type: "bigint", nullable: true),
                    RequestedAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    DecidedAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    MonitorIds = table.Column<long[]>(type: "bigint[]", nullable: false),
                    BoardIds = table.Column<long[]>(type: "bigint[]", nullable: false),
                    DetachIds = table.Column<long[]>(type: "bigint[]", nullable: false),
                    Status = table.Column<string>(type: "text", nullable: false),
                    Copy = table.Column<bool>(type: "boolean", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_Handovers", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "ops_devices",
                columns: table => new
                {
                    Id = table.Column<long>(type: "bigint", nullable: false)
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                    ActorId = table.Column<long>(type: "bigint", nullable: false),
                    Fingerprint = table.Column<string>(type: "text", nullable: false),
                    ProtectedSubscription = table.Column<string>(type: "text", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_ops_devices", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "ops_incidents",
                columns: table => new
                {
                    Id = table.Column<long>(type: "bigint", nullable: false)
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                    WorkspaceId = table.Column<long>(type: "bigint", nullable: false),
                    Title = table.Column<string>(type: "text", nullable: false),
                    Severity = table.Column<int>(type: "integer", nullable: false),
                    OwnerId = table.Column<long>(type: "bigint", nullable: true),
                    HandoverTo = table.Column<long>(type: "bigint", nullable: true),
                    LastDutyId = table.Column<long>(type: "bigint", nullable: true),
                    StartedAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    AlertAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    RecoveredAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    ClosedAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    Published = table.Column<bool>(type: "boolean", nullable: false),
                    Cause = table.Column<string>(type: "text", nullable: false),
                    Prevention = table.Column<string>(type: "text", nullable: false),
                    Version = table.Column<int>(type: "integer", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_ops_incidents", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "ops_maintenance",
                columns: table => new
                {
                    Id = table.Column<long>(type: "bigint", nullable: false)
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                    WorkspaceId = table.Column<long>(type: "bigint", nullable: false),
                    MonitorId = table.Column<long>(type: "bigint", nullable: true),
                    StartsAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    EndsAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    CancelledAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    OverrunAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    RestoredAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    EvaluatedAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    WaitingForData = table.Column<bool>(type: "boolean", nullable: false),
                    Title = table.Column<string>(type: "text", nullable: false),
                    Description = table.Column<string>(type: "text", nullable: false),
                    TimeZone = table.Column<string>(type: "text", nullable: false),
                    Version = table.Column<int>(type: "integer", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_ops_maintenance", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "ops_settings",
                columns: table => new
                {
                    WorkspaceId = table.Column<long>(type: "bigint", nullable: false),
                    Policy = table.Column<string>(type: "text", nullable: false),
                    ProtectedWebhook = table.Column<string>(type: "text", nullable: true),
                    Version = table.Column<int>(type: "integer", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_ops_settings", x => x.WorkspaceId);
                });

            migrationBuilder.CreateTable(
                name: "Subscriptions",
                columns: table => new
                {
                    Id = table.Column<long>(type: "bigint", nullable: false)
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                    BoardId = table.Column<long>(type: "bigint", nullable: false),
                    MonitorId = table.Column<long>(type: "bigint", nullable: false),
                    Email = table.Column<string>(type: "text", nullable: false),
                    Confirmation = table.Column<string>(type: "text", nullable: false),
                    RequestedAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    Verified = table.Column<bool>(type: "boolean", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_Subscriptions", x => x.Id);
                    table.ForeignKey(
                        name: "FK_Subscriptions_dashboard_boards_BoardId",
                        column: x => x.BoardId,
                        principalTable: "dashboard_boards",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                    table.ForeignKey(
                        name: "FK_Subscriptions_monitors_MonitorId",
                        column: x => x.MonitorId,
                        principalTable: "monitors",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "Workspaces",
                columns: table => new
                {
                    Id = table.Column<long>(type: "bigint", nullable: false),
                    Name = table.Column<string>(type: "text", nullable: false),
                    Personal = table.Column<bool>(type: "boolean", nullable: false),
                    ClosedAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_Workspaces", x => x.Id);
                    table.ForeignKey(
                        name: "FK_Workspaces_accounts_Id",
                        column: x => x.Id,
                        principalTable: "accounts",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "ops_deliveries",
                columns: table => new
                {
                    Id = table.Column<long>(type: "bigint", nullable: false)
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                    WorkspaceId = table.Column<long>(type: "bigint", nullable: false),
                    IncidentId = table.Column<long>(type: "bigint", nullable: true),
                    DeliveryKey = table.Column<string>(type: "text", nullable: false),
                    Kind = table.Column<string>(type: "text", nullable: false),
                    Channel = table.Column<string>(type: "text", nullable: false),
                    Recipient = table.Column<string>(type: "text", nullable: false),
                    Message = table.Column<string>(type: "text", nullable: false),
                    DueAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    Deadline = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    SentAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    State = table.Column<string>(type: "text", nullable: false),
                    Failure = table.Column<string>(type: "text", nullable: true),
                    Attempts = table.Column<int>(type: "integer", nullable: false),
                    Version = table.Column<int>(type: "integer", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_ops_deliveries", x => x.Id);
                    table.ForeignKey(
                        name: "FK_ops_deliveries_ops_incidents_IncidentId",
                        column: x => x.IncidentId,
                        principalTable: "ops_incidents",
                        principalColumn: "Id");
                });

            migrationBuilder.CreateTable(
                name: "ops_impacts",
                columns: table => new
                {
                    Id = table.Column<long>(type: "bigint", nullable: false)
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                    IncidentId = table.Column<long>(type: "bigint", nullable: false),
                    MonitorId = table.Column<long>(type: "bigint", nullable: false),
                    PathId = table.Column<long>(type: "bigint", nullable: false),
                    Label = table.Column<string>(type: "text", nullable: false),
                    StartedAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    RecoveredAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_ops_impacts", x => x.Id);
                    table.ForeignKey(
                        name: "FK_ops_impacts_ops_incidents_IncidentId",
                        column: x => x.IncidentId,
                        principalTable: "ops_incidents",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "ops_timeline",
                columns: table => new
                {
                    Id = table.Column<long>(type: "bigint", nullable: false)
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                    IncidentId = table.Column<long>(type: "bigint", nullable: false),
                    PathId = table.Column<long>(type: "bigint", nullable: true),
                    ActorId = table.Column<long>(type: "bigint", nullable: true),
                    Message = table.Column<string>(type: "text", nullable: false),
                    IsPublic = table.Column<bool>(type: "boolean", nullable: false),
                    CreatedAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_ops_timeline", x => x.Id);
                    table.ForeignKey(
                        name: "FK_ops_timeline_ops_incidents_IncidentId",
                        column: x => x.IncidentId,
                        principalTable: "ops_incidents",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "SubscriberMails",
                columns: table => new
                {
                    Id = table.Column<long>(type: "bigint", nullable: false)
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                    SubscriptionId = table.Column<long>(type: "bigint", nullable: false),
                    EventId = table.Column<string>(type: "text", nullable: false),
                    Title = table.Column<string>(type: "text", nullable: false),
                    Message = table.Column<string>(type: "text", nullable: false),
                    Attempts = table.Column<int>(type: "integer", nullable: false),
                    RetryAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    SentAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_SubscriberMails", x => x.Id);
                    table.ForeignKey(
                        name: "FK_SubscriberMails_Subscriptions_SubscriptionId",
                        column: x => x.SubscriptionId,
                        principalTable: "Subscriptions",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "Memberships",
                columns: table => new
                {
                    WorkspaceId = table.Column<long>(type: "bigint", nullable: false),
                    ActorId = table.Column<long>(type: "bigint", nullable: false),
                    Role = table.Column<string>(type: "text", nullable: false),
                    CanPublish = table.Column<bool>(type: "boolean", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_Memberships", x => new { x.WorkspaceId, x.ActorId });
                    table.ForeignKey(
                        name: "FK_Memberships_Workspaces_WorkspaceId",
                        column: x => x.WorkspaceId,
                        principalTable: "Workspaces",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                    table.ForeignKey(
                        name: "FK_Memberships_accounts_ActorId",
                        column: x => x.ActorId,
                        principalTable: "accounts",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "TeamInvites",
                columns: table => new
                {
                    Hash = table.Column<string>(type: "text", nullable: false),
                    WorkspaceId = table.Column<long>(type: "bigint", nullable: false),
                    CreatedBy = table.Column<long>(type: "bigint", nullable: false),
                    Role = table.Column<string>(type: "text", nullable: false),
                    CanPublish = table.Column<bool>(type: "boolean", nullable: false),
                    Expires = table.Column<DateTime>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_TeamInvites", x => x.Hash);
                    table.ForeignKey(
                        name: "FK_TeamInvites_Workspaces_WorkspaceId",
                        column: x => x.WorkspaceId,
                        principalTable: "Workspaces",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateIndex(
                name: "IX_monitor_paths_heartbeat_due_at",
                table: "monitor_paths",
                column: "heartbeat_due_at",
                filter: "heartbeat_due_at IS NOT NULL");

            migrationBuilder.CreateIndex(
                name: "IX_monitor_paths_heartbeat_hash",
                table: "monitor_paths",
                column: "heartbeat_hash",
                unique: true,
                filter: "heartbeat_hash IS NOT NULL");

            migrationBuilder.CreateIndex(
                name: "ix_monitor_paths_monitor_id_path",
                table: "monitor_paths",
                columns: new[] { "monitor_id", "path" });

            migrationBuilder.CreateIndex(
                name: "IX_measurements_sample_id",
                table: "measurements",
                column: "sample_id",
                unique: true,
                filter: "sample_id IS NOT NULL");

            migrationBuilder.CreateIndex(
                name: "IX_AccountLinks_ActorId",
                table: "AccountLinks",
                column: "ActorId",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_AccountMigrations_Applicant",
                table: "AccountMigrations",
                column: "Applicant");

            migrationBuilder.CreateIndex(
                name: "IX_AccountMigrations_TicketHash",
                table: "AccountMigrations",
                column: "TicketHash",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_BoardProfiles_Domain",
                table: "BoardProfiles",
                column: "Domain",
                unique: true,
                filter: "\"VerifiedAt\" IS NOT NULL");

            migrationBuilder.CreateIndex(
                name: "IX_Memberships_ActorId",
                table: "Memberships",
                column: "ActorId");

            migrationBuilder.CreateIndex(
                name: "IX_ops_deliveries_DeliveryKey",
                table: "ops_deliveries",
                column: "DeliveryKey",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_ops_deliveries_IncidentId",
                table: "ops_deliveries",
                column: "IncidentId");

            migrationBuilder.CreateIndex(
                name: "IX_ops_deliveries_State_DueAt",
                table: "ops_deliveries",
                columns: new[] { "State", "DueAt" });

            migrationBuilder.CreateIndex(
                name: "IX_ops_deliveries_WorkspaceId_IncidentId",
                table: "ops_deliveries",
                columns: new[] { "WorkspaceId", "IncidentId" });

            migrationBuilder.CreateIndex(
                name: "IX_ops_devices_Fingerprint",
                table: "ops_devices",
                column: "Fingerprint",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_ops_impacts_IncidentId",
                table: "ops_impacts",
                column: "IncidentId");

            migrationBuilder.CreateIndex(
                name: "IX_ops_impacts_MonitorId",
                table: "ops_impacts",
                column: "MonitorId");

            migrationBuilder.CreateIndex(
                name: "IX_ops_impacts_PathId_RecoveredAt",
                table: "ops_impacts",
                columns: new[] { "PathId", "RecoveredAt" });

            migrationBuilder.CreateIndex(
                name: "IX_ops_incidents_WorkspaceId_ClosedAt_StartedAt",
                table: "ops_incidents",
                columns: new[] { "WorkspaceId", "ClosedAt", "StartedAt" });

            migrationBuilder.CreateIndex(
                name: "IX_ops_maintenance_WorkspaceId_MonitorId_EndsAt",
                table: "ops_maintenance",
                columns: new[] { "WorkspaceId", "MonitorId", "EndsAt" });

            migrationBuilder.CreateIndex(
                name: "IX_ops_timeline_IncidentId_CreatedAt",
                table: "ops_timeline",
                columns: new[] { "IncidentId", "CreatedAt" });

            migrationBuilder.CreateIndex(
                name: "IX_SubscriberMails_SubscriptionId_EventId",
                table: "SubscriberMails",
                columns: new[] { "SubscriptionId", "EventId" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_Subscriptions_BoardId_MonitorId_Email",
                table: "Subscriptions",
                columns: new[] { "BoardId", "MonitorId", "Email" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_Subscriptions_MonitorId",
                table: "Subscriptions",
                column: "MonitorId");

            migrationBuilder.CreateIndex(
                name: "IX_TeamInvites_WorkspaceId",
                table: "TeamInvites",
                column: "WorkspaceId");

            // Preserve all ownership keys, even for accounts whose users have not linked yet.
            migrationBuilder.Sql("""
                INSERT INTO "Workspaces" ("Id", "Name", "Personal")
                SELECT id, 'Personligt', true FROM accounts WHERE deleted_at IS NULL
                ON CONFLICT DO NOTHING;
                INSERT INTO "Memberships" ("WorkspaceId","ActorId","Role","CanPublish")
                SELECT "Id","Id",'owner',false FROM "Workspaces" WHERE "Personal"
                ON CONFLICT DO NOTHING;
                CREATE TABLE IF NOT EXISTS discord_receipts (
                    delivery_id text PRIMARY KEY, sent_at timestamptz NOT NULL DEFAULT now()
                );
                """);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql("DROP TABLE IF EXISTS discord_receipts");
            migrationBuilder.DropTable(
                name: "AccountLinks");

            migrationBuilder.DropTable(
                name: "AccountMigrations");

            migrationBuilder.DropTable(
                name: "BoardProfiles");

            migrationBuilder.DropTable(
                name: "Handovers");

            migrationBuilder.DropTable(
                name: "Memberships");

            migrationBuilder.DropTable(
                name: "ops_deliveries");

            migrationBuilder.DropTable(
                name: "ops_devices");

            migrationBuilder.DropTable(
                name: "ops_impacts");

            migrationBuilder.DropTable(
                name: "ops_maintenance");

            migrationBuilder.DropTable(
                name: "ops_settings");

            migrationBuilder.DropTable(
                name: "ops_timeline");

            migrationBuilder.DropTable(
                name: "SubscriberMails");

            migrationBuilder.DropTable(
                name: "TeamInvites");

            migrationBuilder.DropTable(
                name: "ops_incidents");

            migrationBuilder.DropTable(
                name: "Subscriptions");

            migrationBuilder.DropTable(
                name: "Workspaces");

            migrationBuilder.DropIndex(
                name: "IX_monitor_paths_heartbeat_due_at",
                table: "monitor_paths");

            migrationBuilder.DropIndex(
                name: "IX_monitor_paths_heartbeat_hash",
                table: "monitor_paths");

            migrationBuilder.DropIndex(
                name: "ix_monitor_paths_monitor_id_path",
                table: "monitor_paths");

            migrationBuilder.DropIndex(
                name: "IX_measurements_sample_id",
                table: "measurements");

            migrationBuilder.DropColumn(
                name: "check_options",
                table: "monitor_paths");

            migrationBuilder.DropColumn(
                name: "check_type",
                table: "monitor_paths");

            migrationBuilder.DropColumn(
                name: "config_version",
                table: "monitor_paths");

            migrationBuilder.DropColumn(
                name: "heartbeat_due_at",
                table: "monitor_paths");

            migrationBuilder.DropColumn(
                name: "heartbeat_hash",
                table: "monitor_paths");

            migrationBuilder.DropColumn(
                name: "last_heartbeat_at",
                table: "monitor_paths");

            migrationBuilder.DropColumn(
                name: "config_version",
                table: "measurements");

            migrationBuilder.DropColumn(
                name: "error_reason",
                table: "measurements");

            migrationBuilder.DropColumn(
                name: "interval_seconds",
                table: "measurements");

            migrationBuilder.DropColumn(
                name: "observation",
                table: "measurements");

            migrationBuilder.DropColumn(
                name: "sample_id",
                table: "measurements");

            migrationBuilder.DropColumn(
                name: "succeeded",
                table: "measurements");

            migrationBuilder.CreateIndex(
                name: "ix_monitor_paths_monitor_id_path_unique",
                table: "monitor_paths",
                columns: new[] { "monitor_id", "path" },
                unique: true);
        }
    }
}
