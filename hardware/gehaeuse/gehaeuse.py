"""Gehäuse des RemoteHub für Autodesk Fusion.

Erzeugt im offenen Dokument die Komponenten Gehaeuse_Boden, Gehaeuse_Haube und IR-Fenster neu (frühere werden
gelöscht) und rechnet danach auf Kollisionen. Maße in mm, Nullpunkt vordere linke Ecke der Trägerplatine, X nach rechts,
Y nach hinten, Z = 0 an der Unterseite der Platine. Das Dokument enthält die Platine (STEP-Export, hardware/konzept.md).

Aufbau: Die Platine liegt auf den Stützen des Bodens, die Haube kommt von oben darüber. Das IR-Fenster schiebt sich von
vorn unten entlang der Schräge in die Haube: oben greift es hinter die Haube, unten mit einer Zunge hinter den Rand des
Bodens. So hält es ohne Kleber und lässt sich tauschen. Verschraubt wird von unten: H5/H6 in die Säulen der Haube, H1/H2 durch Platine,
Abstandshalter und NanoPi in die Haube, H3/H4 mit Mutter auf dem NanoPi.
"""
import math
import os

import adsk.core
import adsk.fusion

# --- Maße -------------------------------------------------------------------------------------------------------------
PX, PY, FASE = 80.0, 75.0, 12.0     # Trägerplatine mit Fasen vorn
POBEN = 1.51                        # Oberseite der Platine
SPALT, WAND = 0.7, 2.0              # Luft um die Platine, Wandstärke
BODEN_AUSSEN, BODEN_INNEN = -6.0, -4.0
DACH_INNEN, DACH_AUSSEN = 21.0, 23.0
KNICK = 10.5                        # Höhe, ab der die Front 45° schräg wird (außen)
R_STUMPF, R_KANTE = 8.0, 3.5        # Rundung außen: stumpfe Kanten (vorn), rechtwinklige Kanten (hinten, oben)
FENSTER_OBEN, FENSTER_RAND = 15.5, 2.0   # darüber kommt der Lichtleiter durch die Schräge
FRONT_ENDE = 22.0                   # bis hier reicht das Fenster nach hinten, dahinter greift die Feder des Bodens
FALZ = 1.5                          # Überlappung des Fensters mit Haube und Boden (je halbe Wandstärke)
LUFT = 0.15                         # Spiel zwischen gedruckten Teilen
LOCH = 2.8                          # Durchgang M2,5
ABSTAND = (4.4, 2.7, 11.0)          # Abstandshalter: außen (höchstens 4,5, daneben sitzen die Leisten), innen, Höhe
KOPF = (5.2, 1.6)                   # Senkung für Zylinderkopf M2,5: Durchmesser, Tiefe
EINSATZ = 3.3                       # Loch für Gewindeeinsatz M2,5 (an den eigenen Einsatz anpassen)

BOHRUNG = {'H1': (75.72, 54.68), 'H2': (75.72, 19.27), 'H3': (40.29, 54.71), 'H4': (40.29, 19.30),
           'H5': (4.0, 58.0), 'H6': (4.0, 17.0)}
USB_C = (10.0, 3.1, 13.0, 7.2)      # Mitte X, Mitte Z, Breite, Höhe: der Stecker taucht in die Öffnung ein
KLINKE = (33.0, 4.02, 10.6)         # Mitte X, Mitte Z, Durchmesser
USB_A = (48.5, 70.5)                # Mitte X; die Buchsen ragen in die Rückwand
USB_A_BREITE, USB_A_OBEN = 16.4, 9.8
MICRO_USB = (47.2, 15.5, 12.0, 8.4)  # rechte Seite: Mitte Y, Mitte Z, Breite, Höhe
TASTER = (6.0, 27.0)
STATUS_LED = (55.0, 6.0)
NANOPI_UNTEN = POBEN + 8.5 + 2.54
# Gruppen im Browser zum Ein- und Ausblenden; was nicht genannt ist (STEP-Import), gehört zur Trägerplatine
GRUPPEN = {'1_Traegerplatine': (), '2_NanoPi': ('NanoPi_Platzhalter', 'Abstandshalter'),
           '3_Gehaeuse': ('Gehaeuse_Boden', 'Gehaeuse_Haube', 'IR-Fenster'), '4_Stecker': ('Stecker_Platzhalter',)}
