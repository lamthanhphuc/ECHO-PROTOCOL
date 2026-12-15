namespace EchoProtocol.Api.Services;

public static class MatchContentCatalog
{
    public const string SalvageMap = "Salvage_SciFi";
    public static bool IsSalvage(string? map) => string.Equals(map, SalvageMap, StringComparison.Ordinal);
    internal static string? NormalizeMapId(string? mapId) => mapId switch
    {
        "M2-MAP-1" => "SciFi",
        "EXPEDITION-SCENE-A" => "Scene_A",
        "PURGE-SCENE-B" => "Scene_B",
        _ => mapId
    };

    public sealed record Entry(string Map, string Mode, string Monster, string Route);

    public static readonly Entry[] Entries =
    [
        new("SciFi", "EXPEDITION", "STALKER", "DEFAULT_ROUTE"),
        new("Scene_A", "EXPEDITION", "LIZARD", "SCENE_A_AUTHORED"),
        new("Scene_B", "PURGE", "LIZARD", "SCENE_B_AUTHORED")
    ];

    public static readonly string[] Difficulties = ["EASY", "NORMAL", "HARD"];
}
