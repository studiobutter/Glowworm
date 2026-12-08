using Glowworm.Core;
using Glowworm.Core.Gacha;
using Glowworm.Core.Gacha.Genshin;
using Glowworm.Core.Gacha.StarRail;
using Glowworm.Core.Gacha.ZZZ;
using Glowworm.Core.Localization;
using Glowworm.Features.Gacha;
using Glowworm.Features.GachaCard.Models;
using System;
using System.Collections.Generic;
using System.Linq;

namespace Glowworm.Features.GachaCard.Services;

/// <summary>
/// Shared banner normalization, pity calculation, and UP/50-50 classification helpers.
/// </summary>
internal static class GachaCardRecordCalculator
{
    /// <summary>
    /// Normalizes raw gacha type into the effective shared-pity pool key.
    /// </summary>
    public static int NormalizeBannerType(GachaCardGame game, int gachaType) => game switch
    {
        GachaCardGame.Genshin when gachaType == GenshinGachaType.CharacterEventWish_2 => GenshinGachaType.CharacterEventWish,
        GachaCardGame.GenshinBeyond when gachaType != 1000 => 2000,
        _ => gachaType,
    };

    /// <summary>
    /// Returns the localized display name for a banner type.
    /// </summary>
    public static string GetBannerDisplayName(GachaCardGame game, int gachaType)
    {
        int normalized = NormalizeBannerType(game, gachaType);
        return game switch
        {
            GachaCardGame.Genshin => ((GenshinGachaType)normalized).ToLocalization(),
            GachaCardGame.StarRail => ((StarRailGachaType)normalized).ToLocalization(),
            GachaCardGame.ZZZ => ((ZZZGachaType)normalized).ToLocalization(),
            GachaCardGame.GenshinBeyond => normalized == 1000 ? CoreLang.GachaType_StandardOde : CoreLang.GachaType_EventOde,
            _ => normalized.ToString(),
        };
    }

    /// <summary>
    /// Filters items belonging to the requested banner pool and computes pity and UP status.
    /// </summary>
    public static List<GachaCardRecord> BuildPoolRecords(GachaCardGame game, int gachaType, IEnumerable<GachaLogItem> items)
    {
        int poolKey = NormalizeBannerType(game, gachaType);
        int topRank = game.GetTopRarityRank(poolKey);
        GameBiz biz = game.ToGameBiz();
        bool hasNoUp = GachaNoUp.Dictionary.TryGetValue($"{biz}{poolKey}", out var noUp);

        var ordered = items
            .Where(x => NormalizeBannerType(game, x.GachaType) == poolKey)
            .OrderBy(x => x.Id)
            .ToList();

        var result = new List<GachaCardRecord>(ordered.Count);
        int pity = 0;

        foreach (var item in ordered)
        {
            pity++;
            bool isTop = item.RankType == topRank;
            bool isUp = false;

            if (isTop && hasNoUp)
            {
                isUp = IsItemUp(noUp!, item.ItemId, item.Time);
            }

            result.Add(new GachaCardRecord
            {
                Id = item.Id,
                Uid = item.Uid,
                GachaType = poolKey,
                ItemId = item.ItemId,
                Name = item.Name ?? string.Empty,
                ItemType = item.ItemType ?? string.Empty,
                RankType = item.RankType,
                Time = item.Time,
                Pity = pity,
                HasUpItem = isTop && hasNoUp,
                IsUp = isUp,
                Lang = item.Lang,
            });

            if (isTop)
            {
                pity = 0;
            }
        }

        return result;
    }

    /// <summary>
    /// Computes pity for Genshin Miliastra Wonderland records in a specific pool (1000 or 2000).
    /// </summary>
    public static List<GachaCardRecord> BuildBeyondPoolRecords(int gachaType, IEnumerable<GenshinBeyondGachaItem> items)
    {
        int poolKey = NormalizeBannerType(GachaCardGame.GenshinBeyond, gachaType);
        int topRank = GachaCardGame.GenshinBeyond.GetTopRarityRank(poolKey);
        bool isEventPool = poolKey != 1000;

        var ordered = items
            .Where(x => NormalizeBannerType(GachaCardGame.GenshinBeyond, x.OpGachaType) == poolKey)
            .OrderBy(x => x.Id)
            .ToList();

        var result = new List<GachaCardRecord>(ordered.Count);
        int pity = 0;

        foreach (var item in ordered)
        {
            pity++;
            bool isTop = item.RankType == topRank;

            result.Add(new GachaCardRecord
            {
                Id = item.Id,
                Uid = item.Uid,
                GachaType = poolKey,
                ItemId = item.ItemId,
                Name = item.ItemName ?? string.Empty,
                ItemType = item.ItemType ?? string.Empty,
                RankType = item.RankType,
                Time = item.Time,
                Pity = pity,
                HasUpItem = isTop && isEventPool,
                IsUp = isTop && isEventPool && item.IsUp > 0,
            });

            if (isTop)
            {
                pity = 0;
            }
        }

        return result;
    }

    private static bool IsItemUp(GachaNoUp noUp, int itemId, DateTime pullTime)
    {
        if (!noUp.Items.TryGetValue(itemId, out var noUpItem))
        {
            return true;
        }

        foreach ((DateTime start, DateTime end) in noUpItem.NoUpTimes)
        {
            if (pullTime >= start && pullTime <= end)
            {
                return false;
            }
        }

        return true;
    }
}
