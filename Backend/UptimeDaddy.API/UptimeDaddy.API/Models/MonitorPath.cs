using System.ComponentModel.DataAnnotations.Schema;

namespace UptimeDaddy.API.Models
{
    [Table("monitor_paths")]
    public class MonitorPath
    {
        [Column("id")]
        public long Id { get; set; }

        [Column("monitor_id")]
        public long MonitorId { get; set; }

        public SiteMonitor Monitor { get; set; } = null!;

        [Column("path")]
        public string Path { get; set; } = "/";

        [Column("display_label")]
        public string? DisplayLabel { get; set; }

        [Column("keyword")]
        public string? Keyword { get; set; }

        [Column("keyword_must_contain")]
        public bool KeywordMustContain { get; set; } = true;

        [Column("check_type")]
        public string CheckType { get; set; } = "http";

        [Column("check_options")]
        public string CheckOptions { get; set; } = "{}";

        [Column("config_version")]
        public long ConfigVersion { get; set; } = 1;

        [Column("heartbeat_hash")]
        public string? HeartbeatHash { get; set; }

        [Column("last_heartbeat_at")]
        public DateTime? LastHeartbeatAt { get; set; }

        [Column("heartbeat_due_at")]
        public DateTime? HeartbeatDueAt { get; set; }

        public List<Measurement> Measurements { get; set; } = new();
        public List<CheckPause> Pauses { get; set; } = [];
        public LupCheck? LupCheck { get; set; }

        public DiscordMonitorSubscription? DiscordMonitorSubscription { get; set; }

        public MonitorIncidentState? MonitorIncidentState { get; set; }
    }
}