ALT = ('Gehaeuse_Boden', 'Gehaeuse_Haube', 'IR-Fenster', 'NanoPi_Platzhalter', 'Stecker_Platzhalter', 'Abstandshalter')
# Druckteile: Komponente → Dateiname, Farbe in Fusion
DRUCK = {'Gehaeuse_Boden': ('boden', 'Kunststoff - matt (Schwarz)'), 'Gehaeuse_Haube': ('haube', 'Kunststoff - matt (Grau)'),
         'IR-Fenster': ('ir-fenster', 'Kunststoff - glänzend (Schwarz)'),
         'Abstandshalter': ('abstandshalter', 'Kunststoff - matt (Weiß)')}

P, V = adsk.core.Point3D.create, adsk.core.Vector3D.create
UNION = adsk.fusion.BooleanTypes.UnionBooleanType
MINUS = adsk.fusion.BooleanTypes.DifferenceBooleanType
SCHNITT = adsk.fusion.BooleanTypes.IntersectionBooleanType
DA = SPALT + WAND
tb = None
root = None


# --- Hilfen -----------------------------------------------------------------------------------------------------------
def box(x0, x1, y0, y1, z0, z1):
    mitte = P((x0 + x1) / 20, (y0 + y1) / 20, (z0 + z1) / 20)
    return tb.createBox(adsk.core.OrientedBoundingBox3D.create(
        mitte, V(1, 0, 0), V(0, 1, 0), (x1 - x0) / 10, (y1 - y0) / 10, (z1 - z0) / 10))


def zyl(a, b, d):
    return tb.createCylinderOrCone(P(*[v / 10 for v in a]), d / 20, P(*[v / 10 for v in b]), d / 20)


def op(a, b, art):
    if not tb.booleanOperation(a, b, art):
        raise RuntimeError('Boolesche Operation fehlgeschlagen')
    return a


def langloch(achse, u, z, breite, hoehe, r, v0, v1):
    """Quader mit runden Ecken quer durch eine Wand; achse 'y' (hinten, u = X) oder 'x' (rechts, u = Y)."""
    def quader(du, dz):
        if achse == 'y':
            return box(u - du, u + du, v0, v1, z - dz, z + dz)
        return box(v0, v1, u - du, u + du, z - dz, z + dz)
    k = op(quader(breite / 2 - r, hoehe / 2), quader(breite / 2, hoehe / 2 - r), UNION)
    for su in (-1, 1):
        for sz in (-1, 1):
            a, b = u + su * (breite / 2 - r), z + sz * (hoehe / 2 - r)
            p, q = ((a, v0, b), (a, v1, b)) if achse == 'y' else ((v0, a, b), (v1, a, b))
            op(k, zyl(p, q, 2 * r), UNION)
    return k


def behalte(koerper, n, k):
    """Schneidet alles mit n·p < k weg."""
    laenge = math.sqrt(sum(v * v for v in n))
    u, k, gross = [v / laenge for v in n], k / laenge, 400.0
    start = (40, 40, 10)
    s = sum(a * b for a, b in zip(start, u))
    mitte = [a - (s - k) * b - b * gross / 2 for a, b in zip(start, u)]
    h = (0, 0, 1) if abs(u[2]) < 0.9 else (1, 0, 0)
    w = (u[1] * h[2] - u[2] * h[1], u[2] * h[0] - u[0] * h[2], u[0] * h[1] - u[1] * h[0])
    wl = math.sqrt(sum(v * v for v in w))
    op(koerper, tb.createBox(adsk.core.OrientedBoundingBox3D.create(
        P(*[v / 10 for v in mitte]), V(*u), V(*[v / wl for v in w]), gross / 10, gross / 10, gross / 10)), MINUS)


