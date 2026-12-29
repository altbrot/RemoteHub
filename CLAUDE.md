# CLAUDE.md

This file provides guidance to Claude Code (claude.ai/code) when working with code in this repository.

## Projekt: RemoteHub – Harmony-Hub-Ersatz auf NanoPi NEO Air

Eigenständiger Hub als Ersatz für einen Logitech Harmony Hub:
- Geräte steuern, bevorzugt per Netzwerk (LG webOS, Denon, Nvidia Shield), sonst per IR
- Szenen (Harmony: „Aktivitäten“), z. B. „Fernsehen“: Denon an + SAT + Lautstärke 25, Shield an, LG an + HDMI-Eingang
- Universalfernbedienung (zuerst 2,4-GHz-Dongle, danach Bluetooth) mit Tasten-Mapping pro Szene
- Weboberfläche zum Anlernen von Geräten und Fernbedienungen und zum Definieren von Szenen
- Oberfläche auf Deutsch und Englisch (geplant, Abschnitt „Mehrsprachigkeit“ in `docs/konzept.md`)
- REST-API mit API-Keys und MQTT (HA Discovery) für Home Assistant und FHEM
- Komplett lokal, keine Cloud, Open Source auf GitHub

Sprache für Antworten, Kommentare und Doku: Deutsch.

Konzept mit Begründungen, Risiken und Phasenplan: `docs/konzept.md`.

## Stand

Phase 0 (Test auf echter Hardware) ist abgeschlossen, Anleitung und Ergebnisse in `docs/phase0.md`.

Phase 1 (Kern) läuft in vier Schritten (`docs/konzept.md`): 1. Grundgerüst und Betrieb, 2. Netzwerktreiber, 3. Szenen, 4. IR. Schritt 2 ist abgeschlossen: 2a Geräte-Oberfläche fertig und auf dem Pi getestet, 2b Denon-Treiber fertig und am AVR-X2100W getestet, 2c LG-Treiber fertig und am C1 getestet (Apps als Eingänge und Farbtasten kamen danach, am TV noch ungeprüft), 2d Android-TV-Treiber für die Shield an der Shield getestet: Koppeln, Ein/Aus, Tasten, Ziffern, Anzeige der App und App-Start per https-Link funktionieren; Kodi startet über `market://` nicht, `KEYCODE_GUIDE` bewirkt in Kodi nichts, Buchstaben als Zusatztasten noch ungeprüft. Schritt 3 (Szenen) läuft in zwei Teilen: 3a Szenen und Ablauf (fertig, auf dem Pi mit Denon, LG und Shield getestet, auch „Alles aus“), 3b Tastenbelegung pro Szene und virtuelle Fernbedienung (fertig, auf dem Pi getestet). Damit ist Schritt 3 abgeschlossen. Schritt 4 (IR) ist fertig und auf dem Pi getestet (Anlernen, Senden, IR-Gerät). **Phase 1 ist damit abgeschlossen.** Phase 2 (physische Fernbedienung) läuft in vier Schritten (`docs/konzept.md`): 2a Lesen und bedienen (fertig, auf dem Pi mit dem Rii-Dongle getestet), 2b Tasten anlernen und belegen (fertig, auf dem Pi getestet), 2c Tastatur durchreichen (fertig, auf dem Pi mit Rii i25 und Shield getestet, Y/Z kommen richtig an), 2d Bluetooth-Fernbedienung koppeln (zurückgestellt, bis eine vorhanden ist). Damit ist Phase 2 bis auf 2d abgeschlossen. **Planänderung (14.12.):** Softwareseitig ist der MVP erreicht; Phase 3 (Anbindung) wird zurückgestellt, als Nächstes kommt die Hardware (Phase H: Trägerplatine und Gehäuse, `hardware/konzept.md`; H1 Konzept abgeschlossen; H2 Schaltplan und H3 Platine abgeschlossen in `hardware/traegerplatine/`: 4 Lagen, 80 × 75 mm, geroutet (VBUS von Hand, Rest Freerouting-Plugin), DRC ohne Fehler, Layout-Physik abgenommen; H4 abgeschlossen: Fertigungsdaten für JLCPCB in `hardware/traegerplatine/fertigung/` (ohne die IR-LEDs D3–D8, die lötet der Nutzer), bei JLCPCB gefertigt und bestückt; H6 läuft: **Inbetriebnahme am 29.12.2026, laut Nutzer funktioniert alles** (USB-A, IR-Empfang, IR-Senden über alle sechs LEDs, Status-LED, Taster; Prüfschritte in `hardware/konzept.md`), offen sind IR-Reichweite, Wärme und Dauerbetrieb; H5 läuft: Gehäuse in `hardware/gehaeuse/` entworfen und am Modell geprüft, offen sind Probedruck und Material des IR-Fensters; Software für Status-LED und Taster am Pi getestet (29.12.), inkl. Gelb mit getaktetem Grün und Abbruch des Koppelns per Taster). **Planänderung (29.12.):** Einstellungen sichern/laden und das Update aus der Oberfläche sind vorgezogen und fertig (auf dem Pi getestet: Update mit hochgeladenem Paket, Sichern und Laden; Zurückrollen nur in einer Sandbox unter WSL getestet). Erstes Release v0.1.0 am 29.12. über GitHub Actions. Der Code liegt im öffentlichen GitHub-Repo `altbrot/RemoteHub` ohne die bisherige Historie (Lizenz Apache-2.0; die alte Historie liegt im Remote `azure`); Releases baut GitHub Actions (`docs/release.md`), der Hub sucht nur auf Knopfdruck (`RemoteHub:Update:Repository` in `appsettings.json`). **Phase 3 (Anbindung) begonnen (29.12.):** 3a MQTT fertig (Zustände, Szenen, Befehle, Home-Assistant-Discovery, erzeugte FHEM-Befehle, Wirkung „Ereignis“ für Tasten), an FHEM getestet (Lesewerte und Befehle, 29.12.), Home Assistant nur mit eingebettetem Broker (keins vorhanden); Release v0.2.0. Danach Mehrsprachigkeit, dann Anmeldung. KiCad-Arbeit läuft über Konnect in einer Claude-Code-Sitzung unter Windows; unter WSL gibt es die Konnect-Werkzeuge nicht. Schritt 1 ist abgeschlossen und läuft als Dienst auf dem Pi: Start in 8,2 s (beim Booten 14,5 s), 87 MB Speicher. In Phase 0 ohne Datenbank waren es 5,1 s; die Differenz geht vermutlich auf EF Core (Modellaufbau, Migrationsprüfung). Beschleunigen erst bei der Härtung (Phase 5), z. B. mit vorberechnetem Modell.

