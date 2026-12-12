using System.Text.Json.Serialization;

namespace UptimeDaddy.API.DTOs;

public class MqttFaviconUpdateDto
{
    [JsonPropertyName("monitor_id")] public long MonitorId { get; set; }
    [JsonPropertyName("path_id")] public long PathId { get; set; }
    [JsonPropertyName("config_version")] public long ConfigVersion { get; set; }
    [JsonPropertyName("favicon")] public string Favicon { get; set; } = string.Empty;
}
