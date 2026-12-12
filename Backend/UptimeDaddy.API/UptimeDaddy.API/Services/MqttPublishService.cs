using System.Text.Json;
using MQTTnet;
using MQTTnet.Protocol;
using UptimeDaddy.API.DTOs;

namespace UptimeDaddy.API.Services;

public sealed class MqttPublishService(IConfiguration configuration, ILogger<MqttPublishService> logger)
    : IMqttPublishService
{
    internal static MqttClientOptions Options(IConfiguration configuration)
    {
        var builder = new MqttClientOptionsBuilder()
            .WithTcpServer(configuration["Mqtt:Host"] ?? "mqtt", configuration.GetValue("Mqtt:Port", 1883))
            .WithTimeout(TimeSpan.FromSeconds(5));
        if (!string.IsNullOrEmpty(configuration["MQTT_USER"]))
            builder.WithCredentials(configuration["MQTT_USER"], configuration["MQTT_PASSWORD"]);
        return builder.Build();
    }

    private async Task PublishAsync(string topic, object data, bool required = false)
    {
        using var client = new MqttClientFactory().CreateMqttClient();
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(4));
        try
        {
            await client.ConnectAsync(Options(configuration), timeout.Token);
            var message = new MqttApplicationMessageBuilder().WithTopic(topic)
                .WithQualityOfServiceLevel(MqttQualityOfServiceLevel.AtLeastOnce)
                .WithPayload(JsonSerializer.SerializeToUtf8Bytes(data, CheckOptions.Json)).Build();
            await client.PublishAsync(message, timeout.Token);
        }
        catch (Exception e)
        {
            logger.LogWarning("MQTT {Topic} kunne ikke sendes ({Failure}).", topic, e.GetType().Name);
            if (required) throw new InvalidOperationException("MQTT er utilgængelig.", e);
        }
    }

    private Task Changed(long id) =>
        PublishAsync("uptime/monitors/changed", new { version = 2, monitorPathId = id });

    public Task PublishMonitorPathCreatedAsync(long userId, long monitorPathId, string baseUrl, string path,
        int intervalTime, string? keyword = null, bool keywordMustContain = true) => Changed(monitorPathId);

    public Task PublishMonitorPathUpdatedAsync(long userId, long monitorPathId, string baseUrl, string path,
        int intervalTime, string? keyword = null, bool keywordMustContain = true) => Changed(monitorPathId);

    public Task PublishMonitorPathDeletedAsync(long userId, long monitorPathId) => Changed(monitorPathId);

    public Task PublishPingPreviewAsync(string requestId, CheckTask task) =>
        PublishAsync("uptime/ping/requests", new { version = 2, requestId, task, timestamp = DateTime.UtcNow }, true);
}
