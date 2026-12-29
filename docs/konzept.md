# Konzept: RemoteHub – Harmony-Hub-Ersatz auf NanoPi NEO Air

Stand: 2026-11-08

## Ziel

Der NanoPi NEO Air mit USB-Shield ersetzt einen Logitech Harmony Hub als eigenständiger Hub:

- Geräte steuern, bevorzugt über das Netzwerk, sonst per Infrarot
- Szenen (bei Harmony „Aktivitäten“) mit festen Abläufen, z. B. „Fernsehen“: Denon an, Quelle SAT, Lautstärke 25, Nvidia Shield an, LG TV an und auf den richtigen HDMI-Eingang
- Universalfernbedienung per 2,4-GHz-Dongle oder Bluetooth mit hinterlegtem Tasten-Mapping
- Weboberfläche (responsive, auch am Handy) zum Anlernen von Geräten und Fernbedienungen und zum Definieren von Szenen
- Oberfläche auf Deutsch und Englisch
- REST-API mit API-Keys und MQTT für Home Assistant und FHEM
- Benutzerkonfiguration als Download exportierbar
- Mitgelieferte Gerätedatenbank
- OTA-Updates (spätere Ausbaustufe)
- Komplett lokal, keine Cloud, Open Source auf GitHub

## Entscheidungen

| Thema | Entscheidung | Begründung |
|---|---|---|
| Betriebssystem | Armbian Minimal, Ubuntu 26.04, Kernel `current` | Für `nanopiair` angeboten; Debian 13 ginge gleichwertig |
| Laufzeit | .NET 10 LTS, self-contained für `linux-arm`, ReadyToRun | Arm32 offiziell unterstützt; für Arm32 gibt es keine Microsoft-apt-Pakete; R2R verkürzt den Start auf dem Cortex-A7 |
| Oberfläche | Blazor WebAssembly + MudBlazor, als PWA installierbar | Rendering im Browser entlastet den Pi; Blazor Server verliert am Handy im Hintergrund die Verbindung |
| Daten | SQLite (EF Core); Gerätedatenbank als eigene, schreibgeschützte SQLite-Datei | Transaktionssicher, einfache Sicherung |
| Ansteuerung | Netzwerk vor IR | Nur so gibt es Rückmeldung und absolute Werte (Lautstärke 25) |
| IR-Hardware | Adafruit IR-Transceiver (Produkt 5990): Sender `gpio-ir-tx` an PG11, Empfänger am Hardware-IR-Eingang PL11 (`sunxi-cir`) | Treiber im Armbian-Kernel vorhanden, USB-IR-Treiber fehlen; Details in `hardware/README.md` |
| Fernbedienung | Zuerst 2,4-GHz-Dongle, danach Bluetooth über USB-BT-Dongle | Dongle braucht kein Pairing; Bluetooth des AP6212 läuft unter Kernel 6.18 nicht (Phase 0) |
| Anbindung HA/FHEM | REST mit API-Key **und** MQTT (Hub als Client, HA MQTT Discovery) | REST für gezielte Aufrufe, MQTT für sofortige Zustandsmeldungen |
| Zugang Oberfläche | Ein Admin-Konto, nur im Heimnetz | Kein Zugriff von außen vorgesehen |
| Sprachen | Oberfläche auf Deutsch und Englisch, Sprache nach dem Browser, umschaltbar | Das Projekt ist öffentlich; Doku, Kommentare und Logs bleiben deutsch |
| Veröffentlichung | Open Source auf GitHub (`altbrot/RemoteHub`), Lizenz Apache-2.0 | Wie `androidtvremote2`, aus dem die `.proto`-Dateien stammen; Lizenzen der Gerätedatenbank beachten, Updates über GitHub Releases |
| Harmony | Import von Geräten, Aktivitäten und IR-Codes (Phase 4) | Liefert genau die Codes der vorhandenen Geräte |
| OTA | Auf App-Ebene mit Versionsverzeichnissen und automatischem Zurückrollen | Ein A/B-Image (RAUC, Mender) ist für ein Community-Board zu aufwendig |

## Geprüfte Rahmenbedingungen (Stand 2026-11-08)

