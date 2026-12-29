# Design intake: RemoteHub-Trägerplatine

Anforderungen für Schaltplan (H2), Platine (H3) und Bestellung (H4). Grundlage ist `hardware/konzept.md` (H1, Stand 14.12.2026). Feldnamen und Zustände (`given`, `decided`, `hypothesis`, `n/a`) folgen der Vorlage von Konnect.

## scope
State: given — Source: `hardware/konzept.md`, Abschnitte „Blockschaltbild“ und „Baugruppen“
- Funktionsblöcke: Stromversorgung (USB-C-Senke 5 V, ESD, Sicherung, Puffer), Steckplatz NanoPi NEO Air V1.1 (Buchsenleisten GPIO1 2×12, GPIO2 1×12, CON8 1×8), zwei USB-A-Buchsen mit Lastschalter und ESD, IR-Sender (3 Stränge à 2 LEDs, MOSFET, Schutz gegen Dauerlicht), IR-Klinkenbuchse (eigener MOSFET), IR-Empfänger 38 kHz, Status-LED RGB, Taster, Service-Stecker Debug-UART.
- Schnittstellen: USB-C (nur 5 V, keine Daten), 2× USB-A (USB 2.0 Full Speed, Host-Ports USB2/USB3 des H3), 3,5-mm-Klinke mono (IR-Kabel-Emitter), Debug-UART 3,3 V (3-polige Stiftleiste), IR 940 nm/38 kHz.

## rails
- +5V (VDD_5V): 5,0 V aus USB-C (Netzteil 4,75–5,25 V); Dauerstrom ca. 1,3 A, Spitze ca. 1,6 A; Quelle USB-C-Netzteil ≥ 2 A (besser 3 A); begrenzt durch Polyfuse 2 A Haltestrom.
  Verbraucher: NanoPi bis 0,8 A, Dongles je ≤ 0,1 A (Lastschalter begrenzt auf ca. 0,5 A pro Port), IR-LEDs 3 × ≤ 178 mA Puls (Mittel ≤ 0,27 A während einer Sendung), Klinke ≤ 77 mA Puls, Status-LED ≤ 20 mA.
  State: decided — Source: `hardware/konzept.md` (Strombedarf, Schätzung), Werte unten unter calculations
- +3V3 (VDD_SYS_3.3V): 3,3 V, erzeugt auf dem NanoPi (RT8059, 1 A); auf der Trägerplatine nur IR-Empfänger (≤ 0,7 mA), Pull-up Taster (0,33 mA); Quelle NanoPi GPIO1 Pin 1/17.
  State: given — Source: `hardware/konzept.md`, Schaltplan NanoPi V1.1 Blatt 8

## fab
State: decided — Source: Nutzer (Bestückung durch JLCPCB inkl. THT, 14.12.2026), `hardware/konzept.md`
- Fertiger und Stufe: JLCPCB, 4 Lagen (siehe stackup), PCBA Standard (SMD + THT, einseitig)
- Fähigkeiten (jlcpcb.com/capabilities/pcb-capabilities, abgerufen 16.12.2026, Mehrlagen, 1 oz): Bahn/Abstand 0,09 mm; Via 0,15/0,25 mm; Restring PTH ≥ 0,15 mm (empfohlen 0,20); Loch-Loch 0,45 mm (Pads), 0,2 mm (Vias); NPTH ≥ 0,5 mm; Schlitz plattiert 0,35 bzw. 0,5 mm (Seite widersprüchlich); Kupfer zur Kante ≥ 0,2 mm; Lötstopp-Steg 0,10 mm; Aufdruck Linie ≥ 0,15 mm, Texthöhe ≥ 1,0 mm
- Bestückung (…/pcb-assembly-capabilities, abgerufen 16.12.2026): Economic 2–50 Stück, einseitig, SMT und THT, 2/4/6 Lagen, ohne Randstreifen und Passermarken; Standard verlangt beides. Empfehlung Economic, ob alle Teile dafür zugelassen sind, zeigt erst die Bestellseite (hypothesis)

## stackup
State: decided — Source: Nutzer (14.12.2026, H3: 4 Lagen statt 2 laut Konzept)
- 4 Lagen, 1,6 mm FR-4, JLCPCB-Standardaufbau (JLC04161H-7628 o. ä., in H4 bestätigen)
- Kupfer 1 oz außen, 0,5 oz innen (JLCPCB-Standard)
- In1.Cu durchgehend GND (Bezugsfläche), In2.Cu Versorgung +5V als Fläche plus GND, F.Cu Bauteile und Signale, B.Cu langsame Signale

## mechanical
State: decided (Umriss), hypothesis (Höhen) — Source: Nutzer (14.12.2026, H3)
- Umriss 80 × 75 mm, Rechteck mit zwei 45°-Fasen an den vorderen Ecken (Fase 12 mm), nur gerade Linien. Das Gehäuse (H5) wird um die Platine entworfen.
- Hinten: USB-C, 2× USB-A, Klinke; vorn: TSAL6100 geradeaus, TSAL6200 auf den Fasen schräg nach links/rechts, IR-Empfänger, Lichtleiter Status-LED
- NanoPi gesteckt (Bauteilseite oben), Lochabstand 35,4 mm, M2,5; Buchsenleisten 8,5 mm; Gehäusehöhe offen (H5)

## environment
State: given — Source: Nutzer (14.12.2026)
- Wohnraum innen, 0–40 °C, keine Zwangslüftung, normale Luftfeuchte, keine Vibration
- ESD nur an den Buchsen (USB-C, USB-A, Klinke)

## compliance
State: given — Source: Nutzer (14.12.2026)
- Einzelstück, privat, Open Source. Keine EMV-, Sicherheits- oder Funkzertifizierung. Funk nur über das vorzertifizierte Modul AP6212 auf dem NanoPi und die gesteckten Dongles; die Trägerplatine ändert daran nichts.

## assembly
State: given — Source: Nutzer (14.12.2026)
- JLCPCB bestückt alles, auch Durchsteckteile (Buchsenleisten, USB-A, Klinke), **außer den IR-LEDs D3–D8**: Die lötet der Nutzer selbst (Entscheidung 16.12.2026; liegend, vier davon um 30° gedreht, Beine biegen)
- Bauteile einseitig oben; Klinke wird bestückt

