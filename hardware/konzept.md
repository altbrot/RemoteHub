# Hardware-Konzept: Trägerplatine und Gehäuse (Phase H)

Stand: H1 abgeschlossen (14.12.2026). Offen ist nur das Material des IR-Fensters (H5). Werte mit „Schätzung“ sind noch nicht durch Datenblatt oder Messung belegt, offene Punkte stehen am Ende.

## Vorgaben

- Fertigung bei JLCPCB mit Bestückung durch den Hersteller (SMD, kleine Bauformen möglich; Teile möglichst aus der JLCPCB-Bibliothek, bevorzugt „Basic Parts“).
- Stromversorgung über eine USB-C-Buchse, nach außen am Gehäuse.
- Die Dongles (Bluetooth CSR8510, 2,4-GHz-Dongle der Rii i25) bleiben Sticks in USB-A-Buchsen. Die Buchsen sitzen auf der eigenen Platine und ersetzen das bisherige USB-Shield (MSL Digital Hub-Zero, nicht mehr erhältlich).
- IR-Reichweite bis 7 m. Buchse für einen IR-Kabel-Emitter optional.
- Gehäuse aus dem eigenen 3D-Drucker (Bambu Lab X1 Carbon). Der Hub steht sichtbar in einer Ecke; die Form soll eine modernisierte Fassung des Logitech Harmony Hub sein.

## Aufbau: Trägerplatine statt HAT

Ein HAT in der Größe des NanoPi (40 × 40 mm) reicht nicht: Zwei USB-A-Buchsen, die USB-C-Buchse, mehrere IR-LEDs und die Klinkenbuchse brauchen Platz an den Kanten, und das Gehäuse soll flach sein. Deshalb eine **Trägerplatine** in der Grundfläche des Gehäuses, auf die der NanoPi mit seinen beiden Stiftleisten gesteckt wird (Buchsenleisten auf der Trägerplatine). Die Trägerplatine versorgt den NanoPi über die 5-V-Pins mit.

Vorteile: Buchsen und IR-LEDs liegen an den Kanten, wo das Gehäuse sie braucht; der NanoPi bleibt steckbar (Tausch ohne Löten); keine Kabel mehr im Gehäuse.

### Mechanik des NanoPi NEO Air (V1.1, Aufdruck 1708)

Aus der Maßzeichnung von FriendlyElec (`NanoPi_NEO_Air-V1.1-1708.dxf`, im Wiki als `Dimensional-NanoPi_NEO_Air-V1.1-1708.rar`). Draufsicht auf die Bauteilseite, Ursprung linke untere Ecke, Micro-USB an der linken Kante; Maße in mm.

| Element | Lage |
|---|---|
| Platine | 40 × 40 |
| Befestigungslöcher | (2,28 / 2,32), (2,28 / 37,73), (37,71 / 2,29), (37,71 / 37,70); Abstand 35,4, Ø 3 (nachgemessen) → Schrauben und Abstandshalter M2,5 |
| GPIO1, 2 × 12 | ungerade Pins 1–23 bei y = 36,25, gerade Pins 2–24 bei y = 38,79; Pin 1/2 bei x = 6,03, Pin 23/24 bei x = 33,97 |
| GPIO2, 1 × 12 | y = 1,28; Pin 1 (5 V) bei x = 6,03, Pin 12 (GND) bei x = 33,97 |
| Debug/Audio, 1 × 8 (CON8) | y = 3,82; Pin 1 (GND, quadratisches Pad) bei x = 33,97, Pin 8 (MP) bei x = 16,19 |

Alle Leisten im 2,54-mm-Raster. Am echten Board geprüft (Aufdruck V1.1): Micro-USB links, GPIO1 (2 × 12) an der oberen Kante.

**Steckverbindung:** Am NanoPi sind noch keine Stiftleisten eingelötet. Vorschlag: Stiftleisten nach unten einlöten (Bauteilseite mit AP6212 und Antennenanschluss oben), auf der Trägerplatine Buchsenleisten 2 × 12, 1 × 12 und 1 × 8. Die 8-polige Reihe bringt die Debug-UART auf die Trägerplatine und gibt zusätzlichen Halt. Abstand der Platinen je nach Buchsenleiste (Standard 8,5 mm plus Kunststoff der Stiftleiste ≈ 11 mm, niedrige Buchsenleisten deutlich weniger); festgelegt in H3 zusammen mit der Gehäusehöhe.