- **Armbian für `nanopiair`:** Minimal-Images für Ubuntu 26.04 und Debian 13, Kernel `current` 6.18, Status „Community“.
- **Ubuntu 26.04** hat armhf weiterhin im Archiv (`ports.ubuntu.com`, `dists/resolute/main/binary-armhf`).
- **.NET 10 und .NET 11** listen Arm32 für Ubuntu 26.04 und Debian 13 als unterstützt. .NET 11 erscheint am 10.11.2026, beide werden bis November 2028 unterstützt.
- **Armbian-Kernel (sunxi current):**
  - Vorhanden: `RC_CORE`, `LIRC` (fest eingebaut), `IR_GPIO_TX`, `IR_GPIO_CIR`, `IR_SPI`, `IR_SUNXI`, Protokoll-Decoder (NEC, RC5, RC6, Sony, …), `INPUT_EVDEV`, `UHID`, `BT_HIDP`, `BT_HCIBTUSB`, `BT_HCIUART_BCM`, USB-Seriell (`CH341`, `CP210X`, `FTDI_SIO`), `OF_OVERLAY`. USB-HID ist über die Kernel-Standardwerte aktiv.
  - Fehlt: `IR_MCEUSB`, `IR_TOY` (USB-IR-Transceiver), `USB_ACM` (native USB-Seriell, z. B. ESP32-S3).
- **Armbian-Boardkonfiguration `nanopiair`:** aktiviert die USB-Ports der GPIO2-Leiste (Overlays `usbhost2 usbhost3`) und nutzt den Micro-USB-Port als serielle Konsole (`g_serial`). Für den IR-Empfänger gibt es das Overlay `cir` (PL11).

## Geräte

| Gerät | Ansteuerung | Anmerkung |
|---|---|---|
| LG TV | webOS-API (`wss://<tv>:3001`), Einschalten per Wake-on-LAN | Eingang über `ssap://tv/switchInput` (`HDMI_1` …); client-key nach dem Pairing speichern |
| Denon AVR | Telnet (Port 23), dauerhafte Verbindung mit Zustand; Befehle `ZMON`, `SISAT/CBL`, `MV25` | Telnet erlaubt nur eine Verbindung gleichzeitig; FHEM `DENON_AVR` abschalten |
| Nvidia Shield | Android-TV-Remote-Protokoll v2, selbst in .NET umgesetzt | Keine offizielle API; Vorlage ist die Python-Bibliothek `androidtvremote2` (Apache-2.0). P2897 mit Android TV 11, Pairing und Steuerung in Phase 0 getestet. Ob das Modell IR versteht, ist ungeprüft. |
| Geräte ohne Netzwerk (z. B. Sat-Receiver) | IR | Diskrete Ein-/Aus-Codes bevorzugen |

## Architektur

### Projektstruktur

```
src/
  RemoteHub.Server        ASP.NET Core: REST-API, Anmeldung, SignalR, liefert die WASM-Oberfläche aus, Hintergrunddienste
  RemoteHub.Web           Blazor WebAssembly + MudBlazor (PWA)
  RemoteHub.Contracts     Datenobjekte, gemeinsam für Server und Oberfläche
  RemoteHub.Core          Geräte, Befehle, Szenen, Mappings, Szenen-Ablauf, Zustandsverwaltung
  RemoteHub.Drivers.*     Ir (/dev/lirc), WebOs, Denon, AndroidTv, WakeOnLan, Fake
  RemoteHub.Input         Fernbedienung lesen (evdev), Bluetooth-Pairing über BlueZ (D-Bus)
  RemoteHub.Mqtt          MQTTnet + HA Discovery
  RemoteHub.IrCodes       Protokoll-Encoder/-Decoder, Pronto-Format
tools/DeviceDbBuilder     Flipper-IRDB → SQLite (läuft beim Build, nicht auf dem Pi)
tools/RemoteHub.Probe     Testwerkzeug für Phase 0 (WoL, webOS, Denon, Shield)
tests/
  RemoteHub.Core.Tests    Kern mit echter SQLite-Datei
  RemoteHub.Server.Tests  ganzer Server über WebApplicationFactory
```

### Laufzeitmodell

- Ein Prozess als systemd-Dienst. Hintergrunddienste für Eingabe, Szenen-Ablauf, Verbindungen zu Netzwerkgeräten (mit Reconnect) und MQTT.
- **Treiber-Schnittstelle:** Jeder Treiber meldet seine Fähigkeiten (Befehle, setzbare Zustände wie Eingang oder Lautstärke) und, falls möglich, den echten Zustand.
- **Fake-Treiber** protokollieren nur. Damit laufen Oberfläche und Szenen unter Windows/WSL ohne Hardware.
- **Speicher:** Workstation-GC ohne Nebenläufigkeit. Ziel ist unter 150 MB Speicherverbrauch, gemessen in Phase 0.

