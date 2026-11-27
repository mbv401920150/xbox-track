using System.Text.Json.Serialization;

namespace XboxTrack.Models;

public class XboxTrackUserData
{
    public int Version { get; set; } = 1;
    public List<string> Categories { get; set; } =
    [
        "Action",
        "Adventure",
        "RPG",
        "FPS",
        "TPS",
        "Platformer",
        "Metroidvania",
        "Roguelike / Roguelite",
        "Open World",
        "Stealth",
        "Survival Horror",
        "Strategy",
        "Simulation",
        "Puzzle",
        "Racing",
        "Sports",
        "Fighting",
        "Multiplayer / Co-op",
        "Indie",
        "DLC / Expansion",
        "MISC"
    ];
    public Dictionary<string, ItemMetadata> Items { get; set; } = new(StringComparer.OrdinalIgnoreCase);
}

public class ItemMetadata
{
    public string? Comment { get; set; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? Category { get; set; }

    public List<string> Categories { get; set; } = [];
    public bool IsCompleted { get; set; }
    public DateTimeOffset UpdatedAt { get; set; } = DateTimeOffset.UtcNow;
}
