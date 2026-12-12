using System.Text.Json;
using WebPush;

namespace UptimeDaddy.API.Operations;

public sealed class PushIdentity
{
    internal VapidDetails? Credentials { get; }
    private sealed record KeyPair(string PublicKey, string PrivateKey);

    public PushIdentity(IConfiguration config, ILogger<PushIdentity> log)
    {
        var subject = config["WebPush:Subject"];
        if (string.IsNullOrWhiteSpace(subject)) subject = config["Site:PublicBaseUrl"];
        if (!Uri.TryCreate(subject, UriKind.Absolute, out var uri) || uri.Scheme is not ("mailto" or "https" or "http"))
        {
            log.LogWarning("Web Push kræver WebPush:Subject eller Site:PublicBaseUrl.");
            return;
        }
        try
        {
            var publicKey = config["WebPush:PublicKey"];
            var privateKey = config["WebPush:PrivateKey"];
            if (string.IsNullOrWhiteSpace(publicKey) && string.IsNullOrWhiteSpace(privateKey) &&
                config["KEY_DIRECTORY"] is { Length: > 0 } directory)
            {
                var pair = LoadOrCreate(directory);
                publicKey = pair.PublicKey;
                privateKey = pair.PrivateKey;
            }
            if (string.IsNullOrWhiteSpace(publicKey) || string.IsNullOrWhiteSpace(privateKey))
            {
                log.LogWarning("Angiv begge VAPID-nøgler eller en vedvarende KEY_DIRECTORY for at bruge Web Push.");
                return;
            }
            Credentials = new VapidDetails(subject, publicKey, privateKey);
        }
        catch (Exception ex)
        {
            log.LogWarning("Web Push er ikke tilgængelig. Kontrollér VAPID-nøgler og mappeadgang ({Type}).", ex.GetType().Name);
        }
    }

    private static KeyPair LoadOrCreate(string directory)
    {
        Directory.CreateDirectory(directory);
        var path = Path.Combine(directory, "uptime-vapid.json");
        if (!File.Exists(path))
        {
            var created = VapidHelper.GenerateVapidKeys();
            var temp = Path.Combine(directory, Path.GetRandomFileName());
            var options = new FileStreamOptions { Mode = FileMode.CreateNew, Access = FileAccess.Write };
            if (!OperatingSystem.IsWindows()) options.UnixCreateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite;
            try
            {
                using (var stream = new FileStream(temp, options))
                    JsonSerializer.Serialize(stream, new KeyPair(created.PublicKey, created.PrivateKey));
                // A concurrent replica may already have published its key pair.
                try { File.Move(temp, path); }
                catch (IOException) when (File.Exists(path)) { }
            }
            finally { File.Delete(temp); }
        }
        return JsonSerializer.Deserialize<KeyPair>(File.ReadAllText(path)) ?? throw new InvalidDataException();
    }
}
