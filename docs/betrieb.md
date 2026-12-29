# Betrieb auf dem Pi

RemoteHub läuft als systemd-Dienst `remotehub` unter einem eigenen Benutzer `remotehub` auf Port 80.

## Installieren und aktualisieren

Am Entwicklungsrechner (WSL):

```bash
scripts/publish.sh                              # baut nach artifacts/linux-arm/
scripts/deploy.sh altbrot@nanopiair --install   # kopiert nach ~/remotehub und installiert (fragt nach dem sudo-Passwort)
```

Ohne `--install` wird nur kopiert. Installieren lässt es sich dann auf dem Pi mit `sudo ~/remotehub/scripts/install.sh`.

Danach geht es auch ohne Entwicklungsrechner: **System → Update** in der Oberfläche (siehe unten). Das setzt voraus, dass die laufende Version mit `install.sh` installiert wurde, die erste mit Update-Skript also noch über `deploy.sh`.

`install.sh` macht Folgendes:
- legt den Benutzer `remotehub` an, in den Gruppen `input` und (falls vorhanden) `bluetooth`
- kopiert den Build nach `/opt/remotehub/releases/<version>` und stellt `/opt/remotehub/current` darauf um
- installiert die systemd-Units (Dienst, Neustart über den Taster, Update aus der Oberfläche) und die udev-Regel für `/dev/lirc*`, `/dev/hidraw*` und `/dev/gpiochip*`, startet den Dienst und wartet, bis er antwortet
- behält die letzten drei Versionen, ältere löscht es

Beim ersten Mal kommt der eigene Benutzer (z. B. `altbrot`) in die Gruppe `remotehub`. Damit funktioniert `ir-ctl` weiter ohne sudo, allerdings erst nach einer neuen Anmeldung.

Bricht `scripts/publish.sh` mit „Das SDK … liefert die Laufzeit … mit“ ab, ist das .NET-SDK unter WSL älter als die Pakete. Dann `sudo apt update && sudo apt install --only-upgrade dotnet-sdk-10.0` ausführen.

### Update aus der Oberfläche

Unter **System → Update**:

- **Nach Updates suchen** fragt GitHub nach der neuesten Version (nur auf Knopfdruck, sonst nie). Ist sie neuer, zeigt die Seite die Änderungen und bietet **Herunterladen** an. Gesucht wird in den Releases von `altbrot/RemoteHub`.
- **Paket hochladen** nimmt eine Datei `remotehub-<version>-linux-arm.tar` aus den GitHub Releases entgegen, für den Hub ohne Internet.
- Der Hub prüft Signatur und Prüfsumme und bietet dann **Installieren** an. Nur neuere Versionen.

Beim Installieren legt der Hub `/run/remotehub/update` an; die Path-Unit `remotehub-update.path` startet `update.sh` der laufenden Version als root. Das prüft das Paket noch einmal, stoppt den Dienst, sichert die Datenbank nach `/var/lib/remotehub-update/db` und ruft `install.sh` der neuen Version auf. Antwortet die neue Version nicht innerhalb von 2 Minuten auf `/api/health`, spielt `update.sh` die Datenbank zurück und installiert die vorige Version erneut. Das Ergebnis zeigt die Seite an; die Seite lädt nach dem Neustart von selbst neu.

```bash
journalctl -u remotehub-update        # Ablauf des letzten Updates
cat /var/lib/remotehub-update/result.json
```

Ein Update braucht `openssl` auf dem Pi (in Armbian vorhanden, sonst `sudo apt install openssl`). Wie Releases entstehen: `docs/release.md`.

## Ablage

| Pfad | Inhalt |
|---|---|
| `/opt/remotehub/releases/<version>` | Installierte Versionen samt `scripts/` (`install.sh`, `update.sh`, Units), `<version>` = Release-Version, bei eigenem Build Version + Git-Commit (`-geaendert` bei nicht committetem Stand) |
| `/opt/remotehub/current` | Verweis auf die aktive Version |
| `/var/lib/remotehub/remotehub.db` | Datenbank (SQLite, dazu `-wal` und `-shm`) |
| `/var/lib/remotehub/backups/` | Sicherungen, automatisch vor jeder Datenbank-Migration und vor dem Laden von Einstellungen (die letzten 20) |
| `/var/lib/remotehub/updates/` | Heruntergeladenes oder hochgeladenes Update-Paket (`update.tar`), bis es installiert ist |
| `/var/lib/remotehub-update/` | Ergebnis des letzten Updates (`result.json`) und die Datenbank von davor (`db/`); schreibt nur root |
| `/etc/systemd/system/remotehub.service` | Dienst |
| `/etc/systemd/system/remotehub-reboot.path`, `….service` | Neustart des Pi, wenn der Hub `/run/remotehub/reboot` anlegt (Taster) |
| `/etc/systemd/system/remotehub-update.path`, `….service` | Update, wenn der Hub `/run/remotehub/update` anlegt (`update.sh` der laufenden Version als root) |
| `/etc/udev/rules.d/90-remotehub.rules` | Zugriff auf `/dev/lirc*`, `/dev/hidraw*` und `/dev/gpiochip*` für die Gruppe `remotehub`, Protokoll-Erkennung des IR-Empfängers |

