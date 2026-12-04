using Dapper;
using Glowworm.Core;
using Glowworm.Features.Database;
using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;

namespace Glowworm.Features.GachaCard;

public sealed class LocalGachaDataProvider : IGachaDataProvider
{
    public Task<IReadOnlyList<GachaCardPull>> GetItemsAsync(
        GameBiz gameBiz,
        long uid,
        bool isBeyond = false,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();

        using var connection = DatabaseService.CreateConnection();
        if (isBeyond)
        {
            IReadOnlyList<GachaCardPull> beyondItems = connection.Query<GachaCardPull>("""
                SELECT item.Id,
                       item.ItemId,
                       item.ItemName AS Name,
                       item.ItemType,
                       item.RankType,
                       item.Time,
                       item.OpGachaType AS GachaType,
                       item.IsUp,
                       info.Icon
                FROM GenshinBeyondGachaItem item
                LEFT JOIN GenshinBeyondGachaInfo info ON item.ItemId = info.Id
                WHERE item.Uid = @uid
                ORDER BY item.Time DESC, item.Id DESC;
                """, new { uid }).AsList();
            return Task.FromResult(beyondItems);
        }

        var tableName = gameBiz.ToGame().Value switch
        {
            GameBiz.hk4e => "GenshinGachaItem",
            GameBiz.hkrpg => "StarRailGachaItem",
            GameBiz.nap => "ZZZGachaItem",
            _ => null,
        };
        if (tableName is null)
        {
            return Task.FromResult<IReadOnlyList<GachaCardPull>>(Array.Empty<GachaCardPull>());
        }

        IReadOnlyList<GachaCardPull> items = connection.Query<GachaCardPull>($"""
            SELECT Id, ItemId, Name, ItemType, RankType, Time, GachaType
            FROM {tableName}
            WHERE Uid = @uid
            ORDER BY Time DESC, Id DESC;
            """, new { uid }).AsList();
        return Task.FromResult(items);
    }
}