def normale(flaeche):
    return flaeche.evaluator.getNormalAtPoint(flaeche.pointOnFace)[1]


def huelle(d, z0, z1, schraeg, fase_unten=0.0):
    """Umriss der Platine, um d nach außen versetzt, mit Rundungen. schraeg: mit 45°-Front und runder Oberkante."""
    k = box(-d, PX + d, -d, PY + d, z0, z1)
    c = FASE - d * math.sqrt(2)
    behalte(k, (1, 1, 0), c)
    behalte(k, (-1, 1, 0), c - PX)
    if schraeg:
        knick = KNICK - (DA - d) * (math.sqrt(2) - 1)
        behalte(k, (0, 1, -1), -d - knick)
        behalte(k, (1, 1, -1), c - knick)
        behalte(k, (-1, 1, -1), c - PX - knick)
    # Temporäre Körper lassen sich nicht verrunden, deshalb kurz als Werkstück ins Dokument
    werk = root.occurrences.addNewComponent(adsk.core.Matrix3D.create())
    komp = werk.component
    basis = komp.features.baseFeatures.add()
    basis.startEdit()
    komp.bRepBodies.add(k, basis)
    basis.finishEdit()
    stumpf, kante = adsk.core.ObjectCollection.create(), adsk.core.ObjectCollection.create()
    for e in komp.bRepBodies.item(0).edges:
        a, b = [normale(f) for f in e.faces]
        if min(a.z, b.z) < -0.9 or (not schraeg and max(a.z, b.z) > 0.9):
            continue
        (kante if abs(a.dotProduct(b)) < 0.05 else stumpf).add(e)
    ein = komp.features.filletFeatures.createInput()
    for kanten, r in ((stumpf, R_STUMPF), (kante, R_KANTE)):
        ein.edgeSetInputs.addConstantRadiusEdgeSet(
            kanten, adsk.core.ValueInput.createByReal((r - (DA - d)) / 10), False)
    komp.features.filletFeatures.add(ein)
    if fase_unten:
        unten = adsk.core.ObjectCollection.create()
        for f in komp.bRepBodies.item(0).faces:
            if f.geometry.surfaceType == adsk.core.SurfaceTypes.PlaneSurfaceType and normale(f).z < -0.9:
                for e in f.edges:
                    unten.add(e)
        f_ein = komp.features.chamferFeatures.createInput2()
        f_ein.chamferEdgeSets.addEqualDistanceChamferEdgeSet(
            unten, adsk.core.ValueInput.createByReal(fase_unten / 10), False)
        komp.features.chamferFeatures.add(f_ein)
    fertig = tb.copy(komp.bRepBodies.item(0))
    werk.deleteMe()
    return fertig


def gruppe_von(name):
    return next((g for g, teile in GRUPPEN.items() if name.startswith(teile)), '1_Traegerplatine')


def alte_loeschen():
    """Vor dem Gruppieren: Löscht man ein in eine Gruppe verschobenes Teil, taucht es außerhalb wieder auf."""
    for _ in range(5):
        orte = [root] + [o.component for o in root.occurrences if o.component.name in GRUPPEN]
        alte = [o for ort in orte for o in ort.occurrences if o.component.name.startswith(ALT)]
        if not alte:
            return
        for occ in alte:
            occ.deleteMe()
    raise RuntimeError('Alte Teile ließen sich nicht löschen')