## test
State: decided — Source: `hardware/konzept.md`, Schritt H6
- Kein Programmieren auf der Platine. Inbetriebnahme: 5 V und 3,3 V messen, USB-Dongles (lsusb), IR senden/empfangen mit `remotehub-probe ir`, Strom der LED-Stränge über den Spannungsabfall an den Vorwiderständen, Reichweite 7 m, Debug-UART über die Stiftleiste.

## departures
Keine.

## circuit departures
| Block | Baseline (document, revision, figure) | Departure | Reason and evidence |
|---|---|---|---|
| USB-C-Senke | USB Type-C Spec R2.x, Rd = 5,1 kΩ an CC1/CC2 (Senke) | keine | – |
| VBUS-Schutz | kein Referenzschaltbild (Kennwerte SMF5.0A, SMD1812P200TF) | keine | – |
| USB-Lastschalter | Silergy SY6280 Rev. 0.3, Fig. 1 (Bild im PDF nicht lesbar), Pinbeschreibung S. 2 | EN fest an IN statt an GPIO | Dongles sollen immer versorgt sein; EN darf nicht offen bleiben (Datenblatt Pinbeschreibung) |
| USB-ESD | ST USBLC6-2SC6, Anwendung an USB-Port (VBUS-Pin an 5 V, I/O an D+/D−) | keine | – |
| IR-Sender | `hardware/README.md` (Eigenbau, LED-Strang mit Transistor); kein Hersteller-Referenzschaltbild | MOSFET AO3400A statt BC337; Gate über Koppelkondensator mit Klemmdiode und Ableitwiderstand; 3 Stränge | Spitzenstrom 3 × 178 mA; Schutz gegen Dauerlicht (Konzept); AO3400A bei VGS 2,5 V spezifiziert (48 mΩ) |
| IR-Quelle wählbar | – | Lötbrücke: Gate-Signal von PG11 (Standard) oder PC0/SPI0-MOSI (Pin 19) | Ausweichweg `ir-spi`, falls der Software-Träger von `gpio-ir-tx` nicht sauber genug ist (`hardware/README.md`) |
| IR-Klinke | wie IR-Sender | Vorwiderstand 68 Ω statt 50–100 mA-Auslegung ohne Kurzschlussbetrachtung | Kurzschluss Spitze–Hülse beim Stecken muss der 1206-Widerstand aushalten (calculations K3) |
| IR-Empfänger | Everlight IRM-H6XXT/TR2, DMO-0000008 Rev. 2, „Application Circuit“ S. 2: 47–220 Ω, ≥ 2,2 µF, Pull-up ≥ 10 kΩ optional | keine (100 Ω / 4,7 µF, ohne Pull-up) | innerhalb der Vorgabe, geprüft 16.12.2026 |
| Status-LED | kein Referenzschaltbild | NPN-Schalter pro Farbe, LED-Anode an 5 V | GPIO liefert nur 5 mA; Blau/Grün VF bis 3,6 V > 3,3 V |
| Taster | kein Referenzschaltbild | – | Pull-up 10 kΩ an 3,3 V, 100 nF (Konzept) |
| NanoPi-Steckplatz | FriendlyElec NanoPi NEO Air V1.1 Schaltplan Blatt 10 (GPIO), Wiki-Pinbelegung | CON8 Pin 2 (VDD_5V) an +5V, aber nicht zum Service-Stecker | Konzept: 5 V nicht nach außen führen |

