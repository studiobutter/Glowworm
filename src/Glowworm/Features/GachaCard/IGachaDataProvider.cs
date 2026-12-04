using Glowworm.Core;
using Glowworm.Core.Gacha;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;

namespace Glowworm.Features.GachaCard;

public interface IGachaDataProvider
{
    Task<IReadOnlyList<GachaLogItem>> GetItemsAsync(
        GameBiz gameBiz,
        long uid,
        CancellationToken cancellationToken = default);
}
