using System.Diagnostics;
using System.Net;
using System.Runtime.Versioning;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.WebUtilities;
using Microsoft.Extensions.Logging;

namespace UptimeDaddy.Mcp;

internal static class Login
{
    private const string Issuer = "https://auth.mercantec.tech";
    private const string ClientId = "uptimedaddy-mcp";
    private const string Callback = "/auth/mercantec/callback";
    private const int Port = 53684;
    private static readonly string Redirect = $"http://127.0.0.1:{Port}{Callback}";
    private static readonly string Folder = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "UptimeDaddy", "Mcp");
    private static readonly string Cache = Path.Combine(Folder, "session.dpapi");
    private static readonly HttpClient Http = new(new HttpClientHandler { AllowAutoRedirect = false, UseCookies = false })
        { Timeout = TimeSpan.FromSeconds(20) };
    private static string? EnvironmentToken => Environment.GetEnvironmentVariable("UPTIMEDADDY_ACCESS_TOKEN")?.Trim();
    private static bool DefaultSite => Environment.GetEnvironmentVariable("UPTIMEDADDY_URL")?.Trim().TrimEnd('/')
        is null or "" or "https://uptimedaddy.mercantec.tech";
    private sealed record Session(string Access, string? Refresh, long ExpiresAt);
    private static string? lastIssued;

    internal static async Task<int> RunAsync(string command)
    {
        try
        {
            if (!OperatingSystem.IsWindows() || !DefaultSite)
                return Report("Lokalt login kræver Windows og standardadressen. Brug ellers UPTIMEDADDY_ACCESS_TOKEN.");
            if (command == "--logout")
            {
                using var guard = await LockAsync(CancellationToken.None);
                File.Delete(Cache);
                return Report("Den lokale MCP-session er slettet." +
                    (string.IsNullOrEmpty(EnvironmentToken) ? "" : " Fjern også UPTIMEDADDY_ACCESS_TOKEN fra miljøet."), 0);
            }
            if (command != "--login") return Report("Brug --login eller --logout.");
            if (!string.IsNullOrEmpty(EnvironmentToken))
                return Report("Fjern UPTIMEDADDY_ACCESS_TOKEN fra miljøet før lokalt login.");
            return await BrowserLoginAsync();
        }
        catch (OperationCanceledException) { return Report("Login blev afbrudt eller tog for lang tid."); }
        catch { return Report($"Login mislykkedes. Kontrollér browseren og lokal port {Port}."); }
    }

    private static int Report(string message, int result = 1)
    {
        Console.Error.WriteLine(message);
        return result;
    }

    [SupportedOSPlatform("windows")]
    private static async Task<int> BrowserLoginAsync()
    {
        var state = WebEncoders.Base64UrlEncode(RandomNumberGenerator.GetBytes(32));
        var verifier = WebEncoders.Base64UrlEncode(RandomNumberGenerator.GetBytes(32));
        var url = QueryHelpers.AddQueryString(Issuer + "/oauth/authorize", new Dictionary<string, string?>
        {
            ["response_type"] = "code", ["client_id"] = ClientId, ["redirect_uri"] = Redirect,
            ["state"] = state, ["code_challenge_method"] = "S256",
            ["code_challenge"] = WebEncoders.Base64UrlEncode(SHA256.HashData(Encoding.ASCII.GetBytes(verifier)))
        });

        using var timeout = new CancellationTokenSource(TimeSpan.FromMinutes(5));
        var done = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        var used = 0;
        var builder = WebApplication.CreateSlimBuilder();
        builder.Configuration.Sources.Clear();
        builder.Logging.ClearProviders();
        builder.WebHost.ConfigureKestrel(server => server.Listen(IPAddress.Loopback, Port));
        await using var app = builder.Build();
        app.Run(async context =>
        {
            var request = context.Request;
            var response = context.Response;
            response.Headers.CacheControl = "no-store";
            response.Headers["Referrer-Policy"] = "no-referrer";
            response.ContentType = "text/html; charset=utf-8";
            if (!HttpMethods.IsGet(request.Method) || request.Host.Value != $"127.0.0.1:{Port}" ||
                request.Path.Value != Callback || request.Query["state"].ToString() != state ||
                Interlocked.Exchange(ref used, 1) != 0)
            {
                response.StatusCode = 400;
                await response.WriteAsync("Ugyldigt loginforsøg.");
                return;
            }
            var ok = false;
            try
            {
                if (!request.Query.ContainsKey("error") && request.Query["code"] is { Count: 1 } codes &&
                    !string.IsNullOrWhiteSpace(codes[0]))
                {
                    using var guard = await LockAsync(timeout.Token);
                    await ExchangeAsync(new()
                    {
                        ["grant_type"] = "authorization_code", ["code"] = codes[0]!,
                        ["redirect_uri"] = Redirect, ["code_verifier"] = verifier
                    }, timeout.Token);
                    ok = true;
                }
            }
            catch { /* OAuth-fejl og koder må ikke ende i browser eller log. */ }
            try
            {
                var message = ok ? "Du er logget ind i UptimeDaddy MCP. Du kan lukke fanen."
                    : "Login mislykkedes. Prøv igen med --login.";
                await response.WriteAsync($"""
                    <!doctype html><html lang="da"><meta charset="utf-8"><title>UptimeDaddy MCP</title>
                    <script>history.replaceState(null, "", location.pathname)</script>
                    <main><h1>UptimeDaddy MCP</h1><p>{message}</p></main></html>
                    """);
                await response.CompleteAsync();
            }
            finally { done.TrySetResult(ok); }
        });

        await app.StartAsync(timeout.Token);
        try
        {
            Process.Start(new ProcessStartInfo(url) { UseShellExecute = true })?.Dispose();
            Console.Error.WriteLine("Fortsæt i browseren med Mercantec Auth. Login udløber om fem minutter.");
            return await done.Task.WaitAsync(timeout.Token)
                ? Report("UptimeDaddy MCP er logget ind.", 0) : Report("Mercantec-login mislykkedes.");
        }
        finally { await app.StopAsync(); }
    }

    internal static async Task<string> GetTokenAsync(CancellationToken ct, bool forceRefresh = false)
    {
        if (EnvironmentToken is { Length: > 0 } token)
            return !forceRefresh ? token : throw new InvalidOperationException("Forny UPTIMEDADDY_ACCESS_TOKEN.");
        if (!OperatingSystem.IsWindows() || !DefaultSite)
            throw new InvalidOperationException("Angiv UPTIMEDADDY_ACCESS_TOKEN for denne server.");
        try
        {
            var previous = Volatile.Read(ref lastIssued);
            using var guard = await LockAsync(ct);
            var data = ProtectedData.Unprotect(File.ReadAllBytes(Cache), null, DataProtectionScope.CurrentUser);
            var session = JsonSerializer.Deserialize<Session>(data) ?? throw new InvalidDataException();
            // En anden klient kan have fornyet sessionen, mens vi ventede på låsen.
            if (session.ExpiresAt <= DateTimeOffset.UtcNow.ToUnixTimeSeconds() + 45 ||
                forceRefresh && (previous == null || previous == session.Access))
            {
                if (string.IsNullOrWhiteSpace(session.Refresh)) throw new InvalidDataException();
                ct.ThrowIfCancellationRequested();
                // Når rotationen er startet, skal det nye token gemmes, selv hvis MCP-kaldet annulleres.
                session = await ExchangeAsync(new()
                {
                    ["grant_type"] = "refresh_token", ["refresh_token"] = session.Refresh
                }, CancellationToken.None);
            }
            Volatile.Write(ref lastIssued, session.Access);
            return session.Access;
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
        catch { throw new InvalidOperationException("Kunne ikke hente Mercantec-adgang. Prøv igen eller kør --login."); }
    }

    // Lås hele læs–forny–gem-forløbet på tværs af samtidige stdio-processer.
    private static async Task<FileStream> LockAsync(CancellationToken ct)
    {
        Directory.CreateDirectory(Folder);
        for (var attempt = 0; ; attempt++)
        {
            ct.ThrowIfCancellationRequested();
            try { return File.Open(Cache + ".lock", FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None); }
            catch (IOException ex) when ((ex.HResult & 0xffff) is 32 or 33 && attempt < 300)
            {
                await Task.Delay(100, ct);
            }
        }
    }

    [SupportedOSPlatform("windows")]
    private static async Task<Session> ExchangeAsync(Dictionary<string, string> fields, CancellationToken ct)
    {
        fields["client_id"] = ClientId;
        using var body = new FormUrlEncodedContent(fields);
        using var response = await Http.PostAsync(Issuer + "/oauth/token", body, ct);
        response.EnsureSuccessStatusCode();
        using var json = JsonDocument.Parse(await response.Content.ReadAsByteArrayAsync(ct));
        var root = json.RootElement;
        var access = root.GetProperty("access_token").GetString();
        if (string.IsNullOrWhiteSpace(access)) throw new InvalidDataException();
        var refresh = root.TryGetProperty("refresh_token", out var value) ? value.GetString() : null;
        var session = new Session(access, refresh, ExpiresAt(root, access));
        var bytes = ProtectedData.Protect(JsonSerializer.SerializeToUtf8Bytes(session), null, DataProtectionScope.CurrentUser);
        File.WriteAllBytes(Cache + ".tmp", bytes);
        File.Move(Cache + ".tmp", Cache, overwrite: true);
        return session;
    }

    private static long ExpiresAt(JsonElement response, string access)
    {
        if (response.TryGetProperty("expires_in", out var lifetime) && long.TryParse(lifetime.ToString(), out var seconds))
            return DateTimeOffset.UtcNow.ToUnixTimeSeconds() + seconds;
        // Kun et hint til tidspunktet for fornyelse. API'et validerer altid JWT'en.
        if (access.Split('.') is [_, var payload, _])
        {
            try
            {
                using var jwt = JsonDocument.Parse(WebEncoders.Base64UrlDecode(payload));
                if (jwt.RootElement.TryGetProperty("exp", out var exp) && exp.TryGetInt64(out var unix)) return unix;
            }
            catch (Exception ex) when (ex is FormatException or JsonException or InvalidOperationException) { }
        }
        return long.MaxValue; // Uden udløbstid fornyes adgangen ved første 401.
    }
}