def gruppieren():
    """Legt die Gruppen an und verschiebt hinein, was noch lose im Dokument liegt."""
    da = {o.component.name: o for o in root.occurrences if o.component.name in GRUPPEN}
    for name in GRUPPEN:
        if name not in da:
            da[name] = root.occurrences.addNewComponent(adsk.core.Matrix3D.create())
            da[name].component.name = name
    for occ in [o for o in root.occurrences if o.component.name not in GRUPPEN]:
        occ.moveToComponent(da[gruppe_von(occ.component.name)])
    return da


def komponente(name, koerper):
    ziel = next(o for o in root.occurrences if o.component.name == gruppe_von(name))
    occ = ziel.component.occurrences.addNewComponent(adsk.core.Matrix3D.create())
    occ.component.name = name
    basis = occ.component.features.baseFeatures.add()
    basis.startEdit()
    for n, k in koerper:
        occ.component.bRepBodies.add(k, basis).name = n
    basis.finishEdit()
    return occ


# --- Teile ------------------------------------------------------------------------------------------------------------
def oeffnungen():
    """Hinten und rechts, durch beide Gehäuseteile. USB-A nur für die Haube, siehe dort."""
    x, z, b, h = USB_C
    y, zm, bm, hm = MICRO_USB
    return [langloch('y', x, z, b, h, 2.2, PY - 0.1, PY + 9),
            zyl((KLINKE[0], PY + 0.1, KLINKE[1]), (KLINKE[0], PY + 9, KLINKE[1]), KLINKE[2]),
            langloch('x', y, zm, bm, hm, 2.5, PX - 1.0, PX + 9)]


def boden():
    k = huelle(DA, BODEN_AUSSEN, 0, False, fase_unten=1.0)
    op(k, huelle(SPALT, BODEN_INNEN, 5, False), MINUS)
    # Feder innen am Rand, vorn nicht (dort steht das Fenster)
    feder = op(huelle(SPALT + 0.9, -1, 1.2, False), huelle(SPALT, -2, 5, False), MINUS)
    op(feder, box(-9, PX + 9, -9, FRONT_ENDE + LUFT, -9, 9), MINUS)
    op(k, feder, UNION)
    # Vorn innen Platz für die Zunge des Fensters
    zunge = op(huelle(SPALT + WAND / 2, -FALZ - LUFT, 1, False), huelle(SPALT, -9, 5, False), MINUS)
    op(k, op(zunge, box(FENSTER_RAND - LUFT, PX - FENSTER_RAND + LUFT, -9, FRONT_ENDE, -9, 9), SCHNITT), MINUS)
    # Unter den USB-A-Buchsen schließt der Boden den Spalt
    for x in USB_A:
        steg = box(x - USB_A_BREITE / 2 + LUFT, x + USB_A_BREITE / 2 - LUFT, PY + SPALT, PY + DA, -1, 1.3)
        op(k, steg, UNION)
    for n, (x, y) in BOHRUNG.items():
        # H1 bis H4: neben den Lötstellen der Leisten ist nur wenig Platz
        op(k, zyl((x, y, BODEN_INNEN - 0.5), (x, y, 0), 7.0 if n in ('H5', 'H6') else 4.6), UNION)
    for x, y in BOHRUNG.values():
        op(k, zyl((x, y, BODEN_AUSSEN - 1), (x, y, 1), LOCH), MINUS)
        op(k, zyl((x, y, BODEN_AUSSEN - 1), (x, y, BODEN_AUSSEN + KOPF[1]), KOPF[0]), MINUS)
    for x, y in ((14, 8), (66, 8), (14, 67), (66, 67)):
        op(k, zyl((x, y, BODEN_AUSSEN - 1), (x, y, BODEN_AUSSEN + 1), 10.4), MINUS)   # Gummifüße Ø 10
    for o in oeffnungen():
        op(k, o, MINUS)
    return k


