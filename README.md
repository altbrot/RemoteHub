# RemoteHub

Lokaler Ersatz für den Logitech Harmony Hub auf einem NanoPi NEO Air: Szenen, Universalfernbedienung und
Weboberfläche. Komplett lokal, ohne Cloud.

## Was er kann

- **Geräte steuern**, bevorzugt über das Netzwerk mit Rückmeldung: LG webOS, Denon/Marantz (Telnet),
  Android TV / Nvidia Shield (Remote-Protokoll v2). Dazu der Pi als Bluetooth-Tastatur (für Tasten, die das
  Android-TV-Protokoll nicht durchlässt) und IR mit angelernten Codes für alles andere.
- **Szenen** (bei Harmony „Aktivitäten“): Zielzustand pro Gerät (an, Eingang, Lautstärke) plus eigene Schritte. Der
  Hub schaltet nur, was abweicht, wartet auf die Rückmeldung der Geräte und schaltet den Rest aus.
- **Fernbedienung:** 2,4-GHz-Fernbedienungen mit USB-Dongle (z. B. Rii mini i25), Tastenbelegung pro Szene,
  Tastatur zum Durchreichen; dazu eine virtuelle Fernbedienung im Browser.
- **Weboberfläche** (Blazor WebAssembly, als App installierbar) zum Einrichten von Geräten, Szenen und
  Fernbedienungen, Anlernen von IR-Codes, Sichern und Laden der Einstellungen und für Updates.
- **MQTT** für FHEM und Home Assistant: Zustände, aktive Szene und Befehle, Discovery für Home Assistant, fertige
  FHEM-Konfiguration zum Kopieren; freie Tasten der Fernbedienung melden Ereignisse (z. B. Licht über FHEM).

Getestet mit LG OLED C1, Denon AVR-X2100W und Nvidia Shield TV (2017).

Geplant: Oberfläche auf Englisch, Anmeldung und REST-API mit API-Keys, Bluetooth-Fernbedienungen, Import aus einem
Harmony Hub. Bis dahin hat die API **keine Anmeldung** und ist im Heimnetz offen.

## Hardware

- NanoPi NEO Air (Allwinner H3, 512 MB RAM, WLAN) mit Armbian
- USB-Bluetooth-Dongle (der Bluetooth-Chip des Boards antwortet unter Armbian nicht)
- Eigene Trägerplatine mit USB-A, IR-Empfänger, sechs IR-Sendedioden, Status-LED und Taster
  (KiCad-Projekt in [`hardware/traegerplatine/`](hardware/traegerplatine/)), Gehäuse zum Drucken in
  [`hardware/gehaeuse/`](hardware/gehaeuse/)

## Installation

Gebaut wird unter Linux oder WSL mit dem .NET 10 SDK, self-contained für `linux-arm`:

```bash
scripts/publish.sh
scripts/deploy.sh <benutzer>@<nanopi> --install
```

Danach läuft der Hub als systemd-Dienst auf Port 80. Updates kommen aus den
[Releases](https://github.com/altbrot/RemoteHub/releases) über **System → Update** in der Oberfläche. Einrichtung
des Pi und Betrieb: [`docs/betrieb.md`](docs/betrieb.md), Armbian-Installation: [`docs/phase0.md`](docs/phase0.md).

## Entwicklung

```bash
dotnet build
dotnet test
dotnet run --project src/RemoteHub.Server   # http://localhost:5077
```

Ohne Hardware laufen Oberfläche und Szenen mit dem Testgerät und einer simulierten Fernbedienung. Konzept,
Entscheidungen und Phasenplan: [`docs/konzept.md`](docs/konzept.md); Releases: [`docs/release.md`](docs/release.md).

## Lizenz

[Apache License 2.0](LICENSE).

Die Protokollbeschreibungen für Android TV (`polo.proto`, `remotemessage.proto`) stammen aus
[androidtvremote2](https://github.com/tronikos/androidtvremote2) (Apache-2.0), die Herkunft steht in den Dateien.
Logitech und Harmony sind Marken von Logitech; dieses Projekt hat mit Logitech nichts zu tun.