### Szenen

- Eine Szene beschreibt den **Zielzustand** pro Gerät (an/aus, Eingang, Lautstärke) und kann zusätzlich freie Schritte enthalten (Befehl, Wartezeit).
- Beim Wechsel zwischen Szenen wird nur geschaltet, was sich unterscheidet. Beispiel: Von „Fernsehen“ zu „Shield“ bleibt der Denon an, nur der Eingang wechselt.
- **Wartezeiten pro Gerät:** nach dem Einschalten, nach dem Eingangswechsel und zwischen Tastendrücken.
- Jeder Sender (IR-Ausgang, Netzwerkverbindung) hat eine eigene Warteschlange, damit sich Befehle nicht überlappen. Startet man während eines Ablaufs eine neue Szene, wird der laufende Ablauf abgebrochen.
- **IR hat keine Rückmeldung.** Der Hub führt den vermuteten Zustand. Über eine „Hilfe“-Funktion lässt er sich nachsynchronisieren, wie bei Harmony.

### Fernbedienung und Tasten-Mapping

- Eingabegeräte werden über evdev gelesen und exklusiv belegt (`EVIOCGRAB`).
- Ein Dongle meldet sich oft als mehrere evdev-Geräte (Tastatur, Medientasten, Maus). Diese werden zu einer logischen Fernbedienung gruppiert.
- **Anlernen in der Oberfläche:** Taste drücken, der Code erscheint live (SignalR), dann wird eine Aktion zugeordnet.
- **Mapping:** pro Szene, mit globalen Standardbelegungen. Unterschieden werden kurzer Druck, langer Druck und Wiederholung.
- **Aktionen:** Gerätebefehl, Szene starten/stoppen oder nur ein Ereignis an MQTT melden (Wirkung „Ereignis“, seit Schritt 3a).
- Bluetooth-Pairing aus der Oberfläche über die D-Bus-API von BlueZ (Bibliothek `Tmds.DBus`): suchen, koppeln, vertrauen, verbinden.

### API, Anmeldung und MQTT

- **Oberfläche:** ein Admin-Konto mit Cookie-Anmeldung.
- **API-Keys:**
  - Werden in der Oberfläche erzeugt und nur einmal angezeigt.
  - Gespeichert wird nur ein SHA-256-Hash.
  - Rechte: lesen, steuern, admin. Keys sind widerrufbar.
  - Übergabe im Header `X-Api-Key`.
- **OpenAPI-Beschreibung** mit Testoberfläche.
- **MQTT** (umgesetzt in Schritt 3a, Topics und Einrichtung in `docs/betrieb.md`): Der Hub ist Client am Broker (FHEMs `MQTT2_SERVER` oder Mosquitto), MQTT 3.1.1, weil `MQTT2_SERVER` kein MQTT 5 kann. Zustände retained und einzeln pro Wert (`remotehub/device/<id>/power` …), damit jedes Topic in FHEM ein Lesewert wird; Befehle unter `…/set/…`; Geräte mit Kennung im Topic, damit Umbenennen nichts zerstört. Last Will auf `remotehub/status`.
- **FHEM:** Der Hub erzeugt die FHEM-Befehle (`defmod`, `readingList`, `setList`) für „Raw definition“ in FHEMWEB. Das Gerät des Hubs trägt die Client-ID als CID und `autocreate 0`, sonst legt FHEMs Autocreate für jedes nicht angenommene Topic (Discovery, neue Geräte) eigene Geräte an.
- **Home Assistant:** Discovery pro Gerät (`<discovery>/device/<id>/config` mit `components`), der Hub als eigenes Gerät mit Szenenauswahl, „Alles aus“ und Ereignissen der Fernbedienungen. Erneut gesendet, wenn Home Assistant `online` meldet; gelöschte Geräte werden mit leerer retained Nachricht entfernt.
- **Ereignisse von Tasten:** Wirkung „Ereignis“ in der Tastenbelegung, z. B. eine freie Taste schaltet über FHEM das Licht.

### Datenhaltung und Export

