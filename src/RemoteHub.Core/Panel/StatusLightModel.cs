using RemoteHub.Contracts;
using RemoteHub.Core.Devices;

namespace RemoteHub.Core.Panel;

/// <summary>Was ein Druck auf den Taster auslöst.</summary>
public enum ButtonAction
{
    None,
    /// <summary>Kürzer als <see cref="PanelOptions.ShortPress"/>: Bluetooth-Tastatur koppeln.</summary>
    Short,
    /// <summary>Mindestens <see cref="PanelOptions.LongPress"/>: Pi neu starten.</summary>
    Long,
}

/// <summary>Farbe jetzt, angezeigter Zustand und wann sich die Farbe frühestens ändert (null: erst beim nächsten Ereignis).</summary>
public readonly record struct LedState(LedColor Color, string State, TimeSpan? Next);

/// <summary>
/// Was die Status-LED zeigt, ohne Zeitgeber und ohne Hardware: Jeder Aufruf bekommt die Zeit (monoton, z. B. seit
/// dem Start), <see cref="Evaluate"/> liefert die Farbe und den Zeitpunkt der nächsten Änderung.
/// Nicht threadsicher, <see cref="StatusLight"/> ruft es unter einer Sperre auf.
/// </summary>
/// <remarks>
/// Zustände, die höchste Stufe gewinnt: Taster lang gehalten (gelb), kein Netzwerk (rot), Koppeln (blau blinkend),
/// Start (weiß blinkend), Szene läuft (grün blinkend), bereit (aus). Darüber liegen kurze Meldungen: bereit (2 s grün),
/// Szene fertig (1 s grün), gekoppelt (2 s blau), Fehler (3 × rot), Befehl gesendet (magenta Blitz). Nur das Gelb
/// des Tasters verdecken sie nicht: Man muss sehen, wann man loslassen kann.
/// </remarks>
public sealed class StatusLightModel(PanelOptions options)
{
    /// <summary>Volle Periode (an + aus).</summary>
    public static readonly TimeSpan SlowBlink = TimeSpan.FromSeconds(1);

    public static readonly TimeSpan FastBlink = TimeSpan.FromMilliseconds(500);

    public static readonly TimeSpan ReadyDuration = TimeSpan.FromSeconds(2);

    public static readonly TimeSpan SceneDoneDuration = TimeSpan.FromSeconds(1);

    public static readonly TimeSpan PairedDuration = TimeSpan.FromSeconds(2);

    public static readonly TimeSpan SentDuration = TimeSpan.FromMilliseconds(80);

    /// <summary>Dauer eines Abschnitts beim Fehlerblinken (an, aus, an, aus, an, aus).</summary>
    public static readonly TimeSpan ErrorBlink = TimeSpan.FromMilliseconds(150);

    public const int ErrorBlinks = 3;

    private TimeSpan? _startingSince;
    private TimeSpan? _sceneSince;
    private TimeSpan? _pairingSince;
    private int _pairings;
    private TimeSpan? _buttonSince;
    private bool _rebooting;
    private TimeSpan? _networkDownSince;
    private Overlay? _overlay;

    /// <summary>Kurze Meldung über dem Zustand. <paramref name="Blink"/> null: dauerhaft an.</summary>
    private sealed record Overlay(LedColor Color, TimeSpan Start, TimeSpan Duration, TimeSpan? Blink, int Rank);

    public bool IsPairing => _pairings > 0;

    public void Starting(TimeSpan now) => _startingSince ??= now;

    public void Ready(TimeSpan now)
    {
        _startingSince = null;
        Show(new Overlay(LedColor.Green, now, ReadyDuration, null, Rank: 1));
    }

    /// <summary>Stand des Szenenablaufs; der Wechsel von „läuft“ zu „fertig“ zeigt das Ergebnis.</summary>
    public void Scene(bool running, bool hasErrors, TimeSpan now)
    {
        if (running)
        {
            _sceneSince ??= now;
            return;
        }
        if (_sceneSince is null)
        {
            return;
        }
        _sceneSince = null;
        if (hasErrors)
        {
            Error(now);
        }
        else
        {
            Show(new Overlay(LedColor.Green, now, SceneDoneDuration, null, Rank: 1));
        }
    }

    /// <summary>
    /// Befehle und Koppeln an einem Gerät. Während eine Szene läuft, zählt nur ihr Ergebnis: Ihre Befehle blitzen nicht,
    /// und was sie wiederholt, ist noch kein Fehler.
    /// </summary>
    public void Activity(DeviceActivityKind kind, TimeSpan now)
    {
        switch (kind)
        {
            case DeviceActivityKind.CommandSucceeded when _sceneSince is null:
                Show(new Overlay(LedColor.Magenta, now, SentDuration, null, Rank: 0));
                break;
            case DeviceActivityKind.CommandFailed when _sceneSince is null:
                Error(now);
                break;
            case DeviceActivityKind.PairingStarted:
                if (_pairings++ == 0)
                {
                    _pairingSince = now;
                }
                break;
            case DeviceActivityKind.PairingSucceeded:
                EndPairing();
                Show(new Overlay(LedColor.Blue, now, PairedDuration, null, Rank: 1));
                break;
            case DeviceActivityKind.PairingFailed:
                EndPairing();
                Error(now);
                break;
            case DeviceActivityKind.PairingOpen:
                EndPairing();
                break;
        }
    }

