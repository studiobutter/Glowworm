using Glowworm.Features.GachaCard.Models;
using Glowworm.Helpers;
using Microsoft.Extensions.Logging;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

namespace Glowworm.Features.GachaCard.Services;

/// <summary>
/// Orchestrates Gacha Card data aggregation, metadata resolution, feature flag checks, and image asset caching.
/// </summary>
public sealed class GachaCardService
{
    private readonly GachaCardConfigService _configService;
    private readonly GachaMetadataService _metadataService;
    private readonly ProfileAvatarService _profileAvatarService;
    private readonly ILogger<GachaCardService> _logger;

    public GachaCardService(
        GachaCardConfigService configService,
        GachaMetadataService metadataService,
        ProfileAvatarService profileAvatarService,
        ILogger<GachaCardService> logger)
    {
        _configService = configService;
        _metadataService = metadataService;
        _profileAvatarService = profileAvatarService;
        _logger = logger;
    }

    public async Task<GachaCardData> BuildCardDataAsync(
        IGachaDataProvider dataProvider,
        GachaCardOptions options,
        IProgress<string>? progress = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(dataProvider);
        ArgumentNullException.ThrowIfNull(options);

        string effectiveLang = string.IsNullOrWhiteSpace(options.Language)
            ? (AppConfig.Language ?? "en-us")
            : options.Language;

        options.Language = effectiveLang;

        progress?.Report("Loading banner records...");
        var flagTask = _configService.GetGameFlagStatusAsync(options.Game, cancellationToken: cancellationToken);
        var records = dataProvider.GetBannerRecords(options.Game, options.Uid, options.GachaType);
        int lifetimePulls = dataProvider.GetLifetimePullCount(options.Game, options.Uid);

        int normalizedBanner = GachaCardRecordCalculator.NormalizeBannerType(options.Game, options.GachaType);
        int topRank = options.Game.GetTopRarityRank(normalizedBanner);
        int midRank = options.Game.GetMidRarityRank(normalizedBanner);
        int maxPity = options.Game.GetMaxPity(normalizedBanner);
        int recentLimit = options.Game.GetRecentPullLimit();
        bool isRateUpBanner = options.Game.IsRateUpBanner(normalizedBanner);

        var topPullsAsc = records.Where(x => x.RankType == topRank).ToList();
        var outcomesById = ComputePullOutcomes(isRateUpBanner, topPullsAsc);
        int topCount = topPullsAsc.Count;
        int topUpCount = topPullsAsc.Count(x => x.IsUp);
        int midCount = records.Count(x => x.RankType == midRank);

        int currentPity = 0;
        if (records.Count > 0)
        {
            var last = records[^1];
            currentPity = last.RankType == topRank ? 0 : last.Pity;
        }

        double topRatio = records.Count > 0 ? (double)topCount / records.Count : 0d;
        double midRatio = records.Count > 0 ? (double)midCount / records.Count : 0d;
        double avgTopPity = topCount > 0 ? (double)(records.Count - currentPity) / topCount : 0d;

        int midPullsSinceLast = 0;
        int lastMidIndex = -1;
        for (int i = records.Count - 1; i >= 0; i--)
        {
            if (records[i].RankType == midRank)
            {
                lastMidIndex = i;
                break;
            }
        }
        midPullsSinceLast = lastMidIndex >= 0 ? records.Count - 1 - lastMidIndex : records.Count;
        double avgMidPity = midCount > 0 ? (double)(records.Count - midPullsSinceLast) / midCount : 0d;

        GachaNextPityStatus nextPityStatus = ResolveNextPityStatus(options.Game, normalizedBanner, topPullsAsc);

        var recentSource = topPullsAsc.AsEnumerable().Reverse().Take(recentLimit).ToList();
        progress?.Report("Resolving metadata...");
        var missingIdsTask = _metadataService.FindMissingMetadataIdsAsync(
            options.Game,
            records.Select(x => x.ItemId),
            options,
            cancellationToken);

        progress?.Report("Caching images...");
        var resolvedTasks = recentSource.Select(r => BuildPullItemAsync(
            options.Game,
            r,
            outcomesById.GetValueOrDefault(r.Id, GachaPullOutcome.Standard),
            options,
            includeSplash: false,
            cancellationToken)).ToList();

        GachaCardPullItem? featuredPull = null;
        if (recentSource.Count > 0)
        {
            featuredPull = await BuildPullItemAsync(
                options.Game,
                recentSource[0],
                outcomesById.GetValueOrDefault(recentSource[0].Id, GachaPullOutcome.Standard),
                options,
                includeSplash: true,
                cancellationToken).ConfigureAwait(false);
        }

        var recentPulls = (await Task.WhenAll(resolvedTasks).ConfigureAwait(false)).ToList();
        var missingIds = await missingIdsTask.ConfigureAwait(false);
        var flagStatus = await flagTask.ConfigureAwait(false);

        string? username = options.Username;
        string? avatarSource = options.ProfileAvatarSource;
        string? avatarLocalPath = null;

        if (options.UseUidProfileLookup &&
            (string.IsNullOrWhiteSpace(username) || (options.ShowProfilePicture && string.IsNullOrWhiteSpace(avatarSource))))
        {
            progress?.Report("Querying user...");
            var enkaProfile = await _profileAvatarService.TryLookupUidProfileAsync(options.Game, options.Uid, cancellationToken).ConfigureAwait(false);
            if (enkaProfile is not null)
            {
                if (string.IsNullOrWhiteSpace(username))
                {
                    username = enkaProfile.Nickname;
                }
                if (options.ShowProfilePicture && string.IsNullOrWhiteSpace(avatarSource))
                {
                    avatarSource = enkaProfile.AvatarUrl;
                }
            }
        }

        if (options.ShowProfilePicture && options.ResolveLocalAssets && !string.IsNullOrWhiteSpace(avatarSource))
        {
            progress?.Report("Caching profile avatar...");
            avatarLocalPath = await _profileAvatarService.ResolveAvatarLocalPathAsync(avatarSource, cancellationToken).ConfigureAwait(false);
        }

        return new GachaCardData
        {
            Game = options.Game,
            Uid = options.Uid,
            ShowUid = options.ShowUid,
            ShowProfilePicture = options.ShowProfilePicture,
            Username = username,
            ProfileAvatarSource = avatarSource,
            ProfileAvatarLocalPath = avatarLocalPath,
            CustomFontFamily = options.CustomFontFamily,
            BannerType = normalizedBanner,
            BannerName = GachaCardRecordCalculator.GetBannerDisplayName(options.Game, normalizedBanner),
            BannerPulls = records.Count,
            LifetimePulls = lifetimePulls,
            CurrentPity = currentPity,
            MaxPity = maxPity,
            TopRarityRank = topRank,
            MidRarityRank = midRank,
            NextPityStatus = nextPityStatus,
            IsSeventyFiveTwentyFive = options.Game.IsSeventyFiveTwentyFiveBanner(normalizedBanner),
            BackgroundMode = options.BackgroundMode,
            UseSystemColor = options.UseSystemColor,
            BackgroundColor1 = options.BackgroundColor1,
            BackgroundColor2 = options.BackgroundColor2,
            BackgroundColor3 = options.BackgroundColor3,
            TopRarityCount = topCount,
            TopRarityUpCount = topUpCount,
            MidRarityCount = midCount,
            AverageTopRarityPity = avgTopPity,
            TopRarityRatio = topRatio,
            AverageMidRarityPity = avgMidPity,
            MidRarityRatio = midRatio,
            FeaturedPull = featuredPull,
            RecentPulls = recentPulls,
            MissingMetadataItemIds = missingIds,
            FlagStatus = flagStatus,
            GeneratedAt = DateTimeOffset.UtcNow,
        };
    }