## Dienst

```bash
systemctl status remotehub
journalctl -u remotehub -f            # Log live
journalctl -u remotehub -b            # Log seit dem letzten Start des Pi
sudo systemctl restart remotehub
```

Die Oberfläche ist unter `http://nanopiair/` erreichbar.

## API ausprobieren

Bis zur Phase 3 gibt es keine Anmeldung, die API ist im Heimnetz offen.

```bash
H=http://nanopiair
curl $H/api/drivers
curl -X POST $H/api/devices -H 'content-type: application/json' \
  -d '{"name":"Test-AVR","driverType":"fake","settings":{"inputs":"SAT/CBL, GAME"}}'
curl $H/api/devices
curl -X POST $H/api/devices/1/power   -H 'content-type: application/json' -d '{"on":true}'
curl -X POST $H/api/devices/1/input   -H 'content-type: application/json' -d '{"input":"SAT/CBL"}'
curl -X POST $H/api/devices/1/volume  -H 'content-type: application/json' -d '{"volume":25}'
curl -X POST $H/api/devices/1/commands/Mute
curl -X DELETE $H/api/devices/1

# Koppeln (LG): wartet, bis am TV bestätigt ist (bis 60 s)
curl -X POST $H/api/devices/2/pairing
# Kopplung aufheben (Bluetooth-Tastatur)
curl -X DELETE $H/api/devices/3/pairing

# Szenen: anlegen, starten (läuft im Hintergrund, Antwort 202 mit dem Plan), Fortschritt, alles aus
curl -X POST $H/api/scenes -H 'content-type: application/json' \
  -d '{"name":"Fernsehen","icon":"tv","devices":[{"deviceId":1,"input":"SAT/CBL","volume":25},{"deviceId":2,"input":"HDMI_3"}]}'
curl $H/api/scenes
curl -X POST $H/api/scenes/1/start
curl $H/api/scenes/status
curl -X POST $H/api/scenes/off

# IR: Hardware, eine Taste anlernen (wartet bis 15 s), Code senden
curl $H/api/ir
curl -X POST $H/api/ir/learn
curl -X POST $H/api/ir/send -H 'content-type: application/json' -d '{"code":"nec:0x0408"}'

# Fernbedienung der aktiven Szene: belegte Tasten, Taste drücken, Zusatztaste 1
curl $H/api/remote
curl -X POST $H/api/remote/keys/VolumeUp
curl -X POST $H/api/remote/extras/0

# Physische Fernbedienungen: erkannte und verwendete, Standardbelegung, verwenden, ausschalten, nicht mehr verwenden
curl $H/api/remotes
curl $H/api/remotes/defaults
curl -X POST $H/api/remotes -H 'content-type: application/json' -d '{"identity":"usb:1997:2433"}'
curl -X PUT $H/api/remotes/1 -H 'content-type: application/json' -d '{"name":"Rii i25","enabled":false}'
# Eigene Belegung: Taste C = Zusatztaste „Kontextmenü“ der aktiven Szene; OK lang = Alles aus. Anlernen wartet bis 20 s auf einen Druck
curl -X PUT $H/api/remotes/1/buttons -H 'content-type: application/json' \
  -d '[{"button":"KEY_C","press":{"kind":"Extra","extra":"Kontextmenü"}},{"button":"KEY_ENTER","press":{"kind":"Key","key":"Ok"},"hold":{"kind":"AllOff"}}]'
curl -X POST $H/api/remotes/1/learn
curl -X DELETE $H/api/remotes/1
```

Fehler kommen als Problem Details (`application/problem+json`):

