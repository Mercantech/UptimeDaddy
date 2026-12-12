namespace UptimeDaddy.API.DTOs;

public class PingPreviewRequestDto : CreateMonitorPathDto
{
    public string Url { get; set; } = string.Empty;
    public int IntervalTime { get; set; } = 60;
}