## Blockschaltbild

```
USB-C (5 V) ─ ESD ─ Sicherung ─┬─────────────────────────────── 5 V an NanoPi (GPIO1 Pin 2/4)
                               ├─ Strombegrenzung ─ USB-A 1 (VBUS) ── D+/D− ── NanoPi USB2 (GPIO2 Pin 2/3)
                               ├─ Strombegrenzung ─ USB-A 2 (VBUS) ── D+/D− ── NanoPi USB3 (GPIO2 Pin 4/5)
                               ├─ Pufferkondensator ─ IR-LED-Stränge ─ MOSFET ── Schutzschaltung ── PG11 (GPIO1 Pin 7)
                               └─ (optional) Klinke 3,5 mm ─ MOSFET ───────────┘
NanoPi 3,3 V (GPIO1 Pin 1/17) ─ IR-Empfänger 38 kHz ─ PL11 (GPIO2 Pin 6)
NanoPi Debug-UART (4 Pin) ─ Steckverbinder für Service
Status-LED (RGB) ─ PG6, PG7, PG8;  Taster ─ PG9
```

## Baugruppen

### Stromversorgung

- USB-C-Buchse nur als Senke für 5 V: je 5,1 kΩ an CC1 und CC2, kein USB-PD. ESD-Schutz an VBUS, Sicherung (Polyfuse oder eFuse) und Pufferkondensatoren.
- 5 V an GPIO1 Pin 2 und 4 (`VDD_5V`). Laut Wiki ist `VDD_5V` Ein- und Ausgang (4,7–5,6 V): Ist die Spannung von außen höher als die am Micro-USB, versorgt sie die Platine.
- **Keine Rückspeisung in den Micro-USB** (Schaltplan V1.1, Blatt 8 „Power 02“): Micro-USB-VBUS geht über eine ideale Diode (P-MOSFET AO3415A, Q1, mit Transistorpaar BCM856BS, Q10) auf `VDD_5V`. Zurück zum Micro-USB führt nur der Lastschalter SY6280 (U5), den `USB0-DRVVBUS` nur im OTG-Hostbetrieb einschaltet. Die Micro-USB-Konsole am PC darf also gleichzeitig mit der USB-C-Versorgung stecken; die höhere Spannung versorgt.
- 3,3 V (`VDD_SYS_3.3V`) erzeugt auf dem NanoPi ein Abwärtswandler RT8059 (1 A) aus `VDD_5V`.
- Netzteil: USB-C, 5 V, mindestens 2 A, besser 3 A.

Strombedarf (Schätzung, in H2 mit Datenblättern prüfen):

| Verbraucher | Strom bei 5 V |
|---|---|
| NanoPi NEO Air unter Last (H3, WLAN) | bis ca. 0,8 A |
| Bluetooth-Dongle | ca. 0,1 A |
| 2,4-GHz-Dongle | ca. 0,05 A |
| IR-Sender, Spitze während eines Signals | ca. 0,6 A |
| **Summe Spitze** | **ca. 1,6 A** |

### USB

- Zwei USB-A-Buchsen an den beiden Host-Ports der GPIO2-Leiste (USB2: Pin 2/3, USB3: Pin 4/5). Armbian schaltet sie über die Overlays `usbhost2 usbhost3` ein, das läuft schon. Kein Hub-Baustein nötig, solange zwei Buchsen reichen.
- VBUS pro Buchse über eine Strombegrenzung (Lastschalter mit Strombegrenzung oder Polyfuse), damit ein defekter Stick nicht den NanoPi abstürzen lässt.
- ESD-Schutz an D+/D− (z. B. USBLC6-2) nahe den Buchsen. Beide Dongles laufen mit Full Speed (12 Mbit/s); bei kurzen Leitungen reicht eine 2-lagige Platine, die Leitungen trotzdem als Paar führen.

### IR-Sender (bis 7 m)

