using System.Text.Json.Serialization;

namespace Glowworm.Features.GachaCard;

public enum GachaCardItemKind
{
    Character,
    Weapon,
    LightCone,
    WEngine,
    BeyondItem,
}

public sealed record GachaCardItem(
    int ItemId,
    string Name,
    int RankType,
    GachaCardItemKind Kind,
    string? IconUrl,
    string? SplashUrl);

public sealed class ZZZAgentLayout
{
    [JsonPropertyName("anchor")]
    public string Anchor { get; set; } = "center";

    [JsonPropertyName("offset_x")]
    public double OffsetX { get; set; }

    [JsonPropertyName("offset_y")]
    public double OffsetY { get; set; }

    [JsonPropertyName("scale")]
    public double Scale { get; set; } = 1;
}

public sealed class GachaCardFeatureFlags
{
    public bool GachaCardEnabled { get; init; } = true;
    public bool GenshinEnabled { get; init; } = true;
    public bool StarRailEnabled { get; init; } = true;
    public bool ZZZEnabled { get; init; } = true;
    public bool MiliastraEnabled { get; init; } = true;
    public bool GachaLogCollectionEnabled { get; init; } = true;
    public bool ImageExportEnabled { get; init; } = true;
}