def haube_und_fenster():
    aussen = huelle(DA, 0, DACH_AUSSEN, True)
    mitte = huelle(SPALT + WAND / 2, -1, DACH_AUSSEN - WAND / 2, True)
    innen = huelle(SPALT, -2, DACH_INNEN, True)

    def schale(a, b, x_plus, z_plus):
        bereich = box(FENSTER_RAND - x_plus, PX - FENSTER_RAND + x_plus, -9, FRONT_ENDE, -3, FENSTER_OBEN + z_plus)
        return op(op(tb.copy(a), b, MINUS), bereich, SCHNITT)

    k = op(tb.copy(aussen), innen, MINUS)
    # Außen seitlich breiter (liegt auf der Haube auf), innen oben höher (greift hinter die Haube)
    platz = (schale(aussen, mitte, FALZ, 0), schale(mitte, innen, 0, FALZ))
    f = op(schale(aussen, mitte, FALZ - LUFT, -LUFT), schale(mitte, innen, -LUFT, FALZ - LUFT), UNION)
    op(f, box(-9, PX + 9, -9, 40, -9, 0.1), MINUS)
    zunge = op(huelle(SPALT + WAND / 2 - LUFT, -FALZ, 0.6, False), huelle(SPALT, -9, 5, False), MINUS)
    op(f, op(zunge, box(FENSTER_RAND + LUFT, PX - FENSTER_RAND - LUFT, -9, FRONT_ENDE, -9, 9), SCHNITT), UNION)

    # Nut für die Feder des Bodens
    nut = op(huelle(SPALT + 0.9 + LUFT, -1, 1.2 + LUFT, False), box(-9, PX + 9, -9, FRONT_ENDE, -9, 9), MINUS)
    op(k, nut, MINUS)

    raum = huelle(SPALT + 0.5, -1, DACH_INNEN + 0.5, True)

    def anbau(teil):
        op(k, op(teil, raum, SCHNITT), UNION)

    # Säulen: H5/H6 bis auf die Platine, H1/H2 nur bis über die Bauteile des NanoPi
    for n in ('H5', 'H6'):
        x, y = BOHRUNG[n]
        s = op(zyl((x, y, POBEN + 0.1), (x, y, 30), 7.5), box(-3, x, y - 1.5, y + 1.5, 2, 30), UNION)
        op(s, box(-3, 0.3, y - 5, y + 5, 0, 2), MINUS)
        anbau(s)
    for n in ('H1', 'H2'):
        x, y = BOHRUNG[n]
        unten = NANOPI_UNTEN + 1.6 + 0.3    # schmal, daneben sitzen Micro-USB, Kamerastecker und Lötstellen
        anbau(op(zyl((x, y, unten), (x, y, 30), 5.6), zyl((x, y, unten + 3.2), (x, y, 30), 7.5), UNION))
    # Taster: Führung für eine Büroklammer
    anbau(zyl((*TASTER, 4.4), (*TASTER, 30), 5.0))
    # Haken für die Antenne an der linken Wand
    for y in (36, 48):
        anbau(op(box(-3, 3.2, y - 2, y + 2, 12, 13.2), box(2.0, 3.2, y - 2, y + 2, 13, 16), UNION))

    # Lichtleiter Ø 3 über der Status-LED
    anbau(zyl((*STATUS_LED, FENSTER_OBEN + FALZ + 0.3), (*STATUS_LED, 30), 5.5))
    for s in platz:       # erst jetzt, sonst wachsen Säulen und Rippen in das Fenster
        op(k, s, MINUS)
    for n in ('H5', 'H6'):
        op(k, zyl((*BOHRUNG[n], 0), (*BOHRUNG[n], 10), EINSATZ), MINUS)
    for n in ('H1', 'H2'):
        # Schraube M2,5 × 25 endet bei Z 20,6; über H2 ist die Schräge nahe
        op(k, zyl((*BOHRUNG[n], 14), (*BOHRUNG[n], 21.0), EINSATZ), MINUS)
    op(k, zyl((*TASTER, 0), (*TASTER, 40), 2.2), MINUS)
    op(k, zyl((*STATUS_LED, 0), (*STATUS_LED, 40), 3.1), MINUS)

    for o in oeffnungen():
        op(k, o, MINUS)
    for x in USB_A:
        # Nach unten offen: Die Buchsen ragen in die Wand, die Haube kommt von oben
        o = langloch('y', x, USB_A_OBEN - 4, USB_A_BREITE, 8, 1.5, PY + 0.1, PY + 9)
        op(o, box(x - USB_A_BREITE / 2, x + USB_A_BREITE / 2, PY + 0.1, PY + 9, -2, 4), UNION)
        op(k, o, MINUS)

    # Lüftung: rechts in den Spalt unter dem NanoPi (dort sitzt der Prozessor), hinaus durch das Dach
    for i in range(6):
        op(k, langloch('x', 22 + 4 * i, 7.0, 2.0, 7.5, 0.95, PX + 0.1, PX + 9), MINUS)
    for i in range(7):
        y = 42 + 4 * i
        s = box(35, 69, y - 0.9, y + 0.9, 18, 30)
        for x in (35, 69):
            op(s, zyl((x, y, 18), (x, y, 30), 1.8), UNION)
        op(k, s, MINUS)
    return k, f