- Ein Logic-Level-MOSFET (z. B. AO3400A) schaltet die LEDs gegen GND, angesteuert von PG11 (3,3 V). Die LEDs hängen an 5 V, je zwei in Reihe mit Vorwiderstand.
- **Abdeckung für die Eckaufstellung:** etwa 90–120° statt rundum. Vorschlag: drei Stränge, einer nach vorn mit engem Abstrahlwinkel (z. B. TSAL6100, ±10°, für die Reichweite) und zwei schräg links und rechts mit breiterem Winkel (z. B. TSAL6200, ±17°).
- Strom: etwa 200 mA pro Strang im Puls (Schätzung). In H2 gegen die Grenzwerte im Datenblatt der gewählten LED prüfen (Pulsstrom bei 38-kHz-Träger, Tastverhältnis, Dauer eines Signals) und die Vorwiderstände aus der Durchlassspannung bei diesem Strom berechnen.
- Pufferkondensator (einige 100 µF) nahe den LEDs, damit die Spitzen nicht die 5 V des NanoPi einbrechen lassen.
- **Schutz gegen Dauerlicht:** Bleibt PG11 nach einem Absturz auf „high“, liefen die LEDs dauerhaft mit Pulsstrom und würden überlastet. `gpio-ir-tx` erzeugt den Träger selbst (der Pin schaltet mit 38 kHz), deshalb geht eine Kopplung über einen Kondensator mit Klemmdiode am Gate: Der Träger kommt durch, ein Dauerpegel nicht. Tastverhältnis und Gate-Spannung in H2 prüfen.
- Aufbau: LEDs an der Vorderkante, liegend bzw. abgewinkelt, hinter einem IR-durchlässigen Fenster.

### IR-Klinkenbuchse (optional)

- 3,5 mm Mono für handelsübliche IR-Kabel-Emitter (LED zwischen Spitze und Hülse), eigener MOSFET-Kanal mit Vorwiderstand für ca. 50–100 mA, am selben Signal wie die internen LEDs. Bestückung optional, der Platz ist in jedem Fall vorgesehen.

### IR-Empfänger (Anlernen)

- 38-kHz-Empfängermodul in SMD-Bauform (Typ nach Lagerbestand bei JLCPCB), Versorgung 3,3 V mit RC-Filter (z. B. 100 Ω, 4,7 µF), Ausgang an PL11 (GPIO2 Pin 6). Nicht an 5 V, der Ausgang zieht auf die Versorgung hoch. PL11 hat auf dem NanoPi schon einen Pull-up (R90, 10 kΩ an 3,3 V).
- Sitzt vorn hinter dem IR-Fenster, mit Abstand zu den Sende-LEDs.

### Service

- Debug-UART des NanoPi auf einen Steckverbinder, erreichbar bei geöffnetem Gehäuse (oder über eine Öffnung am Boden). Laut Schaltplan liegt sie in einer 8-poligen Reihe mit dem Audio-Anschluss (CON8: 1 GND, 2 `VDD_5V`, 3 TX, 4 RX, 5–8 Audio). 5 V dort nicht nach außen führen.

### Status-LED

- Einfache RGB-LED an drei GPIOs (PG6, PG7, PG8), je Farbe ein kleiner Transistor oder MOSFET mit Vorwiderstand: Die GPIOs des H3 liefern laut Wiki nur 5 mA. Sichtbar über einen Lichtleiter vorn bzw. oben im Gehäuse.
- Anzeige: startet (weiß blinkend), bereit (aus), Szene läuft (grün blinkend), Befehl gesendet (magenta Blitz), koppelt (blau blinkend), Fehler (3 × rot, kein Netzwerk dauerhaft rot), Taster lang gehalten (gelb). Software fertig (20.12.2026, `src/RemoteHub.Gpio`, `src/RemoteHub.Core/Panel`), Bedeutung der Farben in `docs/betrieb.md`.
### Taster

- Ein Taster an PG9 (GPIO1 Pin 18) gegen GND, mit Pull-up (10 kΩ an 3,3 V) und kleinem Kondensator zum Entprellen. Kurz: Bluetooth-Tastatur koppeln; 5 s halten (LED gelb) und loslassen: Pi neu starten. Software fertig (20.12.2026).
- Lage zusammen mit dem Gehäuse festlegen (H5), z. B. unten wie beim Harmony Hub oder versenkt an der Rückseite.

## Pinbelegung (Vorschlag)

