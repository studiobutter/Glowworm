using Dapper;
using Glowworm.Core;
using Glowworm.Core.Gacha;
using Glowworm.Core.Gacha.Genshin;
using Glowworm.Core.Gacha.StarRail;
using Glowworm.Core.Gacha.ZZZ;
using Glowworm.Features.Database;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

namespace Glowworm.Features.GachaCard;

public sealed class LocalGachaDataProvider : IGachaDataProvider
{
    public Task<IReadOnlyList<GachaLogItem>> GetItemsAsync(
        GameBiz gameBiz,
        long uid,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();

        using var connection = DatabaseService.CreateConnection();
        IReadOnlyList<GachaLogItem> items;
        var game = gameBiz.ToGame();
        if (game == GameBiz.hk4e)
        {
            items = connection.Query<GenshinGachaItem>(
                "SELECT * FROM GenshinGachaItem WHERE Uid = @uid;",
                new { uid }).Cast<GachaLogItem>().ToList();
        }
        else if (game == GameBiz.hkrpg)
        {
            items = connection.Query<StarRailGachaItem>(
                "SELECT * FROM StarRailGachaItem WHERE Uid = @uid;",
                new { uid }).Cast<GachaLogItem>().ToList();
        }
        else if (game == GameBiz.nap)
        {
            items = connection.Query<ZZZGachaItem>(
                "SELECT * FROM ZZZGachaItem WHERE Uid = @uid;",
                new { uid }).Cast<GachaLogItem>().ToList();
        }
        else
        {
            items = Array.Empty<GachaLogItem>();
        }
        return Task.FromResult(items);
    }
}