- **Konfiguration:** SQLite in `/var/lib/remotehub`.
- **Export** (umgesetzt, `Config/ConfigBackupService`): JSON-Datei mit Format-Kennzeichen und Schema-Version, Geräte samt versteckter Einstellungen (IR-Codes), Szenen, Fernbedienungen, MQTT-Einstellungen mit der Kennung des Hubs für Home Assistant. Schlüssel (Kopplungen, MQTT-Passwort) nur auf Wunsch. Kein ZIP: Es gibt nur eine Datei, und JSON bleibt lesbar.
- **Import:** ersetzt alles (kein Zusammenführen), Kennungen bleiben erhalten, weil Szenen und Fernbedienungen auf sie verweisen. Fehlen Schlüssel, bleiben die des gleichnamigen bisherigen Geräts. Ältere Schemas werden beim Lesen umgesetzt, neuere abgelehnt.
- **Backups:** automatisch vor jeder Migration, vor jedem Import (`backups/`, die letzten 20) und vor jedem Update (`/var/lib/remotehub-update/db`, für das Zurückrollen).
- **Gerätedatenbank:** gehört nicht zum Export. Exportiert werden nur die tatsächlich verwendeten Codes.

### Systemintegration

- **Benutzer `remotehub`:** in den Gruppen `input` und `bluetooth`. Eine udev-Regel gibt Zugriff auf `/dev/lirc*`.
- **Port 80** über `AmbientCapabilities=CAP_NET_BIND_SERVICE`, kein root nötig.
- **Pfade:**
  - `/opt/remotehub/releases/<version>`: installierte Versionen
  - `/opt/remotehub/current`: Verweis auf die aktive Version
  - `/var/lib/remotehub`: Daten und Backups
- **IR:** Das Overlay für `gpio-ir-tx` liegt im Repo (`hardware/overlays/`) und wird über `armbian-add-overlay` installiert. Der Empfänger nutzt das Armbian-Overlay `cir`. Der Debug-UART bleibt frei.

### OTA-Updates

- Umgesetzt am 29.12.2026, Ablauf in `docs/release.md` und `docs/betrieb.md`.
- Paket (`remotehub-<version>-linux-arm.tar`): `manifest.json` (Version, Plattform, SHA-256 des Inhalts), dessen Signatur (ECDSA P-256, openssl) und `remotehub.tar.gz` (Inhalt von `/opt/remotehub/releases/<version>`, mit `scripts/`). Die GitHub-Pipeline baut und signiert es bei einem Tag `v*`.
- Der Hub sucht nur auf Knopfdruck (GitHub-API `releases/latest`) oder nimmt ein hochgeladenes Paket an und prüft es. Installieren darf er nicht (eigener Benutzer, `NoNewPrivileges`): Er legt `/run/remotehub/update` an, `remotehub-update.path` startet `update.sh` der **installierten** Version als root.
- `update.sh` prüft Signatur und Prüfsumme erneut an einer Kopie, die nur root schreiben kann, stoppt den Dienst, sichert die Datenbank und ruft `install.sh` der neuen Version auf (Units, Regeln, `current`, Warten auf `/api/health`). Antwortet die neue Version nicht, spielt es die Datenbank zurück und installiert die vorige Version erneut.
- Nur neuere Versionen; der öffentliche Schlüssel steckt im Programm und in `scripts/system/update-key.pem` jeder Version.
- Die Gerätedatenbank wird getrennt versioniert und aktualisiert.
- Betriebssystem-Updates laufen weiter über apt.

## Gerätedatenbank und Lizenzen

Das Projekt ist Open Source, deshalb gilt:

- **Flipper-IRDB** (`Lucaslhm/Flipper-IRDB`): CC0-1.0, aber **Beiträge vor Commit 2319685 sind nicht abgedeckt**. Der `DeviceDbBuilder` darf nur abgedeckte Dateien übernehmen.
  - Format `.ir`: entweder „parsed“ (Protokoll, Adresse, Befehl) oder „raw“ (Frequenz, Tastgrad, Zeiten).
  - Für die Protokolle braucht es Encoder in C# (NEC, NECext, Samsung32, RC5, RC6, SIRC, Kaseikyo usw.).
- **probonopd/irdb:** eigene Lizenz mit Auflagen. Vorab per Issue informieren, Hinweistext im Produkt, auf Anfrage bis zu drei Exemplare. Die Auflagen gelten auch für den Abruf über das Netzwerk. Daher nicht mitliefern; ein optionaler Online-Import nur nach Erfüllen der Auflagen.
- **LIRC-Remotes:** keine Lizenzangabe gefunden. Nicht mitliefern; der Nutzer kann einzelne `lircd.conf`-Dateien importieren.
- **Harmony-Import:**
  - Geräte und Aktivitäten über die lokale Hub-API (WebSocket, Port 8088) auslesen.
  - Dann jeden Befehl vom Hub auslösen und mit dem IR-Empfänger mitschneiden.

