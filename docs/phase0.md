# Phase 0: Test auf echter Hardware

Ziel: Bevor Phase 1 beginnt, sollen Hardware, Speicherbedarf und die Netzwerksteuerung der Geräte geklärt sein. Die Ergebnisse kommen in die Tabelle am Ende.

## 1. Armbian und Erststart

1. Mit dem Armbian Imager (≥ 2.5) das Image **NanoPi Air, Ubuntu 26.04 Minimal** auf die SD-Karte schreiben.
2. Profil für den Erststart:
   - WLAN mit Land AT
   - Benutzer und Passwort
   - SSH-Key per GitHub-Benutzername
3. Von SD booten. Konsole, falls nötig:
   - Micro-USB am PC: Armbian startet dort eine serielle Konsole, unter Windows ein COM-Port.
   - Oder Debug-UART mit 115200 Baud.
4. Pakete nachinstallieren:

   ```bash
   sudo apt update && sudo apt install -y curl ir-keytable evtest device-tree-compiler bluez
   ```

5. Die SSH-Anmeldung per Passwort abschalten, sobald der Key funktioniert.

## 2. Bluetooth (AP6212)

Armbian Minimal hat kein `bluez` (`bluetoothctl`), siehe Paketliste in Schritt 1. Der Kernel bindet den Chip über den Device-Tree direkt an UART3 an (`hci_uart`, `btbcm`). Einen eigenen Dienst `ap6212-bluetooth` gibt es dafür vermutlich nicht mehr.

```bash
sudo systemctl enable --now bluetooth
ls /sys/class/bluetooth/                      # hci0 = Kernel hat den Chip erkannt
sudo dmesg | grep -iE 'bluetooth|hci|bcm'     # "Patch file not found" = Firmware BCM43430A1*.hcd fehlt
ls /lib/firmware/brcm/ | grep -i 4343
bluetoothctl list
bluetoothctl scan on
```

Fehlt `hci0` oder der Controller, zuerst `dmesg` und die Firmware prüfen. Lässt sich das nicht beheben, einen USB-BT-Dongle verwenden.

## 3. Server: Speicher und Startzeit

Am Entwicklungsrechner (WSL):

```bash
scripts/publish.sh
scripts/deploy.sh <benutzer>@<nanopi>
```

Am Pi, **zweimal hintereinander**. Der erste Lauf ist ein Kaltstart, der zweite ein Warmstart.

```bash
~/remotehub/scripts/measure.sh
```

Während das Skript wartet:
- Die angezeigte Adresse am Handy öffnen.
- Die Diagnoseseite zeigt die Ladezeit der Oberfläche, den Speicher und den Live-Status.
- Einmal „Zum Startbildschirm hinzufügen“ testen (PWA).

## 4. IR

Aufbau und Befehle stehen in [`hardware/README.md`](../hardware/README.md). Zu prüfen:

- Mitschnitt der Originalfernbedienungen von LG, Denon und Sat-Receiver: welche Protokolle?
- Senden an LG und Denon: Reichweite und Winkel
- Bei Geräten ohne Netzwerk: Gibt es getrennte Ein- und Aus-Codes?

## 5. Fernbedienung

```bash
sudo evtest              # 2,4-GHz-Dongle: alle /dev/input/event*-Geräte des Dongles notieren
```

**Bluetooth-Fernbedienung** (falls vorhanden):

```bash
bluetoothctl
  scan on
  pair <MAC>
  trust <MAC>
  connect <MAC>
```

Danach mit `sudo evtest` die Tastencodes prüfen.

**Notieren:** Wie viele evdev-Geräte erzeugt ein Dongle? Kommen lange Tastendrücke als Wiederholungen an?

## 6. Netzwerkgeräte

Das Testwerkzeug liegt nach dem Deploy unter `~/remotehub/probe/remotehub-probe`. Der client-key des TVs wird im aktuellen Verzeichnis gespeichert.

**LG TV:**

1. Am TV „Mobile TV On“ bzw. „Über WLAN/LAN einschalten“ aktivieren und die MAC-Adresse notieren.
2. Befehle:

   ```bash
   P=~/remotehub/probe/remotehub-probe
   $P webos pair <tv-ip>                                          # Anfrage am TV bestätigen
   $P webos call <tv-ip> tv/getExternalInputList                  # Eingänge, z. B. HDMI_1 … HDMI_4
   $P webos call <tv-ip> tv/switchInput '{"inputId":"HDMI_2"}'
   $P webos call <tv-ip> audio/setVolume '{"volume":10}'
   $P webos button <tv-ip> HOME RIGHT ENTER BACK
   $P webos call <tv-ip> system/turnOff
   $P wol <tv-mac>                                                # nach ca. 10 s: geht der TV an?
   ```

**Denon:**

