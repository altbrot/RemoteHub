# Hardware: IR am NanoPi NEO Air

Stand: Aufgebaut mit dem fertigen Adafruit-Modul (siehe unten), der Empfang funktioniert. Der Sender lag zuerst an PA6 (Pin 12), der hatte einen Kurzschluss gegen GND, vermutlich eine Lötbrücke zu Pin 14. Deshalb jetzt PG11 (Pin 7), dort funktioniert das Senden. Die Pins stammen aus dem Device-Tree des Boards, dem FriendlyElec-Wiki und den Armbian-Overlays.

## Pinbelegung

| Funktion | Leiste | Pin | SoC-Pin | Treiber |
|---|---|---|---|---|
| IR-Sender | GPIO1 (24-polig) | 7 | PG11 | `gpio-ir-tx` (eigenes Overlay, siehe `overlays/`) |
| IR-Empfänger | GPIO2 (12-polig) | 6 | PL11 (IR-RX) | `sunxi-cir`, Hardware-Empfänger des H3 (Armbian-Overlay `cir`) |
| 5 V | GPIO1 | 2 oder 4 | – | Versorgung IR-LEDs |
| 3,3 V | GPIO1 | 1 oder 17 | – | Versorgung TSOP (GPIO2 hat kein 3,3 V) |
| GND | GPIO1 / GPIO2 | 6, 9, 14, 20 / 12 | – | – |

**Belegt bzw. freihalten:**
- Debug-UART: eigene 4-polige Leiste, PA4/PA5
- Bluetooth: UART3 und PA7, PA8, PG13
- USB2 und USB3: Pins 2–5 der GPIO2-Leiste, für das USB-Shield. Armbian aktiviert sie standardmäßig über die Overlays `usbhost2 usbhost3`.
- Der Micro-USB-Port läuft bei Armbian als serielle Konsole (`g_serial`, unter Windows ein COM-Port), nicht als USB-Host.

## Fertiges Modul: Adafruit IR-Transceiver (Produkt 5990)

Das Modul enthält einen 38-kHz-Empfänger und zwei IR-LEDs (940 nm, eine stehend, eine liegend) mit MOSFET-Treiber. Es wird im Projekt verwendet. Angeschlossen wird es über ein 4-poliges JST-PH-Kabel:

| Draht | Funktion | Anschluss am NanoPi |
|---|---|---|
| Schwarz | GND | GND (z. B. GPIO1 Pin 6) |
| Rot | Versorgung **und Logikpegel**, 3–5 V | **3,3 V** (GPIO1 Pin 1 oder 17) |
| Weiß | Eingang Sender (zum LED-Treiber) | PG11 (GPIO1 Pin 7) |
| Grün | Ausgang Empfänger (demoduliert) | PL11 (GPIO2 Pin 6) |

**Rot nicht an 5 V ohne Pegelanpassung.** Der Empfängerausgang zieht auf die Versorgungsspannung hoch, die GPIOs des H3 vertragen nur 3,3 V. Mit 5 V ziehen die LEDs laut Adafruit je ca. 200 mA (mehr Reichweite). Dann muss in den grünen Draht ein Spannungsteiler, z. B. 10 kΩ in Reihe und 20 kΩ gegen GND. Ungeprüft ist, ob der weiße Eingang bei 5 V Versorgung die 3,3 V des GPIO noch als „high“ erkennt.

## Eigenbau-Schaltung (Alternative)

**Sender** (zwei IR-LEDs in Reihe, ca. 95 mA Pulsstrom):

```
5 V  (GPIO1 Pin 2) ── 22 Ω ── IR-LED 1 ──▶ IR-LED 2 ──▶ Kollektor
PG11 (GPIO1 Pin 7)  ── 1 kΩ ── Basis      BC337 (NPN)
GND  (GPIO1 Pin 6) ─────────── Emitter
```

**Empfänger** (zum Anlernen):

```
TSOP38238  Pin 1 OUT ── GPIO2 Pin 6 (PL11)
           Pin 2 GND ── GPIO2 Pin 12
           Pin 3 VS  ── 3,3 V (GPIO1 Pin 1), optional 100 Ω in Reihe und 4,7 µF gegen GND
```