## calculations
| Ref | Quantity | Formula | Inputs and sources | Result | Chosen value | Margin |
|---|---|---|---|---|---|---|
| K1 | CC-Widerstände | Rd laut Type-C-Spec | Rd = 5,1 kΩ ±20 % | 5,1 kΩ | 5,1 kΩ 1 % | – |
| K2 | Vorwiderstand IR-Strang (2 LEDs) | R ≥ (V5max − 2·VFmin)/IFM | V5max 5,25 V; VFmin bei ~180 mA ≈ 1,30 V (hypothesis: typ. 1,44 V interpoliert aus VF typ 1,35 V@100 mA / 2,2 V@1 A, Vishay 81009 Rev. 1.8 „Basic Characteristics“, minus Streuung); IFM 200 mA (tp/T = 0,5, tp = 100 µs) | R ≥ 13,3 Ω | 15 Ω 1 %, 1206 | Ipk max 178 mA (≤ 200 mA, 11 %); nominal (4,9 V − 2·1,43 V)/15 Ω = 136 mA; minimal (4,75 − 0,15 − 2·1,76)/15,15 = 71 mA |
| K2a | Mittelstrom/Leistung LED | Imittel = 0,5·Ipk (Träger 50 %) | Ipk 178 mA; IF max 100 mA, PV 160 mW (81009) | 89 mA; 0,5·0,178·1,5 V = 134 mW | – | IF 11 %, PV 16 % |
| K2b | Leistung Vorwiderstand | P = 0,5·Ipk²·R | 0,5·0,178²·15 | 0,24 W während Träger | 1206 mit 0,5 W (C2934388, H4) | 52 % Reserve, auch bei Dauersenden; Temperatur in H6 messen |
| K2c | Reichweite | E = Ie/d² | Ie min 80 mW/sr @100 mA (TSAL6100), bei 71 mA ≈ 57 mW/sr; d = 7 m | 1,2 mW/m² | – | Empfänger brauchen typ. ~0,1–0,3 mW/m² (hypothesis, H6 messen) |
| K3 | Vorwiderstand Klinke | I = (V5 − VF)/R | V5 4,9 V, VF ~1,4 V (Emitter unbekannt) | 51 mA nominal | 68 Ω 1 %, 1206 | Kurzschluss: 5,25 V/67,3 Ω = 78 mA, P = 0,5·78²·68 = 0,21 W; 1206 mit 0,5 W (C54102247, H4), 58 % Reserve |
| K4 | Strombegrenzung USB | ILIM = 6800/RSET | SY6280 Rev. 0.3 Pinbeschreibung; Toleranz ±25 % (0,75–1,25 A bei 6,8 kΩ) | 13 kΩ → 0,52 A typ | 13 kΩ 1 % | 0,39–0,65 A; Dongle ≤ 0,1 A |
| K5 | Gate-Kopplung (Schutz Dauerlicht) | τ = R·C; Abschaltzeit t = τ·ln(VG/VTHmin); Abfall pro Halbwelle ΔV = VG·t/τ | C 22 nF, R 47 kΩ; VG ≈ 3,2 V (Teiler mit 2 × Ciss 630 pF); VTH min 0,65 V (AO3400A); Halbwelle 13 µs | τ = 1,03 ms; t = 1,6 ms; ΔV ≈ 1,3 % | 22 nF X7R, 47 kΩ, Klemmdiode 1N4148W | Dauer-High: LEDs nach ≤ 1,6 ms aus |
| K5a | Gate-Vorwiderstand | τ = Rs·(C ∥ Ciss in Reihe) | Rs 330 Ω, Cges ≈ 1,2 nF | 0,4 µs ≪ 13 µs; Spitzenstrom 3,3 V/330 Ω = 10 mA kurzzeitig | 330 Ω | – |
| K6 | RC-Filter IR-Empfänger | ΔU = Icc·R | Icc max 0,7 mA (DMO-0000008 Rev. 2); Vs min 2,7 V | 70 mV → Vs ≥ 3,2 V | 100 Ω / 4,7 µF | Datenblatt (DMO-0000008 Rev. 2, S. 2, Bild gelesen 16.12.2026): 47–220 Ω, ≥ 2,2 µF → erfüllt |
| K7 | Status-LED Rot | R = (V5 − VF − VCEsat)/IF | IF 5 mA; VF 1,8–2,4 V @20 mA (C273610, Katalog); VCEsat ≈ 0,2 V | 580 Ω | 560 Ω | max (5,25 − 1,7 − 0,1)/560 = 6,2 mA ≤ 20 mA |
| K7a | Status-LED Grün/Blau | wie K7 | VF 2,8–3,6 V @20 mA | 380 Ω | 390 Ω | max 6,5 mA; min (4,75 − 3,6 − 0,3)/390 = 2,2 mA |
| K7b | Basiswiderstand NPN | RB = (VOH − VBE)/(IC/10) | VOH 3,3 V, VBE 0,7 V, IC 6,5 mA | 4,0 kΩ | 3,3 kΩ (IB 0,8 mA) | GPIO ≤ 5 mA (Wiki) |
| K8 | Taster | τ = R·C | 10 kΩ, 100 nF | 1 ms | 10 kΩ / 100 nF | Pull-up-Strom 0,33 mA |
| K9 | Polyfuse | IHOLD ≥ Dauerstrom | Dauer 1,3 A; IHOLD 2 A @25 °C (SMD1812P200TF/16) | – | 2 A / 4 A trip, 16 V | Abminderung bei 40 °C ca. 15 % (hypothesis) → 1,7 A |
| K10 | Puffer IR-LEDs | ΔV = I·t/C + I·ESR | Ipk 0,53 A, Halbwelle 13 µs, 470 µF, ESR ~0,3 Ω (hypothesis) | 15 mV + 80 mV | 470 µF/10 V + 10 µF | – |

### Leiterbahnen und Vias (H3)
Methode IPC-2221 (I = k·ΔT^0,44·A^0,725; k = 0,048 außen, 0,024 innen; A in mil²), Kupfer 1 oz außen (35 µm), 0,5 oz innen (17,5 µm), Umgebung 40 °C, Erwärmung ≤ 10 K. Fertigung JLCPCB 4 Lagen: min. Bahn/Abstand 0,09 mm, Via 0,3/0,15 mm (Abrufdatum in H4 nachtragen).
| Netzklasse | Netze | Strom | Rechnung | Gewählt | Reserve |
|---|---|---|---|---|---|
| Power | +5V, VBUS_IN | 1,3 A dauernd, 1,6 A Spitze | außen 1,6 A → 31 mil² → 0,57 mm; Abfall bei 1,0 mm und 30 mm: 15 mΩ → 24 mV | 1,0 mm, Abstand 0,25 mm, Via 0,8/0,4 mm (mehrere parallel an Knoten) | Breite × 1,75; Verteilung zusätzlich über +5V-Fläche In2 (innen 1,6 A → 3 mm, Fläche weit breiter) |
| LED | LED_K, Strang-Anoden/-Mitten, JACK_T/JACK_S | LED_K 0,53 A Puls (0,27 A Mittel), Stränge 0,18 A | außen 0,53 A → 0,13 mm | 0,5 mm | × 3,8 |
| USBPWR | VBUS1, VBUS2 | ≤ 0,65 A (Begrenzung SY6280) | außen 0,65 A → 0,17 mm | 0,5 mm | × 2,9 |
| Default | alle übrigen | ≤ 10 mA | – | 0,25 mm, Abstand 0,2 mm, Via 0,6/0,3 mm | Fertigungsgrenze × 2,2 |
| USB-Daten | USB2_DP/DM, USB3_DP/DM | Full Speed 12 Mbit/s | Leitungslänge < 3 cm ≪ λ/10 der Flanke (≥ 4 ns → ca. 6 cm), keine Impedanzkontrolle nötig; als Paar führen, über GND (In1) | Default-Klasse, Paar | n/a für HS (Dongles nur FS) |