| Funktion | Leiste | Pin | SoC | Bemerkung |
|---|---|---|---|---|
| 5 V Eingang | GPIO1 | 2, 4 | – | von der USB-C-Buchse |
| 3,3 V für IR-Empfänger | GPIO1 | 1 oder 17 | – | 5 mA pro GPIO, Versorgungsstrom des Empfängers ist klein |
| GND | GPIO1 / GPIO2 | 6, 9, 14, 20 / 12 | – | alle verbinden |
| IR-Sender | GPIO1 | 7 | PG11 | wie bisher, Overlay `sun8i-h3-gpio-ir-tx` |
| IR-Empfänger | GPIO2 | 6 | PL11 | wie bisher, Overlay `cir` |
| USB-A 1 | GPIO2 | 2 (D+), 3 (D−) | USB2 | |
| USB-A 2 | GPIO2 | 4 (D+), 5 (D−) | USB3 | |
| Status-LED rot, grün, blau | GPIO1 | 8, 10, 16 | PG6, PG7, PG8 | über Transistoren |
| Taster | GPIO1 | 18 | PG9 | gegen GND, Pull-up 10 kΩ |
| frei für später | GPIO1 | 3, 5 (I2C0), 19–24 (SPI0), 11, 13, 15, 22 (UART2) | | |

**PA6 (GPIO1 Pin 12) nicht verwenden:** Am vorhandenen NanoPi hatte er einen Kurzschluss gegen GND (vermutlich Lötbrücke zu Pin 14).

## Gehäuse

- Form angelehnt an den Harmony Hub: flach, weich gerundet, dunkel; modernisiert z. B. als flacher, abgerundeter Körper mit leicht gewölbter Oberseite. Größe ergibt sich aus der Platine.
- **IR-Fenster vorn:** Viele schwarze Filamente enthalten Ruß und schlucken Infrarot. Vor dem Entwurf Probedrucke messen (Reichweite mit und ohne Fenster). Alternativen: Fenster aus anderem Filament (mehrfarbig mit dem AMS), dünne Wandstärke, oder ein Einsatz aus IR-durchlässigem Acryl.
- Hinten: USB-C, die beiden USB-A-Buchsen (offen, Sticks stecken von hinten), optional Klinke.
- WLAN/Bluetooth des NanoPi hat einen IPX-Antennenanschluss (ANT1, Schaltplan Blatt 13), keine Chipantenne. Derzeit steckt eine Kabelantenne (ca. 10 cm); im Gehäuse mit Halterung an einer Innenwand führen, weg von USB, Stromversorgung und IR-Treiber. Lüftungsschlitze für den H3; Gewindeeinsätze zum Verschrauben, Gummifüße.

### Passprüfung vor der Bestellung (16.12.2026, Fusion)

Gehäusemodell um den STEP-Export der Platine, mit Platzhaltern für NanoPi (Lage der Bauteile aus der DXF, Höhen angenommen), USB-C-Buchse, Dongles (18 mm breit) und Stecker. Maße, Druck und Montage: `gehaeuse/README.md` und `gehaeuse/gehaeuse.py`.

Ergebnis: keine Kollision (Schnittmengen aller Körper gerechnet; Fusions eigene Kollisionsanalyse hat eine Überschneidung übersehen), die Abstrahlkegel der sechs IR-LEDs treffen weder Platine noch Nachbar-LEDs. **An der Platine ist nichts zu ändern.** Der Prozessor des NanoPi sitzt auf der Unterseite, also im Spalt zur Trägerplatine; deshalb Lüftungsschlitze auch in der rechten Wand. Entscheidungen des Nutzers: kein Kühlkörper, Taster nur durch ein Loch, Micro-USB von außen erreichbar, runde Form mit schräger dunkler Front. Offen: Material des IR-Fensters.

STEP-Export: `kicad-cli pcb export step --subst-models --user-origin 100x135mm`. Die EasyEDA-Modelle sitzen versetzt und sind danach zu verschieben: USB-A Y −1,5 mm, Klinke Y +2,2 / Z +2,42 mm. Für J1, F1 und D9 gibt es kein STEP-Modell.

## Platine

- Zweilagig, 1,6 mm, Abmessungen nach Gehäuse. Bauteile oben, NanoPi gesteckt (Ausrichtung je nach Lage der Leisten und der Antenne).
- KiCad 10. Schaltplan und Layout über Konnect in einer Claude-Code-Sitzung unter Windows (die Konnect-Werkzeuge gibt es unter WSL nicht).

