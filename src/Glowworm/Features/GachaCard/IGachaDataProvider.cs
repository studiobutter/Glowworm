using Glowworm.Core;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;

namespace Glowworm.Features.GachaCard;

public interface IGachaDataProvider
{
    Task<IReadOnlyList<GachaCardPull>> GetItemsAsync(
        GameBiz gameBiz,
        long uid,
        bool isBeyond = false,
        CancellationToken cancellationToken = default);
}