## electrical checks
| Block | Check | Inputs and sources | Result |
|---|---|---|---|
| Alle | Absolute maximum | +5V max 5,25 V; SY6280 6 V, IRM 6 V, AO3400A 30 V, USBLC6 6 V | PASS |
| VBUS-Schutz | Protection at the interface | SMF5.0A: VRWM 5 V, VBR min 6,4 V, Vc 9,2 V @21,7 A; nachgeschaltet SY6280/RT8059 abs. max 6 V | Vc bei Surge-Strom > 6 V; für ESD im Wohnraum (Ströme ≪ 21 A) akzeptiert — hypothesis |
| USB-A | Protection at the interface | USBLC6-2SC6 an D+/D− (Full Speed, ≤ 1 pF), VBUS-Pin an +5V, an der Buchse vor jedem Abzweig | PASS (Topologie) |
| Klinke | Protection at the interface | USBLC6-2SC6 auf Spitze und Hülse, VBUS-Pin an +5V | PASS (Topologie) |
| NanoPi | Strapping | PG6–PG9, PG11, PL11 keine Boot-Pins; PC0 (SPI0, BROM-Boot von SPI) nur über offene Lötbrücke und Koppelkondensator | PASS |
| Status/Taster | Logic level | GPIO 3,3 V → NPN-Basis; Taster an 3,3 V; IRM an 3,3 V → PL11 | PASS |
| IR-Sender | Logic level | AO3400A VGS 3,2 V (RDS(on) 48 mΩ max @2,5 V) | PASS |
| USB-Lastschalter | Reset/enable | EN an IN, nicht offen | PASS |
| Versorgung | Sequencing/inrush | Netzteil, kein USB-Host-Port: USB-2.0-Grenze 10 µF gilt nicht; Kapazität ca. 500 µF + NanoPi | n/a (Netzteilbetrieb), Grund dokumentiert |
| Status-LED | Rückspeisung | LED-Anode an 5 V, Basis-Pulldown 100 kΩ hält NPN aus, bevor GPIO aktiv | PASS |

## Abnahme Schaltplan (H2, 14.12.2026)

Sheet: remotehub-traeger.kicad_sch — page A3, 420 × 297 mm
- ERC (kicad-cli 10.0.9): 0 Fehler, 0 Warnungen. Projekt ignoriert `single_global_label`, `four_way_junction`, `simulation_model_issue`, `footprint_filter` (Standard des neuen Projekts).
- Verbindungen: `validate_wire_connections` und `validate_component_connections` ohne Befund, `find_shorted_nets` 0. Unbenannte Netze stichprobenartig über die KiCad-Netzliste geprüft: CC1→R1, CC2→R2, ISET→R3, R5→C9, R7→D3→D4, Basis Q3 = R15/R18, Kollektor Q3/Q4/Q5 → R12/R13/R14 → Kathoden D9.
- Overlaps: keine; unresolved bounds: keine.
- Page boundary: alles innerhalb des Rahmens (Render geprüft).
- Render: `remotehub-traeger.png`, angesehen auf Beschriftungen, Felder, Texte, Drähte, Gruppierung, Signalfluss.
- Findings: J4/J8 gedreht (GND an Pin 1 unten), Wertfelder U1/U2/Q3–Q5/C10/C11/D9 verschoben — fixed.
- Verdict: ACCEPTED (Lesbarkeit). Elektrisch offen sind die Punkte unten.

Noch offen vor H4:
- Schriftfeld (Titel, Revision) ist leer; Konnect kann es nicht setzen. In KiCad unter Datei → Seiteneinstellungen eintragen. Ersatzweise steht der Titel als Text oben links.
- Footprints fehlen oder sind Platzhalter: J5/J6 (USB-A, Platzhalter Molex 67643), J7 (Klinke), U6 (IRM-H638T), D9 (RGB-LED, Pinbelegung aus Datenblatt), SW1 (Taster), D3–D8 (liegende TSAL-Footprints). Wird in H3 mit `kicad-library` und Datenblatt erstellt bzw. geprüft.
- D1 (SMF5.0A) als `Device:D_Zener` gezeichnet: `Device:D_TVS` ist in KiCad bidirektional. Pin 1 = K, Pin 2 = A wie im SOD-123F-Footprint.
- RC-Filter IR-Empfänger (K6): erledigt, siehe K6.
- LCSC-Nummern für Widerstände und Kondensatoren: erledigt, siehe Bauteile.

## sheet plans
| Sheet | Page size | Block | Members | Nets in | Nets out | Power | Flow position |
|---|---|---|---|---|---|---|---|
| remotehub-traeger.kicad_sch | A3 | Stromversorgung | J1 USB-C, R1/R2 CC, D1 TVS, F1, C1/C2 | – | +5V | +5V, GND | oben links |
| | | NanoPi-Steckplatz | J2 GPIO1, J3 GPIO2, J4 CON8 | IR_RX, STAT_R/G/B (out), BTN | IR_TX_PG11, IR_TX_SPI, USB2_DP/DM, USB3_DP/DM, UART_TX/RX | +5V, +3V3, GND | Mitte |
| | | USB-A 1/2 | U1/U2 SY6280, R3/R4, U3/U4 USBLC6, J5/J6, C | USB2_DP/DM, USB3_DP/DM | – | +5V, GND | oben rechts |
| | | IR-Sender | JP1, R5, C5, D2, R6, Q1, LED D3–D8, R7–R9, C6/C7 | IR_TX_PG11, IR_TX_SPI | IR_GATE | +5V, GND | unten links |
| | | IR-Klinke | Q2, R10, U5 USBLC6, J7 | IR_GATE | – | +5V, GND | unten links, rechts neben IR-Sender |
| | | IR-Empfänger | U6 IRM-H638T, R11, C8 | – | IR_RX | +3V3, GND | unten Mitte |
| | | Status-LED | D9 RGB, Q3–Q5, R12–R20 | STAT_R/G/B | – | +5V, GND | unten rechts |
| | | Taster | SW1, R21, C9 | – | BTN | +3V3, GND | unten rechts |
| | | Service | J8 1×3 | UART_TX/RX | – | GND | rechts Mitte |