1. Im Setup die Netzwerksteuerung auf „Immer an“ stellen, sonst ist der AVR im Standby nicht erreichbar.
2. Befehle:

   ```bash
   $P denon <avr-ip> PW? SI? MV?                  # Telnet, zeigt den aktuellen Zustand
   $P denon <avr-ip> PWON SISAT/CBL MV25
   $P denon <avr-ip> PWON --http                  # HTTP, ältere Modelle mit --port 80
   ```

   Hält Home Assistant gerade eine Telnet-Verbindung zum Denon, schlägt der Telnet-Test fehl. Dann HTTP verwenden oder die HA-Integration kurz deaktivieren.

**Nvidia Shield:**
- Modell notieren (Einstellungen → Geräteeinstellungen → Info).
- Steuerung über das Android-TV-Remote-Protokoll v2, direkt vom Pi, ohne Home Assistant. Die Shield muss eingeschaltet sein und der TV auf ihren Eingang stehen, damit der Pairing-Code zu sehen ist. Das Client-Zertifikat landet als `atv-client.pfx` im aktuellen Verzeichnis und darf nicht verloren gehen, sonst ist ein neues Pairing nötig.

  ```bash
  S=<shield-ip>
  $P shield pair $S                               # Code vom Bildschirm eintippen
  $P shield info $S                               # Modell, Einschaltzustand, aktive App
  $P shield key $S HOME DPAD_DOWN DPAD_CENTER BACK
  $P shield key $S SLEEP                          # ausschalten …
  sleep 30
  $P shield key $S WAKEUP                         # … und wieder ein
  $P shield launch $S https://www.youtube.com     # App per Link starten
  ```

  Lehnt die Shield Port 6467 ab, im Play Store die App „Android TV Remote Service“ aktualisieren.

## 7. Installation auf eMMC

`armbian-install` kopiert das laufende System von der SD-Karte auf den eMMC. Alles, was bisher eingerichtet ist, wird mitgenommen: Pakete, Overlays, Blacklist, `~/remotehub`. Das alte OS auf dem eMMC wird dabei überschrieben.

1. Geräte identifizieren:

   ```bash
   lsblk -o NAME,SIZE,MOUNTPOINT
   ```

   - Die **SD-Karte** ist das Gerät mit der Größe der Karte, auf dem `/` liegt.
   - Der **eMMC** hat ca. 7,3 GB und zusätzlich die Einträge `…boot0` und `…boot1`. Meist ist es `mmcblk1` oder `mmcblk2`.

2. Optional das alte OS sichern. Das klappt nur, wenn auf der SD-Karte genug Platz ist (`df -h /`); `mmcblkX` durch den eMMC ersetzen:

   ```bash
   sudo dd if=/dev/mmcblkX bs=4M status=progress | gzip > ~/emmc-backup.img.gz
   ```

3. Installieren:

   ```bash
   sudo armbian-install
   ```

   Im Menü **„Boot from eMMC - system on eMMC“** wählen und als Ziel den eMMC aus Schritt 1 bestätigen.

4. **Eigenes U-Boot schreiben.** Das U-Boot von Armbian kann auf diesem Board nicht vom eMMC starten: Die `nanopi_neo_air_defconfig` setzt `CONFIG_MMC_SUNXI_SLOT_EXTRA=2` nicht, dadurch kennt U-Boot nur die SD-Karte. `scripts/build-uboot.sh` baut dasselbe U-Boot wie Armbian (v2026.07), nur mit dieser Einstellung.

   Am Entwicklungsrechner:

   ```bash
   scripts/build-uboot.sh
   scp artifacts/u-boot/u-boot-sunxi-with-spl.bin altbrot@nanopiair:
   ```

   Am Pi, noch von der SD-Karte gestartet:

   ```bash
   E=/dev/mmcblk2                       # der eMMC aus Schritt 1
   [ -b ${E}boot0 ] && echo "ok, $E ist der eMMC" || echo "FALSCH, das ist nicht der eMMC"
   sudo dd if=~/u-boot-sunxi-with-spl.bin of=$E bs=1024 seek=8 conv=notrunc,fsync status=none
   sync
   N=$(stat -c%s ~/u-boot-sunxi-with-spl.bin)
   sudo dd if=$E bs=1024 skip=8 count=$(( (N+1023)/1024 )) status=none | cmp -n $N ~/u-boot-sunxi-with-spl.bin - && echo "U-Boot korrekt geschrieben"
   ```

   Das schreibt nur in den Bereich vor der ersten Partition, an dieselbe Stelle wie das Armbian-U-Boot.

5. Herunterfahren, SD-Karte entfernen, neu starten. Danach prüfen:

   ```bash
   findmnt /                  # / sollte jetzt auf dem eMMC liegen
   ```

   Danach kurz `bluetoothctl list`, `ls /dev/lirc*` und den Server prüfen.

Startet das Board vom eMMC nicht: SD-Karte wieder einstecken. Der H3 startet immer zuerst von SD. Zur Fehlersuche hilft die serielle Konsole an der Debug-Leiste (115200 Baud).

**Achtung:** Schreibt man den Bootloader später erneut über `armbian-install` oder `armbian-config`, ist wieder das Armbian-U-Boot ohne eMMC-Unterstützung drauf. Dann Schritt 4 wiederholen.

## Ergebnisse

