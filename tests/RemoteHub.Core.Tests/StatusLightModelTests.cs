using RemoteHub.Contracts;
using RemoteHub.Core.Devices;
using RemoteHub.Core.Panel;

namespace RemoteHub.Core.Tests;

public sealed class StatusLightModelTests
{
    private readonly StatusLightModel _model = new(new PanelOptions());

    private static TimeSpan Ms(double ms) => TimeSpan.FromMilliseconds(ms);

    private LedColor At(double ms) => _model.Evaluate(Ms(ms)).Color;

    /// <summary>Hub gestartet und bereit, die grüne Bestätigung ist vorbei.</summary>
    private void Idle(double at = 0)
    {
        _model.Starting(Ms(at));
        _model.Ready(Ms(at));
        Assert.Equal(LedColor.Off, At(at + 2000));
    }

    [Fact]
    public void Start_blinkt_weiss_mit_1_Hz()
    {
        _model.Starting(Ms(0));

        var state = _model.Evaluate(Ms(0));
        Assert.Equal(LedColor.White, state.Color);
        Assert.Equal("startet", state.State);
        Assert.Equal(Ms(500), state.Next);
        Assert.Equal(LedColor.Off, At(500));
        Assert.Equal(LedColor.Off, At(999));
        Assert.Equal(LedColor.White, At(1000));
    }

    [Fact]
    public void Bereit_zeigt_2_s_gruen_dann_aus()
    {
        _model.Starting(Ms(0));
        _model.Ready(Ms(3000));

        var state = _model.Evaluate(Ms(3000));
        Assert.Equal(LedColor.Green, state.Color);
        Assert.Equal(Ms(2000), state.Next);
        Assert.Equal(LedColor.Green, At(4999));

        var idle = _model.Evaluate(Ms(5000));
        Assert.Equal(LedColor.Off, idle.Color);
        Assert.Equal("bereit", idle.State);
        Assert.Null(idle.Next);
    }

    [Fact]
    public void Szene_blinkt_gruen_und_meldet_Erfolg_1_s()
    {
        Idle();

        _model.Scene(running: true, hasErrors: false, Ms(10_000));
        Assert.Equal(LedColor.Green, At(10_000));
        Assert.Equal(LedColor.Off, At(10_250));
        Assert.Equal(LedColor.Green, At(10_500));
        Assert.Equal("Szene läuft", _model.Evaluate(Ms(10_500)).State);

        _model.Scene(running: false, hasErrors: false, Ms(12_100));
        Assert.Equal(LedColor.Green, At(12_100));
        Assert.Equal(LedColor.Green, At(13_099));
        Assert.Equal(LedColor.Off, At(13_100));
    }

    [Fact]
    public void Szene_mit_Fehler_blinkt_dreimal_rot()
    {
        Idle();
        _model.Scene(running: true, hasErrors: false, Ms(10_000));

        _model.Scene(running: false, hasErrors: true, Ms(11_000));

        var colors = Enumerable.Range(0, 7).Select(i => At(11_000 + i * 150 + 1)).ToArray();
        Assert.Equal([LedColor.Red, LedColor.Off, LedColor.Red, LedColor.Off, LedColor.Red, LedColor.Off, LedColor.Off], colors);
    }

    [Fact]
    public void Szenenstatus_ohne_laufenden_Ablauf_zeigt_nichts()
    {
        Idle();

        // z. B. die aktive Szene nach einem Neustart
        _model.Scene(running: false, hasErrors: true, Ms(5000));

        Assert.Equal(LedColor.Off, At(5000));
    }

    [Fact]
    public void Befehl_blitzt_magenta()
    {
        Idle();

        _model.Activity(DeviceActivityKind.CommandSucceeded, Ms(5000));

        var state = _model.Evaluate(Ms(5000));
        Assert.Equal(LedColor.Magenta, state.Color);
        Assert.Equal(Ms(80), state.Next);
        Assert.Equal(LedColor.Off, At(5080));
    }

    [Fact]
    public void Befehle_einer_Szene_blitzen_nicht_und_Fehler_zaehlen_erst_am_Ende()
    {
        Idle();
        _model.Scene(running: true, hasErrors: false, Ms(5000));

        _model.Activity(DeviceActivityKind.CommandSucceeded, Ms(5260));
        Assert.Equal(LedColor.Off, At(5260));
        _model.Activity(DeviceActivityKind.CommandFailed, Ms(5600));
        Assert.Equal(LedColor.Green, At(5600));
    }

    [Fact]
    public void Fehlgeschlagener_Befehl_blinkt_rot_und_ein_Blitz_verdraengt_das_nicht()
    {
        Idle();

        _model.Activity(DeviceActivityKind.CommandFailed, Ms(5000));
        _model.Activity(DeviceActivityKind.CommandSucceeded, Ms(5010));

        Assert.Equal(LedColor.Red, At(5010));
        Assert.Equal(LedColor.Off, At(5160));
        Assert.Equal(LedColor.Red, At(5310));
    }