## Bauteile (Auswahl H2)
| Funktion | Teil | LCSC | Typ | Footprint in H3 prüfen |
|---|---|---|---|---|
| USB-C | HRO TYPE-C-31-M-12 | C165948 | Extended | nein (KiCad-Standard) |
| TVS VBUS | SMF5.0A (hongjiacheng) | C19077497 | Preferred | nein |
| Polyfuse | SMD1812P200TF/16 | C20812 | Extended | nein |
| USB-Lastschalter | SY6280AAC | C55136 | Extended | nein |
| USB-ESD | USBLC6-2SC6 (UMW) | C2687116 | Extended | nein |
| USB-A | 901-211A1021D10100 | C2346 | Extended | **ja** |
| MOSFET | AO3400A | C20917 | Basic | nein |
| IR-LED vorn | TSAL6100 | C111836 | Extended | **ja** (liegend) |
| IR-LED seitlich | TSAL6200 | C55528 | Extended | **ja** (liegend) |
| IR-Empfänger | IRM-H638T/TR2 | C91447 | Extended | **ja** |
| Klinke | PJ-320A-4P DIP | C18185602 | Extended | **ja** |
| RGB-LED | TJ-S1615SW6TGLCCYRGB-A5 (gemeinsame Anode) | C273610 | Extended | **ja**, Pinbelegung aus Datenblatt |
| NPN | MMBT3904 | C20526 | Basic | nein |
| Taster | TS-1187A-C-B-B | C1121873 | Extended | erledigt (H3, siehe Footprints) |
| Buchsenleisten | 2541FV-2x12P / -12P / -8P | C18722937 / C18722934 / C18723052 | Extended | nein |
| Service | Stiftleiste 1×3 | C124376 | Extended | nein |
| Elko 470 µF/10 V | CS1A471M-CRE77 | C116423 | Extended | nein |

### Passive und Standardhalbleiter (H4, 16.12.2026)
Quelle: JLCPCB-Teileliste in Konnect (Stand 13.12.2026), Basic bevorzugt. Vor der Bestellung Bestand erneut prüfen.
| Ref | Wert | Teil | LCSC | Typ |
|---|---|---|---|---|
| R1, R2 | 5,1 kΩ 1 % 0603 | 0603WAF5101T5E | C23186 | Basic |
| R3, R4 | 13 kΩ 1 % 0603 | 0603WAF1302T5E | C22797 | Basic |
| R5 | 330 Ω 1 % 0603 | 0603WAF3300T5E | C23138 | Basic |
| R6 | 47 kΩ 1 % 0603 | 0603WAF4702T5E | C25819 | Basic |
| R7, R8, R9 | 15 Ω 1 % 1206 0,5 W | FRP1206F15R0TSN | C2934388 | Extended |
| R10 | 68 Ω 1 % 1206 0,5 W | FRP1206F68R0TS | C54102247 | Extended |
| R11 | 100 Ω 1 % 0603 | 0603WAF1000T5E | C22775 | Basic |
| R12 | 560 Ω 1 % 0603 | 0603WAF5600T5E | C23204 | Basic |
| R13, R14 | 390 Ω 1 % 0603 | 0603WAF3900T5E | C23151 | Basic |
| R15, R16, R17 | 3,3 kΩ 1 % 0603 | 0603WAF3301T5E | C22978 | Basic |
| R18, R19, R20 | 100 kΩ 1 % 0603 | 0603WAF1003T5E | C25803 | Basic |
| R21 | 10 kΩ 1 % 0603 | 0603WAF1002T5E | C25804 | Basic |
| C1, C11 | 10 µF 50 V X5R 1206 | CL31A106KBHNNNE | C13585 | Basic |
| C2, C5, C8, C13 | 100 nF 50 V X7R 0603 | CC0603KRX7R9BB104 | C14663 | Basic |
| C3, C6 | 1 µF 50 V X5R 0603 | CL10A105KB8NNNC | C15849 | Basic |
| C4, C7 | 22 µF 25 V X5R 1206 | CL31A226KAHNNNE | C12891 | Basic |
| C9 | 22 nF 50 V X7R 0603 | CL10B223KB8NNNC | C21122 | Basic |
| C12 | 4,7 µF 25 V X5R 0805 | CL21A475KAQNNNE | C1779 | Basic |
| D2 | 1N4148W SOD-123 | 1N4148W (ST Semtech) | C81598 | Basic |
| Q3, Q4, Q5 | MMBT3904 SOT-23 | MMBT3904 (RANGE:100-300) | C20526 | Basic |

JP1 ist eine Lötbrücke und kommt nicht in die Stückliste.

Bestand der Teile aus H2 geprüft (13.12.2026): alle lieferbar. Am knappsten sind die Buchsenleisten J4 (C18723052, 400 Stück) und J2 (C18722937, 556 Stück).

## board decisions
- Layer count and triggers found: 4 Lagen (Entscheidung des Nutzers). Auslöser nach Konnect-Regel: USB 2.0 High Speed möglich (Host-Ports des H3 sind HS-fähig; die Dongles nutzen nur Full Speed). Kein Schaltregler auf der Platine, kein Funkmodul auf der Platine (AP6212 sitzt auf dem NanoPi, Antenne per Kabel).
- Role of each copper layer: F.Cu Bauteile und Signale (USB-Paare hier); In1.Cu GND durchgehend, keine Leiterbahnen; In2.Cu +5V-Fläche und GND-Füllung, nur langsame Signale; B.Cu langsame Signale.
- Stackup source: intake `stackup` und `fab` (JLCPCB 4 Lagen Standard)
| Departure | Trigger | Reason | Mitigation | Accepted by |
|---|---|---|---|---|
| keine | – | – | – | – |