def abstandshalter():
    d, loch, h = ABSTAND
    return [(n, op(zyl((*BOHRUNG[n], POBEN), (*BOHRUNG[n], POBEN + h), d),
                   zyl((*BOHRUNG[n], 0), (*BOHRUNG[n], 20), loch), MINUS)) for n in ('H1', 'H2', 'H3', 'H4')]


def nanopi():
    """Platzhalter nach NanoPi_NEO_Air-V1.1-1708.dxf; Höhen angenommen. Um 180° gedreht: X = 78 − x, Y = 57 − y."""
    u, o = NANOPI_UNTEN, NANOPI_UNTEN + 1.6

    def teil(x0, x1, y0, y1, z0, z1):
        return box(78 - x1, 78 - x0, 57 - y1, 57 - y0, z0, z1)
    platine = teil(0, 40, 0, 40, u, o)
    return [('Platine', platine),
            ('Micro-USB', teil(-0.89, 5.2, 5.9, 13.7, o, o + 2.8)),
            ('Kamerastecker', teil(0, 6.9, 18.0, 34.4, o, o + 2.5)),
            ('SD-Schacht', teil(25.0, 40.0, 19.3, 34.6, o, o + 1.6)),
            ('AP6212', teil(22.9, 36.0, 5.4, 18.2, o, o + 1.7)),
            ('Antennenstecker', teil(36.8, 40.0, 6.9, 10.0, o, o + 2.5)),
            ('H3_unten', teil(9.0, 23.0, 18.6, 32.6, u - 1.4, u))]


def stecker():
    """Dongles: Breite 18 mm gemessen, Höhe angenommen. USB-C: größte Umspritzung laut Spezifikation 12,35 × 6,5."""
    aussen = PY + DA
    return [(f'Dongle_{x:.0f}', box(x - 9, x + 9, aussen, aussen + 25, 0.9, 9.9)) for x in USB_A] + [
        ('USB-C-Stecker', langloch('y', USB_C[0], USB_C[1], 12.35, 6.5, 2.0, PY, PY + 25)),
        ('Klinkenstecker', zyl((KLINKE[0], PY + 0.3, KLINKE[1]), (KLINKE[0], PY + 25, KLINKE[1]), 10.0)),
        ('Micro-USB-Stecker', langloch('x', MICRO_USB[0], MICRO_USB[1], 11.0, 7.5, 2.0, PX - 0.9, PX + 25))]


