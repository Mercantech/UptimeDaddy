using System.Text.Json.Serialization;

namespace UptimeDaddy.API.DTOs;

public class MqttMeasurementMessageDto
{
    [JsonPropertyName("version")] public int Version { get; set; }
    [JsonPropertyName("pages")] public List<MqttPageDto> Pages { get; set; } = new();
}

public class MqttPageDto
{
    [JsonPropertyName("id")] public long Id { get; set; }
    [JsonPropertyName("monitor_id")] public long MonitorId { get; set; }
    [JsonPropertyName("sample_id")] public Guid SampleId { get; set; }
    [JsonPropertyName("config_version")] public long ConfigVersion { get; set; }
    [JsonPropertyName("measured_at")] public DateTimeOffset MeasuredAt { get; set; }
    [JsonPropertyName("response")] public MqttResponseDto Response { get; set; } = new();
}

public class MqttResponseDto
{
    [JsonPropertyName("status")] public string Status { get; set; } = string.Empty;
    [JsonPropertyName("dns_lookup")] public double DnsLookup { get; set; }
    [JsonPropertyName("connect_to_page")] public double ConnectToPage { get; set; }
    [JsonPropertyName("tls_hand_shake")] public double TlsHandShake { get; set; }
    [JsonPropertyName("time_to_first_byte")] public double TimeToFirstByte { get; set; }
    [JsonPropertyName("total_time")] public double TotalTime { get; set; }
    [JsonPropertyName("keyword_matched")] public bool? KeywordMatched { get; set; }
    [JsonPropertyName("succeeded")] public bool? Succeeded { get; set; }
    [JsonPropertyName("error_reason")] public string? ErrorReason { get; set; }
    [JsonPropertyName("observation")] public string? Observation { get; set; }
    [JsonPropertyName("ssl_expires_at")] public DateTimeOffset? SslExpiresAt { get; set; }
}