    /// <summary>Dreimal rot blinken.</summary>
    public void Error(TimeSpan now) => Show(new Overlay(LedColor.Red, now, ErrorBlink * (2 * ErrorBlinks), ErrorBlink, Rank: 2));

    public void Network(bool available, TimeSpan now)
    {
        if (available)
        {
            _networkDownSince = null;
        }
        else
        {
            _networkDownSince ??= now;
        }
    }

    public void ButtonPressed(TimeSpan now) => _buttonSince ??= now;

    public ButtonAction ButtonReleased(TimeSpan now)
    {
        if (_buttonSince is not { } since)
        {
            return ButtonAction.None;
        }
        _buttonSince = null;
        var held = now - since;
        return held >= options.LongPress ? ButtonAction.Long
            : held < options.ShortPress ? ButtonAction.Short
            : ButtonAction.None;
    }

    /// <summary>Neustart angefordert: gelb bis zum Ende. false, wenn er nicht kam.</summary>
    public void Rebooting(bool rebooting) => _rebooting = rebooting;

    public LedState Evaluate(TimeSpan now)
    {
        TimeSpan? next = null;
        void WakeAt(TimeSpan at)
        {
            var delay = at - now;
            if (delay > TimeSpan.Zero && (next is null || delay < next))
            {
                next = delay;
            }
        }

        // Zustände, die zu einem bekannten Zeitpunkt beginnen, auch wenn bis dahin etwas anderes leuchtet
        if (_buttonSince is { } pressed && now - pressed < options.LongPress)
        {
            WakeAt(pressed + options.LongPress);
        }
        if (_networkDownSince is { } down && now - down < options.NoNetworkDelay)
        {
            WakeAt(down + options.NoNetworkDelay);
        }

        if (_rebooting)
        {
            return new LedState(LedColor.Yellow, "startet neu", next);
        }
        if (_buttonSince is { } held && now - held >= options.LongPress)
        {
            return new LedState(LedColor.Yellow, "Taster gehalten: Loslassen startet neu", next);
        }

        if (_overlay is { } ended && now - ended.Start >= ended.Duration)
        {
            _overlay = null;
        }
        if (_overlay is { } overlay)
        {
            var elapsed = now - overlay.Start;
            WakeAt(overlay.Start + overlay.Duration);
            var overlayColor = overlay.Color;
            if (overlay.Blink is { } blink)
            {
                var segment = elapsed.Ticks / blink.Ticks;
                WakeAt(overlay.Start + TimeSpan.FromTicks(blink.Ticks * (segment + 1)));
                if (segment % 2 == 1)
                {
                    overlayColor = LedColor.Off;
                }
            }
            // Was darunter blinkt, ist bis zum Ende der Meldung egal
            return new LedState(overlayColor, Base(now, _ => { }).State, next);
        }

        var (color, state) = Base(now, WakeAt);
        return new LedState(color, state, next);
    }

    private (LedColor Color, string State) Base(TimeSpan now, Action<TimeSpan> wakeAt)
    {
        if (_networkDownSince is { } down && now - down >= options.NoNetworkDelay)
        {
            return (LedColor.Red, "Fehler: kein Netzwerk");
        }
        if (_pairingSince is { } pairing)
        {
            return (Blink(LedColor.Blue, FastBlink, pairing, now, wakeAt), "koppelt");
        }
        if (_startingSince is { } starting)
        {
            return (Blink(LedColor.White, SlowBlink, starting, now, wakeAt), "startet");
        }
        if (_sceneSince is { } scene)
        {
            return (Blink(LedColor.Green, FastBlink, scene, now, wakeAt), "Szene läuft");
        }
        return (LedColor.Off, "bereit");
    }

    /// <summary>Beginnt mit „an“; die Hälfte der Periode an, die andere aus.</summary>
    private static LedColor Blink(LedColor color, TimeSpan period, TimeSpan since, TimeSpan now, Action<TimeSpan> wakeAt)
    {
        var half = period.Ticks / 2;
        var segment = (now - since).Ticks / half;
        wakeAt(since + TimeSpan.FromTicks(half * (segment + 1)));
        return segment % 2 == 0 ? color : LedColor.Off;
    }

    private void Show(Overlay overlay)
    {
        // Eine laufende wichtigere Meldung bleibt (ein Blitz verdrängt kein Fehlerblinken)
        if (_overlay is { } current && current.Rank > overlay.Rank && overlay.Start - current.Start < current.Duration)
        {
            return;
        }
        _overlay = overlay;
    }

    private void EndPairing()
    {
        if (_pairings > 0 && --_pairings == 0)
        {
            _pairingSince = null;
        }
    }
}