Die Pinfolge des TSOP vor dem Löten im Datenblatt prüfen. Der TSOP darf nur an 3,3 V hängen, nicht an 5 V: Sein Ausgang zieht auf die Versorgungsspannung hoch, und die GPIOs vertragen nur 3,3 V.

**Bauteile:**
- 2× IR-LED 940 nm, z. B. TSAL6200
- BC337 oder 2N2222
- Widerstände 22 Ω und 1 kΩ
- TSOP38238
- optional 100 Ω und 4,7 µF
- optional IR-Kabel-Emitter für Geräte im Schrank

## Einrichtung auf dem Pi

```bash
sudo apt install -y ir-keytable device-tree-compiler   # ir-ctl und ir-keytable

# Sender: eigenes Overlay (wird mit dtc übersetzt und unter user_overlays eingetragen)
sudo armbian-add-overlay ~/remotehub/hardware/overlays/sun8i-h3-gpio-ir-tx.dts

# Empfänger: Armbian-Overlay "cir" an die bestehende Zeile anhängen
sudo sed -i 's/^overlays=\(.*\)$/overlays=\1 cir/' /boot/armbianEnv.txt
grep -E '^(overlays|user_overlays)=' /boot/armbianEnv.txt   # erwartet: overlays=usbhost2 usbhost3 cir

sudo reboot
```

## Test

```bash
ls -l /dev/lirc*                      # zwei Geräte erwartet

# Welches /dev/lircN empfängt und welches sendet, ist nicht fest; so ermitteln (gilt für die aktuelle Shell):
for d in /dev/lirc*; do
  ir-ctl -f -d $d | grep -q 'can receive' && RX=$d
  ir-ctl -f -d $d | grep -q 'can send' && TX=$d
done
echo "Empfänger: $RX  Sender: $TX"

# Empfangen: Originalfernbedienung auf den TSOP richten
ir-ctl -d $RX -r                      # rohe Pulse/Pausen, Strg+C beendet

# Dekodierte Scancodes und Protokoll; RC ist das rc-Gerät des Hardware-Empfängers (Treiber sunxi-ir)
grep -H DRV_NAME /sys/class/rc/rc*/uevent
RC=$(basename "$(dirname "$(grep -l 'DRV_NAME=sunxi-ir' /sys/class/rc/rc*/uevent)")")
sudo ir-keytable -s $RC -p nec,rc5,rc6,sony,jvc,sanyo,sharp -t

# Senden prüfen: belegt der Treiber PG11 (= Zeile 203 des PA-Controllers, 6 × 32 + 11)?
sudo grep 'gpio-203 ' /sys/kernel/debug/gpio

# Pin ohne Treiber fest auf high setzen und an der Leiste messen (Pin 7 gegen GND, ca. 3,3 V erwartet)
CHIP=$(gpiodetect | awk '/1c20800/ { print $1 }')
sudo modprobe -r gpio_ir_tx
sudo timeout 5 gpioset -c $CHIP 203=1; echo "exit=$?"    # 124 = lief 5 s ohne Fehler
sudo modprobe gpio_ir_tx

# Rückkopplungstest: beim Adafruit-Modul sieht der eigene Empfänger die LEDs.
# Erwartet: "protocol(nec): scancode = 0x408". Kommt nichts, das Modul auf eine helle Wand richten.
sudo ir-keytable -s $RC -p nec >/dev/null
(sudo timeout 4 ir-keytable -s $RC -t &) ; sleep 1
ir-ctl -d $TX -S nec:0x0408
sleep 3
# Alternativ: Handykamera (oft die Frontkamera) auf die LEDs richten, beim Senden flackern sie violett.

# Senden an den TV: LG Power toggle, NEC Adresse 0x04 / Befehl 0x08 (ungetestet)
ir-ctl -d $TX -S nec:0x0408

# Mitschnitt aufnehmen und wieder senden
ir-ctl -d $RX -r --one-shot > denon-power.txt
ir-ctl -d $TX --send=denon-power.txt
```

**Worauf achten:**
- Reichweite und Winkel zu allen Geräten
- Ob der Träger sauber genug ist: `gpio-ir-tx` erzeugt ihn in Software. Klappt das nicht zuverlässig, gibt es zwei Ausweichwege: `ir-spi` (Träger per SPI-Hardware, SPI0 auf Pin 19) oder einen ESP32.