Vorhanden sind:
- `src/RemoteHub.Server`: ASP.NET Core, liefert die WASM-Oberfläche aus, `/api/health`, `/api/diag`, Geräte-API (`/api/drivers`, `/api/devices`), Szenen-API (`/api/scenes`, `…/{id}/start`, `/off`, `/status`), Fernbedienung (`/api/remote`, `…/keys/{taste}`, `…/extras/{nr}`), physische Fernbedienungen (`/api/remotes`, `…/defaults`, `…/{id}/buttons`, `…/{id}/learn`, `…/simulated/{taste}` nur mit simulierter Fernbedienung), Einstellungen (`/api/config/export?secrets=true`, `/api/config/import`), MQTT (`/api/mqtt`, `…/status`, `…/fhem`), Update (`/api/update`, `…/check`, `…/download`, `…/upload`, `…/package`, `…/install`; `Updates/UpdateService`, `UpdatePackage`, `AppVersion`), SignalR-Hub `/hubs/live` (Ticks, `DeviceChanged`, `DeviceRemoved`, `SceneStatus`, `ScenesChanged`, `RemotesChanged`, `RemoteButton`; `DeviceBroadcaster`, `SceneBroadcaster` und `RemoteBroadcaster` fassen schnelle Änderungen zusammen)
- `src/RemoteHub.Web`: Blazor WebAssembly + MudBlazor, PWA. Seiten: Start (`/`: Szenen-Kacheln, „Alles aus“, Fortschritt live, virtuelle Fernbedienung der aktiven Szene in `Components/RemotePanel`), Szenen bearbeiten (`/szenen`, Dialog `SceneDialog`), Geräte (`/geraete`: anlegen, bearbeiten, löschen, steuern, Zustand live per SignalR), Fernbedienungen (`/fernbedienungen`: erkannte verwenden, gedrückte Tasten live, Standardbelegung, eigene Belegung im Dialog `RemoteButtonsDialog`), System (`/system`: Update in `Components/UpdatePanel`, MQTT in `Components/MqttPanel`, Einstellungen sichern und laden) und Diagnose (`/diagnose`). Eine gemeinsame SignalR-Verbindung (`Services/LiveConnection`, verbindet sich endlos neu), REST über `Services/HubApi`.
- `src/RemoteHub.Contracts`: Datenobjekte, gemeinsam für Server und Oberfläche (auch Fähigkeiten und Zustand der Geräte)
- `src/RemoteHub.Core`: Treiber-Schnittstelle, Geräteverwaltung, Szenen (`Scenes/SceneService`, `Scenes/SceneRunner`, `Scenes/RemoteControl`), physische Fernbedienungen (`Remotes/`: `IInputSource`, `RemoteGrouping`, `RemoteService`, `ButtonDispatcher`, `DefaultButtonMap`, `InputKeyNames`), Status-LED und Taster (`Panel/`: `StatusLight`, `StatusLightModel`, `RebootTrigger`, `IPanelHardware`), Einstellungen sichern und laden (`Config/ConfigBackupService`), Datenbank (EF Core, SQLite, Migrationen)
- `src/RemoteHub.Gpio`: Status-LED und Taster über das GPIO-Zeichengerät (`GpioPanel`, uAPI v2 über libc, `GpioPinResolver` für `PG6`-Schreibweise)
- `src/RemoteHub.Input`: Fernbedienungen über evdev (`EvdevInputSource`: Sysfs durchsuchen, öffnen, `EVIOCGRAB`, `poll()` in einem eigenen Thread)
- `src/RemoteHub.Mqtt`: Verbindung zum MQTT-Broker (`MqttBridge`, MQTTnet), Topics (`MqttTopics`), Discovery für Home Assistant (`HomeAssistantDiscovery`), FHEM-Befehle (`FhemConfig`); Einstellungen in `Core/Mqtt/MqttSettingsService`
- `src/RemoteHub.Drivers.Fake`: Testgerät ohne Hardware, simulierte Fernbedienung (`SimulatedInputSource`, Kennung `usb:1209:0001`, aktiv mit `RemoteHub:Remotes:Simulated`, in Development an)
- `src/RemoteHub.Drivers.Denon`: Denon/Marantz über Telnet
- `src/RemoteHub.Drivers.WebOs`: LG webOS über SSAP, Koppeln aus der Oberfläche
- `src/RemoteHub.Drivers.AndroidTv`: Android TV / Nvidia Shield über das Remote-Protokoll v2, Koppeln mit Code vom Bildschirm
- `src/RemoteHub.Bluetooth`: der Pi als Bluetooth-Tastatur (klassisches HID, eigene L2CAP-Sockets, BlueZ über D-Bus für SDP und Agent), für Tasten, die das Remote-Protokoll nicht durchlässt; auch im Testwerkzeug (`btkeyboard`)
- `src/RemoteHub.Drivers.Bluetooth`: Geräteart „Bluetooth-Tastatur“ (Typ `btkeyboard`) im Hub, Koppeln und Kopplung aufheben aus der Oberfläche
- `src/RemoteHub.Ir`: IR senden und anlernen über `/dev/lirc*` (`LircTransceiver`, `LircDevice`), Code-Formate (`IrCode`: `nec:0x0408`, Rohdaten, Pronto), Auswertung von Mitschnitten (`IrCapture`)
- `src/RemoteHub.Drivers.Ir`: Geräteart „IR-Gerät“ (Typ `ir`) mit angelernten Codes, vermutetem Zustand und Wartezeiten; API `/api/ir` (Hardware, `learn`, `send`) und `/api/devices/{id}/ir-codes`, `…/assumed-state
- `tests/`: `RemoteHub.Core.Tests` (Kern mit echter SQLite-Datei; Szenen-Abläufe mit `RecordingDriver`, der Aufrufe protokolliert und langsames Bereitwerden, Ausfälle und verschluckte Befehle nachspielt), `RemoteHub.Server.Tests` (ganzer Server über `WebApplicationFactory`) und `RemoteHub.Drivers.Tests` (Treiber gegen nachgebildete Geräte: `FakeAvr` als TCP-Server, `FakeTv` als Kestrel/WebSocket, `FakeShield` mit TLS, Pairing-Prüfsumme und Pings; `FakeShield` lässt sich mit festen Ports 6467/6466 auch gegen den laufenden Hub starten)
- `scripts/pi/install.sh` und `scripts/pi/system/`: systemd-Dienst, Neustart über `remotehub-reboot.path`, Update über `remotehub-update.path` und `scripts/pi/update.sh`, udev-Regel, öffentlicher Schlüssel für Updates (`update-key.pem`); Anleitung in `docs/betrieb.md`
- `scripts/package.sh` und `.github/workflows/`: signiertes Update-Paket, Build mit Tests bei jedem Push, Release bei Tag `v*` (`docs/release.md`)
- `tools/RemoteHub.Probe` (`remotehub-probe`): Testwerkzeug für Wake-on-LAN, LG webOS (Pairing, SSAP, Tasten), Denon (Telnet/HTTP), Nvidia Shield (Android-TV-Remote-Protokoll v2) die Bluetooth-Tastatur (`btkeyboard`, braucht sudo) und IR (`ir info|learn|send`)
- `hardware/`: Pinbelegung, Schaltung und Device-Tree-Overlay für IR; `hardware/konzept.md`: Konzept für Trägerplatine und Gehäuse (Phase H); `hardware/traegerplatine/`: KiCad-10-Projekt der Trägerplatine mit `design-intake.md` (Anforderungen, Bauteile, Berechnungen, Prüfungen für Konnect) und eigener Symbolbibliothek `remotehub.kicad_sym` (SY6280AAC, IRM-H638T); `hardware/gehaeuse/`: Gehäuse als Fusion-Skript (`gehaeuse.py`) mit STL-, 3MF- und STEP-Dateien

## Befehle

```bash
dotnet build                                          # alles bauen
dotnet test                                           # alle Tests (Microsoft.Testing.Platform, siehe global.json)
dotnet run --project src/RemoteHub.Server             # lokal starten (Development, http://localhost:5077)
dotnet run --project tools/RemoteHub.Probe -- <befehl> # Testwerkzeug lokal, ohne Argumente zeigt es die Hilfe
scripts/publish.sh                                    # self-contained für linux-arm nach artifacts/linux-arm/ (RID=linux-x64 zum lokalen Test, VERSION=0.2.0 für ein Release)
scripts/package.sh                                    # danach: signiertes Update-Paket nach artifacts/release/ (Schlüssel: UPDATE_SIGNING_KEY_FILE)
scripts/deploy.sh <benutzer>@<nanopi> [--install]     # nach ~/remotehub auf dem Pi kopieren, mit --install als Dienst installieren
scripts/build-uboot.sh                                # U-Boot mit eMMC-Unterstützung nach artifacts/u-boot/ (Schreiben: docs/phase0.md, Abschnitt 7)
~/remotehub/scripts/measure.sh                        # auf dem Pi: Startzeit und Speicher messen