## Risiken

| Risiko | Gegenmaßnahme |
|---|---|
| Bluetooth über AP6212 instabil, teilt Funk und Antenne mit dem WLAN | USB-BT-Dongle (`btusb` vorhanden) |
| Speicher oder Startzeit auf 512 MB / Cortex-A7 zu knapp | Messung in Phase 0, WASM-Oberfläche, ReadyToRun, Workstation-GC |
| `gpio-ir-tx` erzeugt den Träger per Software, das Timing kann leiden | Test in Phase 0; Ausweichweg `ir-spi` (Träger per SPI-Hardware) oder ESP32 |
| Shield ohne offizielle API | Protokoll v2 selbst umgesetzt, funktioniert (Phase 0). Ausweichweg ADB |
| Denon-Telnet nur eine Verbindung | Nur der Hub spricht mit dem AVR; FHEM-Modul `DENON_AVR` abschalten, FHEM steuert über den Hub |
| IR ohne Rückmeldung | Zustandsmodell, „Hilfe“-Funktion, diskrete Codes |
| Community-Board: Kernel-Updates können Overlays oder Treiber brechen | Overlays im Repo, nach Kernel-Updates testen, Kernel-Updates bei Bedarf einfrieren |
| Lizenzlage Flipper-IRDB (ältere Beiträge) | Filter im `DeviceDbBuilder` |
| Ladezeit der WASM-Oberfläche am Handy | Vorkomprimierung (Brotli), PWA-Cache |

## Umsetzungsplan

**Planänderung (14.12.2026):** Nach Phase 2 (bis auf 2d) ist der MVP softwareseitig erreicht: Szenen, Netzwerktreiber, IR, physische Fernbedienung mit Belegung und Tastatur laufen auf dem Pi. Vor Phase 3 (Anbindung) kommt deshalb die Hardware. Phase 3 bis 5 folgen danach unverändert. FHEM steuert den Denon bis zur Anbindung nicht mehr (`DENON_AVR` gelöscht, damit der Hub die einzige Telnet-Verbindung allein hat).

**Planänderung (29.12.2026):** Aus Phase 3 und 5 vorgezogen: Einstellungen sichern und laden sowie das Update aus der Oberfläche. Der Code kommt in ein neues, öffentliches GitHub-Repo (ohne die bisherige Historie); GitHub Actions baut, testet und veröffentlicht signierte Releases. Gesucht wird nur auf Knopfdruck.

**Ergänzung (29.12.2026):** Mehrsprachigkeit (Deutsch und Englisch) kommt als eigener Schritt dazu, vorgeschlagen zwischen MQTT und Anmeldung (Abschnitt nach Phase 3).

### Phase 0 – Test auf echter Hardware (S–M)

Anleitung und Ergebnistabelle: [`docs/phase0.md`](phase0.md). Vorbereitet sind:
- der Diagnose-Server mit MudBlazor-Oberfläche
- das Messskript
- das Testwerkzeug `remotehub-probe` (WoL, webOS, Denon, Shield)
- das IR-Overlay

- [x] Armbian Ubuntu 26.04 auf SD, Erststart mit Imager-Profil (WLAN, SSH-Key)
- [x] Bluetooth des AP6212 testen (`bluetoothctl list`, `journalctl -u ap6212-bluetooth`)
- [x] Auf eMMC installieren
- [x] Minimalprogramm (API + WASM + MudBlazor) self-contained für `linux-arm` mit ReadyToRun bauen. Messen: Startzeit, Speicher im Leerlauf und mit zwei Browsern, Ladezeit am Handy
- [x] IR: Sender aufbauen und Overlay `gpio-ir-tx` laden, TSOP an PL11 mit Overlay `cir`. Mit `ir-ctl -r` (Paket `ir-keytable`) Originalfernbedienungen mitschneiden, mit `ir-ctl --send` LG und Denon schalten, Reichweite und Winkel prüfen
- [x] Eingabe: 2,4-GHz-Dongle mit `evtest` prüfen, BT-Fernbedienung koppeln (falls vorhanden)
- [x] Netzwerkgeräte per Testskript ansprechen: webOS-Pairing und WoL, Denon über HTTP/Telnet, Shield-Pairing (Protokoll v2)
- [x] Gerätemodelle notieren (LG-Baujahr, Denon, Shield), USB-Ports am Shield zählen

