using RemoteHub.Bluetooth;

namespace RemoteHub.Probe;

/// <summary>
/// Machbarkeitstest: der Pi als Bluetooth-Tastatur (klassisches Bluetooth, HID-Profil) für die Shield, wie das
/// Harmony-Gerät „Windows Computer“. Nach dem Koppeln Tasten eintippen, z. B. „e“ für den EPG in Kodi.
/// Entscheidend ist der zweite Start: Dann muss sich der Pi ohne neues Koppeln wieder verbinden.
/// </summary>
public static class BluetoothKeyboardProbe
{
    private const string Help = """
        Eingaben (Enter schickt ab):
          pair                                                             alte Kopplungen löschen, 3 Minuten auffindbar
          unpair                                                           Kopplung aufheben (auch an der Shield)
          connect                                                          Verbindung zum gekoppelten Gerät aufbauen
          e  c  t  F1  ENTER  ESC  UP  DOWN  SPACE  PLAYPAUSE  CTRL+C …   einzelne Tasten, mehrere durch Leerzeichen
          text <Text>                                                      Text tippen (US-Belegung)
          status                                                           gekoppelte und verbundene Geräte anzeigen
          quit                                                             beenden
        """;

    public static async Task<int> RunAsync(string[] args, CancellationToken ct)
    {
        string? adapter = null;
        var name = "RemoteHub Tastatur";
        for (var i = 0; i < args.Length; i++)
        {
            switch (args[i])
            {
                case "--adapter" when i + 1 < args.Length:
                    adapter = args[++i];
                    break;
                case "--name" when i + 1 < args.Length:
                    name = args[++i];
                    break;
                default:
                    throw new UsageException($"Unbekannte Option: {args[i]}");
            }
        }

        await CheckControllerAsync();
        await using var keyboard = await ClassicKeyboard.StartAsync(adapter, name, Log);
        keyboard.HostPaired += address => Log($"Gekoppelt und verbunden mit {address}. Jetzt Tasten probieren.");
        var connected = false;
        keyboard.Changed += () =>
        {
            if (keyboard.IsConnected != connected)
            {
                connected = keyboard.IsConnected;
                Log(connected ? $"Verbunden mit {keyboard.HostAddress}" : "Nicht verbunden");
            }
        };

        Console.WriteLine();
        Console.WriteLine("Erstes Koppeln: „pair“ eingeben, dann an der Shield: Einstellungen → Fernbedienungen & Zubehör →");
        Console.WriteLine($"Zubehör hinzufügen → „{name}“ wählen. Eine alte „{name}“ an der Shield vorher entfernen.");
        Console.WriteLine("Ist schon gekoppelt, verbindet sich der Pi von selbst (Ausgabe „Verbunden mit …“).");
        Console.WriteLine();
        Console.WriteLine(Help);
        await PrintHostsAsync(keyboard);

        while (!ct.IsCancellationRequested)
        {
            var line = await Task.Run(Console.ReadLine, ct).WaitAsync(ct);
            if (line is null || line.Trim() == "quit")
            {
                break;
            }
            await HandleAsync(keyboard, line.Trim(), ct);
        }
        return 0;
    }

    /// <summary>Zeigt Einstellungen und Geräteklasse des Controllers; warnt, wenn klassisches Bluetooth aus ist.</summary>
    private static async Task CheckControllerAsync()
    {
        try
        {
            using var process = System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("btmgmt", "info")
            {
                RedirectStandardOutput = true,
                RedirectStandardError = true,
            });
            if (process is null)
            {
                return;
            }
            var output = await process.StandardOutput.ReadToEndAsync();
            await process.WaitForExitAsync();
            var lines = output.Split('\n').Select(l => l.Trim()).ToList();
            var current = lines.FirstOrDefault(l => l.StartsWith("current settings", StringComparison.OrdinalIgnoreCase));
            Log($"btmgmt: {current ?? "keine Angabe"}");
            Log($"btmgmt: {lines.FirstOrDefault(l => l.StartsWith("addr", StringComparison.OrdinalIgnoreCase)) ?? "keine Adresse"}");
            if (current is not null && !current.Contains("br/edr", StringComparison.OrdinalIgnoreCase))
            {
                Log("WARNUNG: klassisches Bluetooth ist aus. scripts/pi/install.sh neu ausführen oder für diesen Test:");
                Log("  sudo btmgmt power off && sudo btmgmt bredr on && sudo btmgmt power on");
            }
        }
        catch (System.ComponentModel.Win32Exception)
        {
            Log("btmgmt nicht gefunden, Prüfung des Controllers übersprungen");
        }
    }

    private static async Task HandleAsync(ClassicKeyboard keyboard, string line, CancellationToken ct)
    {
        try
        {
            switch (line)
            {
                case "":
                    return;
                case "status":
                    await PrintHostsAsync(keyboard);
                    return;
                case "pair":
                    await keyboard.StartPairingAsync(TimeSpan.FromMinutes(3));
                    return;
                case "unpair":
                    await keyboard.UnpairAsync();
                    return;
                case "connect":
                    Log($"Verbinden: {await keyboard.ConnectAsync(ct)}");
                    return;
            }
            if (line.StartsWith("text ", StringComparison.Ordinal))
            {
                await keyboard.TypeAsync(line[5..], ct);
                Log($"getippt: {line[5..]}");
                return;
            }
            foreach (var token in line.Split(' ', StringSplitOptions.RemoveEmptyEntries))
            {
                if (!HidKeys.TryParse(token, out var key))
                {
                    Log($"unbekannte Taste: {token}");
                    continue;
                }
                await keyboard.PressAsync(key, ct);
                Log($"> {token}");
                await Task.Delay(150, ct);
            }
        }
        catch (Exception ex) when (ex is InvalidOperationException or Tmds.DBus.Protocol.DBusErrorReplyException)
        {
            Log(ex.Message);
        }
    }

    private static async Task PrintHostsAsync(ClassicKeyboard keyboard)
    {
        var hosts = await keyboard.GetHostsAsync();
        if (hosts.Count == 0)
        {
            Log("kein Gerät gekoppelt");
        }
        foreach (var host in hosts)
        {
            Log($"{host.Name} ({host.Address}): gekoppelt {host.Paired}, Bluetooth-Verbindung {host.Connected}");
        }
        Log($"HID-Verbindung: {(keyboard.IsConnected ? $"ja, mit {keyboard.HostAddress}" : "nein")}" +
            $"{(keyboard.IsPairing ? ", Kopplungsmodus aktiv" : "")}{(keyboard.HostRejects ? ", Gerät lehnt ab (neu koppeln)" : "")}");
    }

    private static void Log(string message) => Console.WriteLine($"{DateTime.Now:HH:mm:ss} {message}");
}
