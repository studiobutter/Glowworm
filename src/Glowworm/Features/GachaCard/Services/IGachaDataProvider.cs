using Glowworm.Features.GachaCard.Models;
using System.Collections.Generic;

namespace Glowworm.Features.GachaCard.Services;

/// <summary>
/// Abstraction decoupling Gacha Card generation from local database storage vs standalone UIGF/SRGF files.
/// </summary>
public interface IGachaDataProvider
{
    /// <summary>
    /// Indicates whether local AppData-only features (such as Miliastra local avatars) are available.
    /// </summary>
    bool IsLocalAppDataAvailable { get; }

    IReadOnlyList<long> GetAvailableUids(GachaCardGame game);

    IReadOnlyList<GachaCardBannerInfo> GetBannerTypes(GachaCardGame game, long uid);

    IReadOnlyList<GachaCardRecord> GetBannerRecords(GachaCardGame game, long uid, int gachaType);

    int GetLifetimePullCount(GachaCardGame game, long uid);
}
