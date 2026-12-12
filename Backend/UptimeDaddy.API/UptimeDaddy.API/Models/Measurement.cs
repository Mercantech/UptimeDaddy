using System.ComponentModel.DataAnnotations.Schema;

namespace UptimeDaddy.API.Models
{
    [Table("measurements")]
    public class Measurement
    {
        [Column("id")]
        public long Id { get; set; }

        [Column("monitor_path_id")]
        public long MonitorPathId { get; set; }

        [Column("status_code")]
        public int StatusCode { get; set; }

        [Column("dns_lookup_ms")]
        public double DnsLookupMs { get; set; }

        [Column("connect_ms")]
        public double ConnectMs { get; set; }

        [Column("tls_handshake_ms")]
        public double TlsHandshakeMs { get; set; }

        [Column("time_to_first_byte_ms")]
        public double TimeToFirstByteMs { get; set; }

        [Column("total_time_ms")]
        public double TotalTimeMs { get; set; }

        [Column("created_at")]
        public DateTime CreatedAt { get; set; } = DateTime.UtcNow;

        [Column("keyword_matched")]
        public bool? KeywordMatched { get; set; }

        [Column("sample_id")]
        public Guid? SampleId { get; set; }

        [Column("config_version")]
        public long? ConfigVersion { get; set; }

        [Column("interval_seconds")]
        public int? IntervalSeconds { get; set; }

        [Column("succeeded")]
        public bool? Succeeded { get; set; }

        [Column("error_reason")]
        public string? ErrorReason { get; set; }

        [Column("observation")]
        public string? Observation { get; set; }

        public MonitorPath MonitorPath { get; set; } = null!;
    }
}