| Status | Bedeutung |
|---|---|
| 400 | Ungültige Eingaben (mit Feldern unter `errors`) oder Fähigkeit fehlt |
| 404 | Gerät, Szene, Fernbedienung oder Pfad gibt es nicht |
| 503 | Gerät nicht erreichbar oder Treiberfehler |

## Bluetooth-Tastatur

Für Tasten, die das Android-TV-Protokoll nicht durchlässt (z. B. die Tastatur-Kürzel von Kodi), meldet sich der Hub per Bluetooth als Tastatur, wie das Harmony-Gerät „Windows Computer“. Es ist klassisches Bluetooth (HID-Profil), kein BLE: Nach einem Neustart von Hub oder Pi verbindet sich der Hub von selbst wieder mit der Shield, ohne neues Koppeln.

1. BlueZ muss installiert sein: `sudo apt install bluez`, danach `install.sh` erneut ausführen. Das Skript
   - setzt in `/etc/bluetooth/main.conf` `ControllerMode = dual` (klassisches Bluetooth an) und `Class = 0x000540` (Tastatur, sonst listet Android TV den Hub nicht als Zubehör), Sicherung in `main.conf.vor-remotehub`,
   - schaltet das BlueZ-Plugin `input` ab (`/etc/systemd/system/bluetooth.service.d/remotehub.conf`), weil es die HID-Kanäle belegt. Bluetooth-Tastaturen und -Mäuse am Pi gehen damit nicht mehr, BLE-Fernbedienungen schon (Plugin `hog`),
   - erlaubt dem Dienst den Zugriff auf BlueZ (`/etc/dbus-1/system.d/remotehub.conf`).
2. In der Oberfläche ein Gerät „Bluetooth-Tastatur“ anlegen. Die Tasten sind mit Kodi-Kürzeln vorbelegt (`e=EPG, c=Kontextmenü, …`).
3. Auf der Karte „Koppeln“ wählen. Der Hub ist 90 Sekunden lang auffindbar. Die bisherige Kopplung bleibt, bis sich ein Gerät neu gekoppelt hat; erst dann löscht der Hub die alte. Abbrechen (Dialog schließen) oder Ablauf ändern nichts.
4. An der Shield: Einstellungen → Fernbedienungen & Zubehör → Zubehör hinzufügen → „RemoteHub Tastatur“. Steht dort noch eine alte „RemoteHub Tastatur“, diese vorher entfernen.
5. Die Karte zeigt „verbunden“, sobald die Shield die Tastatur verbunden hat.

„Kopplung aufheben“ (Menü der Karte) löscht die Kopplung im Hub und meldet der Shield, dass die Tastatur getrennt wurde.

**Buchstaben ändern:** Szenen und Fernbedienungen verweisen auf den Befehl, also auf den Buchstaben (`c=Kontextmenü` ist der Befehl `Key_c`). Wird aus `c=Kontextmenü` beim Speichern `h=Kontextmenü`, stellt der Hub alle Verweise auf `Key_h` um. Das passiert nur bei unveränderter Beschriftung (Groß-/Kleinschreibung egal), sonst ist nicht klar, welche Taste gemeint ist. Ändern sich Buchstabe und Beschriftung zugleich, zeigen die Verweise ins Leere: Der Szenen-Dialog zeigt den Befehl als „gibt es nicht mehr“, und ein Druck darauf meldet, wo er noch verwendet wird. Dasselbe gilt für die Zusatztasten der Shield (`keys`).

Hat die Shield die Kopplung vergessen, der Hub aber nicht, koppelt sie im Kopplungsmodus einfach erneut (BlueZ-Einstellung `JustWorksRepairing = confirm`, setzt `install.sh`). Außerhalb des Kopplungsmodus ist der Hub weder auffindbar noch koppelbar. Hat die Shield die Kopplung gelöscht, lehnt sie die Verbindung ab; nach drei Ablehnungen zeigt die Karte „Koppeln“.

Ohne Oberfläche testen: `sudo systemctl stop remotehub`, dann `sudo ~/remotehub/probe/remotehub-probe btkeyboard` (Befehle `pair`, `unpair`, `connect`, `status`, Tasten).

Zurück zum Ausgangszustand: Sicherung `main.conf.vor-remotehub` zurückkopieren, `bluetooth.service.d/remotehub.conf` löschen, `sudo systemctl daemon-reload && sudo systemctl restart bluetooth`.

## Fernbedienung (2,4-GHz-Dongle)

