using System.Collections.Generic;
using System.Text.Json.Serialization;

namespace Glowworm.Features.GachaCard.Models;

#region Feature Flags (flags.json)

public class GachaCardFeatureFlagsRoot
{
    [JsonPropertyName("featureFlags")]
    public Dictionary<string, List<GachaCardFlagEntry>> FeatureFlags { get; set; } = new();
}

public class GachaCardFlagEntry
{
    [JsonPropertyName("disable")]
    public bool Disable { get; set; }

    [JsonPropertyName("reason")]
    public string? Reason { get; set; }
}

#endregion

#region Nanoka Manifest & Metadata

public class NanokaManifest
{
    [JsonPropertyName("gi")]
    public NanokaGameManifest? Gi { get; set; }

    [JsonPropertyName("hsr")]
    public NanokaGameManifest? Hsr { get; set; }

    [JsonPropertyName("zzz")]
    public NanokaGameManifest? Zzz { get; set; }
}

public class NanokaGameManifest
{
    [JsonPropertyName("latest")]
    public string? Latest { get; set; }

    [JsonPropertyName("live")]
    public string? Live { get; set; }

    [JsonPropertyName("available")]
    public List<string>? Available { get; set; }
}

public abstract class NanokaLocalizedItemBase
{
    [JsonPropertyName("en")]
    public string? En { get; set; }

    [JsonPropertyName("ko")]
    public string? Ko { get; set; }

    [JsonPropertyName("zh")]
    public string? Zh { get; set; }

    [JsonPropertyName("ja")]
    public string? Ja { get; set; }

    public string? GetLocalizedName(string? language)
    {
        if (string.IsNullOrWhiteSpace(language))
        {
            return En ?? Zh ?? Ja ?? Ko;
        }

        string normalized = language.Trim().ToLowerInvariant();
        if (normalized.StartsWith("zh"))
        {
            return Zh ?? En ?? Ja ?? Ko;
        }
        if (normalized.StartsWith("ja"))
        {
            return Ja ?? En ?? Zh ?? Ko;
        }
        if (normalized.StartsWith("ko"))
        {
            return Ko ?? En ?? Zh ?? Ja;
        }
        return En ?? Zh ?? Ja ?? Ko;
    }
}

public class NanokaGenshinCharacter : NanokaLocalizedItemBase
{
    [JsonPropertyName("icon")]
    public string? Icon { get; set; }

    [JsonPropertyName("rank")]
    public string? Rank { get; set; }

    [JsonPropertyName("weapon")]
    public string? Weapon { get; set; }

    [JsonPropertyName("element")]
    public string? Element { get; set; }
}

public class NanokaGenshinWeapon : NanokaLocalizedItemBase
{
    [JsonPropertyName("icon")]
    public string? Icon { get; set; }

    [JsonPropertyName("rank")]
    public int Rank { get; set; }

    [JsonPropertyName("type")]
    public string? Type { get; set; }
}

public class NanokaHsrCharacter : NanokaLocalizedItemBase
{
    [JsonPropertyName("icon")]
    public string? Icon { get; set; }

    [JsonPropertyName("rank")]
    public string? Rank { get; set; }

    [JsonPropertyName("baseType")]
    public string? BaseType { get; set; }

    [JsonPropertyName("damageType")]
    public string? DamageType { get; set; }
}

public class NanokaHsrLightCone : NanokaLocalizedItemBase
{
    [JsonPropertyName("rank")]
    public string? Rank { get; set; }

    [JsonPropertyName("baseType")]
    public string? BaseType { get; set; }
}

public class NanokaZzzCharacter : NanokaLocalizedItemBase
{
    [JsonPropertyName("code")]
    public string? Code { get; set; }

    [JsonPropertyName("icon")]
    public string? Icon { get; set; }

    [JsonPropertyName("rank")]
    public int Rank { get; set; }

    [JsonPropertyName("type")]
    public int Type { get; set; }

    [JsonPropertyName("element")]
    public int Element { get; set; }
}

public class NanokaZzzWeapon : NanokaLocalizedItemBase
{
    [JsonPropertyName("icon")]
    public string? Icon { get; set; }

    [JsonPropertyName("rank")]
    public int Rank { get; set; }

    [JsonPropertyName("type")]
    public int Type { get; set; }
}

public class NanokaZzzBangboo : NanokaLocalizedItemBase
{
    [JsonPropertyName("icon")]
    public string? Icon { get; set; }

    [JsonPropertyName("rank")]
    public int Rank { get; set; }

    [JsonPropertyName("codename")]
    public string? Codename { get; set; }
}

#endregion

#region Miliastra Wonderland (BeyondItem.json)

public class BeyondMetadataItem
{
    [JsonPropertyName("Id")]
    public int Id { get; set; }

    [JsonPropertyName("Name")]
    public string? Name { get; set; }

    [JsonPropertyName("Description")]
    public string? Description { get; set; }

    [JsonPropertyName("Icon")]
    public string? Icon { get; set; }

    [JsonPropertyName("Type")]
    public int Type { get; set; }

    [JsonPropertyName("RankLevel")]
    public int RankLevel { get; set; }
}

#endregion

#region ZZZ Agent Layout Config (zzz_agent_pos.json)

public class ZZZAgentLayoutConfig
{
    [JsonPropertyName("anchor")]
    public string Anchor { get; set; } = "center";

    [JsonPropertyName("offset_x")]
    public double OffsetX { get; set; }

    [JsonPropertyName("offset_y")]
    public double OffsetY { get; set; }

    [JsonPropertyName("scale")]
    public double Scale { get; set; } = 1.0;

    [JsonPropertyName("bounds")]
    public ZZZAgentBounds? Bounds { get; set; }

    [JsonPropertyName("source")]
    public ZZZAgentSourceSize? Source { get; set; }

    [JsonIgnore]
    public bool IsFallback { get; set; }

    public static ZZZAgentLayoutConfig CreateDefaultFallback() => new()
    {
        Anchor = "center",
        OffsetX = 540,
        OffsetY = 340,
        Scale = 1.0,
        IsFallback = true,
    };
}

public class ZZZAgentBounds
{
    [JsonPropertyName("x")]
    public double X { get; set; }

    [JsonPropertyName("y")]
    public double Y { get; set; }

    [JsonPropertyName("width")]
    public double Width { get; set; }

    [JsonPropertyName("height")]
    public double Height { get; set; }
}

public class ZZZAgentSourceSize
{
    [JsonPropertyName("natural_width")]
    public double NaturalWidth { get; set; }

    [JsonPropertyName("natural_height")]
    public double NaturalHeight { get; set; }
}

#endregion