    private async Task<GachaCardPullItem> BuildPullItemAsync(
        GachaCardGame game,
        GachaCardRecord record,
        GachaPullOutcome outcome,
        GachaCardOptions options,
        bool includeSplash,
        CancellationToken cancellationToken)
    {
        var metadata = await _metadataService.ResolveItemAsync(game, record.ItemId, options, cancellationToken).ConfigureAwait(false);

        int displayStars = game == GachaCardGame.ZZZ
            ? record.RankType + 1 // ZZZ API RankType 4/3/2 -> S(5)/A(4)/B(3)
            : record.RankType;

        var pull = new GachaCardPullItem
        {
            ItemId = record.ItemId,
            Name = !string.IsNullOrWhiteSpace(metadata?.Name) ? metadata.Name : record.Name,
            ItemType = record.ItemType,
            RankType = record.RankType,
            DisplayStars = displayStars,
            Pity = record.Pity,
            Time = record.Time,
            HasUpItem = record.HasUpItem,
            IsUp = record.IsUp,
            Outcome = outcome,
            IsCharacter = metadata?.IsCharacter ?? false,
            IsWeapon = metadata?.IsWeapon ?? false,
            IsBangboo = metadata?.IsBangboo ?? false,
            SplashImageUrl = metadata?.SplashImageUrl,
            SmallIconUrl = metadata?.SmallIconUrl,
        };

        if (includeSplash && game == GachaCardGame.ZZZ && pull.IsCharacter)
        {
            pull.ZZZLayout = await _configService.GetZzzAgentLayoutAsync(record.ItemId, cancellationToken: cancellationToken).ConfigureAwait(false);
        }

        if (options.ResolveLocalAssets)
        {
            if (includeSplash && !string.IsNullOrWhiteSpace(pull.SplashImageUrl))
            {
                pull.SplashImageLocalPath = await TryCacheImageAsync(pull.SplashImageUrl, cancellationToken).ConfigureAwait(false);
            }

            if (!string.IsNullOrWhiteSpace(pull.SmallIconUrl))
            {
                pull.SmallIconLocalPath = await TryCacheImageAsync(pull.SmallIconUrl, cancellationToken).ConfigureAwait(false);
            }
        }

        return pull;
    }