**Fertig, wenn:** Messwerte dokumentiert sind, IR senden und empfangen funktioniert und feststeht, ob BT über den AP6212 oder einen Dongle läuft.

**Abgeschlossen.** BT läuft über einen USB-Dongle, IR sendet über PG11 und empfängt über PL11, alle drei Netzwerkgeräte lassen sich vom Pi steuern. Offen geblieben und nicht blockierend: IR-Reichweite, Protokolle der einzelnen Original-Fernbedienungen, Speicher mit verbundenem Handy, Anzahl der USB-Ports.

### Phase 1 – Kern (L)

In vier Schritten. Nach jedem läuft etwas Testbares auf dem Pi.

1. **Grundgerüst und Betrieb** (abgeschlossen; auf dem Pi: Start 8,2 s, beim Booten 14,5 s, 87 MB):
   - Kern mit Treiber-Schnittstelle, Geräteverwaltung (Warteschlange pro Gerät) und Fake-Treiber
   - SQLite mit Migrationen und Sicherung vor jeder Migration
   - REST-API für Geräte, Tests für Kern und Server
   - systemd-Dienst, udev-Regel, Installationsskript (`docs/betrieb.md`)
2. **Netzwerktreiber:**
   - 2a Oberfläche: Geräte anlegen, bearbeiten, löschen, steuern, Zustand live (fertig, auf dem Pi getestet)
   - 2b Denon (fertig, am AVR getestet), 2c LG webOS mit WoL (fertig, am TV getestet; Apps als Eingänge und Farbtasten noch ungeprüft), 2d Android TV/Shield (fertig, an der Shield getestet): dauerhafte Treiber mit Reconnect und Zustand, Pairing aus der Oberfläche
3. **Szenen:**
   - 3a Szenen und Ablauf (fertig, auf dem Pi mit Denon, LG und Shield getestet): Zielzustand pro Gerät (an, Eingang, Lautstärke), Geräte außerhalb der Szene werden ausgeschaltet, nur Unterschiede werden geschaltet, Geräte parallel, Warten auf Rückmeldung statt fester Zeiten, Wiederholung und Endkontrolle, Abbruch durch neue Szene, zusätzliche Schritte (Befehl, Warten). Oberfläche: Startseite mit Szenen-Kacheln, „Alles aus“ und Fortschritt live; Szenen-Editor.
   - 3b Tastenbelegung pro Szene und virtuelle Fernbedienung (fertig, auf dem Pi getestet): Tastengruppen (Lautstärke, Steuerkreuz und Menüs, Wiedergabe, Ziffern/Kanäle, Farbtasten) gehen an je ein Gerät, einzelne Tasten lassen sich abweichend belegen, Zusatztasten mit eigener Beschriftung. Fernbedienung auf der Startseite mit Wiederholung beim Halten. Grundlage für das Tasten-Mapping der physischen Fernbedienung in Phase 2.
4. **IR** (fertig, auf dem Pi getestet):
   - Senden und Anlernen über `/dev/lirc` (Rohdaten, Kernel-Decoder für gängige Protokolle, Pronto-Codes eingeben)
   - Geräteart „IR-Gerät“ mit vermutetem Zustand, Wartezeiten und „Zustand korrigieren“; IR-Geräte in Szenen und auf der Fernbedienung

Automatischer Build mit Tests (CI): GitHub Actions (`.github/workflows/build.yml`), seit dem Umzug auf GitHub (Planänderung 29.12.).

**Fertig, wenn:** die Szene „Fernsehen“ über die Weboberfläche zuverlässig startet und stoppt.

### Phase 2 – Physische Fernbedienung (M)

Umsetzung in vier Schritten:

