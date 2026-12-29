# Releases und Update-Pakete

Ein Release ist ein GitHub Release mit einem signierten Update-Paket für den Pi. Der Hub findet es unter
**System → Update** („Nach Updates suchen“); ohne Internet lässt sich dieselbe Datei dort hochladen.

Gesucht wird im Repo aus `RemoteHub:Update:Repository` (`src/RemoteHub.Server/appsettings.json`, hier
`altbrot/RemoteHub`). Ein Fork trägt dort sein eigenes Repo ein und erzeugt einen eigenen Schlüssel (siehe unten):
Pakete aus fremden Repos sind mit einem anderen Schlüssel signiert und werden abgelehnt.

## Release veröffentlichen

```bash
git tag v0.2.0
git push origin v0.2.0
```

Die Pipeline (`.github/workflows/release.yml`) testet, baut für `linux-arm` (`VERSION=0.2.0 scripts/publish.sh`),
packt und signiert (`scripts/package.sh`) und legt das Release `v0.2.0` mit der Datei
`remotehub-0.2.0-linux-arm.tar` an. Die Änderungen erzeugt GitHub aus den Commits seit dem letzten Tag.
Tags mit Bindestrich (`v0.3.0-rc.1`) werden Vorabversionen; die findet der Hub nicht, sie lassen sich aber hochladen.

Versionen folgen Semantic Versioning. Der Hub installiert nur Versionen, die neuer sind als die laufende
(`1.0.0-rc.1` ist älter als `1.0.0`). Eigene Builds ohne `VERSION` heißen `<Version aus Directory.Build.props>-<Commit>`
und gelten als Vorabversion dieser Version. Deshalb steht in `Directory.Build.props` immer die nächste geplante Version: nach
dem Release `v0.2.0` auf `0.3.0` erhöhen. Sonst gilt ein eigener Build als älter als das installierte Release.

## Paket von Hand bauen

Ohne GitHub, z. B. zum Testen eines Updates auf dem Pi (unter WSL):

```bash
VERSION=0.2.0 scripts/publish.sh
UPDATE_SIGNING_KEY_FILE=/mnt/c/Users/<benutzer>/.remotehub/update-signing-key.pem scripts/package.sh
# → artifacts/release/remotehub-0.2.0-linux-arm.tar, in der Oberfläche unter System → Update hochladen
```

## Aufbau des Pakets

Ein tar mit drei Einträgen in dieser Reihenfolge:

| Eintrag | Inhalt |
|---|---|
| `manifest.json` | `format` (`remotehub-update`), `version`, `rid` (`linux-arm`), `sha256` und `size` von `remotehub.tar.gz`, `created` |
| `manifest.json.sig` | Signatur des Manifests: ECDSA P-256 mit SHA-256, DER (`openssl dgst -sha256 -sign`) |
| `remotehub.tar.gz` | Inhalt von `/opt/remotehub/releases/<version>`: Programm, `release.txt`, `scripts/` (`install.sh`, `update.sh`, Units, öffentlicher Schlüssel) |

Geprüft wird zweimal: im Hub (`UpdatePackage`, bevor er die Installation anbietet) und auf dem Pi als root
(`update.sh`, mit openssl und `sha256sum`), dort an einer Kopie, die der Dienst nicht ändern kann. `update.sh` stammt
aus der laufenden Version, nicht aus dem Paket.

## Schlüssel

- **Öffentlich:** `scripts/pi/system/update-key.pem`, im Programm eingebettet und in jeder Version unter
  `scripts/system/`.
- **Privat:** liegt nicht im Repo. Erzeugt am 29.12.2026 unter `%USERPROFILE%\.remotehub\update-signing-key.pem`.
  In der Pipeline als Secret `UPDATE_SIGNING_KEY` (Inhalt der PEM-Datei, unter Settings → Secrets and variables →
  Actions). Sicher aufbewahren, z. B. im Passwort-Manager: Ohne ihn lassen sich keine Updates mehr signieren, die
  installierten Hubs annehmen.

Neu erzeugen (nur wenn er verloren oder kompromittiert ist):

```bash
openssl genpkey -algorithm EC -pkeyopt ec_paramgen_curve:P-256 -out update-signing-key.pem
openssl pkey -in update-signing-key.pem -pubout -out scripts/pi/system/update-key.pem
```

Ein neuer Schlüssel gilt erst, wenn eine Version mit dem neuen öffentlichen Schlüssel installiert ist. Die muss
noch mit dem alten signiert sein, oder sie wird von Hand installiert (`scripts/deploy.sh … --install`).
