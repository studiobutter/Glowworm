using Glowworm.Core;
using Glowworm.Core.Gacha.Genshin;
using Glowworm.Core.Gacha.StarRail;
using Glowworm.Core.Gacha.ZZZ;

namespace Glowworm.Features.GachaCard.Models;

/// <summary>
/// Supported games and sub-modes for Gacha Card generation.
/// </summary>
public enum GachaCardGame
{
    Genshin = 0,
    StarRail = 1,
    ZZZ = 2,
    GenshinBeyond = 3,
}

/// <summary>
/// Metadata mirror preference for Genshin Miliastra Wonderland (BeyondItem.json).
/// </summary>
public enum BeyondMetadataSource
{
    GitHub = 0,
    GitCode = 1,
}

/// <summary>
/// Pity guarantee state for the next top-rarity pull.
/// </summary>
public enum GachaNextPityStatus
{
    None = 0,
    FiftyFifty = 1,
    Guaranteed = 2,
    Standard = 3,
}

public static class GachaCardGameExtensions
{
    /// <summary>
    /// Returns the remote feature flag key in flags.json.
    /// </summary>
    public static string ToFlagKey(this GachaCardGame game) => game switch
    {
        GachaCardGame.Genshin => "hk4e",
        GachaCardGame.StarRail => "hkrpg",
        GachaCardGame.ZZZ => "nap",
        GachaCardGame.GenshinBeyond => "hk4e_beyond",
        _ => "hk4e",
    };

    /// <summary>
    /// Maps to the core GameBiz identifier.
    /// </summary>
    public static GameBiz ToGameBiz(this GachaCardGame game) => game switch
    {
        GachaCardGame.Genshin => GameBiz.hk4e,
        GachaCardGame.StarRail => GameBiz.hkrpg,
        GachaCardGame.ZZZ => GameBiz.nap,
        GachaCardGame.GenshinBeyond => GameBiz.hk4e,
        _ => GameBiz.None,
    };

    /// <summary>
    /// Returns the numeric RankType representing the top rarity for the banner.
    /// </summary>
    public static int GetTopRarityRank(this GachaCardGame game, int gachaType) => game switch
    {
        GachaCardGame.ZZZ => 4,
        GachaCardGame.GenshinBeyond when gachaType == 1000 => 4,
        _ => 5,
    };

    /// <summary>
    /// Returns the numeric RankType representing the mid rarity (4-star / A-rank) for the banner.
    /// </summary>
    public static int GetMidRarityRank(this GachaCardGame game, int gachaType) => game switch
    {
        GachaCardGame.ZZZ => 3,
        GachaCardGame.GenshinBeyond when gachaType == 1000 => 3,
        _ => 4,
    };

    /// <summary>
    /// Returns the hard-pity ceiling for the given game and banner type.
    /// </summary>
    public static int GetMaxPity(this GachaCardGame game, int gachaType) => game switch
    {
        GachaCardGame.Genshin => gachaType == GenshinGachaType.WeaponEventWish ? 80 : 90,
        GachaCardGame.StarRail => gachaType switch
        {
            StarRailGachaType.LightConeEventWarp or StarRailGachaType.LightConeCollaborationWarp => 80,
            StarRailGachaType.DepartureWarp => 50,
            _ => 90,
        },
        GachaCardGame.ZZZ => gachaType is ZZZGachaType.WEngineChannel or ZZZGachaType.WEngineReverberation or ZZZGachaType.BangbooChannel ? 80 : 90,
        GachaCardGame.GenshinBeyond => 70,
        _ => 90,
    };

    /// <summary>
    /// Returns the maximum number of recent top-rarity pulls displayed on the card.
    /// </summary>
    public static int GetRecentPullLimit(this GachaCardGame game) => game == GachaCardGame.ZZZ ? 4 : 5;

    /// <summary>
    /// Returns whether the banner has 50/50 or 75/25 guarantee mechanics.
    /// </summary>
    public static bool IsRateUpBanner(this GachaCardGame game, int gachaType) => game switch
    {
        GachaCardGame.Genshin => gachaType is GenshinGachaType.CharacterEventWish or GenshinGachaType.CharacterEventWish_2 or GenshinGachaType.WeaponEventWish or GenshinGachaType.ChronicledWish,
        GachaCardGame.StarRail => gachaType is StarRailGachaType.CharacterEventWarp or StarRailGachaType.LightConeEventWarp or StarRailGachaType.CharacterCollaborationWarp or StarRailGachaType.LightConeCollaborationWarp,
        GachaCardGame.ZZZ => gachaType is ZZZGachaType.ExclusiveChannel or ZZZGachaType.WEngineChannel or ZZZGachaType.ExclusiveRescreening or ZZZGachaType.WEngineReverberation,
        GachaCardGame.GenshinBeyond => gachaType != 1000,
        _ => false,
    };

    /// <summary>
    /// Returns whether the rate-up banner uses 75/25 odds instead of 50/50.
    /// </summary>
    public static bool IsSeventyFiveTwentyFiveBanner(this GachaCardGame game, int gachaType) => game switch
    {
        GachaCardGame.Genshin => gachaType == GenshinGachaType.WeaponEventWish,
        GachaCardGame.StarRail => gachaType is StarRailGachaType.LightConeEventWarp or StarRailGachaType.LightConeCollaborationWarp,
        GachaCardGame.ZZZ => gachaType is ZZZGachaType.WEngineChannel or ZZZGachaType.WEngineReverberation,
        _ => false,
    };

    public static string GetDisplayName(this GachaCardGame game) => game switch
    {
        GachaCardGame.Genshin => "Genshin Impact",
        GachaCardGame.StarRail => "Honkai: Star Rail",
        GachaCardGame.ZZZ => "Zenless Zone Zero",
        GachaCardGame.GenshinBeyond => "Miliastra Wonderland",
        _ => game.ToString(),
    };
}
