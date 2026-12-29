using MudBlazor;

namespace RemoteHub.Web.Components;

/// <summary>Bilder und Namen zu den Symbolen der Szenen (<see cref="RemoteHub.Contracts.SceneIcons"/>).</summary>
public static class SceneIcon
{
    public static string For(string? icon) => icon switch
    {
        "movie" => Icons.Material.Filled.Movie,
        "music" => Icons.Material.Filled.MusicNote,
        "radio" => Icons.Material.Filled.Radio,
        "game" => Icons.Material.Filled.SportsEsports,
        "media" => Icons.Material.Filled.PlayCircle,
        "power" => Icons.Material.Filled.PowerSettingsNew,
        _ => Icons.Material.Filled.Tv,
    };

    public static string Label(string icon) => icon switch
    {
        "movie" => "Film",
        "music" => "Musik",
        "radio" => "Radio",
        "game" => "Spiel",
        "media" => "Medien",
        "power" => "Ein/Aus",
        _ => "Fernsehen",
    };
}