Der Dongle meldet sich als mehrere Eingabegeräte (Tastatur, Maus, Medientasten). Der Hub fasst sie zu einer Fernbedienung zusammen. Der Dienstbenutzer braucht dafür die Gruppe `input`, das richtet `install.sh` ein.

1. Dongle anstecken. Unter „Fernbedienungen“ erscheint er nach wenigen Sekunden als erkannt.
2. „Verwenden“: Der Hub belegt den Dongle exklusiv. Andere Programme und die Konsole bekommen seine Tasten dann nicht mehr. Das bleibt so nach Neustarts und nach dem Abziehen und Wiederanstecken.
3. Tasten drücken: Die Karte zeigt live, welche Taste ankam (Linux-Tastencode, z. B. `KEY_VOLUMEUP`), was sie ausgelöst hat und an welches Gerät sie ging.

Bekannte Tasten (Lautstärke, Pfeile, OK, Zurück, Home, Menü, Wiedergabe, Ziffern, Farbtasten) sind vorbelegt, siehe „Standardbelegung“ auf der Seite. Sie gehen über die Tastenbelegung der aktiven Szene an die Geräte, genau wie die Tasten der virtuellen Fernbedienung. Ohne aktive Szene passiert nichts. Die Ein/Aus-Taste schaltet alles aus. Festhalten wiederholt Lautstärke, Pfeile und Kanal.

**Tasten belegen** (Knopf auf der Karte): „Taste anlernen“, dann die Taste an der Fernbedienung drücken. Sie erscheint als Zeile, vorbelegt mit ihrer Standardbelegung. Während des Anlernens löst der Druck nichts aus. Für jede Taste lässt sich eine Wirkung für den kurzen und optional eine für den langen Druck wählen:

| Wirkung | Was passiert |
|---|---|
| Taste der Szene | logische Taste (z. B. „Lauter“), geht an das Gerät, das die aktive Szene dafür vorsieht |
| Zusatztaste der Szene | die Zusatztaste mit dieser Beschriftung in der aktiven Szene, z. B. „Kontextmenü“. Dieselbe Beschriftung kann in jeder Szene etwas anderes tun |
| Tastatur der Szene | die Taste unverändert an die Tastatur der Szene (nur Tasten einer Tastatur), z. B. Esc als Esc statt „Zurück“ |
| Gerätebefehl | fester Befehl an ein Gerät, unabhängig von der Szene |
| Szene starten | startet die gewählte Szene |
| Alles aus | wie „Alles aus“ auf der Startseite |
| Keine Wirkung | schaltet die Taste ab, auch ihre Standardbelegung |

Eigene Einträge ersetzen nur die Standardbelegung ihrer Taste. Mit langem Druck (ab 0,6 s) wirkt der kurze Druck erst beim Loslassen, und Halten wiederholt nicht mehr. Ohne langen Druck wirkt die Taste sofort, Lautstärke, Pfeile und Kanal wiederholen beim Halten (auch als Gerätebefehl).

**Langer Druck auf Power oder Sleep:** Diese Tasten (`KEY_POWER`, `KEY_SLEEP`, `KEY_WAKEUP`) lässt der Kernel bei manchen Dongles sofort wieder los, egal wie lange sie gehalten werden. Der Hub liest das echte Loslassen deshalb aus den Rohdaten (`/dev/hidraw*`). Den Zugriff gibt die udev-Regel aus `install.sh`; nach einem Update von einer älteren Version also einmal mit `--install` ausliefern. Im Log steht dann „Loslassen der System-Tasten aus /dev/hidraw…“. Fehlt der Zugriff, steht dort eine Warnung, und der lange Druck wirkt bei diesen Tasten wie ein kurzer.

**Tastatur durchreichen** (Fernbedienungen mit Tastatur, z. B. Rii i25): In der Szene unter „Tasten“ → „Tastatur“ ein Gerät wählen, das Tastatureingaben annimmt (Bluetooth-Tastatur). Dann gehen alle Tasten einer Tastatur ohne Standard- oder eigene Belegung unverändert dorthin: Buchstaben, Leertaste, Rücktaste, Tab, Satzzeichen, F-Tasten. Umschalt, Strg, Alt und Meta lösen allein nichts aus, sie gelten für die nächste Taste (Umschalt+A = „A“). Mit gehaltener Umschalt-, Strg- oder Alt-Taste geht jede Tastaturtaste an die Tastatur, auch belegte wie Ziffern und Pfeile (Umschalt+1 = „!“). Eigene Belegung geht immer vor: Eine selbst belegte Taste wird nie durchgereicht. Festhalten wiederholt wie an einer echten Tastatur.