## Footprints (H3)
Quelle: EasyEDA/LCSC über easyeda2kicad 1.0.1 (14.12.2026), mit `kicad-cli fp upgrade` ins KiCad-10-Format gebracht, Bibliothek `lib/lcsc.pretty` (Projekt-Tabelle `fp-lib-table`), 3D-Modelle in `lib/lcsc.3dshapes`. Pinzuordnung geprüft gegen die EasyEDA-Symbole derselben LCSC-Nummer (JLCPCB-Daten); Maßzeichnungen der Datenblätter waren nicht automatisch lesbar (LCSC liefert die PDFs nicht an Skripte).
| Teil | LCSC | Footprint | Pinzuordnung | Anpassung |
|---|---|---|---|---|
| USB-A | C2346 | lcsc:USB-A-TH_USB-M-1_C2346 | 1 VBUS, 2 D−, 3 D+, 4 GND (EasyEDA) = `Connector:USB_A` | Schirm-Pads „0“ → „SH“ |
| Klinke | C18185602 | lcsc:AUDIO-TH_PJ-320A-4P-DIP | Pads A–D ohne Funktion bei EasyEDA. Geometrie identisch mit KiCad `Jack_3.5mm_PJ320D_Horizontal` (QingPu WQP-PJ320D, Fixierlöcher 7,0 mm, alle Pads gleich relativ dazu), dort benannt → A = S, D = T, C = R1, B = R2 | Pads umbenannt; Rest-Risiko: nur über Geometrie belegt, bei H6 mit Durchgangsprüfer bestätigen (Vertauschen wäre ungefährlich, 68 Ω) |
| IR-Empfänger | C91447 | lcsc:SENSOR-SMD_IRM-H638T-TR2-TL | 1 GND, 2 GND, 3 OUT, 4 VCC (EasyEDA und Datenblatt DMO-0000008) = `remotehub:IRM-H638T` | keine |
| RGB-LED | C273610 | lcsc:LED-SMD_4P-L1.6-W1.5-TR | 1 Anode, 2 B, 3 G, 4 R (EasyEDA) ≠ `Device:LED_RAGB` | Symbol D9 auf `Device:LED_ABGR` |
| Taster | C1121873 (statt C21262539, EasyEDA hatte dazu keine Daten; gleiche Bauform, Goldkontakte) | lcsc:SW-SMD_4P-L5.1-W5.1-P3.70-LS6.5-TL_H1.6 | interne Paarung unbekannt | Symbol `remotehub:SW_Push_Diag` an den diagonalen Pads 1 und 4: bei jeder 4-Pad-Paarung auf verschiedenen Kontakten |
| IR-LEDs | C111836, C55528 | LED_THT:LED_D5.0mm_Horizontal_O1.27mm_Z3.0mm | KiCad Pad 1 = K = `Device:LED` Pin 1 | keine |

## placement checkpoint
Stand 14.12.2026, Platine (100, 60)–(180, 135), hinten = oben (y = 60), vorn = unten (y = 135).
- NanoPi: Leisten J2/J3/J4 nach Maßzeichnung V1.1-1708, um 180° gedreht (GPIO2 hinten, GPIO1 vorn, Micro-USB zur rechten Kante bei x ≈ 178). J2 mit Pad-Muster `PinHeader_2x12` statt `PinSocket_2x12`: KiCads Buchsen-Footprint ist für eine kopfüber gesteckte Platine gespiegelt; der NanoPi steckt Bauteilseite oben. Pin 1/2/3 von J2 rückgelesen: (171,97/114,25), (171,97/116,79), (169,43/114,25) = Maßzeichnung.
- Hinten: J1 USB-C (x 110), J7 Klinke (x 136), J6 USB-A 2/USB3 (x 152,5), J5 USB-A 1/USB2 (x 170,5). USB-A 1,5 mm über die Hinterkante (Platz für U3/U4 vor J3). D+/D− kreuzen sich zwischen GPIO2 und Buchse → je eine Durchkontaktierung beim Routing.
- Vorn: D3/D4 (TSAL6100) geradeaus, D5/D6 links und D7/D8 rechts sollen um −30°/+30° gedreht werden (KiCad-API dreht diesen Footprint nur in 90°-Schritten, Drehung von Hand in KiCad). U6 und D9 vorn mittig, Q1 mit Gate-Netz dahinter.
- Unter dem NanoPi (ca. 11 mm Luft): nur flache Bauteile (U1/U2, Status-Treiber, Gate-Netz).
- Bohrungen M2,5 (2,7 mm): H1–H4 unter den NanoPi-Bohrungen (Abstandshalter, zugleich Befestigung im Gehäuse), H5/H6 links.
- Bewertung (`score_placement`): verbleibende harte Fehler nur gewollt: H1–H4 an J2/J3/J4 (durch die NanoPi-Maße vorgegeben, Abstandshalter rund Ø ≤ 4,5 mm), J3/J4 (zwei 1-reihige Leisten im 2,54-mm-Raster), D5/D6 und D7/D8 (vor der Schrägstellung). Überstand J5/J6 1,5 mm gewollt.
- Offen: Fasen 12 mm an den vorderen Ecken (Konnect kann nur Rechtecke), Drehung D5–D8, DRC-Ausnahmen für die gewollten Überlappungen, Abnahme durch den Nutzer.
- Hinweise für H5: IR-Empfänger IRM-H638T schaut nach oben (Fenster vorn oben); 3D-Modell der USB-A-Buchse von EasyEDA sitzt versetzt (Pads und Umriss stimmen), vor dem STEP-Export korrigieren.
| Board revision | Render, score, courtyard, connector and keepout evidence | Accepted by and when |
|---|---|---|
| H3 Platzierung 1 | `get_board_2d_view`, `score_placement` (siehe oben) | verworfen: USB-A-Mittenabstand 18 mm, Dongle-Gehäuse bis 18 mm breit (vom Nutzer gemessen) |
| H3 Platzierung 2 | USB-A-Mittenabstand 22 mm (J6 x 148,5, J5 x 170,5; 4 mm Luft zwischen 18-mm-Dongles), Klinke x 133, Power-Block und R10/Q2/U4/C7 nachgezogen; Fasen und Drehung D5–D8 in KiCad gesetzt, D6/D8 mit 6,6 mm Querabstand neu gesetzt; J7-Fixierlöcher mit Restring (1,8 mm Pad), JP1/J1/J7 aus der Bibliothek erneuert (Net-Tie der Brücke). DRC-Fehler: nur die 6 gewollten Überlappungen (H1–H4/J2–J4, J3/J4) und ungeroutete Verbindungen; Rest Bestückungsdruck (vor H4 aufräumen); Beschriftung „RemoteHub V1.0“ / „www.altbrot.at“ auf F.SilkS bei (113, 86/89) | Nutzer, 14.12.2026 |