    [Fact]
    public void Koppeln_blinkt_blau_und_meldet_Erfolg_2_s()
    {
        Idle();

        _model.Activity(DeviceActivityKind.PairingStarted, Ms(5000));
        Assert.True(_model.IsPairing);
        Assert.Equal(LedColor.Blue, At(5000));
        Assert.Equal(LedColor.Off, At(5250));
        Assert.Equal("koppelt", _model.Evaluate(Ms(5250)).State);

        _model.Activity(DeviceActivityKind.PairingSucceeded, Ms(30_000));
        Assert.False(_model.IsPairing);
        Assert.Equal(LedColor.Blue, At(30_000));
        Assert.Equal(LedColor.Blue, At(31_999));
        Assert.Equal(LedColor.Off, At(32_000));
    }

    [Fact]
    public void Koppeln_wartet_auf_Code_ohne_Meldung()
    {
        Idle();

        _model.Activity(DeviceActivityKind.PairingStarted, Ms(5000));
        _model.Activity(DeviceActivityKind.PairingOpen, Ms(5300));

        Assert.False(_model.IsPairing);
        Assert.Equal(LedColor.Off, At(5300));
    }

    [Fact]
    public void Koppeln_geht_vor_Start_und_Szene()
    {
        _model.Starting(Ms(0));
        _model.Activity(DeviceActivityKind.PairingStarted, Ms(100));

        Assert.Equal(LedColor.Blue, At(100));
        Assert.Equal("koppelt", _model.Evaluate(Ms(100)).State);
    }

    [Fact]
    public void Kein_Netzwerk_erst_nach_der_Wartezeit_dann_rot_vor_allem_anderen()
    {
        Idle();
        _model.Activity(DeviceActivityKind.PairingStarted, Ms(1000));

        _model.Network(available: false, Ms(2000));
        var before = _model.Evaluate(Ms(2000));
        Assert.Equal(LedColor.Blue, before.Color);
        Assert.Equal(Ms(250), before.Next);

        var state = _model.Evaluate(Ms(12_000));
        Assert.Equal(LedColor.Red, state.Color);
        Assert.Equal("Fehler: kein Netzwerk", state.State);
        Assert.Null(state.Next);

        _model.Network(available: true, Ms(13_000));
        Assert.Equal(LedColor.Blue, At(13_000));
    }

    [Fact]
    public void Wartezeit_fuer_fehlendes_Netzwerk_weckt_auch_ohne_Blinken()
    {
        Idle();

        _model.Network(available: false, Ms(3000));

        Assert.Equal(Ms(10_000), _model.Evaluate(Ms(3000)).Next);
    }

    [Theory]
    [InlineData(200, ButtonAction.Short)]
    [InlineData(999, ButtonAction.Short)]
    [InlineData(1000, ButtonAction.None)]
    [InlineData(4999, ButtonAction.None)]
    [InlineData(5000, ButtonAction.Long)]
    [InlineData(20_000, ButtonAction.Long)]
    public void Taster_kurz_mittel_lang(double heldMs, ButtonAction expected)
    {
        Idle();

        _model.ButtonPressed(Ms(10_000));

        Assert.Equal(expected, _model.ButtonReleased(Ms(10_000 + heldMs)));
    }

    [Fact]
    public void Taster_lang_gehalten_wird_gelb_auch_bei_rotem_Fehler()
    {
        Idle();
        _model.Network(available: false, Ms(0));
        Assert.Equal(LedColor.Red, At(20_000));

        _model.ButtonPressed(Ms(20_000));
        var waiting = _model.Evaluate(Ms(20_000));
        Assert.Equal(LedColor.Red, waiting.Color);
        Assert.Equal(Ms(5000), waiting.Next);

        _model.Activity(DeviceActivityKind.CommandFailed, Ms(25_000));
        var held = _model.Evaluate(Ms(25_000));
        Assert.Equal(LedColor.Yellow, held.Color);
        Assert.StartsWith("Taster gehalten", held.State);

        Assert.Equal(ButtonAction.Long, _model.ButtonReleased(Ms(26_000)));
        _model.Rebooting(true);
        Assert.Equal(LedColor.Yellow, At(26_000));
        Assert.Equal("startet neu", _model.Evaluate(Ms(26_000)).State);
    }

    [Fact]
    public void Loslassen_ohne_Druecken_bewirkt_nichts()
    {
        Idle();

        Assert.Equal(ButtonAction.None, _model.ButtonReleased(Ms(1000)));
    }
}
