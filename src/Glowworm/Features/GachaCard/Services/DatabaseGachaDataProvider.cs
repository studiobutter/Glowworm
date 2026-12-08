using Dapper;
using Glowworm.Core.Gacha;
using Glowworm.Core.Gacha.Genshin;
using Glowworm.Core.Gacha.StarRail;
using Glowworm.Core.Gacha.ZZZ;
using Glowworm.Features.Database;
using Glowworm.Features.Gacha;
using Glowworm.Features.GachaCard.Models;
using System.Collections.Generic;
using System.Linq;

namespace Glowworm.Features.GachaCard.Services;

/// <summary>
/// Reads user gacha logs from Glowworm's local SQLite database via the existing gacha services.
/// </summary>
internal sealed class DatabaseGachaDataProvider : IGachaDataProvider
{
    private readonly GenshinGachaService _genshinService;
    private readonly StarRailGachaService _starRailService;
    private readonly ZZZGachaService _zzzService;
    private readonly GenshinBeyondGachaService _beyondService;

    public DatabaseGachaDataProvider(
        GenshinGachaService genshinService,
        StarRailGachaService starRailService,
        ZZZGachaService zzzService,
        GenshinBeyondGachaService beyondService)
    {
        _genshinService = genshinService;
        _starRailService = starRailService;
        _zzzService = zzzService;
        _beyondService = beyondService;
    }

    public bool IsLocalAppDataAvailable => true;

    public IReadOnlyList<long> GetAvailableUids(GachaCardGame game) => game switch
    {
        GachaCardGame.Genshin => _genshinService.GetUids(),
        GachaCardGame.StarRail => _starRailService.GetUids(),
        GachaCardGame.ZZZ => _zzzService.GetUids(),
        GachaCardGame.GenshinBeyond => _beyondService.GetUids(),
        _ => [],
    };

    public IReadOnlyList<GachaCardBannerInfo> GetBannerTypes(GachaCardGame game, long uid)
    {
        if (game == GachaCardGame.GenshinBeyond)
        {
            var items = LoadBeyondItems(uid);
            return items
                .GroupBy(x => GachaCardRecordCalculator.NormalizeBannerType(GachaCardGame.GenshinBeyond, x.OpGachaType))
                .Select(g => new GachaCardBannerInfo
                {
                    GachaType = g.Key,
                    Name = GachaCardRecordCalculator.GetBannerDisplayName(GachaCardGame.GenshinBeyond, g.Key),
                    PullCount = g.Count(),
                })
                .OrderBy(x => x.GachaType)
                .ToList();
        }

        var service = GetStandardService(game);
        if (service is null)
        {
            return [];
        }

        var allItems = service.GetGachaLogItemEx(uid);
        return allItems
            .GroupBy(x => GachaCardRecordCalculator.NormalizeBannerType(game, x.GachaType))
            .Select(g => new GachaCardBannerInfo
            {
                GachaType = g.Key,
                Name = GachaCardRecordCalculator.GetBannerDisplayName(game, g.Key),
                PullCount = g.Count(),
            })
            .OrderBy(x => x.GachaType)
            .ToList();
    }

    public IReadOnlyList<GachaCardRecord> GetBannerRecords(GachaCardGame game, long uid, int gachaType)
    {
        if (game == GachaCardGame.GenshinBeyond)
        {
            return GachaCardRecordCalculator.BuildBeyondPoolRecords(gachaType, LoadBeyondItems(uid));
        }

        var service = GetStandardService(game);
        if (service is null)
        {
            return [];
        }

        int poolKey = GachaCardRecordCalculator.NormalizeBannerType(game, gachaType);
        var allItems = service.GetGachaLogItemEx(uid);
        return allItems
            .Where(x => GachaCardRecordCalculator.NormalizeBannerType(game, x.GachaType) == poolKey)
            .OrderBy(x => x.Id)
            .Select(x => new GachaCardRecord
            {
                Id = x.Id,
                Uid = x.Uid,
                GachaType = poolKey,
                ItemId = x.ItemId,
                Name = x.Name ?? string.Empty,
                ItemType = x.ItemType ?? string.Empty,
                RankType = x.RankType,
                Time = x.Time,
                Pity = x.Pity,
                HasUpItem = x.HasUpItem,
                IsUp = x.IsUp,
                Lang = x.Lang,
            })
            .ToList();
    }

    public int GetLifetimePullCount(GachaCardGame game, long uid)
    {
        using var dapper = DatabaseService.CreateConnection();
        string tableName = game switch
        {
            GachaCardGame.Genshin => "GenshinGachaItem",
            GachaCardGame.StarRail => "StarRailGachaItem",
            GachaCardGame.ZZZ => "ZZZGachaItem",
            GachaCardGame.GenshinBeyond => "GenshinBeyondGachaItem",
            _ => string.Empty,
        };

        if (string.IsNullOrEmpty(tableName))
        {
            return 0;
        }

        return dapper.QueryFirstOrDefault<int>($"SELECT COUNT(*) FROM {tableName} WHERE Uid = @uid;", new { uid });
    }

    private GachaLogService? GetStandardService(GachaCardGame game) => game switch
    {
        GachaCardGame.Genshin => _genshinService,
        GachaCardGame.StarRail => _starRailService,
        GachaCardGame.ZZZ => _zzzService,
        _ => null,
    };

    private static List<GenshinBeyondGachaItem> LoadBeyondItems(long uid)
    {
        using var dapper = DatabaseService.CreateConnection();
        return dapper.Query<GenshinBeyondGachaItem>(
            "SELECT * FROM GenshinBeyondGachaItem WHERE Uid = @uid ORDER BY Id;",
            new { uid }).ToList();
    }
}