- **2a Lesen und bedienen** (fertig, auf dem Pi mit dem Rii-Dongle getestet): evdev über das Sysfs finden, die Geräte eines Dongles zu einer Fernbedienung gruppieren (Kennung aus Bus, Hersteller- und Produkt-ID), in der Oberfläche „verwenden“ (exklusiv belegen), Anstecken und Abziehen im laufenden Betrieb. Standardbelegung für bekannte Tastencodes, Wiederholen beim Halten, Ein/Aus schaltet alles aus. Gedrückte Tasten live in der Oberfläche.
- **2b Tasten anlernen und belegen** (fertig, auf dem Pi getestet): eigene Belegung pro Fernbedienung (Taste anlernen, Wirkung wählen), ersetzt die Standardbelegung tastenweise. Wirkungen: logische Taste, Zusatztaste der Szene über ihre Beschriftung, fester Gerätebefehl, Szene starten, Alles aus, keine Wirkung. Langer Druck mit eigener Wirkung.
- **2c Tastatur durchreichen** (fertig, auf dem Pi mit Rii i25 und Shield getestet): Fernbedienungen mit Tastatur (Rii i25). Pro Szene ein Gerät für die Tastatur (Bluetooth-Tastatur); Tasten einer Tastatur ohne Belegung gehen unverändert dorthin, Umschalt/Strg/Alt gelten für die nächste Taste und reichen dann auch belegte Tasten durch.
- **2d Bluetooth-Fernbedienung koppeln** (BLE über BlueZ), zurückgestellt, bis eine vorhanden ist. Vorher die Bluetooth-Tastatur so ändern, dass sie beim Koppeln und Aufheben nur ihre eigenen Hosts löscht, nicht alle Geräte am Adapter.

Ursprüngliche Liste:

- evdev lesen, Geräte gruppieren, exklusiv belegen
- Fernbedienung in der Oberfläche auswählen, Tasten live anlernen
- Mapping pro Szene und global; kurzer Druck, langer Druck, Wiederholung
- Bluetooth-Pairing über BlueZ (D-Bus)
- Der Pi als Bluetooth-Tastatur für die Shield (wie das Harmony-Gerät „Windows Computer“), weil das Android-TV-Remote-Protokoll keine Buchstaben durchlässt (Kodi-Kürzel). Mit BLE (HID over GATT) zwar machbar, aber nach jedem Neustart von Hub oder Pi muss neu gekoppelt werden: BlueZ vergisst das Tasten-Abo, Android 11 meldet es nicht neu an. Deshalb klassisches Bluetooth (HID-Profil, eigene L2CAP-Kanäle), Koppeln und Aufheben aus der Oberfläche. An der Shield getestet, funktioniert.

**Fertig, wenn:** sich mit der Fernbedienung Szenen starten und die Geräte der Szene bedienen lassen, ohne spürbare Verzögerung.

### Phase H – Hardware: Trägerplatine und Gehäuse (M)

Vorgezogen vor Phase 3 (Planänderung oben). Trägerplatine für den NanoPi NEO Air mit USB-C-Versorgung, zwei USB-A-Buchsen für die Dongles, IR-Sender für 7 m (Eckaufstellung), IR-Empfänger und optionaler Klinkenbuchse für einen IR-Kabel-Emitter; Fertigung bei JLCPCB mit Bestückung. Gehäuse aus dem 3D-Drucker, angelehnt an den Harmony Hub. Schritte H1 Konzept, H2 Schaltplan, H3 Platine, H4 Prüfung und Bestellung, H5 Gehäuse, H6 Aufbau und Test. Details: `hardware/konzept.md`. Die Software für Status-LED und Taster ist vorab fertig (GPIO über `/dev/gpiochip*`, Neustart des Pi über eine systemd-Path-Unit), damit sie in H6 mitgetestet werden kann.

**Fertig, wenn:** der Hub im eigenen Gehäuse mit der Trägerplatine läuft und IR-Geräte in 7 m Entfernung zuverlässig schaltet.

### Phase 3 – Anbindung (M)

Begonnen am 29.12.2026. Reihenfolge: zuerst MQTT, dann Mehrsprachigkeit (eigener Abschnitt unten), dann Anmeldung und API-Keys. Export und Import sind vorgezogen (29.12.).

- **3a MQTT** (fertig, an FHEM mit `MQTT2_SERVER` getestet: Lesewerte und Befehle; Home Assistant nur mit eingebettetem Broker geprüft, Release v0.2.0): Zustände, Szenen und Befehle über MQTT, Discovery für Home Assistant, FHEM-Befehle zum Kopieren, Wirkung „Ereignis“ für Tasten. Einstellungen unter System, auch in „Einstellungen sichern“.
- Admin-Login, API-Keys mit Rechten, OpenAPI
- Live-Zustand in der Oberfläche (SignalR, fertig seit Phase 1)
- Export, Import, automatische Backups (vorgezogen, fertig)