## routing (H3, Stand 15.12.2026)
- Erledigt: GND-Fläche In1.Cu über die ganze Platine (0,5 mm vom Rand, Fasen folgend, Abstand 0,25 mm); Netzklassen Power/LED/USBPWR/Default in der .kicad_pro (siehe calculations), Mindestwerte 0,15/0,15 mm, Via 0,5/0,3 mm, Loch–Loch 0,5 mm; Auswahllisten Bahn 0,25/0,5/1,0 mm, Via 0,6/0,3 und 0,8/0,4 mm.
- Werkzeuge: Freerouting 2.6.0 (KiCad-Plugin), Java Temurin 25 unter `C:\Program Files\Eclipse Adoptium\jdk-25.0.5.10002-hotspot` (Claude Code aus einem nach der Java-Installation geöffneten Terminal starten, sonst fehlt Java im Pfad).
- In1.Cu/In2.Cu als „Versorgung“ typisiert (Nutzer); +5V-Fläche auf In2.Cu (gleicher Umriss wie GND In1).
- 53 Vias 0,8/0,4 mm neben den SMD-Pads an GND/+5V (berechnet aus der gespeicherten Platine: außerhalb aller Bauteilumrisse, ≥ 0,3 mm zum eigenen Pad, ≥ 0,25 mm zu Fremdem, ≥ 0,9 mm zum Rand); USB-C-GND-Pads ohne eigenes Via (liegen neben den durchkontaktierten Schirm-Pads); C10-GND-Via 5 mm unterhalb des Elkos.
- Von Hand geroutet (F.Cu): VBUS_IN von beiden VBUS-Pads der USB-C-Buchse (je 0,5-mm-Stich, Pads zu dicht für 1 mm) über eine 1-mm-Sammelleitung bei y = 70,3 zu D1 und F1; hinter F1 1 mm auf zwei +5V-Vias (124,55/62,86 und 124,55/61,4).
- Netzklasse Power: Abstand 0,25 → 0,2 mm, weil VBUS- und GND-Pads im Footprint der USB-C-Buchse nur 0,2 mm Abstand haben (JLCPCB-Grenze 0,09 mm).
- Konnects Specctra-Export lehnt Pads ohne Nummer und NPTH-Löcher ab (auch mit KiCads eigenem Exporter). Unnummerierte Löcher nummeriert („MP“): Klinke in `lcsc.pretty`, USB-C und Befestigungsloch als Kopien `USB_C_Receptacle_HRO_TYPE-C-31-M-12_MP` und `MountingHole_2.7mm_MP` in `lcsc.pretty` (J1 im Schaltplan umgestellt, H1–H6 neu gesetzt). NPTH bleibt nicht unterstützt → Autorouting mit dem Freerouting-Plugin direkt in KiCad (Entscheidung des Nutzers, 15.12.2026), danach Prüfung mit DRC über Konnect.
- Ergebnis Freerouting (15.12.2026): 361 Segmente (291 F.Cu, 70 B.Cu, keine auf In1/In2), keine offenen Verbindungen. Breiten nach Netzklasse (LED/JACK/VBUS1/2 0,5 mm, +5V 1 mm mit Verjüngung an kleinen Pads, Signale 0,25 mm). USB2 D± 12,4/13,4 mm, USB3 D± 23,7/27,0 mm (Längenunterschied für Full Speed unerheblich); die D+/D−-Kreuzung liegt auf B.Cu zwischen den Durchsteck-Pads. GND-Anbindungen der USBLC6 mit 0,15 mm (kurz, bis zum Via).
- Nacharbeit: ein Freerouting-Via an C12 zu nah an meinem (Loch-Loch) → auf meines geschoben und gelöscht, Anbindung C12-GND auf 0,5 mm verschmälert (Abstand zum Via von D9-BK). 7 vorab gesetzte Vias ungenutzt (nur an der Fläche), bleiben als zusätzliche Flächenanbindung.
- DRC 15.12.2026: Fehler nur die 6 gewollten Überlappungen (H1–H4 mit J2–J4, J3/J4); Warnungen: Bestückungsdruck (60), 7 ungenutzte Vias, `lib_footprint_mismatch` D5–D8 (schräge Drehung). Offen: Bestückungsdruck aufräumen, DRC-Ausnahmen mit Begründung, Layout-Physik-Prüfung.
- Nächste Schritte: In1.Cu und In2.Cu in KiCad als „Versorgung“ typisieren (Nutzer); kritische Netze von Hand (VBUS_IN/+5V-Pfad J1–D1–F1–C1, LED_K und Stränge, USB-Paare mit Kreuzung per Via), sperren lassen; GND-Vias neben jedes SMD-GND-Pad, +5V-Vias zu In2; Specctra-Export → Freerouting → SES-Import; danach +5V-Fläche auf In2 (Rest GND), Zonen füllen, DRC.

## layout physics
Stand 15.12.2026, nach Routing, Flächen neu gefüllt, Platine gespeichert, DRC ohne Fehler außer den gewollten Überlappungen.
| Check | Verdict | Evidence or reason |
|---|---|---|
| Reference-plane continuity | PASS | Keine Bahn auf In1.Cu/In2.Cu (Auswertung der Platine); In1.Cu ist eine GND-Fläche ohne Schlitze. Schnelle Netze im Sinne der Prüfung gibt es nicht: USB nur Full Speed (Flanke ≥ 4 ns), kein Takt. USB-Leitungen überwiegend auf F.Cu über In1 (GND); USB2_DP wechselt an den Durchsteck-Pads von J3/J5 kurz auf B.Cu (Bezug In2 = +5V-Fläche), für Full Speed unkritisch |
| Decoupling current loop | PASS | C3/C6 (Eingang SY6280) direkt neben IN, GND-Pad mit eigenem Via (nachgezogen); C5/C8 (Ausgang) 1,9/2,0 mm vom OUT-Pin, GND-Pad mit Via; C12 (IR-Empfänger) mit Via; USBLC6 (U3–U5) ohne eigene Kondensatoren, VBUS-Pin über Via an die +5V-Fläche. Datenblatt SY6280 Rev. 0.3 zeigt kein Layoutbild |
| Switching-regulator hot loop | N/A | Kein Schaltregler auf der Platine (3,3 V erzeugt der NanoPi) |
| Thermal path | PASS | Keine Exposed Pads. Größte Verlustleistung R7–R9 mit 0,24 W während der Sendung in 1206 (0,5 W, H4), Anbindung 0,5 mm; SY6280 ≤ 34 mW, AO3400A ≤ 14 mW. Annahme Tastverhältnis siehe K2b (in H6 Temperatur messen) |
| Current capacity | PASS | VBUS_IN/+5V-Hauptpfad 1,0 mm; die beiden 2-mm-Stiche von den VBUS-Pads der USB-C-Buchse 0,5 mm (je ≤ 0,8 A, IPC-2221 außen → 0,2 mm). Verjüngungen an +5V auf 0,48–0,6 mm nur zu den VBUS-Pins der USBLC6 (stromlos) und zur Anode von D9 (≤ 20 mA). Hinter F1 zwei Vias 0,8/0,4 mm (je ca. 1,2 A, zusammen > 1,6 A). LED_K, Stränge, JACK, VBUS1/2 durchgehend 0,5 mm |
| Differential-pair geometry | N/A | Nur USB 2.0 Full Speed (Dongles); kein High Speed vorgesehen (siehe board decisions) |
| Antenna keepout | N/A | Kein Funkmodul auf der Trägerplatine; AP6212 sitzt auf dem gesteckten NanoPi, Antenne per Kabel (Führung im Gehäuse, H5) |
| Board-edge emissions | PASS | Auswertung der Platine: nur GND und +5V liegen näher als 1,5 mm am Rand (min. 0,85 mm, +5V-Bahn zum Via hinter F1); keine Signal- oder Pulsleitung am Rand; USB-Leitungen enden an den Buchsen an der Hinterkante |
| Ground stitching | N/A | Nur eine GND-Fläche (In1.Cu); F.Cu/B.Cu ohne GND-Füllung |
| Via-in-pad | PASS | Kein Via in einem SMD-Pad (Auswertung der Platine) |
| Test access | PASS | Test laut `test`: +5V und +3V3 an J2 (Durchsteck), LED-Strom über die Vorwiderstände R7–R9 (1206, oben), UART an J8, USB an J5/J6 – alles von oben erreichbar |
| Crystal layout | N/A | Kein Quarz |
Verdict: alle Zeilen PASS oder N/A; vom Nutzer abgenommen am 15.12.2026.