Durchgereicht wird die Position der Taste, nicht das Zeichen. Welches Zeichen ankommt, bestimmt das Layout, das am Zielgerät für die Tastatur eingestellt ist. Es sollte zur Beschriftung der Fernbedienung passen, sonst sind z. B. Y und Z vertauscht. Rii i25 an der Shield: Y und Z kommen ohne weitere Einstellung richtig an.

Der Schalter auf der Karte gibt die Fernbedienung frei, ohne sie zu vergessen. „Nicht mehr verwenden“ vergisst sie samt Belegung.

## IR-Geräte

Für Geräte ohne Netzwerk. Voraussetzung: IR-Sender und -Empfänger sind eingerichtet (`hardware/README.md`), `install.sh` ist gelaufen. Die udev-Regel daraus gibt dem Dienst Zugriff auf `/dev/lirc*` und schaltet die Protokoll-Erkennung des Empfängers ein.

1. Gerät „IR-Gerät (Infrarot)“ anlegen, Wartezeiten bei Bedarf anpassen (nach dem Einschalten Standard 3 s).
2. Im Menü der Karte „IR-Codes anlernen“: Funktion wählen (Ein/Aus, Ein, Aus, Eingang, Taste, eigene Taste), „Anlernen“, dann die Taste der Originalfernbedienung auf den Hub gerichtet drücken. „Testen“ sendet den Code, „Übernehmen“ speichert ihn. Alternativ „Code eingeben“ (z. B. Pronto aus einer Datenbank).
3. Getrennte Codes für Ein und Aus sind besser als Umschalten: Dann stimmt der Zustand immer. Stimmt der vermutete Zustand nicht mehr (Originalfernbedienung benutzt), im Kartenmenü „Zustand korrigieren“.

Ohne Oberfläche: `~/remotehub/probe/remotehub-probe ir info`, `… ir learn`, `… ir send nec:0x0408`. Der Dienst darf dabei weiterlaufen.

## Status-LED und Taster

Auf der Trägerplatine: RGB-LED an PG6/PG7/PG8 (GPIO1 Pin 8, 10, 16), Taster an PG9 (Pin 18) gegen GND. Der Hub spricht sie über `/dev/gpiochip*` an. Ohne GPIOs (WSL, Windows) läuft die Logik trotzdem, die Diagnose-Seite zeigt Farbe und Zustand („Status-LED“, „LED und Taster“).

| LED | Bedeutung |
|---|---|
| weiß, langsam blinkend | Hub startet (vom Start des Dienstes bis er bereit ist; während Linux bootet, bleibt sie dunkel) |
| 2 s grün, dann aus | bereit. Im Ruhezustand ist die LED aus, damit sie beim Fernsehen nicht stört |
| grün, schnell blinkend | Szene läuft; danach 1 s grün (fertig) oder 3 × rot (ein Schritt ist fehlgeschlagen) |
| magenta Blitz | Befehl ausgeführt (Taste der Fernbedienung, Oberfläche), egal ob IR oder Netzwerk. Nicht während einer Szene |
| 3 × rot | Befehl fehlgeschlagen (z. B. Gerät nicht erreichbar) oder Koppeln gescheitert |
| blau, schnell blinkend | Koppeln läuft (Bluetooth-Tastatur 90 s, LG bis zur Bestätigung am TV); danach 2 s blau, wenn es geklappt hat |
| rot, dauerhaft | kein Netzwerk seit mindestens 10 s |
| gelb | Taster 5 s gehalten: Loslassen startet den Pi neu. Bleibt gelb bis zum Neustart |

Gelb und Weiß sind Mischfarben. Grün leuchtet bei dieser LED etwa 3,5-mal so hell wie Rot und Blau, deshalb taktet der Hub Grün darin auf ein Viertel (`RemoteHub:Panel:GreenInMix`, 0 bis 1). Sieht Gelb noch grünlich aus, den Wert verkleinern; 1 schaltet das Takten ab.

Bei mehreren Zuständen gilt: gelb vor rot (kein Netzwerk) vor blau (Koppeln) vor weiß (Start) vor grün (Szene). Kurze Meldungen (Blitz, 3 × rot, grün/blau als Bestätigung) liegen darüber, nur das Gelb verdecken sie nicht.