| Prüfpunkt | Ergebnis |
|---|---|
| Armbian-Version, Kernel | |
| Bluetooth AP6212 | Defekt unter 6.18.60: `hci0` vorhanden, aber `command 0x0c03 tx timeout`, `BCM: Reset failed (-110)`. Firmware `BCM43430A1.hcd` vorhanden. Verdacht: Armbian-Knoten `rfkill_bt` belegt PG13 (BT_REG_ON) zusätzlich, nicht weiter verfolgt. **USB-BT-Dongle funktioniert** (CSR8510 A10, `0a12:0001`, HCI ver 6 = BT 4.0, rev 0x22bb, kein Nachbau-Hinweis vom Kernel, LE vorhanden: Rollen central/peripheral) |
| Server: erste Antwort (kalt / warm) | 5,1 s (ein Lauf, ob kalt oder warm ist offen) |
| Server: RSS direkt / nach 30 s / nach 200 Anfragen | 67,1 / 69,0 / 76,0 MB (anderer Lauf: 66,1 / – / 87,2 MB) |
| Server: Antwortzeit `/api/diag` | offen. Die alte Messung mit einem curl pro Anfrage (12,4 s für 200) misst vor allem den Start von curl. |
| Server: RSS mit Handy verbunden | |
| `free -m`: verfügbar mit laufendem Server | 366 von 484 MB (vor dem Start 403 MB) |
| Oberfläche: Ladezeit am Handy (erster Aufruf / erneut) | 836 ms beim ersten Aufruf / Neuladen nicht gemessen |
| IR empfangen: Protokolle LG / Denon / Sat | Empfang über PL11 (`sunxi-ir`) funktioniert mit dem Adafruit-Modul. Protokolle der einzelnen Fernbedienungen: offen |
| IR senden: Reichweite, Zuverlässigkeit | PA6 (Pin 12) hatte einen Kurzschluss gegen GND, **Senden über PG11 (Pin 7) funktioniert**. Rot muss an 3,3 V. Der IR-Teil funktioniert im Test |
| 2,4-GHz-Dongle: evdev-Geräte, Tastencodes | Rii mini i25 mit 2,4-GHz-Dongle: `evtest` funktioniert. Vier evdev-Geräte: Tastatur, Maus, System Control, Consumer Control. Details in `CLAUDE.md` |
| BT-Fernbedienung | Keine vorhanden. Der USB-BT-Dongle ist für später bereit |
| LG: Pairing, Eingänge, Tasten, Ausschalten, WoL | OLED55C17LB (C1, 2021). Pairing über `ws://:3000` funktioniert, der TV antwortet nicht auf `hello`, `wss://:3001` funktioniert (TLS 1.2, LG-eigene CA). Mit ReadyToRun dauert der erste Aufbau 987 ms, jeder weitere ca. 150 ms. Ohne ReadyToRun über 6,8 s (JIT des TLS-Codes) und damit Zeitüberschreitung. Der client-key aus dem Pairing über `ws://` gilt auch für `wss://`. Auch über `wss://` keine Antwort auf `hello`. Eingänge: HDMI_1–4, an HDMI_3 hängt die Shield (CEC-Name „SHIELD“). **Umschalten, Lautstärke, Tasten, Ausschalten und Einschalten per WoL funktionieren.** |
| Denon: Telnet, HTTP, Einschalten aus Standby | AVR-X2100W (2014). **Telnet funktioniert**: Abfragen, `PWSTANDBY`, Einschalten aus dem Standby. `PWON` schaltet auch Zone 2 ein (`Z2ON`). `MV?` liefert `MV155` (= 15,5) und `MVMAX 80`. HTTP auf Port 80 antwortet mit 200, die Wirkung eines Befehls über HTTP ist noch nicht geprüft. `MV10` allein wird bestätigt (`MV10`, `MVMAX 80`). **Ergebnis: Ein, Aus, Quelle und Lautstärke funktionieren**, auch `PWON SISAT/CBL MV25` in einem Zug. Dabei kam keine Rückmeldung auf `MV25`, obwohl der AVR den Befehl ausgeführt hat. Rückmeldungen sind also nicht verlässlich |
| Shield: Modell, Android TV Remote (Protokoll v2) | P2897 (SHIELD TV 2017), Android TV 11. CEC am LG nicht aktiv. **Pairing und Steuerung über das Protokoll v2 (`remotehub-probe shield`) funktionieren**, direkt vom Pi |
| USB-Ports am Shield (Anzahl, was steckt wo) | Das Shield hat einen Hub an USB2 (`2-1`): BT-Dongle an `2-1.3`, Rii-Dongle an `2-1.4`. Anzahl der Ports: offen |
| Installation auf eMMC | **Funktioniert mit eigenem U-Boot.** Das Armbian-U-Boot startet nicht vom eMMC (`nanopi_neo_air_defconfig` ohne `CONFIG_MMC_SUNXI_SLOT_EXTRA=2`), U-Boot aus `scripts/build-uboot.sh` schon. Dateisystem ext4 |