DRC 15.12.2026: 0 Fehler. Die 6 Überlappungen (H1–H4 mit J2/J3/J4, J3/J4) sind in KiCad als Ausnahmen mit Begründung eingetragen („Lage durch NanoPi-Maßzeichnung vorgegeben; Abstandshalter rund ≤ 4,5 mm bzw. zwei 1-reihige Leisten im 2,54-mm-Raster“). Verbleibende Warnungen bewusst: Bestückungsdruck der Buchsen J3–J7 über Pads/Kante (JLCPCB schneidet ab), 5 ungenutzte Zusatz-Vias an der Fläche, `lib_footprint_mismatch` D5–D8 (schräge Drehung), Feld-Abweichungen Schaltplan/Platine (Beschreibung, LCSC; Abgleich mit KiCad F8 in H4). Bestückungsdruck aufgeräumt: Referenzen 0,8 mm, H1–H6/J3/J4/R15–R20 ausgeblendet, C8/C11/Q2/U5/R6/R9/R11 verschoben.

H3 abgeschlossen. Offen für H4: LCSC-Nummern der Passiven, Felder Schaltplan → Platine abgleichen (F8), JP1 im Symbol „nicht in Stückliste“, Schriftfeld, Stückliste/Positionsdatei/Gerber. Für H5: 3D-Modell der USB-A-Buchse (EasyEDA) sitzt versetzt; IR-Empfänger schaut nach oben.

## Fertigung (H4, Stand 16.12.2026)
- Schriftfeld ausgefüllt (Rev. 1.0), JP1 nicht in der Stückliste, alle 64 Bauteile mit LCSC-Nummer, davon 58 von JLCPCB bestückt. ERC 0/0, DRC 0 Fehler, `validate_for_manufacturing` READY. Schaltplan und Platine stimmen bei Bauteilen und Netzen überein (Probelauf `update_pcb_from_schematic`: nichts zu ändern); Textfelder weichen ab, für die Fertigung ohne Bedeutung.
- Geprüft gegen die JLCPCB-Grenzen: kleinster Restring 0,2 mm (J1), Schlitze 0,6 mm, NPTH 0,65/2,7 mm, Vias 0,6/0,3 und 0,8/0,4 mm → eingehalten. Bauteilnamen mit 0,8 mm Höhe und 0,12 mm Strich liegen unter der Empfehlung und werden eventuell unscharf; Titel und Adresse (1,5/1,2 mm) sind in Ordnung.
- Export: `export_manufacturing_package` mit `jlcpcb-cpl.json` (Drehkorrekturen), Spalten Comment/Designator/Footprint/JLCPCB Part #/Quantity, Gerber mit F.Paste/B.Paste. Positionsdatei braucht den offenen PCB-Editor.
- Drehkorrekturen berechnet aus KiCad- gegen EasyEDA-Pinlage: SOT-23 +180°, SOT-23-5/-6 +270°, Leisten +270°, liegende IR-LEDs +180° (EasyEDA: Pad 1 = Anode, KiCad: Pad 1 = Kathode, sonst verpolt). J1 ohne Korrektur (180°): Konnects eingebaute Regel (0°) war falsch, `jlcpcb-cpl.json` setzt sie außer Kraft. **In der JLCPCB-Vorschau vom Nutzer bestätigt am 16.12.2026** (alle übrigen Bauteile richtig).
- Offen: JLCPCB nennt 2,5 mm Mindestabstand Bauteilkörper–Kante; J1, J5–J7 sitzen gewollt an bzw. über der Hinterkante → bei der Bestellung anmerken.
- Paket für die Bestellung in `fertigung/`: `gerber-remotehub-traeger.zip`, `BOM-remotehub-traeger.csv` (37 Positionen), `CPL-remotehub-traeger.csv` (58 Bauteile). D3–D8 sind nach dem Export aus BOM und CPL entfernt; ein neuer Export enthält sie wieder, solange sie im Schaltplan nicht als „nicht bestücken“ markiert sind. Nach jeder Änderung an Schaltplan oder Platine neu erzeugen.
- Bestellnotiz: "J1, J5, J6 and J7 are intentionally placed at / over the rear board edge. D3-D8 are intentionally not assembled (hand soldered by customer)."
- D3–D8 selbst löten: D3, D4 = TSAL6100, D5–D8 = TSAL6200. Eckiges Pad 1 = Kathode (kurzes Bein, abgeflachte Seite).