**Taster** (mit einer Büroklammer durch das Loch im Dach):
- kurz (unter 1 s): Bluetooth-Tastatur koppeln, wie „Koppeln“ in der Oberfläche. Gibt es kein Gerät „Bluetooth-Tastatur“, blinkt die LED 3 × rot.
- noch einmal kurz, während die LED blau blinkt: Koppeln abbrechen. Die bisherige Kopplung bleibt bestehen. Ein in der Oberfläche gestartetes Koppeln bricht man dort ab.
- 5 s halten, bis die LED gelb wird, dann loslassen: Der Pi startet neu. Loslassen zwischen 1 und 5 s bricht ab.

Neustarten darf der Dienst nicht selbst (eigener Benutzer, `NoNewPrivileges`). Er legt `/run/remotehub/reboot` an, die Path-Unit `remotehub-reboot.path` (läuft als root) sieht die Datei und startet neu. Ohne die Unit (alte Installation) kommt nach 60 s 3 × rot, im Log steht „Neustart … nicht erfolgt“. Prüfen und von Hand auslösen:

```bash
systemctl status remotehub-reboot.path    # muss „active (waiting)“ sein
sudo touch /run/remotehub/reboot          # startet den Pi neu
```

**Ohne Trägerplatine testen:** Der Taster ist Pin 18 gegen Pin 20 (GND), die beiden liegen nebeneinander; kurz überbrücken, z. B. mit einer Pinzette. Die LED-Ausgänge mit dem Multimeter gegen GND messen (3,3 V = an). `gpioinfo` (Paket `gpiod`) zeigt die Leitungen 198–201 von `gpiochip0` mit dem Verbraucher `remotehub`. Im Log steht beim Start „Status-LED und Taster: LED an PG6 (gpiochip0:198), …“ oder der Grund, warum es nicht ging (z. B. „belegt“: ein Overlay verwendet den Pin).

Andere Pins oder abschalten über die `appsettings.json` im Datenverzeichnis:

```json
{ "RemoteHub": { "Panel": { "LedRed": "PG6", "LedGreen": "PG7", "LedBlue": "PG8", "Button": "PG9", "Enabled": true } } }
```

Pins als `PG6` (Allwinner), als Leitungsname aus `gpioinfo` oder als `gpiochip0:198`. Änderungen wirken nach einem Neustart des Dienstes.

## MQTT (FHEM, Home Assistant)

Der Hub ist MQTT-Client (MQTT 3.1.1) und meldet Zustände, aktive Szene und Ereignisse von Tasten an einen Broker, z. B. FHEMs `MQTT2_SERVER` oder Mosquitto. Befehle nimmt er dort an. Einrichten unter **System → MQTT**: Broker, Port (meist 1883), optional Benutzer und Passwort, Präfix (Standard `remotehub`, zugleich Client-ID). Der Zustand der Verbindung steht dort mit Fehlermeldung; ohne Verbindung versucht der Hub es nach 1, 2, 5, 10 und dann alle 30 s erneut.

### FHEM

1. In FHEM einen `MQTT2_SERVER` anlegen, falls es noch keinen gibt: `define mqtt2s MQTT2_SERVER 1883 global`. Ohne `global` nimmt er nur Verbindungen vom FHEM-Rechner selbst an.
2. Unter **System → MQTT** den FHEM-Rechner als Broker eintragen, einschalten, speichern. Beim ersten Verbinden legt FHEM per Autocreate ein Gerät `MQTT2_remotehub` an.
3. **FHEM-Befehle anzeigen**, **Kopieren**. In FHEMWEB ein beliebiges Gerät öffnen (z. B. `mqtt2s`), unten **Raw definition**, den Inhalt des Fensters durch den kopierten Text ersetzen und **Execute commands** drücken.
4. `save` (oder **Save config**), sonst sind die Geräte nach einem Neustart von FHEM weg.

Die Reihenfolge ist wichtig: Ein `MQTT2_DEVICE` bekommt seinen Server (`IODev`) nur beim Anlegen. Gab es da noch keinen `MQTT2_SERVER`, kommen zwar Lesewerte an, aber `set`-Befehle verpuffen ohne Fehlermeldung (in `list` fehlt unter Internals `IODev`). Nachholen mit `attr room=RemoteHub IODev mqtt2s` und `save`.

