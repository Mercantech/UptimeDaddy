using System.Text.Json.Serialization;

namespace UptimeDaddy.API.DTOs;

public class MqttPingPreviewResponseDto : MqttResponseDto
{
    [JsonPropertyName("type")] public string Type { get; set; } = string.Empty;
    [JsonPropertyName("requestId")] public string RequestId { get; set; } = string.Empty;
    [JsonPropertyName("path")] public string Path { get; set; } = string.Empty;
}