    private async Task<string?> TryCacheImageAsync(string url, CancellationToken cancellationToken)
    {
        try
        {
            if (Uri.TryCreate(url, UriKind.Absolute, out var uri))
            {
                return await FileCache.GetFromCacheAsync(uri, throwOnError: false, cancellationToken).ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Failed caching GachaCard image {Url}", url);
        }

        return null;
    }

    private static GachaNextPityStatus ResolveNextPityStatus(
        GachaCardGame game,
        int normalizedBanner,
        List<GachaCardRecord> topPullsAsc)
    {
        if (!game.IsRateUpBanner(normalizedBanner))
        {
            return GachaNextPityStatus.Standard;
        }

        if (topPullsAsc.Count == 0)
        {
            return GachaNextPityStatus.FiftyFifty;
        }

        var lastTop = topPullsAsc[^1];
        if (!lastTop.HasUpItem)
        {
            return GachaNextPityStatus.None;
        }

        return lastTop.IsUp ? GachaNextPityStatus.FiftyFifty : GachaNextPityStatus.Guaranteed;
    }

    private static Dictionary<long, GachaPullOutcome> ComputePullOutcomes(
        bool isRateUpBanner,
        List<GachaCardRecord> topPullsAsc)
    {
        var outcomes = new Dictionary<long, GachaPullOutcome>(topPullsAsc.Count);
        if (!isRateUpBanner)
        {
            foreach (var pull in topPullsAsc)
            {
                outcomes[pull.Id] = GachaPullOutcome.Standard;
            }
            return outcomes;
        }

        bool nextGuaranteed = false;
        foreach (var pull in topPullsAsc)
        {
            if (!pull.HasUpItem)
            {
                outcomes[pull.Id] = GachaPullOutcome.Standard;
                continue;
            }

            if (!pull.IsUp)
            {
                outcomes[pull.Id] = GachaPullOutcome.FiftyFiftyLost;
                nextGuaranteed = true;
            }
            else
            {
                outcomes[pull.Id] = nextGuaranteed ? GachaPullOutcome.Guaranteed : GachaPullOutcome.FiftyFiftyWon;
                nextGuaranteed = false;
            }
        }

        return outcomes;
    }
}
