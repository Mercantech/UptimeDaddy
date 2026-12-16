namespace UptimeDaddy.API.Models;

public sealed class CheckPause
{
    public long Id { get; set; }
    public long PathId { get; set; }
    public DateTime StartedAt { get; set; }
    public DateTime? EndedAt { get; set; }
}

// The original workspace and address are part of the grant. Moving or retargeting a
// monitor must never confer permission to pause another site's checks.
public sealed class LupCheck
{
    public long PathId { get; set; }
    public long WorkspaceId { get; set; }
    public string Url { get; set; } = "";
    public bool Owned { get; set; }
    public DateTime LinkedAt { get; set; }
}
