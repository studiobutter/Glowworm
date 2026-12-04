using System.Text.Json.Serialization;
using System;

namespace Glowworm.Features.GachaCard;

public enum GachaCardItemKind
{
    Character,
    Weapon,
    LightCone,
    WEngine,
    BeyondItem,
}

public sealed class GachaCardPull
{
    public long Id { get; set; }
    public int ItemId { get; set; }
    public string Name { get; set; } = string.Empty;
    public string ItemType { get; set; } = string.Empty;
    public int RankType { get; set; }
    public DateTime Time { get; set; }
    public int GachaType { get; set; }
    public int IsUp { get; set; }
    public string? Icon { get; set; }

    public string DisplayText => $"{Time:yyyy-MM-dd HH:mm}  ·  {Name}";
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
    public string? GenshinDisabledReason { get; init; }
    public bool StarRailEnabled { get; init; } = true;
    public string? StarRailDisabledReason { get; init; }
    public bool ZZZEnabled { get; init; } = true;
    public string? ZZZDisabledReason { get; init; }
    public bool MiliastraEnabled { get; init; } = true;
    public string? MiliastraDisabledReason { get; init; }
    public bool GachaLogCollectionEnabled { get; init; } = true;
    public bool ImageExportEnabled { get; init; } = true;
}