## Offene Punkte

1. IR-Fenster: Material per Probedruck klären (H5).

Geklärt: NanoPi V1.1 (1708), Lage der Leisten am Board geprüft; Befestigungslöcher und Leisten aus der Maßzeichnung; GPIO2 einreihig; Taster an PG9; keine Rückspeisung in den Micro-USB (ideale Diode); Antenne über IPX, derzeit Kabelantenne ca. 10 cm; Status-LED als einfache RGB-LED; USB-A-Buchsen hinten offen.

## Schritte

1. **H1 Konzept** (dieses Dokument): Vorgaben, Aufbau, Bauteile, Pinbelegung, offene Punkte klären.
2. **H2 Schaltplan** in KiCad, Bauteile aus der JLCPCB-Bibliothek, Werte berechnen.
3. **H3 Platine:** Umriss aus dem Gehäuseentwurf, Platzierung, Routing.
4. **H4 Prüfung und Bestellung:** ERC, DRC, Review, Fertigungsdaten (Gerber, Stückliste, Bestückungsplan).
5. **H5 Gehäuse** für den X1 Carbon, Probedruck mit IR-Fenster.
6. **H6 Aufbau und Test:** IR-Reichweite (7 m, Ecke), USB-Dongles, Stromaufnahme, Dauerbetrieb.

## Inbetriebnahme (H6)

Platine von JLCPCB bestückt, IR-LEDs D3–D8 von Hand eingelötet. **29.12.2026: Laut Nutzer funktioniert alles auf Anhieb.**

Prüfschritte auf dem Pi, mit gestopptem Hub (`sudo systemctl stop remotehub`, sonst belegt er LIRC und GPIOs); Werkzeuge aus den Paketen `gpiod` und `ir-keytable`:

| Prüfung | Befehl | Erwartet |
|---|---|---|
| Overlays | `grep -E '^(overlays\|user_overlays)=' /boot/armbianEnv.txt` | `usbhost2 usbhost3 cir`, `sun8i-h3-gpio-ir-tx` |
| USB-A | `lsusb`, `lsusb -t`; jeden Dongle in beide Buchsen | jeder Dongle an einem eigenen Bus |
| IR-Empfang | `/dev/lircN` mit „can receive“ (`ir-ctl -f`), dann `ir-ctl -d $RX -r` | Pulse beim Druck auf eine Fernbedienung |
| IR-Senden | `ir-ctl -d $TX -S nec:0xa55a` in einer Schleife, Handykamera | alle sechs LEDs flackern (Paare D3+D4, D5+D6, D7+D8); ebenso ein Kabelsender an der Klinke |
| Status-LED | `CHIP=$(sudo gpiodetect \| awk '/1c20800/ { print $1 }')`, `sudo timeout 2 gpioset -c $CHIP 198=1` (199 grün, 200 blau) | rot, grün, blau, alle drei weiß |
| Taster | `sudo gpioget -c $CHIP 201`, `sudo gpiomon -c $CHIP 201` | 1 offen, 0 gedrückt |
| Konsole J8 | USB-Seriell-Adapter 3,3 V, 115200 Baud: Pin 1 GND, Pin 2 (TX) an RX, Pin 3 (RX) an TX | Login |

`gpiodetect` braucht `sudo`, solange die udev-Regel für `/dev/gpiochip*` (kommt mit der Software für Status-LED und Taster) nicht installiert ist.

Offen: IR-Reichweite (Ziel 7 m aus der Ecke, auch seitlich), Temperatur der Vorwiderstände R7–R9 nach längerem Senden und des NanoPi (`/sys/class/thermal/thermal_zone0/temp`), Status-LED und Taster mit der Hub-Software, Dauerbetrieb im Gehäuse.

Quellen: FriendlyElec-Wiki NanoPi NEO Air (Pinbelegung, Stromversorgung), Schaltplan V1.1 (Blatt 8 Stromversorgung, Blatt 10 GPIO, Blatt 13 AP6212/Antenne): https://wiki.friendlyelec.com/wiki/images/7/70/Schematic_NanoPi-NEO-Air-V1.1_1708.pdf
