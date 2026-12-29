# Gehäuse

Gehäuse aus drei Druckteilen, 85,4 × 80,4 × 29 mm: `boden`, `haube`, `ir-fenster`; dazu `abstandshalter` (vier Stück in einer Datei). Je `.stl` und `.3mf` zum Drucken (eine davon genügt), `.step` zum Weiterbearbeiten. Quelle ist `gehaeuse.py`, ein Skript für Autodesk Fusion mit allen Maßen am Anfang. Stand 16.12.2026: am Modell geprüft, noch nicht gedruckt.

## Neu erzeugen

Das Fusion-Dokument muss die Trägerplatine enthalten (STEP-Export und Verschiebung der EasyEDA-Modelle: `../konzept.md`, „Passprüfung“). Das Skript ersetzt die drei Teile und die Platzhalter für NanoPi und Stecker und rechnet auf Kollisionen. Über den Fusion-MCP:

```python
def run(_context: str):
    p = 'C:/git/Altbrot.RemoteHub/hardware/gehaeuse/gehaeuse.py'
    g = {'__name__': 'gehaeuse'}
    exec(compile(open(p, encoding='utf-8').read(), p, 'exec'), g)
    g['run'](_context)
```

Im Browser liegt alles in vier Gruppen zum Ein- und Ausblenden: `1_Traegerplatine`, `2_NanoPi`, `3_Gehaeuse`, `4_Stecker`. Neu importierte Teile sortiert das Skript selbst ein.

Das Skript exportiert die Dateien am Ende selbst. Änderungen von Hand an diesen Teilen in Fusion gehen beim nächsten Lauf verloren.

## Drucken

Alle Teile liegen in den Dateien schon richtig herum. Material PETG (oder ABS/ASA) statt PLA: Der Prozessor sitzt im Spalt neben den Abstandshaltern, PLA wird ab etwa 55–60 °C weich.

- **Haube** mit dem Dach nach oben und Stützen im Inneren, dann bleiben alle Außenflächen sauber.
- **Boden** flach auf das Druckbett.
- **IR-Fenster** aufrecht wie eingebaut, mit Rand (Brim).
- **Abstandshalter** stehend, mit Rand (Brim), der danach ganz abmuss: Sie dürfen außen höchstens 4,5 mm haben, direkt daneben sitzen die Buchsenleisten. Wandstärke 0,85 mm, also zwei Bahnen mit der 0,4-mm-Düse.
- Spiel zwischen den Teilen: 0,15 mm (`LUFT`).

## Material des IR-Fensters

Noch offen. Schwarz ist nicht gleich IR-durchlässig: Ruß im Filament schluckt Infrarot. Deshalb das Fenster aus mehreren Materialien drucken (z. B. transparentes oder dunkel durchscheinendes PETG) und vergleichen:

1. Grob: Fernbedienung durch das Fenster auf eine Handykamera richten (die Frontkamera filtert Infrarot oft weniger) und mit und ohne Fenster vergleichen.
2. Genau: mit dem fertigen Hub die Reichweite messen (Ziel 7 m) und einen Code anlernen.

Das Fenster lässt sich ohne Werkzeug tauschen, sobald die Haube ab ist.

## Teile zum Verschrauben

| Teil | Anzahl | Wofür |
|---|---|---|
| Zylinderkopfschraube M2,5 × 25 | 4 | H1–H4 |
| Zylinderkopfschraube M2,5 × 10 | 2 | H5, H6 |
| Gewindeeinsatz M2,5, außen 3,5 mm, höchstens 5 mm lang | 4 | Säulen der Haube; Lochmaß `EINSATZ` an den eigenen Einsatz anpassen |
| Mutter M2,5 | 2 | auf dem NanoPi bei H3 und H4 |
| Abstandshalter 11 mm (`abstandshalter`, gedruckt) | 4 | zwischen Trägerplatine und NanoPi |
| Gummifuß Ø 10 | 4 | Vertiefungen im Boden |
| Lichtleiter Ø 3, ca. 17 mm (klarer Acrylstab) | 1 | Status-LED |

## Zusammenbauen

1. Gewindeeinsätze in die vier Säulen der Haube einschmelzen, Lichtleiter von oben einkleben.
2. Trägerplatine in den Boden legen, Abstandshalter auf H1–H4, NanoPi aufstecken.
3. Bei H3 und H4 von unten verschrauben, Mutter auf den NanoPi. Damit hält die Elektronik auch ohne Haube.
4. Antenne in die Haken an der linken Wand der Haube legen, Kabel zum Anschluss des NanoPi führen.
5. IR-Fenster von vorn unten entlang der Schräge in die Haube schieben.
6. Haube gerade aufsetzen, von unten verschrauben: H1 und H2 lang, H5 und H6 kurz.

Der Taster ist durch das Loch im Dach mit einer Büroklammer erreichbar, die serielle Konsole (Micro-USB) rechts.