Das ersetzt `MQTT2_remotehub` durch ein Gerät für den Hub (Lesewerte `status`, `scene`, `running`, `error`, je Fernbedienung `event_<name>`; `set … scene <name>|off`, `set … allOff`) und legt pro Gerät ein `RemoteHub_<name>` an (Lesewerte `power`, `input`, `inputname`, `volume`, `muted`, `connection`; `set … on|off|input|volume|mute|command`). Alles im Raum `RemoteHub`. Die Befehle verwenden `defmod` und lassen sich nach Änderungen an Geräten, Szenen oder Ereignissen erneut ausführen. Das Gerät des Hubs hat `autocreate 0`, damit FHEM für weitere Topics (z. B. die Discovery für Home Assistant) keine eigenen Geräte anlegt.

In Auswahllisten von FHEM stehen Leerzeichen, Komma und Doppelpunkt als `_` (z. B. Szene `Musik_hören`); der Hub nimmt beide Schreibweisen an. Nach einem Neustart von FHEM verbindet sich der Hub neu und schickt alle Zustände noch einmal.

### Home Assistant

Häkchen **Home Assistant** setzen (Discovery-Präfix meist `homeassistant`). Der Hub erscheint als Gerät mit **Szene** (Auswahl, „Aus“ = alles aus), **Alles aus**, **Szene läuft** und einem Ereignis pro Fernbedienung mit Ereignissen. Jedes Gerät des Hubs wird ein eigenes Gerät mit Ein/Aus, Lautstärke, Stumm, Eingang und Verbindung, soweit es das kann. Startet Home Assistant neu (`online` auf `homeassistant/status`), schickt der Hub die Discovery erneut. Gelöschte Geräte verschwinden auch aus Home Assistant.

### Topics

Unter dem Präfix (hier `remotehub`); Zustände retained, Befehle unter `…/set/…`:

| Topic | Inhalt |
|---|---|
| `remotehub/status` | `online`/`offline` (Last Will) |
| `remotehub/version` | Version des Hubs |
| `remotehub/scene` | aktive Szene (Name) oder `off` |
| `remotehub/scene/running` | `on`, solange ein Ablauf läuft |
| `remotehub/scene/set` | ← Name, Kennung oder `off` |
| `remotehub/error` | Fehler beim Ausführen eines Befehls (ohne retain) |
| `remotehub/device/<id>/name` | Name des Geräts |
| `remotehub/device/<id>/power` | `on`/`off`/`unknown` |
| `remotehub/device/<id>/input`, `…/inputname` | Kennung und Name des Eingangs |
| `remotehub/device/<id>/volume`, `…/muted` | Lautstärke (Punkt als Dezimalzeichen), `on`/`off` |
| `remotehub/device/<id>/connection` | `connected`, `connecting`, `disconnected`, `none` (IR) |
| `remotehub/device/<id>/pairing` | `needed`/`ok` bei Geräten mit Koppeln |
| `remotehub/device/<id>/set/power` | ← `on`, `off`, `toggle` |
| `remotehub/device/<id>/set/input` | ← Kennung oder Name des Eingangs |
| `remotehub/device/<id>/set/volume` | ← Zahl, `up`, `down` |
| `remotehub/device/<id>/set/muted` | ← `on`, `off`, `toggle` |
| `remotehub/device/<id>/set/command` | ← Befehl (Kennung oder Beschriftung, z. B. `VolumeUp`, `Key_e`) |
| `remotehub/remote/<id>/event` | Ereignis einer Taste (ohne retain) |

Ausprobieren mit Mosquitto: `mosquitto_sub -h fhem -t 'remotehub/#' -v` und `mosquitto_pub -h fhem -t remotehub/device/1/set/power -m on`.

### Tasten an FHEM oder Home Assistant

Unter **Fernbedienungen → Tasten belegen** eine Taste anlernen und die Wirkung **Ereignis an FHEM/HA** mit einem Namen wählen (Buchstaben, Ziffern, `_`, `-`; z. B. `licht`, für den langen Druck z. B. `licht_lang`). Ein Druck schickt den Namen nach `remotehub/remote/<id>/event`. In FHEM ist das der Lesewert `event_<fernbedienung>` am Gerät des Hubs, z. B. für ein `notify`; in Home Assistant ein Ereignis für Automationen. Ohne MQTT-Verbindung meldet die Taste in der Oberfläche einen Fehler.

## Fehlersuche: ausführliches Log