**Fertig, wenn:** HA Szenen und Zustände automatisch anzeigt, FHEM per MQTT oder REST steuern kann, und Export → Neuinstallation → Import dieselbe Konfiguration ergibt.

### Mehrsprachigkeit: Deutsch und Englisch (M)

Aufgenommen am 29.12.2026. Vorschlag: zwischen MQTT und Anmeldung, damit Anmeldung und API-Keys gleich zweisprachig entstehen. Je später, desto mehr Texte sind nachzuziehen.

- **Oberfläche:** Texte aus dem Markup in Ressourcen (`IStringLocalizer`, `.resx`), dazu die eingebauten Texte von MudBlazor (eigener `MudLocalizer`).
- **Sprache:** nach der Sprache des Browsers (`de*` → Deutsch, sonst Englisch), umschaltbar unter System, gespeichert im Browser. Jedes Handy kann also eine andere Sprache haben.
- **Texte vom Server:** Fehlermeldungen, Szenen-Fortschritt, Einstellungen, Befehle und Kopplungshinweise der Treiber. Die Oberfläche schickt ihre Sprache mit (`Accept-Language`), der Server antwortet in dieser Sprache. Zu klären: Der Server läuft mit `InvariantGlobalization` (spart Speicher auf dem Pi). Ressourcen nach Sprache gehen dann nur mit `PredefinedCulturesOnly=false`; die Alternative sind Kennungen mit Parametern, die erst die Oberfläche übersetzt.
- **Nicht übersetzt:** Namen, die der Nutzer vergibt (Geräte, Szenen, Eingänge, Zusatztasten), Logs, Code-Kommentare und die Doku unter `docs/`. Das README bekommt eine englische Fassung.
- Ein Test prüft, dass jeder Text in beiden Sprachen vorhanden ist.

**Fertig, wenn:** sich die Oberfläche komplett auf Englisch bedienen lässt, auch mit Meldungen vom Server, und die Sprache sich umschalten lässt.

### Phase 4 – Gerätedatenbank und Migration (M–L)

- Protokoll-Encoder mit Tests gegen die Rohdaten der Flipper-IRDB
- `DeviceDbBuilder` mit Lizenzfilter
- Suche in der Oberfläche (Hersteller, Gerätetyp, Modell) mit Test-Senden
- Import von `lircd.conf`
- Harmony-Import mit automatischem IR-Mitschnitt

**Fertig, wenn:** Codes für LG und Denon aus der Datenbank funktionieren und die Harmony-Geräte und -Aktivitäten übernommen sind.

### Phase 5 – OTA und Härtung (M)

- Release-Pipeline: `linux-arm` bauen, signieren, als GitHub Release veröffentlichen (vorgezogen, fertig)
- Updater: prüfen, laden, Signatur prüfen, umschalten, Gesundheitsprüfung, automatisch zurückrollen (vorgezogen, fertig; auf dem Pi getestet, Zurückrollen nur in einer Sandbox)
- Update-Seite in der Oberfläche (vorgezogen, fertig), eigene Updates für die Gerätedatenbank
- systemd-Watchdog, begrenzte Logs

**Fertig, wenn:** ein reguläres Update und ein absichtlich kaputtes Update (mit automatischem Zurückrollen) auf dem Pi getestet sind.

## Offene Punkte

- Verfahren für den Lizenzfilter der Flipper-IRDB (welche Dateien sind nach Commit 2319685 entstanden)

## Quellen

- Armbian NanoPi Air: https://www.armbian.com/boards/nanopiair
- Ubuntu Ports resolute: http://ports.ubuntu.com/ubuntu-ports/dists/resolute/main/
- .NET 10 Supported OS: https://github.com/dotnet/core/blob/main/release-notes/10.0/supported-os.md
- .NET 11 Supported OS: https://github.com/dotnet/core/blob/main/release-notes/11.0/supported-os.md
- Armbian Kernel-Konfiguration: https://raw.githubusercontent.com/armbian/build/main/config/kernel/linux-sunxi-current.config
- Flipper-IRDB: https://github.com/Lucaslhm/Flipper-IRDB
- probonopd/irdb Lizenz: https://github.com/probonopd/irdb/blob/master/LICENSE.md
- LIRC-Remotes: https://sourceforge.net/p/lirc-remotes/code/
- Armbian Autoconfig: https://docs.armbian.com/user-guide/autoconfig/