# Datenbank-Migration nach Änderungen am Modell (einmalig vorher: dotnet tool restore)
dotnet ef migrations add <Name> --project src/RemoteHub.Core --startup-project src/RemoteHub.Core --output-dir Data/Migrations
```

Auf dem Pi lauscht der Dienst auf Port 80 (`--urls` in der systemd-Unit). `measure.sh` startet einen eigenen Server auf Port 8080 (`appsettings.Production.json`).

## Technische Entscheidungen

- **.NET 10 LTS**: ASP.NET-Core-REST-API, Blazor WebAssembly + MudBlazor (responsive, PWA). Kein Blazor Server: Rendering im Browser entlastet den Pi, Handys kappen Hintergrundverbindungen.
- **Auslieferung self-contained für `linux-arm`** (32 Bit, armhf) mit ReadyToRun. Für Arm32 gibt es keine Microsoft-apt-Pakete, die Laufzeit kommt mit der App. Gebaut wird unter WSL, nicht auf dem Pi.
- **512 MB RAM**: Workstation-GC, keine schweren Abhängigkeiten. Kein Home Assistant auf dem Pi.
- **Daten**: SQLite (EF Core) in `/var/lib/remotehub`; Gerätedatenbank als eigene, schreibgeschützte SQLite-Datei.
- **Netzwerk vor IR**: nur so gibt es Rückmeldung und absolute Werte (Lautstärke). IR hat keine Rückmeldung, der Hub führt den vermuteten Zustand.
- **IR über GPIO**: Sender `gpio-ir-tx` an PG11, Pin 7 (eigenes Overlay; PA6/Pin 12 hatte einen Kurzschluss gegen GND), Empfänger am Hardware-IR-Eingang PL11 (`sunxi-cir`, Armbian-Overlay `cir`). Die Software spricht nur `/dev/lircN` an. Welches `/dev/lircN` sendet und welches empfängt, ist nicht fest, deshalb per `LIRC_GET_FEATURES` bzw. `ir-ctl -f` ermitteln. Details in `hardware/README.md`.
- **IR-Hardware: Adafruit IR-Transceiver (Produkt 5990)**: Empfänger und zwei LEDs mit MOSFET-Treiber. Der rote Draht legt auch den Logikpegel fest, deshalb an 3,3 V, nicht an 5 V. Empfang und Senden (über PG11) funktionieren.
- **Hardware hinter Treiber-Schnittstellen**, dazu Fake-Treiber, damit Oberfläche und Szenen unter Windows/WSL ohne Hardware laufen.
- **Treiber** (`IDeviceDriver`, Basisklasse `DeviceBase`): Ein Treiber beschreibt seine Einstellungen (`DriverSettingInfo`) und erzeugt pro Gerät eine `IDevice`-Instanz. Die meldet ihre Fähigkeiten (Ein/Aus diskret oder nur Umschalten, Eingänge, Lautstärkebereich mit Schrittweite, Befehle, echte Rückmeldung ja/nein) und ihren Zustand. `ManagedDevice` prüft jeden Aufruf vorab gegen die Fähigkeiten, rundet die Lautstärke auf die Schrittweite und führt Befehle pro Gerät nacheinander aus. Fehler aus dem Treiber werden zu `DeviceUnavailableException` (HTTP 503).
- **Befehlsnamen** möglichst aus `StandardCommands` (`Up`, `Ok`, `VolumeUp` …), damit das Tasten-Mapping für alle Geräte gleich aussieht.
- **Geräte-Einstellungen** als Schlüssel/Wert-Paare, in der Datenbank als JSON-Spalte. Werte der Art `Secret` (z. B. Pairing-Schlüssel) gibt die API nie aus; fehlen sie beim Ändern, bleiben die gespeicherten erhalten.
- **Koppeln:** Geräte mit `DeviceCapabilities.Pairing` ≠ `None` implementieren `IPairableDevice`. `ConfirmOnDevice` (LG): `POST /api/devices/{id}/pairing` wartet, bis am Gerät bestätigt ist. `CodeFromScreen` (Android TV): derselbe Aufruf liefert `Completed = false`, der Code kommt über `POST …/pairing/code`. Treiber speichern Schlüssel selbst über `DeviceContext.SaveSettingsAsync`, ohne dass die Instanz neu erzeugt wird. `DeviceState.NeedsPairing` zeigt der Oberfläche, dass gekoppelt werden muss.
- **Szenen** (`src/RemoteHub.Core/Scenes`): Eine Szene ist der Zielzustand pro Gerät (`SceneDevice`: an, optional Eingang und Lautstärke) plus zusätzliche Schritte (Befehl, Warten). Geräte und Schritte stehen als JSON-Spalten in `Scenes`, die aktive Szene in `HubState` (übersteht Neustarts, ohne erneut abzulaufen).
  - Ablauf (`SceneRunner`): Plan aus Ziel und aktuellem Zustand, nur Unterschiede. Geräte, die nicht in der Szene sind, werden ausgeschaltet (Entscheidung des Nutzers, wie bei Harmony); „Alles aus“ ist die leere Szene. Geräte ohne Ein/Aus (Bluetooth-Tastatur) bleiben unberührt, nicht erreichbare Geräte mit Rückmeldung werden beim Ausschalten übersprungen.
  - Pro Gerät: Einschalten, dann Eingang, dann Lautstärke; die Geräte laufen parallel (jedes hat ohnehin seine Warteschlange in `ManagedDevice`). Bei Geräten mit Rückmeldung wartet der Ablauf auf den Zustand: nach dem Einschalten bis „an und verbunden“ (`ReadyTimeout` 30 s, 2 Versuche, für den LG nach Wake-on-LAN), sonst auf die Bestätigung (`ConfirmTimeout` 8 s, 3 Versuche). „Nicht erreichbar“ wird nach `RetryDelay` wiederholt, ein unbekannter Eingang ebenfalls (der LG kennt seine Apps erst nach dem Verbinden).
  - Endkontrolle nach `SettleDelay` (1,5 s): Stimmt ein erledigter Schritt nicht mehr (z. B. Denon hat einen Befehl verschluckt und der Treiber korrigiert nach seiner Nachfrage), wird er einmal wiederholt. Danach die zusätzlichen Schritte der Reihe nach.
  - Eine neue Szene bricht den laufenden Ablauf ab (Abbruch wirkt auf laufende Befehle, höchstens 10 s Wartezeit). Feste Wartezeiten pro Gerät (für IR ohne Rückmeldung) kommen in Schritt 4.
  - Zeiten in `RemoteHub:Scenes` der Konfiguration (`SceneOptions`); die Kerntests setzen sie in `CoreHost` auf Millisekunden.
  - Fortschritt als `SceneStatus` mit `SceneTask`s (Gerät, Aktion, Zustand, Meldung), live über SignalR. Start über die API antwortet sofort (202) mit dem Plan.
- **Tastenbelegung und Fernbedienung** (Schritt 3b): Logische Tasten sind die Kennungen aus `StandardCommands`, gruppiert in `RemoteKeys` (Lautstärke, Steuerkreuz und Menüs, Wiedergabe, Ziffern/Kanäle/EPG, Farbtasten). Pro Szene (`SceneKeys`, JSON-Spalte `Keys`): Gruppe → Gerät, einzelne Tasten abweichend (`SceneKeyBinding`), Zusatztasten mit Beschriftung (`SceneExtraKey`, z. B. „EPG“ → Bluetooth-Tastatur `Key_e`). Das Gerät einer Gruppe muss nicht in der Szene eingeschaltet werden.
  - Szenen und Fernbedienungen verweisen auf Befehle über die Kennung. Bekommt ein Befehl beim Speichern des Geräts eine neue Kennung bei gleicher Beschriftung (Bluetooth-Tastatur `c=Kontextmenü` → `h=Kontextmenü`, also `Key_c` → `Key_h`), stellt `DeviceService` die Verweise um (`CommandRenames`, `SceneService.RenameCommandsAsync`, `RemoteService.RenameCommandsAsync`). Nur eindeutige Paare. Verweise ohne passenden Befehl bleiben stehen; ein Druck darauf meldet, wo sie anzupassen sind.
  - `RemoteControl` ordnet eine Taste der aktiven Szene zu: zuerst die einzeln belegte Taste, sonst das Gerät der Gruppe, sofern es den gleichnamigen Befehl kennt (sonst „nicht belegt“, HTTP 404). Die aktive Szene liegt zwischengespeichert vor, `ScenesChanged` leert den Speicher. Dieselbe Stelle nutzt in Phase 2 die physische Fernbedienung: Dort wird jede Taste nur einmal einer logischen Taste zugeordnet.
  - Virtuelle Fernbedienung: nur belegte Tasten aktiv, Halten wiederholt Lautstärke, Steuerkreuz und Kanal (nach 500 ms alle 150 ms, jeder Druck wartet auf die Antwort; das Loslassen danach zählt nicht als Klick). Zeigt die Lautstärke des Geräts, das die Lautstärketasten bekommt.
- **Physische Fernbedienungen** (Phase 2, `src/RemoteHub.Core/Remotes`, `src/RemoteHub.Input`):
  - Quellen (`IInputSource`) melden alle Eingabegeräte; `RemoteGrouping` fasst sie zu Fernbedienungen zusammen: nur USB und Bluetooth mit Tasten, Kennung `usb:<vid>:<pid>` (Bluetooth zusätzlich mit Adresse), unabhängig vom USB-Anschluss. Zwei gleiche Dongles gelten als eine Fernbedienung. Name = kürzester Gerätename.
  - Verwendete Fernbedienungen stehen in der Tabelle `Remotes` (Kennung, Name, eingeschaltet). Nur eingeschaltete werden geöffnet und exklusiv belegt, nach dem Wiederanstecken automatisch.
  - evdev (`EvdevInputSource`): Sysfs `/sys/class/input/eventN/device/` (Name, `id/*`, `phys`, `uniq`, `capabilities/ev`) alle 2 s durchsuchen, abgezogene Geräte meldet `poll()` sofort (POLLHUP/ENODEV). `struct input_event` ist auf armhf 16 Byte, auf x64 24 Byte (Zeitstempel aus zwei Wörtern). `EVIOCGRAB` bekommt den Wert 1/0 direkt als Argument, keinen Zeiger. Ohne Belegung tippt die Tastatur des Dongles in die Konsole.
  - Tastennamen aus `linux/input-event-codes.h` (`InputKeyNames`, erzeugt). Tasten ohne eigenen Code (`KEY_UNKNOWN`) heißen nach ihrem Scancode (`SCAN_0x…`, aus `MSC_SCAN`).
  - `ButtonDispatcher`: wirkt beim Drücken, nicht beim Loslassen. Wiederholungen des Kernels (Wert 2) zählen nicht; Halten wiederholt `RemoteKeys.Repeatable` selbst (500 ms, dann alle 150 ms, nie vor dem Ende des vorigen Befehls, höchstens 20 s). Ausgeführt wird ohne Warten auf das Ergebnis; die Reihenfolge pro Gerät hält die Warteschlange von `ManagedDevice`. Abziehen oder Ausschalten lässt gehaltene Tasten los.
  - Standardbelegung (`DefaultButtonMap`): bekannte Codes auf logische Tasten (`KEY_VOLUMEUP` → `VolumeUp`, `KEY_ENTER`/`BTN_LEFT` → `Ok`, `KEY_BACK`/`KEY_ESC`/`BTN_RIGHT` → `Back`, Ziffern auch vom Ziffernblock …), `KEY_POWER` → „Alles aus“. Mehrere Codes pro Wirkung, weil verschiedene Fernbedienungen dieselbe Funktion verschieden melden.
  - Eigene Belegung (2b, JSON-Spalte `Remotes.Buttons`, `RemoteButtonMapping`): ersetzt die Standardbelegung tastenweise. Wirkungen (`RemoteAction`): `Key` (logische Taste), `Extra` (Zusatztaste der aktiven Szene über die Beschriftung, Groß-/Kleinschreibung egal), `Command` (fester Gerätebefehl), `Scene`, `AllOff`, `None`, `Event` (Name per MQTT melden, seit 3a; ohne Verbindung meldet die Taste einen Fehler). Tastennamen werden vereinheitlicht (`key_c` → `KEY_C`). `RemoteService` löst beim Druck auf und gibt Belegung für kurz und lang an den `ButtonDispatcher`.
  - Langer Druck: Hat eine Taste eine Wirkung für lang, wirkt kurz erst beim Loslassen, lang nach `LongPress` (600 ms) einmal; der Zeitgeber meldet sich über die Warteschlange des Dispatchers (Laufnummer pro Druck). Abziehen während des Haltens löst nichts aus.
  - Langer Druck auf System-Tasten (Power, Sleep, Wake): Beschreibt der Dongle sie als „relativ“, meldet der Kernel das Loslassen sofort nach dem Drücken (`hidinput_hid_event`). `EvdevInputSource` verwirft dieses Loslassen und nimmt das echte aus `/dev/hidrawN` (leerer Bericht, nur nicht von der Maus). Welche Tasten betroffen sind, steht im Report-Deskriptor (`HidReportDescriptor`), verglichen mit `MSC_SCAN`. Am Rii i25 gemessen: Drücken `02 02 00`, Loslassen `03 00 00`, also mit anderer Berichtsnummer. Zugriff über `90-remotehub.rules` (Gruppe `remotehub`, nur lesen), ohne gilt das Loslassen des Kernels. Am Pi mit dem Rii i25 getestet (16.12.).
  - Tastatur durchreichen (2c): Die Szene nennt ein Gerät für die Tastatur (`SceneKeys.Keyboard`, nur Geräte mit `DeviceCapabilities.Keyboard`, die `IKeyboardDevice` umsetzen: Bluetooth-Tastatur, Testgerät). Tasten einer Tastatur (`KeyboardKeys`: Linux-Name → HID-Usage, bis 0x65 wie im Bericht der Bluetooth-Tastatur) ohne eigene oder Standardbelegung werden zur Wirkung `Keyboard` und gehen über `RemoteControl.PressKeyboardAsync` unverändert dorthin. `RemoteService` merkt sich Strg/Umschalt/Alt/Meta pro Fernbedienung (lösen allein nichts aus, Abziehen setzt zurück); mit gehaltener Taste gehen auch Tasten mit Standardbelegung an die Tastatur (Umschalt+1). Eigene Belegung geht immer vor. Durchgereicht wird die Position, das Zeichen bestimmt das Layout am Zielgerät.
  - Anlernen (`LearnAsync`, `POST …/learn`): der nächste Druck an dieser Fernbedienung geht nur an das Anlernen, nicht an die Geräte. Abbrechen der Anfrage (Dialog zu) beendet es; ein neues Anlernen beendet ein laufendes.
- **Status-LED und Taster** (Trägerplatine, `src/RemoteHub.Core/Panel`, `src/RemoteHub.Gpio`):
  - `StatusLightModel` ist reine Logik ohne Zeitgeber (Zeit als Argument, liefert Farbe und nächsten Wechsel); `StatusLight` sammelt die Ereignisse und schaltet die LED nur bei einem Farbwechsel. Keine Hardware-PWM an PG6–PG8. Mischfarben (gelb, weiß): `GpioPanel` taktet Grün per Software (eigener Thread, Periode 4 ms, Anteil `GreenInMix`, Standard 0,25), weil Grün bei der TJ-S1615 3,5-mal so hell ist wie Rot/Blau (500 statt 120 mcd); ungetaktet sah Gelb am Pi grün aus (29.12.).
  - Vorrang: Taster lang gehalten (gelb) vor kein Netzwerk (rot, erst nach 10 s) vor Koppeln (blau) vor Start (weiß) vor Szene (grün), sonst aus. Darüber kurze Meldungen (bereit 2 s grün, Szene fertig 1 s grün, gekoppelt 2 s blau, Fehler 3 × rot, Befehl magenta 80 ms); eine wichtigere verdrängt keine weniger wichtige. Gelb geht vor Rot, sonst sähe man bei WLAN-Problemen nicht, wann man zum Neustart loslassen kann.
  - Befehle meldet `ManagedDevice` über `DeviceManager.Activity`. Während eine Szene läuft, zählen sie nicht (kein Blitz, Fehler erst als Ergebnis der Szene).
  - `Program.cs` ruft `StatusLight.Begin()` vor dem Laden der Datenbank auf, damit die LED früh blinkt.
  - Taster: kurz (< 1 s) koppelt das erste Gerät vom Typ `btkeyboard`, ein weiterer kurzer Druck während des Koppelns bricht es ab (nur wenn der Taster es gestartet hat; die LED geht ohne Fehler aus); 5 s halten (gelb), loslassen startet den Pi neu; dazwischen nichts. Neustart über die Datei `/run/remotehub/reboot` (`RuntimeDirectory` der Unit) und die Path-Unit `remotehub-reboot.path` als root. Kein polkit (fehlt evtl. in Armbian Minimal), kein sudo (scheitert an `NoNewPrivileges`).
  - GPIO über `/dev/gpiochip*` (uAPI v2), Strukturgrößen und ioctl-Nummern mit gcc gegen `linux/gpio.h` geprüft (gleich auf armhf und x64). Allwinner benennt die Leitungen meist nicht: `PG6` → Haupt-Controller (`*.pinctrl` mit den meisten Leitungen), Bank × 32 + Nummer = 198; Bänke ab L auf dem R-Controller. Taster mit internem Pull-up, active low und Entprellung im Kernel (20 ms); den Pegel nach jeder Flanke neu lesen.
- **Bis Phase 3 keine Anmeldung**: die API ist im Heimnetz offen.
- **Einstellungen sichern und laden** (`ConfigBackupService`): JSON mit `format` und `schemaVersion` (`ConfigBackup`), Geräte mit allen Einstellungen inkl. versteckter (IR-Codes), Szenen, Fernbedienungen; Schlüssel (`SettingKind.Secret`) nur mit `secrets=true`. Laden ersetzt alles in einer Transaktion und behält die Kennungen (Szenen und Fernbedienungen verweisen darauf); vorher Sicherung nach `backups/` (die letzten 20), danach laden `DeviceManager.ReloadAsync`, `RemoteService.ReloadAsync` und `SceneRunner.ResetAsync` neu (keine Szene aktiv, nichts geschaltet). Fehlende Schlüssel übernimmt es vom bisherigen Gerät mit gleichem Namen und Treiber. Verweise werden nicht geprüft (die Datei gibt den Stand wieder, wie er war). Neuere Schemas lehnt `Parse` ab; Umsetzungen älterer kommen dort hin.
- **OTA auf App-Ebene**: `/opt/remotehub/releases/<version>` + Verweis `current`, automatisches Zurückrollen; Daten getrennt in `/var/lib/remotehub`. Jede Version enthält `scripts/` (`install.sh`, `update.sh`, Units), `publish.sh` kopiert sie hinein.
  - Paket: tar mit `manifest.json` (Version, `rid`, SHA-256), `manifest.json.sig` (ECDSA P-256, openssl, DER) und `remotehub.tar.gz`, in dieser Reihenfolge (der Hub liest es in einem Durchgang mit `TarReader`). Öffentlicher Schlüssel `scripts/pi/system/update-key.pem`, eingebettet in den Server.
  - Der Hub sucht nur auf Knopfdruck (`releases/latest`, ohne Vorabversionen), lädt nach `/var/lib/remotehub/updates/update.tar` oder nimmt ein hochgeladenes Paket an (JS-`fetch` direkt aus der Datei, nicht über den WASM-Speicher). Nur neuere Versionen (`AppVersion.Compare`, SemVer).
  - Installieren über `/run/remotehub/update` und `remotehub-update.path` → `update.sh` der **laufenden** Version als root: Paket in ein Verzeichnis von root kopieren (der Dienst darf `updates/` ändern), dort Signatur, Prüfsumme und Einträge (keine Symlinks) prüfen, Dienst stoppen, Datenbank nach `/var/lib/remotehub-update/db`, `install.sh --update <verzeichnis>` der neuen Version (wartet bis 120 s auf `/api/health`). Scheitert es: Datenbank zurück, `current` zurück, `install.sh --update` der vorigen Version. Ergebnis als `result.json` in `/var/lib/remotehub-update` (gehört root, sonst könnte der Dienst über Symlinks root-Schreibzugriffe umlenken).
  - Die Oberfläche fragt während der Installation jede Sekunde nach; antwortet der Hub mit der neuen Version, lädt sie die Seite neu (das WASM ist sonst alt).
- **MQTT** (Phase 3a, `src/RemoteHub.Mqtt`, Topics und Einrichtung in `docs/betrieb.md`):
  - MQTT 3.1.1 (FHEMs `MQTT2_SERVER` lehnt höhere Protokollstufen ab, QoS höchstens 1). Client-ID = Präfix (`/` → `_`), Last Will `offline` auf `<präfix>/status`, beim sauberen Trennen (neue Einstellungen, Stopp) `offline` selbst senden.
  - Zustände retained, ein Topic pro Wert (`device/<id>/power` …): in FHEM wird jedes Topic ein Lesewert. Gesendet wird nur, was sich geändert hat (Speicher pro Verbindung); nach jedem Verbinden alles einmal. Gelöschte Geräte: leere retained Nachricht. Beim Abonnieren gelieferte retained Nachrichten (Flag `Retain` nur dann gesetzt) räumen Reste gelöschter Geräte auf; retained Befehle werden ignoriert.
  - Befehle starten, ohne auf das Ergebnis zu warten (Reihenfolge über die Warteschlange von `ManagedDevice`); Fehler nach `<präfix>/error`. Werte für FHEM-Auswahllisten: Leerzeichen, Komma, Doppelpunkt → `_`, der Hub nimmt beide Schreibweisen an (`MqttTopics.Matches`). Stumm ist ein Umschalter (`Mute`), gesendet nur, wenn der Zustand abweicht.
  - FHEM: erzeugte Befehle für FHEMWEB „Raw definition“ (das Befehlsfeld nimmt nur eine Zeile; Raw definition führt jede Zeile aus und setzt Zeilen mit `\` am Ende fort). `defmod`, damit es sich erneut einfügen lässt. Das Gerät des Hubs heißt wie das von Autocreate (`MQTT2_<CID>`), trägt die CID und `autocreate 0`: Autocreate legt nur ein Gerät an, wenn kein `readingList` eine Nachricht annimmt, und erweitert sonst das Gerät mit dieser CID. In `setList` hängt FHEM das Argument an (ohne `$EVTPART`). Ein `MQTT2_DEVICE` bekommt sein `IODev` nur beim Anlegen (`AssignIoPort`); fehlt es, verpuffen `set`-Befehle still (am 29.12. so an FHEM: Geräte vor dem `MQTT2_SERVER` angelegt), deshalb den Server zuerst anlegen, sonst `attr room=RemoteHub IODev <server>`. Variablen in Perl-Ausdrücken von `readingList`: `$TOPIC`, `$EVENT`, `$NAME`, kein `$EVTPARTx`. Quellen dazu: `10_MQTT2_DEVICE.pm`, `00_MQTT2_SERVER.pm` (die Befehlsreferenz im Netz ist beim Abruf abgeschnitten).
  - Home Assistant: Discovery pro Gerät (`<discovery>/device/<node>/config` mit `components`, volle Schlüsselnamen statt Abkürzungen), `unique_id` mit der Kennung des Hubs (`hubId` in HubState, mit gesichert). Weggefallene Komponenten einmal nur mit `platform` senden. Discovery vor den Zuständen und erneut nach `online` auf `homeassistant/status` (1–3 s Zufall).
  - `MqttBridge` holt `RemoteService` erst beim Start (`IServiceProvider`): `RemoteService` → `ButtonDispatcher` → `IRemoteEventPublisher` → `MqttBridge` wäre eine Schleife.

Geplante weitere Projekte (weitere `.Drivers.*`, `.Input`, `.Mqtt`, `.IrCodes`, `tools/DeviceDbBuilder`): siehe `docs/konzept.md`.

## Stolperstellen im Build

- Paketversionen stehen zentral in `Directory.Packages.props`, gemeinsame Eigenschaften (net10.0, Nullable, Version) in `Directory.Build.props`.
- Der Server referenziert das WASM-Projekt und liefert es mit `MapStaticAssets()` aus. **Kein `UseBlazorFrameworkFiles()`**: Das kollidiert mit `MapStaticAssets` (Fehler 500 auf `_framework/*`).
- `index.html` lädt `_framework/blazor.webassembly.js` mit festem Namen. Die Platzhalter-Ersetzung `#[.{fingerprint}]` (`OverrideHtmlAssetPlaceholders`) funktioniert nicht, wenn der Server die App ausliefert.
- `PublishReadyToRun` steht nur im Server-Projekt. Als globale Eigenschaft (`-p:`) bricht der Publish am WASM-Projekt ab (NETSDK1095).
- **Alles, was auf dem Pi läuft, mit ReadyToRun bauen.** Ohne Vorkompilierung braucht der Cortex-A7 allein für die JIT-Übersetzung des TLS-Codes über 6 s (gemessen beim ersten `wss://`-Aufbau zum TV), mit ReadyToRun 1 s.
- `ContentRootPath` ist fest auf `AppContext.BaseDirectory` gesetzt. Sonst nimmt ASP.NET Core das Arbeitsverzeichnis, findet beim Start aus einem anderen Verzeichnis weder `wwwroot` noch `appsettings*.json`, und die Startseite liefert 404.
- `Urls` nur in `appsettings.Production.json`. In der `appsettings.json` würde es `ASPNETCORE_URLS` und `launchSettings.json` überstimmen.
- **Laufzeit-Version:** `DotNetPackagesVersion` in `Directory.Packages.props` gilt für alle Microsoft-Pakete. Der self-contained Build enthält aber die Laufzeit aus dem SDK. `Directory.Build.targets` bricht den Publish ab, wenn diese älter ist als die Pakete, sonst fehlen dem Pi Sicherheitskorrekturen (z. B. CVE-2026-136568, behoben in 10.0.16). Abhilfe: `sudo apt install --only-upgrade dotnet-sdk-10.0`.
- **Tests:** xUnit v3 (ab 4.x) läuft nur auf Microsoft.Testing.Platform, deshalb `test.runner` in `global.json`. `Microsoft.NET.Test.Sdk` und `xunit.runner.visualstudio` werden nicht gebraucht.
- `WebApplicationFactory`: Die Tests setzen `UseContentRoot(AppContext.BaseDirectory)`, sonst bricht der Start wegen des festen `ContentRootPath` ab. Sie laufen in der Umgebung Production wie auf dem Pi.
- Einstellungen erst zur Laufzeit lesen (`IOptions<RemoteHubOptions>`), nicht in `Program.cs` vor `Build()`. Sonst greifen die Einstellungen der Tests (z. B. `RemoteHub:DataPath`) nicht. Einzige Ausnahme: `Program.cs` liest vorab `RemoteHub:DataPath`, um die optionale `appsettings.json` im Datenverzeichnis einzubinden (eigene Einstellungen, z. B. Log-Stufen, die Updates überstehen; wird bei Änderung neu gelesen).
- Log-Kategorien mit Punkt (z. B. `RemoteHub.Drivers`) lassen sich nicht per Umgebungsvariable setzen, Bash und systemd erlauben keine Punkte im Namen. Dafür die `appsettings.json` im Datenverzeichnis nehmen (`docs/betrieb.md`).
- **Nach einem SDK-Update** `dotnet build-server shutdown` ausführen. Beobachtet (SDK 10.0.116): sporadisch `RZ3600: Invalid value '10.0'' for RazorLangVersion` beim Bauen von `RemoteHub.Web`, danach Folgefehler `CS0234` zu `RemoteHub.Web.Layout`/`Components`. Erneutes Bauen half; Ursache unklar, vermutlich gleichzeitige Builds desselben Projekts.
- Der Server liest die Liste der statischen Dateien (`MapStaticAssets`) nur beim Start. Nach Änderungen an der Oberfläche den laufenden Entwicklungsserver neu starten, sonst liefert er die alte WASM-Version aus.
- MudBlazor-Eingabefelder (`MudNumericField`, `MudSelect`) geben `Style` an ein inneres, spaltenweise angeordnetes Element weiter; `flex` wirkt dort auf die Höhe. Breiten in Zeilen deshalb über ein umschließendes `div` setzen.
- Links auf API-Downloads (z. B. `api/config/export`) brauchen das Attribut `download`, sonst fängt der Blazor-Router sie ab und zeigt „nicht gefunden“. Der Service-Worker liefert für `/api/` nie `index.html` aus. Dateiauswahl: verstecktes `<input type="file">` bzw. `InputFile` plus `MudButton HtmlTag="label"` mit `for`.
- Abhängigkeitsschleifen über Fabrik-Registrierungen (`services.AddSingleton<I>(sp => sp.GetRequiredService<X>())`) erkennt die Dependency Injection nicht: Der Start hängt dann ohne Fehlermeldung, auch in den Tests (am 29.12. so mit `IRemoteEventPublisher` → `MqttBridge`). Nach neuer Verdrahtung Tests mit `timeout` starten, z. B. `timeout 300 dotnet test --no-build`.
- `dotnet run` ohne Development-Umgebung (z. B. mit `--no-launch-profile`) liefert keine Oberfläche: Die WASM-Dateien kommen nur in Development direkt aus dem Projekt. Production lokal testen: `RID=linux-x64 scripts/publish.sh`.

## KiCad über Konnect

- `konnect init` installiert nur Skills, Agenten und Hooks. Den MCP-Server selbst eintragen: `claude mcp add konnect -s user -- "C:\Program Files\konnect-pcm-v<version>-windows\plugins\bin\konnect.exe"` (Pfad ändert sich mit jedem Update).
- Schaltplan: Konnect schreibt die Datei direkt, KiCad muss nicht laufen. Nicht gleichzeitig in KiCad speichern, sonst überschreibt eine Seite die andere. Platine (H3): Konnect arbeitet live über die IPC-Schnittstelle, KiCad muss mit dem PCB-Editor offen sein; `save_project` braucht ebenfalls IPC.
- Konnect schreibt ein älteres Schaltplanformat (`20250610`), KiCad 10 warnt beim Öffnen und hebt es beim Speichern an (`20260306`). Konnect liest die von KiCad gespeicherte Datei weiter (geprüft am 14.12.).
- Das Schriftfeld (Titel, Revision) kann Konnect nicht setzen, das geht nur in KiCad (Datei → Seiteneinstellungen).
- Datenblätter von LCSC lassen sich nicht automatisch laden (HTML statt PDF). Kopien beim Hersteller oder Händlern suchen; `pdftotext` (Git Bash) liest Tabellen, aber keine Bilder (Applikationsschaltungen); dafür die Seite mit Ghostscript unter WSL in ein PNG umwandeln (`gs -sDEVICE=png16m -r110 -dFirstPage=N -dLastPage=N …`).
- Werkzeuge, die `kicad-cli` aufrufen (Netzliste, ERC), nicht parallel starten: Sie kollidieren auf temporären Dateien.
- **Buchsenleiste für den NanoPi:** KiCads `PinSocket_2xN` ist gespiegelt nummeriert (für eine kopfüber gesteckte Platine). Der NanoPi steckt Bauteilseite oben, deshalb hat J2 das Pad-Muster `PinHeader_2x12`. Bei einreihigen Leisten egal.
- Netzklassen, Mindestwerte und Auswahllisten schreibt Konnect in die `.kicad_pro`, das geht nur bei geschlossenem KiCad. Lagentyp („Versorgung“), Schriftfeld, DRC-Ausnahmen und das Verschieben von Bauteilbeschriftungen gehen nur in KiCad.
- Die KiCad-API dreht Footprints mit abgerundetem Umriss nur in 90°-Schritten (schräge IR-LEDs von Hand in KiCad gedreht).
- Konnects Specctra-Export kann keine NPTH-Löcher und keine Pads ohne Nummer. Geroutet wird mit dem Freerouting-Plugin direkt in KiCad (braucht Java ≥ 21; Claude Code aus einem nach der Java-Installation geöffneten Terminal starten, sonst fehlt Java im Pfad).
- Footprints von LCSC: `easyeda2kicad --footprint --3d --project-relative --output <absoluter Pfad>`, danach `kicad-cli fp upgrade` (EasyEDA schreibt das alte `module`-Format). Pinzuordnung gegen die EasyEDA-Symbole prüfen; 3D-Modelle können versetzt sein.
- **Drehung für JLCPCB:** JLCPCB zählt die Drehung ab der Nulllage der EasyEDA-Footprints, KiCad anders. Korrekturen stehen in `hardware/traegerplatine/jlcpcb-cpl.json` (beim Export als `jlcpcb_cpl_corrections_path` angeben). Polung nach Pinnamen vergleichen, nicht nach Nummern: Bei LEDs ist Pad 1 in KiCad die Kathode, bei EasyEDA teils die Anode.

## Fusion über MCP

- Autodesks eigener Server: in Fusion unter Einstellungen → Allgemein → API einschalten, dann `claude mcp add fusion --transport http http://127.0.0.1:27182/mcp`. Fusion muss laufen. Skripte rechnen in Zentimetern.
- STEP nur in ein neues Dokument importieren (`importToNewDocument`); in ein leeres „Bauteil“-Dokument scheitert `importToTarget`.
- `analyzeInterference` hat eine Überschneidung übersehen. Kollisionen mit `TemporaryBRepManager` selbst rechnen (`pruefen()` in `gehaeuse.py`).

## Entwicklungsumgebung

- Entwickelt wird unter WSL2 auf `/mnt/c` (NTFS), das .NET 10 SDK ist installiert.
- `.gitattributes` erzwingt LF, Shell-Skripte und systemd-Units mit CRLF scheitern auf dem Pi.
- `core.fileMode` ist `false`, weil NTFS alle Dateien als ausführbar meldet. Das Ausführungsrecht für neue Skripte deshalb mit `git update-index --chmod=+x <datei>` setzen.
- **Oberfläche prüfen:** `scripts/dev/screenshot.ps1` steuert headless Edge (Windows) über das DevTools-Protokoll, wartet auf ein Element, führt optional JavaScript aus (Klicks) und speichert einen Screenshot. `msedge --screenshot` und `--dump-dom` allein taugen nicht: Sie greifen, bevor Blazor WASM gerendert hat. Das Skript muss unter Windows laufen, weil WSL (NAT-Modus) den DevTools-Port auf Windows-localhost nicht erreicht. Den Port nicht auf andere Adressen als 127.0.0.1 legen. Das Profil (`-Profile`) hält `index.html` im Cache; nach Änderungen daran ein neues Profilverzeichnis nehmen. Dateiauswahl lässt sich per `-Action` nachbilden: `new DataTransfer()`, `File` hinzufügen, `input.files = dt.files`, `change` auslösen.

## Hardware

- **NanoPi NEO Air** (FriendlyElec): Allwinner H3 (4× Cortex-A7, armv7l), 512 MB RAM, 8 GB eMMC, microSD
- WLAN + BT über **AP6212** (BT an **UART3**), **kein Ethernet**
- USB-Shield vorhanden (USB-BT-Dongle, 2,4-GHz-Dongle, ggf. USB-Ethernet). Armbian aktiviert USB2/USB3 der GPIO2-Leiste per Overlays `usbhost2 usbhost3`. Der Micro-USB-Port ist eine serielle Konsole (`g_serial`), kein USB-Host.
- Debug-UART: 115200 Baud, beim Belegen von GPIOs freihalten
- Auf dem eMMC liegt noch ein altes OS (vermutlich FriendlyCore)
- **Kernel** (Armbian sunxi current 6.18): `LIRC`, `gpio-ir-tx`, `gpio-ir`, `ir-spi`, `sunxi-cir`, `btusb`, `uhid`, `hidp` und USB-Seriell (CH341, CP210x, FTDI) vorhanden. **Fehlen:** `mceusb` und `ir_toy` (USB-IR-Transceiver) sowie `cdc_acm` (native USB-Seriell, z. B. ESP32-S3).

## Betriebssystem: Armbian

- Board `nanopiair`, Status „Community“ (automatisch gebaut, ungetestet)
- Gewählt: **Minimal, Ubuntu 26.04 (resolute), Kernel `current`**. Debian 13 Trixie ginge gleichwertig.
- Dateisystem auf dem eMMC: **ext4**, nicht f2fs. Der eMMC macht sein Wear-Leveling selbst, und der Hub schreibt wenig. Wichtiger ist die Robustheit bei Stromausfall, außerdem ist ext4 der Standard von `armbian-install`, ohne extra Bootpartition.
- Bei Stromausfall nichts verlieren: Armbian hängt `/` vermutlich mit `commit=600` ein (prüfen mit `grep ' / ' /etc/fstab`). Ohne `fsync` geschriebene Dateien können dann bis zu 10 Minuten verloren gehen. Für Daten SQLite verwenden. Eigene Dateien atomar schreiben: temporäre Datei, `Flush(true)`, dann umbenennen.
- Flashen über Armbian Imager (imager.armbian.com) oder `xz -dc Armbian_*.img.xz | sudo dd of=/dev/sdX bs=4M status=progress`

### Installationsablauf

1. Von microSD booten. Der H3 bootet SD vor eMMC, das alte OS auf dem eMMC stört nicht.
2. Erststart vorkonfigurieren, per Profil im Armbian Imager (≥ 2.5) oder von Hand in `/root/.not_logged_in_yet`:
   - `PRESET_NET_CHANGE_DEFAULTS="1"`, **ohne diese Variable werden alle Netzwerkeinstellungen ignoriert**
   - `PRESET_NET_WIFI_ENABLED="1"`, `PRESET_NET_WIFI_SSID`, `PRESET_NET_WIFI_KEY`, `PRESET_NET_WIFI_COUNTRYCODE="AT"`, `PRESET_CONNECT_WIRELESS="n"`
   - `PRESET_ROOT_PASSWORD`, `PRESET_USER_NAME`, `PRESET_USER_PASSWORD`, `PRESET_DEFAULT_REALNAME`
   - `PRESET_USER_KEY="https://github.com/<user>.keys"`: Der Imager schreibt nur die URL, das Board lädt den Schlüssel erst beim ersten Start. Das WLAN muss also sofort laufen. Die Passwort-Anmeldung per SSH bleibt aktiv und muss danach selbst abgeschaltet werden.
3. **Zuerst Bluetooth testen** (siehe unten), noch bevor der eMMC überschrieben wird.
4. Optional altes eMMC sichern: eMMC-Gerät per `lsblk` identifizieren (ca. 7,3 GB, hat `boot0/boot1`), dann `dd … | gzip > emmc-backup.img.gz`.
5. `sudo armbian-install` → „Boot from eMMC, system on eMMC“. **Gerätenamen doppelt prüfen.**
6. **Eigenes U-Boot auf den eMMC schreiben** (`scripts/build-uboot.sh`, Schritte in `docs/phase0.md`, Abschnitt 7). Das Armbian-U-Boot kann auf diesem Board nicht vom eMMC starten, weil die `nanopi_neo_air_defconfig` `CONFIG_MMC_SUNXI_SLOT_EXTRA=2` nicht setzt und U-Boot dadurch nur die SD-Karte kennt. Nach jedem erneuten Schreiben des Bootloaders durch `armbian-install` oder `armbian-config` wiederholen.
7. SD-Karte entfernen, neu starten. Läuft seit Phase 0 so.

### Bekanntes Risiko: Bluetooth (AP6212)

- Ältere Armbian-Versionen: Dienst `ap6212-bluetooth` scheiterte mit „Initialization timed out“.
- Lösungsansatz aus dem Forum: richtige UART (UART3) bzw. Device-Tree/Overlay prüfen.
- Der AP6212 teilt Funk und Antenne mit dem WLAN, bei WLAN-Last kann die BT-Latenz leiden.
- **Ergebnis Phase 0 (Kernel 6.18.60):** Der Onboard-Chip ist als `hci0` da, antwortet aber nicht auf HCI Reset (`command 0x0c03 tx timeout`, `Reset failed (-110)`). Die Firmware `BCM43430A1.hcd` ist vorhanden. Verdacht: Armbians DT-Patch fügt einen Knoten `rfkill_bt` (rfkill-gpio) auf PG13 hinzu, das ist zugleich `shutdown-gpios` des BT-Treibers. Nicht weiter verfolgt.
- **Entscheidung: USB-BT-Dongle**, funktioniert. Den Onboard-Treiber per `blacklist hci_uart` abschalten, dann ist der Dongle immer `hci0`.
- Armbian Minimal enthält kein `bluez`, also nachinstallieren. Einen Dienst `ap6212-bluetooth` gibt es nicht mehr, der Kernel bindet den Chip per serdev an UART3.

## Gerätesteuerung

### LG webOS (Netzwerk)

- WebSocket: `ws://<tv>:3000`, bei neuerer Firmware `wss://<tv>:3001` (TLS, Self-signed)
- Erstes Verbinden: Pairing-Prompt am TV → `client-key` speichern und wiederverwenden
- SSAP-Befehle, z. B. `ssap://audio/volumeUp`, `ssap://audio/volumeDown`, `ssap://audio/setMute`, `ssap://system/turnOff`, `ssap://tv/switchInput`, `ssap://system.launcher/launch`
- Navigationstasten: `ssap://com.webos.service.networkinput/getPointerInputSocket` → zweiter WebSocket, Nachrichten wie `type:button\nname:UP\n\n` (UP/DOWN/LEFT/RIGHT/ENTER/BACK/HOME …)
- Status per Subscription (Lautstärke, Vordergrund-App, Eingang)
- **Einschalten nur per Wake-on-LAN.** Am TV „Über WLAN/LAN einschalten“ bzw. „Mobile TV On“ aktivieren, MAC-Adresse des TVs notieren.
- Referenz-Implementierung: Python `aiowebostv` (Basis der Home-Assistant-Integration „LG webOS TV“)
- **Eigenes Gerät: OLED55C17LB** (C1, 2021). `ws://:3000` und `wss://:3001` funktionieren beide, der client-key gilt für beide. Der TV antwortet auf keinem der beiden Wege auf `hello`; der Treiber darf `hello` also nicht voraussetzen.
- `wss://` bevorzugen, `ws://` als Rückfall. Wie `aiowebostv` merkt sich der Treiber das Schema, das zuletzt funktioniert hat. TLS-Zertifikat nicht prüfen und keine Zertifikate nachladen (`DisableCertificateDownloads`, siehe `WebOsConnection.Invoker`).
- Der erste TLS-Aufbau auf dem Pi dauert mit ReadyToRun ca. 1 s, danach ca. 150 ms. Timeout für den ersten Aufbau großzügig wählen.
- In Phase 0 getestet und erfolgreich: Pairing, `tv/switchInput`, `audio/setVolume`, Navigationstasten, `system/turnOff`, Einschalten per Wake-on-LAN.
- Eingänge: HDMI_1–4, an HDMI_3 hängt die Shield. `tv/getExternalInputList` liefert pro Eingang die CEC-Geräte (`subList[].osdName`).
- `ClientWebSocket`: Ein abgebrochenes `ReceiveAsync` bricht die ganze Verbindung ab. Deshalb dauerhaft in einer Schleife lesen und Zeitüberschreitungen nur beim Warten auf die Antwort anwenden (siehe `src/RemoteHub.Drivers.WebOs/WebOsSession.cs`).
- **Treiber** (`src/RemoteHub.Drivers.WebOs`):
  - Dauerhafte SSAP-Verbindung, Neuaufbau nach 1, 2, 5, 10 s. Nach Wake-on-LAN 40 s lang jede Sekunde, damit Eingangswechsel in Szenen schnell möglich sind. Alle 60 s `getPowerState` als Lebenszeichen.
  - Registrierung direkt ohne `hello`. Ohne gültigen client-key verbindet sich der Treiber nicht von selbst (sonst fragt der TV ständig nach), sondern setzt `NeedsPairing`. Gekoppelt wird aus der Oberfläche; ein vorhandener Schlüssel (z. B. `webos-<ip>.key` aus dem Testwerkzeug) lässt sich als Einstellung `clientKey` eintragen.
  - Abos: `tvpower/power/getPowerState` (an: `Active`, `Screen Off`, `Screen Saver`; aus: `Active Standby`, `Suspend`, `Power Off` oder `processing` = `Request …`/`Prepare …`), `audio/getVolume` (webOS 5+: `volumeStatus.volume/muteStatus/maxVolume`), `applicationManager/getForegroundAppInfo` (HDMI-App → Eingang, z. B. `com.webos.app.hdmi3` → `HDMI_3`).
  - Eingänge: zuerst HDMI aus `tv/getExternalInputList` mit CEC-Namen („HDMI 3 (SHIELD)“, bis dahin HDMI_1–4), dann „Startseite“ (`com.webos.app.home`) und die Apps aus `applicationManager/listLaunchPoints` (Kennung = App-ID, Name = Titel). Für den TV ist ein HDMI-Eingang auch nur eine App. Wählen: HDMI über `tv/switchInput`, Startseite über die HOME-Taste, Apps über `system.launcher/launch`. Die Apps kennt der Treiber erst nach dem ersten Verbinden seit dem Start.
  - Nicht erreichbar = aus. Ausschalten eines nicht erreichbaren TVs ist kein Fehler. Einschalten: bei `Screen Off` `turnOnScreen`, sonst Wake-on-LAN (MAC-Adresse nötig).
  - Tasten über den Pointer-Socket (UP, ENTER, BACK, HOME, MENU, EXIT, INFO, CHANNELUP …, Farbtasten RED/GREEN/YELLOW/BLUE), Medien über `media.controls/*`, Lautstärke über `audio/*`.

### Denon AVR (Netzwerk)

- HTTP oder Telnet (Port 23), Befehle z. B. `PWON`, `SISAT/CBL`, `MV25` (absolute Lautstärke)
- Telnet erlaubt nur eine Verbindung gleichzeitig (Konflikt mit FHEM `DENON_AVR`, siehe unten)
- **Eigenes Gerät: AVR-X2100W** (2014). Telnet funktioniert. Die HTTP-Steuerung (`/goform/formiPhoneAppDirect.xml`) antwortet auf Port 80, nicht auf 8080.
- Lautstärke `MVxx` ist immer die absolute Skala 0–98 (80 = 0 dB), unabhängig von der Anzeige am Gerät. Drei Ziffern sind halbe Schritte: `MV155` = 15,5. `MVMAX 80` ist das Lautstärkelimit, keine Lautstärke.
- `PWON` schaltet auch Zone 2 ein (`Z2ON`). Für die Hauptzone `ZMON` verwenden, zum Ausschalten `PWSTANDBY` (alle Zonen).
- Nach dem Einschalten schickt der AVR von sich aus Statusmeldungen (`MS…`, `PS…`, `Z2…`). Der Treiber liest den Telnet-Strom dauerhaft und pflegt daraus den Zustand.
- `PWON SISAT/CBL MV25` im Abstand von 250 ms funktioniert, auch direkt nach dem Einschalten.
- **Rückmeldungen sind nicht verlässlich:** Auf `MV25` kam in diesem Fall keine, obwohl der AVR den Befehl ausgeführt hat. Der Treiber wartet deshalb nicht auf Bestätigungen, sondern prüft am Ende einer Szene den Zustand mit `PW?`, `SI?` und `MV?`.
- **Treiber** (`src/RemoteHub.Drivers.Denon`):
  - Dauerhafte Telnet-Verbindung mit Neuaufbau (1, 2, 5, 10, 30 s). Alle 60 s `PW?` als Lebenszeichen, nach 150 s ohne Meldung gilt die Verbindung als tot. Mindestens 200 ms zwischen zwei Befehlen.
  - Nach dem Verbinden `ZM?`, `SI?`, `MV?`, `MU?`. Zustand aus den Zeilen `ZM…`, `PWSTANDBY`, `SI…`, `MV…`, `MU…`. `MVMAX` setzt das Maximum des Lautstärkereglers.
  - Ein mit `ZMON` (nur Hauptzone), Aus mit `PWSTANDBY`.
  - Nach jedem Befehl wird der erwartete Zustand sofort gesetzt und nach 500 ms nachgefragt (`ZM?`, `SI?`, `MV?`, `MU?`). So stimmt die Anzeige auch ohne Echo.
  - Eingänge als Einstellung, Kürzel wie im Protokoll mit optionalem Namen: `SAT/CBL=Sky, GAME=PS5`.
  - Befehle: Navigation im AVR-Menü (`MNCUP` …, `MNMEN ON`), Klangmodi (`MSAUTO`, `MSSTEREO`, `MSDIRECT`, `MSPURE DIRECT`, `MSMOVIE`, `MSMUSIC`, `MSGAME`), Quick Select 1–4 (`MSQUICK1` …). Ob der X2100W alle Klangmodi kennt, ist ungeprüft.
- **FHEM:** Das Modul `DENON_AVR` belegt die einzige Telnet-Verbindung. `attr <name> disable 1` trennt sofort, wirkt aber nur bis zum nächsten FHEM-Neustart (das Modul verbindet sich beim Start, ohne `disable` zu prüfen). Dauerhaft nur mit `delete`. Am 14.12. in FHEM gelöscht: Der Hub hat die Telnet-Verbindung jetzt allein, FHEM steuert den Denon erst wieder über den Hub (MQTT/REST, Phase 3).

### Nvidia Shield (Netzwerk)

- **Eigenes Gerät: P2897** (SHIELD TV 2017), Android TV 11. Es gibt kein Home Assistant (nur FHEM). Alles soll vom Pi selbst kommen.
- **Entscheidung: Android-TV-Remote-Protokoll v2**, selbst in .NET umgesetzt (`tools/RemoteHub.Probe/AndroidTv/`). Vorlage ist Python `androidtvremote2` (Apache-2.0), die `.proto`-Dateien sind von dort übernommen. Alternativen: Bluetooth-HID (so hat es der Harmony Hub gemacht, aufwendig), ADB (braucht den Entwicklermodus), HDMI-CEC über den LG (am TV nicht aktiv).
- **Pairing auf Port 6467** (Protokoll „polo“): `pairing_request` → `options` → `configuration`, dann zeigt das Gerät 6 Hex-Zeichen. Geheimnis = SHA-256 über Modulus und Exponent von Client- und Server-Schlüssel (big-endian, ohne führende Nullen) plus die letzten 4 Zeichen des Codes. Die ersten 2 Zeichen des Codes sind eine Prüfsumme (= erstes Byte des Hashes).
- **Steuerung auf Port 6466:** `remote_configure` und `remote_set_active` beantworten (Features: Ping, Tasten, Power, Lautstärke, App-Link), Pings mit `remote_ping_response` beantworten. `remote_start.started` ist der Einschaltzustand. Tasten über `remote_key_inject` mit `RemoteKeyCode` (z. B. `KEYCODE_WAKEUP`/`KEYCODE_SLEEP` für diskretes Ein/Aus).
- Nachrichten haben ein Varint-Längenpräfix. TLS mit eigenem, selbstsigniertem Client-Zertifikat (RSA 2048). In .NET `LocalCertificateSelectionCallback` setzen, sonst wird das Zertifikat nicht mitgeschickt, wenn das Gerät andere Aussteller erwartet. Das Zertifikat ist die Identität beim Gerät; geht es verloren, ist ein neues Pairing nötig.
- In Phase 0 getestet und erfolgreich: Pairing und Steuerung vom Pi aus.
- **Treiber** (`src/RemoteHub.Drivers.AndroidTv`, Protokoll-Code aus dem Testwerkzeug übernommen):
  - Client-Zertifikat pro Gerät als geheime Einstellung `certificate` (PKCS#12, Base64) in der Datenbank, nicht als Datei. Es entsteht beim ersten Koppeln. Das Zertifikat aus Phase 0 lässt sich übernehmen: `base64 -w0 atv-client.pfx` in die Einstellung kopieren, dann ist kein neues Koppeln nötig.
  - Koppeln in zwei Schritten (`PairingKind.CodeFromScreen`): `StartPairingAsync` baut die polo-Verbindung auf, das Gerät zeigt den Code; die Verbindung bleibt bis zu 2 Minuten offen. `CompletePairingAsync` prüft zuerst die Prüfsumme (Tippfehler → Fehler am Feld, Eingabe bleibt offen) und schickt dann das Geheimnis.
  - Dauerhafte Steuerverbindung mit Neuaufbau (1, 2, 5, 10, 30 s). Das Gerät pingt etwa alle 5 s; nach 30 s ohne Meldung gilt die Verbindung als tot.
  - Lehnt das Gerät das Zertifikat ab (`AuthenticationException` beim oder direkt nach dem TLS-Aufbau), verlangt der Treiber ein neues Koppeln und verbindet sich nicht mehr von selbst. Eine Verbindung, die ohne jede Meldung endet, zählt erst beim zweiten Mal so (könnte auch ein Neustart sein).
  - Zustand: `remote_start.started` = an/aus, `remote_ime_key_inject.app_info.app_package` = Eingang (Launcher-Pakete → „Startseite“). Lautstärke meldet der Treiber nicht.
  - **Features in `remote_configure`:** Ping 1, Tasten 2, IME 4, Ein/Aus 32, Lautstärke 64, App-Links 512. Ohne IME meldet die Shield die App im Vordergrund nicht (an der Shield beobachtet, androidtvremote2 meldet IME standardmäßig an).
  - Ein/Aus diskret mit `KEYCODE_WAKEUP`/`KEYCODE_SLEEP`; die Verbindung bleibt im Ruhezustand bestehen. Eingänge: „Startseite“ (HOME-Taste) und Apps aus der Einstellung `apps` (`paket=Name, …`). Gestartet werden YouTube, Netflix, Prime Video und Disney+ per https-Link (wie in der Home-Assistant-Integration), andere Apps mit `market://launch?id=<paket>`. `market://` hat an der Shield nicht funktioniert.
  - Tasten: Steuerkreuz, Zurück, Home, Menü, Info, Einstellungen, Lautstärke/Stumm, Medientasten, Kanal ±, Farbtasten (`KEYCODE_PROG_*`), Ziffern 0–9, Programm (`KEYCODE_GUIDE`). Dazu frei wählbare Zusatztasten in der Einstellung `keys` (`KEYCODE_E=EPG, c=Kontextmenü`; Präfix optional, Kennung = voller Tastencode), z. B. Tastatur-Kürzel für Kodi.
  - **An der Shield getestet:** `KEYCODE_GUIDE` (Taste „Programm (EPG)“) bewirkt in Kodi nichts; vermutlich fängt Android TV die Taste ab. Für Kodi stattdessen dessen Tastatur-Kürzel als Zusatztasten (z. B. `KEYCODE_E` = EPG), noch ungeprüft.
  - **Harmony** steuerte die Shield per Bluetooth als Tastatur (Gerät „Windows Computer“ → „Harmony Keyboard“), weil es das Remote-Protokoll nicht kann.
  - **An der Shield getestet: Buchstaben kommen über das Remote-Protokoll nicht an** (`KEYCODE_E` erscheint auch nicht im Suchfeld), nur Navigation, Medien, Ziffern. Für Kodi-Kürzel deshalb die Bluetooth-Tastatur (siehe unten).

### Bluetooth-Tastatur (Pi als HID-Gerät, klassisches Bluetooth)

- **Zweck:** Tasten, die das Android-TV-Remote-Protokoll nicht durchlässt (Buchstaben, Kodi-Kürzel). Code in `src/RemoteHub.Bluetooth` (`ClassicKeyboard`, `HidSession`, `HidProtocol`, `L2capSocket`, `HidKeys`), Geräteart `btkeyboard` in `src/RemoteHub.Drivers.Bluetooth`, Testwerkzeug `remotehub-probe btkeyboard` (braucht sudo, Hub vorher stoppen).
- **Warum nicht BLE (HID over GATT)?** Funktionierte nach frischem Koppeln, aber nach jedem Neustart von Hub oder Pi kamen keine Tasten mehr an. Ursache (aus den Quellen von BlueZ 5.8x und Android 11 belegt):
  - Android 11 schreibt das Abo der Eingabe-Reports (CCC) nur bei der ersten Dienstsuche nach dem Koppeln (`bta_hh_le.cc`: `bta_hh_le_write_rpt_clt_cfg` nur aus `bta_hh_le_gatt_disc_cmpl`). Danach lädt es die Reports aus dem Cache (`HidReport` in der btif-Konfiguration) und verlässt sich darauf, dass der Server das Abo behält. „Service Changed“ ignoriert der HID-Host.
  - BlueZ hält CCCs nur im Speicher (`gatt-database.c`); dauerhaft gespeichert wird nur das CCC von „Service Changed“. Beim Abmelden der GATT-Anwendung (Neustart des Hubs) löscht BlueZ die CCCs der Dienste (`remove_device_ccc`), beim Neustart von bluetoothd sind alle weg.
  - BlueZ schickt Benachrichtigungen nur an Geräte mit gesetztem CCC; „ohne Abo senden“ geht also nicht.
- **Klassisches HID:** Kein Abo, kein Zustand beim Server. Der Pi lauscht auf PSM 17 (Steuerkanal) und 19 (Interrupt-Kanal) und verbindet sich als Gerät selbst mit dem gekoppelten Host (`HIDReconnectInitiate`), nach dem Start und bei Bedarf beim Tastendruck; Pausen bei Nichterreichbarkeit 2, 5, 10, 30, 60 s. BlueZ liefert nur den SDP-Eintrag (`ProfileManager1.RegisterProfile` mit `ServiceRecord`, Rolle server, ohne PSM) und den Agenten (`NoInputNoOutput`).
  - .NET kennt `AF_BLUETOOTH` nicht: Sockets über `LibraryImport` aus `libc.so.6` (`L2capSocket`), nicht blockierend mit `poll()`, `BT_SECURITY` mittel (verschlüsselt, Just Works reicht). Je ein eigener Thread für das Annehmen und pro Verbindung, damit der Thread-Pool frei bleibt.
  - PSM unter 0x1001 brauchen `CAP_NET_BIND_SERVICE`; der Dienst hat das schon für Port 80.
  - Das BlueZ-Plugin `input` (HID-Host) belegt PSM 17/19 und muss aus sein: Drop-in `bluetooth.service.d/remotehub.conf` mit `--noplugin=input` (`install.sh`). BLE-Fernbedienungen am Pi laufen über das Plugin `hog` und sind nicht betroffen; klassische Bluetooth-Tastaturen am Pi gehen dann nicht.
  - `main.conf`: `ControllerMode = dual` (vorher `le`) und `Class = 0x000540` (Peripherie/Tastatur), sonst zeigt Android TV den Hub nicht unter „Zubehör hinzufügen“.
  - Steuerkanal: `SET_PROTOCOL`, `SET_REPORT` (LEDs), `SET_IDLE` mit Handshake bestätigen, `GET_*` beantworten, `HID_CONTROL` „Virtual Cable Unplug“ = Host hebt Kopplung auf. Reports: `0xA1` + Report-ID 1 (Tastatur, 8 Byte) bzw. 2 (Consumer, 16 Bit); im Boot-Protokoll Tastatur ohne Report-ID.
- **Koppeln aus der Oberfläche** (`PairingKind.ConfirmOnDevice`, Anleitung über `DeviceCapabilities.PairingHint`): macht den Adapter 90 s auffindbar und koppelbar (`DiscoverableTimeout`/`PairableTimeout`) und wartet, bis ein Host beide Kanäle geöffnet hat. 90 s, weil der HttpClient der Oberfläche nach 100 s aufgibt. Öffnet der Host nach dem Koppeln keine Kanäle, verbindet sich der Pi selbst.
  - Bestehende Kopplungen bleiben, bis sich ein Host neu gekoppelt und verbunden hat; dann löscht der Hub die übrigen (eine Tastatur, ein Host). Abbruch oder Ablauf ändern nichts. Bis 29.12. löschte der Start des Koppelns sofort alles, ein versehentlicher Tastendruck trennte die Shield.
  - Hat der Host die Kopplung vergessen, der Pi aber nicht, lehnt BlueZ das erneute Just-Works-Koppeln standardmäßig ab (`JustWorksRepairing = never`; so am 13.12.: Shield ohne, Pi mit Kopplung, Koppeln scheiterte still). `install.sh` setzt `confirm`: Dann fragt BlueZ den Agenten (`RequestAuthorization`, der Kernel meldet Just Works mit vorhandenem Schlüssel mit `confirm_hint`), und der Hub erlaubt es nur im Kopplungsmodus. Ein im Kopplungsmodus nur wieder verbindender alter Host beendet den Modus nicht: Neu gekoppelt ist eine Adresse, die vorher nicht gekoppelt war oder über `RequestAuthorization` kam. An der Shield getestet (29.12.): neu koppeln und Abbruch per Taster (die Kopplung bleibt); erneutes Koppeln, nachdem nur die Shield die Kopplung vergessen hat, noch ungeprüft.
  - **Vor Schritt 2d (Bluetooth-Fernbedienungen) ändern:** Koppeln (übrige löschen) und „Kopplung aufheben“ löschen alle gekoppelten Geräte am Adapter (`GetHostsAsync` unterscheidet nicht), also auch eine BLE-Fernbedienung. Dann nur noch Hosts der Tastatur anfassen (z. B. Adressen merken, die PSM 17/19 geöffnet haben).
  - Außerhalb des Kopplungsmodus ist der Adapter weder auffindbar noch koppelbar (`Pairable` aus); gekoppelte Hosts brauchen das nicht.
  - **Kopplung aufheben** (`DELETE /api/devices/{id}/pairing`, `IUnpairableDevice`, `DeviceCapabilities.CanUnpair`): schickt dem verbundenen Host „Virtual Cable Unplug“ und löscht alle Kopplungen im Pi.
  - Lehnt der Host dreimal in Folge ab (Kopplung dort gelöscht), versucht der Hub es nicht mehr von selbst und zeigt „Koppeln“. Risiko: Jeder dieser Versuche kann an der Shield eine Kopplungsanfrage auslösen.
- **Stand 13.12.: an der Shield getestet, funktioniert** (Koppeln aus der Oberfläche, Tasten, Wiederverbinden nach Neustart). Lokal getestet: Protokoll, Treiber mit nachgebildeter Verbindung, Sockets bis `accept4` unter WSL.
- Tasten nach US-Belegung (HID-Usages), Medientasten über einen Consumer-Report.

### IR (für Geräte ohne Netzwerk)

- **Umgesetzt in Schritt 4** (`src/RemoteHub.Ir`, `src/RemoteHub.Drivers.Ir`):
  - Zugriff auf `/dev/lircN` über libc (`LibraryImport`, ioctl-Nummern aus `linux/lirc.h`, gleich auf armhf und x64). Welches Gerät sendet und welches empfängt, ermittelt `LIRC_GET_FEATURES`.
  - **Senden:** Protokoll-Codes im Scancode-Modus, der Kernel kodiert den Rahmen und setzt den Träger; Rohdaten im Pulse-Modus mit eigenem Träger. `write` kehrt erst nach dem Senden zurück und sendet genau einen Rahmen; Wiederholungen (Sony: 3) im Abstand von 25 ms. Sendungen laufen nacheinander.
  - **Anlernen:** zwei Zugänge auf den Empfänger, einer im Modus „mode2“ (Rohdaten), einer im Scancode-Modus (Kernel-Decoder). Vorschlag ist das erkannte Protokoll, sonst der erste Rahmen der Rohdaten (Rahmen getrennt an Pausen ab 12 ms). Ende 300 ms nach dem letzten Puls, höchstens 2 s.
  - **Kernel-Decoder** sind am Empfänger standardmäßig aus. Die udev-Regel (`scripts/pi/system/90-remotehub.rules`) schaltet sie ein: `ATTR{protocols}="+nec +rc-5 …"`. Das „+“ ist nötig, ohne gilt nur das zuletzt genannte Protokoll (`parse_protocol_change` in `rc-main.c`). Ohne Decoder geht Anlernen trotzdem, dann als Rohdaten.
  - **Code-Formate** (`IrCode`): `nec:0x0408` (Namen wie `ir-ctl -S`), `raw:38000:9000 4500 …` (endet mit einem Puls), Pronto `0000 006D …` wird zu Rohdaten.
  - **IR-Gerät:** Codes mit Kennungen `Power` (umschalten), `PowerOn`/`PowerOff` (diskret), `Input:<Name>`, sonst Befehle (`VolumeUp`, `Custom_1` …). Codes und vermuteter Zustand liegen in versteckten Einstellungen (`SettingKind.Hidden`: nicht im Gerätedialog, nicht in der Ausgabe, beim Bearbeiten erhalten). Umschalten sendet nur, wenn der vermutete Zustand abweicht („unbekannt“ gilt als aus); diskrete Codes werden immer gesendet. „Zustand korrigieren“ im Kartenmenü entspricht der Harmony-Hilfe.
  - **Rechte auf `/dev/lirc*`:** Ubuntu setzt in `80-debian-compat.rules` die Gruppe `video`. Die eigene Regel muss deshalb danach laufen (`90-remotehub.rules`) und `GROUP:=` verwenden; als `70-…` griff sie nicht (am Pi beobachtet: `root video`, Dienst ohne Zugriff).
  - **Wartezeiten** (nach dem Einschalten, nach dem Eingangswechsel, zwischen Tasten) hält das Gerät selbst ein. Szenen und Fernbedienung rufen es über die Warteschlange nacheinander auf, deshalb braucht der Szenen-Ablauf dafür nichts Eigenes.

- LG-TVs nutzen NEC: Power toggle Rohcode `0x20DF10EF` (ESPHome `transmit_nec` Adresse `0xFB04`, Command `0xEF08`). **Ungetestet, am Gerät verifizieren.**
- Diskrete Ein-/Aus-Codes bevorzugen, Toggle-Codes bringen den vermuteten Zustand durcheinander
- Der TSOP-Empfänger misst die Trägerfrequenz nicht: aus dem erkannten Protokoll ableiten, sonst 38 kHz
- Alternative: ESP32 mit ESPHome als IR-Blaster im WLAN

## Fernbedienung

- 2,4-GHz-Dongle: erscheint als evdev-Gerät, kein Pairing. Umsetzung siehe „Physische Fernbedienungen“ unter Technische Entscheidungen.
- **Eigene Fernbedienung: Rii mini i25** mit 2,4-GHz-Dongle (USB `1997:2433`). Er erzeugt vier evdev-Geräte, laut `/proc/bus/input/devices`:
  - Interface 0, Name `"  AirMouse"`: Tastatur mit LEDs
  - Interface 1, `"  AirMouse"`: Maus mit Tasten und `REL_X/Y/WHEEL`
  - Interface 1, `"  AirMouse System Control"`: Power/Sleep
  - Interface 1, `"  AirMouse Consumer Control"`: Medientasten
- Die Namen beginnen mit zwei Leerzeichen, also trimmen. `Uniq` ist leer, es gibt keine Seriennummer. Gruppiert wird über das gemeinsame USB-Gerät im Sysfs-Pfad (z. B. `…/usb2/2-1/2-1.4`), als Kennung dient `VID:PID` plus Name.
- Der IR-Empfänger `sunxi-ir` erscheint ebenfalls als evdev-Gerät (Bus `0x19`). In der Fernbedienungsliste ausblenden oder später bewusst als IR-Fernbedienung anbieten.
- Bluetooth: BLE-HID über BlueZ, Pairing aus der Oberfläche über D-Bus (`Tmds.DBus`)
- Geeignet: BLE-HID-Fernbedienungen, z. B. Android-TV-Ersatzfernbedienungen, Xiaomi Mi Remote, Air-Mouse in **BT**-Variante (viele haben nur einen 2,4-GHz-Dongle)
- Ungeeignet: Fire-TV- und Siri-Remotes
- Eingabegeräte exklusiv belegen (`EVIOCGRAB`). Ein Dongle meldet sich oft als mehrere evdev-Geräte (Tastatur, Medientasten, Maus), diese zu einer Fernbedienung gruppieren.

## Gerätedatenbank: Lizenzen beachten (Projekt ist Open Source)

- **Flipper-IRDB** (`Lucaslhm/Flipper-IRDB`): CC0, aber Beiträge vor Commit 2319685 sind nicht abgedeckt. Nur abgedeckte Dateien übernehmen.
- **probonopd/irdb**: eigene Lizenz mit Auflagen, auch für den Abruf übers Netzwerk. Nicht mitliefern.
- **LIRC-Remotes**: keine Lizenzangabe. Nicht mitliefern, nur Import durch den Nutzer.

## Kontext: Logitech Harmony

- Harmony ist eingestellt. Der Hub läuft lokal per WebSocket auf Port 8088 weiter (`aioharmony`, harmony-api). Konfigurationsänderungen brauchen weiterhin Logitechs Cloud/App.
- Ablauf: HTTP-POST `setup.account?getProvisionInfo` → `activeRemoteId` → `ws://<hub>:8088/?domain=svcs.myharmony.com&hubId=<id>`; Befehle `harmony.engine?config`, `harmony.activityengine?runactivity`, `harmony.engine?holdAction`
- Geplanter Harmony-Import (Phase 4): Geräte und Aktivitäten über diese API lesen, jeden Befehl vom Hub auslösen und mit dem IR-Empfänger mitschneiden.
- Ältere USB-Harmonys: offline programmierbar mit Concordance (libconcord)