Normalerweise protokolliert der Hub nur Verbindungen und Fehler, keine einzelnen Befehle. Für die Fehlersuche lässt sich das Debug-Log der Treiber einschalten. Dann stehen z. B. jede gesendete Taste und jede Meldung eines Geräts im Journal.

Dafür liest der Hub eine optionale `appsettings.json` im Datenverzeichnis. Sie übersteht Updates und wird bei Änderungen sofort neu gelesen, ein Neustart ist nicht nötig.

```bash
sudo tee /var/lib/remotehub/appsettings.json <<'JSON'
{ "Logging": { "LogLevel": { "RemoteHub.Drivers": "Debug" } } }
JSON
journalctl -u remotehub -f
```

Wieder ausschalten: `sudo rm /var/lib/remotehub/appsettings.json`.

Eine Umgebungsvariable geht hier nicht: Der Name müsste einen Punkt enthalten (`Logging__LogLevel__RemoteHub.Drivers`), und das lassen Bash und systemd nicht zu.

## Einstellungen sichern und laden

Unter **System** in der Oberfläche:

- **Einstellungen sichern** lädt eine JSON-Datei herunter: Geräte samt angelernter IR-Codes, Szenen mit Tastenbelegung, Fernbedienungen mit eigener Belegung, MQTT-Einstellungen. Mit dem Häkchen **Mit Schlüsseln** kommen die Kopplungen von LG (client-key) und Shield (Zertifikat) und das MQTT-Passwort mit; dann die Datei sicher aufbewahren.
- **Einstellungen laden** ersetzt alle Geräte, Szenen, Fernbedienungen und die MQTT-Einstellungen durch die aus der Datei. Vorher sichert der Hub die Datenbank nach `backups/`. Eine laufende Szene wird abgebrochen, danach ist keine aktiv. Fehlen in der Datei Schlüssel, bleiben die Kopplungen gleichnamiger Geräte und das MQTT-Passwort erhalten. Die Kennung des Hubs für Home Assistant kommt mit, damit die Entitäten auf einem neuen Pi dieselben bleiben.
- Nicht enthalten: die Kopplung der Bluetooth-Tastatur (liegt in BlueZ unter `/var/lib/bluetooth`). Auf einem neu aufgesetzten Pi einmal neu koppeln.

Über die API: `curl -OJ 'http://nanopiair/api/config/export?secrets=true'` und `curl -X POST -H 'Content-Type: application/json' --data-binary @datei.json http://nanopiair/api/config/import`.

Die Datenbank als Ganzes von Hand sichern:

```bash
sudo systemctl stop remotehub
sudo cp -a /var/lib/remotehub/remotehub.db* ~/
sudo systemctl start remotehub
```

## Auf eine frühere Version zurück

Nach einem fehlgeschlagenen Update passiert das von selbst (siehe oben). Von Hand:

```bash
ls /opt/remotehub/releases
sudo ln -sfn releases/<version> /opt/remotehub/current
sudo systemctl restart remotehub
```

Hat die neuere Version die Datenbank migriert, versteht die ältere sie womöglich nicht mehr. Dann zusätzlich die Sicherung von vor der Migration zurückspielen (Dienst vorher stoppen, die Datei aus `backups/` als `remotehub.db` kopieren, `-wal` und `-shm` löschen).

## Entfernen

```bash
sudo systemctl disable --now remotehub remotehub-reboot.path remotehub-update.path
sudo rm -rf /opt/remotehub /var/lib/remotehub-update /etc/systemd/system/remotehub*.service /etc/systemd/system/remotehub*.path /etc/udev/rules.d/90-remotehub.rules
sudo systemctl daemon-reload
sudo rm -rf /var/lib/remotehub        # Daten, nur wenn sie weg sollen
sudo userdel remotehub
```

## Messen

Startzeit des Dienstes: `journalctl -u remotehub -b | grep Bereit`. Mit `-o short-precise` zeigt das Log Millisekunden, damit lässt sich sehen, wo die Zeit hängt. Speicher: `systemctl status remotehub` (Zeile `Memory`).

Gemessen mit Phase 1, Schritt 1: Start 8,2 s nach `systemctl restart`, 14,5 s beim Booten (mit erstem Anlegen der Datenbank), 87 MB.

`~/remotehub/scripts/measure.sh` startet einen eigenen Server auf Port 8080, unabhängig vom Dienst. Seine Daten liegen in `~/.local/share/RemoteHub`. Läuft der Dienst parallel, sind beide im Speicher.
