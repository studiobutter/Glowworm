namespace Glowworm.Features.GachaCard.Models;

/// <summary>
/// Configuration options controlling how a Gacha Card payload is constructed.
/// </summary>
public class GachaCardOptions
{
    public GachaCardGame Game { get; set; }

    public long Uid { get; set; }

    public int GachaType { get; set; }

    /// <summary>
    /// Optional explicit language code (e.g., "en-us", "zh-cn", "ja-jp", "ko-kr").
    /// Defaults to AppConfig.Language when null/empty.
    /// </summary>
    public string? Language { get; set; }

    public bool ShowUid { get; set; } = true;

    public bool ShowProfilePicture { get; set; } = true;

    public string? Username { get; set; }

    public string? ProfileAvatarSource { get; set; }

    /// <summary>
    /// When true and an Enka profile provider is available, falls back to UID lookup
    /// when Username or ProfileAvatarSource is not explicitly specified.
    /// </summary>
    public bool UseUidProfileLookup { get; set; } = false;

    public string? CustomFontFamily { get; set; }

    /// <summary>
    /// When true for Genshin characters, uses AvatarIcon_Side instead of AvatarIcon for small icons.
    /// </summary>
    public bool PreferGenshinSideIcons { get; set; } = false;

    /// <summary>
    /// Preferred Snap.Metadata source for Genshin Miliastra Wonderland.
    /// </summary>
    public BeyondMetadataSource BeyondMetadataSource { get; set; } = BeyondMetadataSource.GitHub;

    /// <summary>
    /// Whether to prefetch/resolve image URLs into local FileCache paths while building the card data.
    /// </summary>
    public bool ResolveLocalAssets { get; set; } = true;

    public GachaCardBackgroundMode BackgroundMode { get; set; } = GachaCardBackgroundMode.Gradient;

    public bool UseSystemColor { get; set; } = false;

    public string BackgroundColor1 { get; set; } = "#0F1464";

    public string BackgroundColor2 { get; set; } = "#151A38";

    public string BackgroundColor3 { get; set; } = "#566ECE";
}