def pruefen():
    """Schnittmengen selbst rechnen: analyzeInterference hat am 16.12.2026 eine Überschneidung übersehen."""
    def teil(occ):
        pfad = occ.fullPathName.split('+')       # Gruppe + Bauteil + …
        return pfad[1] if len(pfad) > 1 else pfad[0]
    alle = [(teil(o), b.name, tb.copy(b)) for o in root.allOccurrences for b in o.bRepBodies]
    neu, paare, funde = ('Gehaeuse', 'IR-Fenster', 'NanoPi', 'Stecker', 'Abstandshalter'), 0, 0
    for i, (ka, na, a) in enumerate(alle):
        for kb, nb, b in alle[i + 1:]:
            if ka == kb or not (ka.startswith(neu) or kb.startswith(neu)) \
                    or not a.boundingBox.intersects(b.boundingBox):
                continue
            paare += 1
            x = tb.copy(a)
            if tb.booleanOperation(x, b, SCHNITT) and x.faces.count and x.volume * 1000 > 0.01:
                g, funde = x.boundingBox, funde + 1
                print('KOLLISION', ka, na, '<->', kb, nb, round(x.volume * 1000, 2), 'mm³',
                      [round(v * 10, 1) for v in (g.minPoint.x, g.maxPoint.x, g.minPoint.y, g.maxPoint.y,
                                                  g.minPoint.z, g.maxPoint.z)])
    print('Geprüfte Paare:', paare, 'Kollisionen:', funde)


def exportieren():
    """STL, 3MF und STEP neben dieses Skript; färbt die Teile in Fusion."""
    app = adsk.core.Application.get()
    design = adsk.fusion.Design.cast(app.activeProduct)
    farben = app.materialLibraries.itemByName('Fusion-Darstellungsbibliothek')
    ordner = os.path.dirname(exportieren.__code__.co_filename)
    ex = design.exportManager
    for occ in design.rootComponent.allOccurrences:
        komp = occ.component
        if komp.name not in DRUCK:
            continue
        datei, farbe = DRUCK[komp.name]
        if farben:
            a = design.appearances.itemByName(farbe) \
                or design.appearances.addByCopy(farben.appearances.itemByName(farbe), farbe)
            for k in komp.bRepBodies:
                k.appearance = a
        for endung, mache in (('stl', ex.createSTLExportOptions), ('3mf', ex.createC3MFExportOptions)):
            e = mache(komp, os.path.join(ordner, f'{datei}.{endung}'))
            e.meshRefinement = adsk.fusion.MeshRefinementSettings.MeshRefinementHigh
            e.sendToPrintUtility = False
            if endung == 'stl':
                e.isBinaryFormat = True
                e.unitType = adsk.fusion.DistanceUnits.MillimeterDistanceUnits
            if not ex.execute(e):
                raise RuntimeError(f'Export fehlgeschlagen: {datei}.{endung}')
        ex.execute(ex.createSTEPExportOptions(os.path.join(ordner, f'{datei}.step'), komp))


def run(_context: str):
    global tb, root
    app = adsk.core.Application.get()
    root = adsk.fusion.Design.cast(app.activeProduct).rootComponent
    tb = adsk.fusion.TemporaryBRepManager.get()
    b = boden()
    h, f = haube_und_fenster()
    alte_loeschen()
    gruppieren()
    komponente('NanoPi_Platzhalter', nanopi())
    komponente('Abstandshalter', abstandshalter())
    komponente('Stecker_Platzhalter', stecker())
    for name, k in (('Gehaeuse_Boden', b), ('Gehaeuse_Haube', h), ('IR-Fenster', f)):
        occ = komponente(name, [(name, k)])
        q = occ.component.bRepBodies.item(0)
        g = q.boundingBox
        print(name, 'Teile', q.lumps.count, 'Volumen', round(q.volume, 1), 'cm³', [round(v * 10, 2) for v in (
            g.minPoint.x, g.maxPoint.x, g.minPoint.y, g.maxPoint.y, g.minPoint.z, g.maxPoint.z)])
    pruefen()
    exportieren()
