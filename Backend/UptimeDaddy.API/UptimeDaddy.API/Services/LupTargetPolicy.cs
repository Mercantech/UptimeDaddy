using System.Net;
using System.Net.Sockets;

namespace UptimeDaddy.API.Services;

public interface ILupTargetPolicy
{
    Task<bool> IsPublicAsync(string host, CancellationToken ct);
}

// Check before registration. The actual probe independently checks every DNS answer
// and pins the connection to the validated IP, including after a later DNS change.
public sealed class LupTargetPolicy : ILupTargetPolicy
{
    private static readonly IPNetwork[] Reserved = new[]
    {
        "0.0.0.0/8", "10.0.0.0/8", "100.64.0.0/10", "127.0.0.0/8", "169.254.0.0/16",
        "172.16.0.0/12", "192.0.0.0/24", "192.0.2.0/24", "192.88.99.0/24", "192.168.0.0/16",
        "198.18.0.0/15", "198.51.100.0/24", "203.0.113.0/24", "224.0.0.0/3",
        "2001::/23", "2001:db8::/32", "2002::/16", "3fff::/20"
    }.Select(IPNetwork.Parse).ToArray();

    internal static bool IsPublicAddress(IPAddress address)
    {
        if (address.IsIPv4MappedToIPv6) address = address.MapToIPv4();
        if (address.AddressFamily == AddressFamily.InterNetworkV6 &&
            (address.GetAddressBytes()[0] & 0xe0) != 0x20) return false;
        return !Reserved.Any(x => x.Contains(address));
    }

    public static string? PublicUrl(string? value)
    {
        if (value is not { Length: > 0 and <= 2048 } || value.Any(c => char.IsControl(c) || char.IsWhiteSpace(c)) ||
            value.IndexOfAny(['\\', '?', '#', '@']) >= 0 ||
            !Uri.TryCreate(value, UriKind.Absolute, out var uri) || uri.Scheme != "https" || !uri.IsDefaultPort ||
            uri.UserInfo.Length != 0 || uri.HostNameType != UriHostNameType.Dns || uri.IsLoopback ||
            uri.AbsolutePath.StartsWith("//", StringComparison.Ordinal)) return null;
        var host = uri.IdnHost.ToLowerInvariant();
        var labels = host.Split('.');
        if (host.Length > 253 || labels.Length < 2 || labels.Any(l => l.Length is 0 or > 63 ||
            l.StartsWith('-') || l.EndsWith('-') || !l.All(c => char.IsAsciiLetterOrDigit(c) || c == '-')) ||
            !labels[^1].Any(char.IsAsciiLetter) || labels[^1] is "local" or "localhost" or "internal" or
            "arpa" or "home" or "lan" or "onion" or "test" or "invalid" or "example") return null;
        var normalized = $"https://{host}{uri.AbsolutePath}";
        return normalized.Length <= 2048 ? normalized : null;
    }

    public async Task<bool> IsPublicAsync(string host, CancellationToken ct)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(TimeSpan.FromSeconds(3));
        try
        {
            // An absolute name avoids the server's own DNS search suffix.
            var addresses = await Dns.GetHostAddressesAsync(host + ".", timeout.Token);
            return addresses.Length != 0 && addresses.All(IsPublicAddress);
        }
        catch (SocketException) { return false; }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested) { return false; }
    }
}
