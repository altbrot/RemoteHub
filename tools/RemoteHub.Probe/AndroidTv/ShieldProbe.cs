using Remote;
using RemoteHub.Probe.AndroidTv;

namespace RemoteHub.Probe;

/// <summary>Nvidia Shield (bzw. jedes Android-TV-Gerät) über das Android-TV-Remote-Protokoll v2.</summary>
public static class ShieldProbe
{
    private static readonly TimeSpan KeyGap = TimeSpan.FromMilliseconds(300);
    private static readonly TimeSpan StateWait = TimeSpan.FromSeconds(2);

    public static async Task<int> RunAsync(string[] args, CancellationToken ct)
    {
        if (args.Length < 2)
        {
            throw new UsageException("Aufruf: shield pair|info|key|launch <ip> …");
        }

        var (command, host) = (args[0], args[1]);
        var rest = args[2..];
        return command switch
        {
            "pair" => await PairAsync(host, ct),
            "info" => await InfoAsync(host, ct),
            "key" when rest.Length > 0 => await KeyAsync(host, rest, ct),
            "launch" when rest.Length == 1 => await LaunchAsync(host, rest[0], ct),
            _ => throw new UsageException($"Ungültiger shield-Aufruf: {string.Join(' ', args)}"),
        };
    }

    private static async Task<int> PairAsync(string host, CancellationToken ct)
    {
        var certificate = AtvCertificate.LoadOrCreate();
        Console.WriteLine($"Client-Zertifikat: {AtvCertificate.FileName}");
        await AtvPairing.PairAsync(host, certificate, "RemoteHub", () =>
        {
            Console.Write("Code vom Bildschirm eingeben: ");
            return Console.ReadLine();
        }, ct);
        Console.WriteLine("Gekoppelt.");
        return 0;
    }

    private static async Task<int> InfoAsync(string host, CancellationToken ct)
    {
        await using var device = await ConnectAsync(host, ct);
        Console.WriteLine($"Gerät: {device.Device ?? "unbekannt"}");
        await Task.Delay(StateWait, ct);
        return 0;
    }

    private static async Task<int> KeyAsync(string host, string[] names, CancellationToken ct)
    {
        // Vor dem Verbinden prüfen, damit Tippfehler sofort auffallen
        var keys = names.Select(ParseKey).ToList();

        await using var device = await ConnectAsync(host, ct);
        foreach (var (name, key) in keys)
        {
            await device.SendKeyAsync(key, ct);
            Console.WriteLine($"> {name}");
            await Task.Delay(KeyGap, ct);
        }

        await Task.Delay(StateWait, ct);
        return 0;
    }

    private static async Task<int> LaunchAsync(string host, string appLink, CancellationToken ct)
    {
        await using var device = await ConnectAsync(host, ct);
        await device.LaunchAsync(appLink, ct);
        Console.WriteLine($"> {appLink}");
        await Task.Delay(StateWait, ct);
        return 0;
    }

    private static async Task<AtvRemoteSession> ConnectAsync(string host, CancellationToken ct)
    {
        if (!AtvCertificate.Exists)
        {
            throw new UsageException($"Kein {AtvCertificate.FileName} im aktuellen Verzeichnis, zuerst 'shield pair {host}' ausführen.");
        }

        return await AtvRemoteSession.ConnectAsync(host, AtvCertificate.LoadOrCreate(), Console.WriteLine, ct);
    }

    /// <summary>„home“, „KEYCODE_HOME“ oder „dpad_up“ → RemoteKeyCode. Die C#-Namen haben keine Unterstriche (KeycodeDpadUp).</summary>
    private static (string Name, RemoteKeyCode Key) ParseKey(string name)
    {
        var full = name.ToUpperInvariant();
        if (!full.StartsWith("KEYCODE_", StringComparison.Ordinal))
        {
            full = "KEYCODE_" + full;
        }

        if (Enum.TryParse<RemoteKeyCode>(full.Replace("_", ""), ignoreCase: true, out var key) && Enum.IsDefined(key))
        {
            return (full, key);
        }

        throw new UsageException($"Unbekannte Taste: {name}");
    }
}
