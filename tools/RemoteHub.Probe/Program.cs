using RemoteHub.Probe;

// Phase-0-Werkzeug: prüft die Netzwerksteuerung der Geräte, bevor es echte Treiber gibt.
const string Usage = """
    remotehub-probe – Geräte im Netzwerk testen (Phase 0)

      wol <mac> [broadcast-adresse]           Wake-on-LAN-Paket senden
      webos pair <tv>                          Pairing, client-key wird in webos-<tv>.key gespeichert
      webos call <tv> <uri> [json]             SSAP-Anfrage, z. B. ssap://tv/getExternalInputList
      webos button <tv> <name>...              Tasten senden, z. B. UP ENTER BACK HOME
      webos tls <tv>                           Diagnose: dreimal wss:// auf Port 3001 verbinden und Dauer messen
      shield pair <ip>                         Pairing mit Code vom Bildschirm, Client-Zertifikat in atv-client.pfx
      shield info <ip>                         Gerät, Einschaltzustand, aktive App
      shield key <ip> <taste>...               Tasten senden, z. B. WAKEUP SLEEP HOME BACK DPAD_DOWN DPAD_CENTER
      shield launch <ip> <link>                App per Link starten, z. B. https://www.youtube.com
      btkeyboard [--adapter hci0] [--name n]   Pi als Bluetooth-Tastatur (klassisch, HID) für die Shield, danach Tasten eintippen
      ir info                                  IR-Sender, -Empfänger und eingeschaltete Decoder
      ir learn [sekunden]                      Taste der Originalfernbedienung anlernen, zeigt den Code
      ir send <code> [--repeats n]             Code senden, z. B. nec:0x0408, raw:38000:9000 4500 …, Pronto
      denon <ip> <befehl>... [--http] [--port n]
                                               Befehle an Denon/Marantz, z. B. PW? PWON SISAT/CBL MV25
                                               Standard: Telnet (Port 23); --http: Port 8080, ältere Geräte --port 80
    """;

if (args.Length == 0)
{
    Console.WriteLine(Usage);
    return 1;
}

try
{
    using var cts = new CancellationTokenSource();
    Console.CancelKeyPress += (_, e) =>
    {
        e.Cancel = true;
        cts.Cancel();
    };

    return args[0] switch
    {
        "wol" => await WakeOnLan.RunAsync(args[1..], cts.Token),
        "webos" => await WebOsProbe.RunAsync(args[1..], cts.Token),
        "shield" => await ShieldProbe.RunAsync(args[1..], cts.Token),
        "denon" => await DenonProbe.RunAsync(args[1..], cts.Token),
        "btkeyboard" => await BluetoothKeyboardProbe.RunAsync(args[1..], cts.Token),
        "ir" => await IrProbe.RunAsync(args[1..], cts.Token),
        _ => throw new UsageException($"Unbekannter Befehl: {args[0]}"),
    };
}
catch (UsageException ex)
{
    Console.Error.WriteLine(ex.Message);
    Console.Error.WriteLine();
    Console.Error.WriteLine(Usage);
    return 2;
}
catch (OperationCanceledException)
{
    Console.Error.WriteLine("Abgebrochen.");
    return 130;
}
catch (Exception ex)
{
    Console.Error.WriteLine($"Fehler: {ex.Message}");
    return 1;
}
