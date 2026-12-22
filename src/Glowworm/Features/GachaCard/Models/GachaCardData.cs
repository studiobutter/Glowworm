using System;
using System.Collections.Generic;

namespace Glowworm.Features.GachaCard.Models;

public enum GachaCardBackgroundMode
{
    Gradient = 0,
    Solid = 1,
}

public enum GachaCardResolution
{
    P1440 = 0,
    P1080 = 1,
    P720 = 2,
}

public enum GachaCardExportFormat
{
    Png = 0,
    Jpeg = 1,
    Webp = 2,
}

public enum GachaPullOutcome
{
    Standard = 0,
    FiftyFiftyWon = 1,
    FiftyFiftyLost = 2,
    Guaranteed = 3,
}

/// <summary>
/// Normalized gacha record consumed by IGachaDataProvider implementations.
/// </summary>
public class GachaCardRecord
{
    public long Id { get; set; }

    public long Uid { get; set; }

    public int GachaType { get; set; }

    public int ItemId { get; set; }

    public string Name { get; set; } = string.Empty;

    public string ItemType { get; set; } = string.Empty;

    public int RankType { get; set; }

    public DateTime Time { get; set; }

    public int Pity { get; set; }

    public bool HasUpItem { get; set; }

    public bool IsUp { get; set; }

    public string? Lang { get; set; }
}

/// <summary>
/// Banner metadata available for a UID.
/// </summary>
public class GachaCardBannerInfo
{
    public int GachaType { get; set; }

    public string Name { get; set; } = string.Empty;

    public int PullCount { get; set; }
}

/// <summary>
/// Resolved metadata and image paths for an individual item on the card.
/// </summary>
public class GachaCardPullItem
{
    public int ItemId { get; set; }

    public string Name { get; set; } = string.Empty;

    public string ItemType { get; set; } = string.Empty;

    public int RankType { get; set; }

    /// <summary>
    /// Display star count (5 for GI/HSR/Beyond Event, 4 for Beyond Standard, 5/4/3 for ZZZ S/A/B).
    /// </summary>
    public int DisplayStars { get; set; }

    public int Pity { get; set; }

    public DateTime Time { get; set; }

    public bool HasUpItem { get; set; }

    public bool IsUp { get; set; }

    public GachaPullOutcome Outcome { get; set; }

    public bool IsCharacter { get; set; }

    public bool IsWeapon { get; set; }

    public bool IsBangboo { get; set; }

    public string? SplashImageUrl { get; set; }

    public string? SplashImageLocalPath { get; set; }

    public string? SmallIconUrl { get; set; }

    public string? SmallIconLocalPath { get; set; }

    public ZZZAgentLayoutConfig? ZZZLayout { get; set; }
}

/// <summary>
/// Remote feature flag status for a game module.
/// </summary>
public class GachaCardFeatureFlagStatus
{
    public bool IsDisabled { get; set; }

    public string? Reason { get; set; }

    public static GachaCardFeatureFlagStatus Enabled { get; } = new() { IsDisabled = false };
}

/// <summary>
/// Complete data model representing a generated Gacha Card ready for UI preview or rendering.
/// </summary>
public class GachaCardData
{
    public GachaCardGame Game { get; set; }

    public long Uid { get; set; }

    public bool ShowUid { get; set; } = true;

    public bool ShowProfilePicture { get; set; } = true;

    public string? Username { get; set; }

    public string? ProfileAvatarSource { get; set; }

    public string? ProfileAvatarLocalPath { get; set; }

    public string? CustomFontFamily { get; set; }

    public int BannerType { get; set; }

    public string BannerName { get; set; } = string.Empty;

    public int BannerPulls { get; set; }

    public int LifetimePulls { get; set; }

    public int CurrentPity { get; set; }

    public int MaxPity { get; set; }

    public int TopRarityRank { get; set; }

    public int MidRarityRank { get; set; }

    public GachaNextPityStatus NextPityStatus { get; set; }

    public bool IsSeventyFiveTwentyFive { get; set; }

    public GachaCardBackgroundMode BackgroundMode { get; set; } = GachaCardBackgroundMode.Gradient;

    public bool UseSystemColor { get; set; }

    public string BackgroundColor1 { get; set; } = "#0F1464";

    public string BackgroundColor2 { get; set; } = "#151A38";

    public string BackgroundColor3 { get; set; } = "#566ECE";

    public int TopRarityCount { get; set; }

    public int TopRarityUpCount { get; set; }

    public int MidRarityCount { get; set; }

    public double AverageTopRarityPity { get; set; }

    public double TopRarityRatio { get; set; }

    public double AverageMidRarityPity { get; set; }

    public double MidRarityRatio { get; set; }

    public GachaCardPullItem? FeaturedPull { get; set; }

    public List<GachaCardPullItem> RecentPulls { get; set; } = [];

    /// <summary>
    /// Item IDs present in the user's banner pulls that could not be found in cached metadata.
    /// </summary>
    public List<int> MissingMetadataItemIds { get; set; } = [];

    public bool IsMetadataComplete => MissingMetadataItemIds.Count == 0;

    public GachaCardFeatureFlagStatus FlagStatus { get; set; } = GachaCardFeatureFlagStatus.Enabled;

    public DateTimeOffset GeneratedAt { get; set; } = DateTimeOffset.UtcNow;
}
