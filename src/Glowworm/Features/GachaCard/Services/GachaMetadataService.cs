using Glowworm.Core.Gacha.Genshin;
using Glowworm.Features.GachaCard.Models;
using Microsoft.Extensions.Logging;
using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;

namespace Glowworm.Features.GachaCard.Services;

/// <summary>
/// Resolved metadata and image URLs for a single gacha item.
/// </summary>
public sealed class ResolvedGachaItemMetadata
{
    public int ItemId { get; init; }

    public string? Name { get; init; }

    public int Rarity { get; init; }

    public bool IsCharacter { get; init; }

    public bool IsWeapon { get; init; }

    public bool IsBangboo { get; init; }

    public string? SplashImageUrl { get; init; }

    public string? SmallIconUrl { get; init; }
}

/// <summary>
/// Fetches, caches, and resolves Nanoka (live-version only) and Snap.Metadata (Miliastra Wonderland) item metadata.
/// </summary>
public sealed class GachaMetadataService
{
    public const string NanokaManifestUrl = "https://static.nanoka.cc/manifest.json";
    private const string NanokaAssetsGiBase = "https://static.nanoka.cc/assets/gi";
    private const string NanokaAssetsHsrBase = "https://static.nanoka.cc/assets/hsr";
    private const string NanokaAssetsZzzBase = "https://static.nanoka.cc/assets/zzz";

    private const string BeyondGitHubTemplate = "https://raw.githubusercontent.com/SnapHutaoRemasteringProject/Snap.Metadata/refs/heads/main/Genshin/{0}/BeyondItem.json";
    private const string BeyondGitCodeTemplate = "https://raw.gitcode.com/JWJUN233233/Snap.Metadata/raw/main/Genshin/{0}/BeyondItem.json";

    private static readonly TimeSpan ManifestCacheAge = TimeSpan.FromHours(1);
    private static readonly TimeSpan VersionedMetadataCacheAge = TimeSpan.FromDays(30);
    private static readonly TimeSpan BeyondCacheAge = TimeSpan.FromHours(6);

    private readonly IHttpClientFactory _httpClientFactory;
    private readonly ILogger<GachaMetadataService> _logger;
    private readonly SemaphoreSlim _manifestLock = new(1, 1);
    private readonly ConcurrentDictionary<string, SemaphoreSlim> _bucketLocks = new();
    private readonly ConcurrentDictionary<string, object> _memoryCaches = new();

    private NanokaManifest? _manifest;
    private DateTimeOffset _manifestFetchedAt;

    public GachaMetadataService(IHttpClientFactory httpClientFactory, ILogger<GachaMetadataService> logger)
    {
        _httpClientFactory = httpClientFactory;
        _logger = logger;
    }

    public async Task<NanokaManifest?> GetManifestAsync(bool forceRefresh = false, CancellationToken cancellationToken = default)
    {
        if (!forceRefresh && _manifest is not null && DateTimeOffset.UtcNow - _manifestFetchedAt < ManifestCacheAge)
        {
            return _manifest;
        }

        await _manifestLock.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            if (!forceRefresh && _manifest is not null && DateTimeOffset.UtcNow - _manifestFetchedAt < ManifestCacheAge)
            {
                return _manifest;
            }

            string cacheFile = Path.Combine(GachaJsonCacheHelper.GetCacheDirectory("nanoka"), "manifest.json");
            var client = _httpClientFactory.CreateClient();
            var manifest = await GachaJsonCacheHelper.FetchJsonWithFallbackAsync<NanokaManifest>(
                client,
                _logger,
                [NanokaManifestUrl],
                cacheFile,
                ManifestCacheAge,
                forceRefresh,
                cancellationToken: cancellationToken).ConfigureAwait(false);

            if (manifest is not null)
            {
                _manifest = manifest;
                _manifestFetchedAt = DateTimeOffset.UtcNow;
            }

            return _manifest;
        }
        finally
        {
            _manifestLock.Release();
        }
    }

    /// <summary>
    /// Returns the production ("live") version string for the given game, avoiding unreleased beta versions.
    /// </summary>
    public async Task<string?> GetLiveVersionAsync(GachaCardGame game, bool forceRefresh = false, CancellationToken cancellationToken = default)
    {
        var manifest = await GetManifestAsync(forceRefresh, cancellationToken).ConfigureAwait(false);
        return game switch
        {
            GachaCardGame.Genshin or GachaCardGame.GenshinBeyond => manifest?.Gi?.Live,
            GachaCardGame.StarRail => manifest?.Hsr?.Live,
            GachaCardGame.ZZZ => manifest?.Zzz?.Live,
            _ => null,
        };
    }

    public async Task<ResolvedGachaItemMetadata?> ResolveItemAsync(
        GachaCardGame game,
        int itemId,
        GachaCardOptions options,
        CancellationToken cancellationToken = default)
    {
        return game switch
        {
            GachaCardGame.Genshin => await ResolveGenshinItemAsync(itemId, options, cancellationToken).ConfigureAwait(false),
            GachaCardGame.StarRail => await ResolveStarRailItemAsync(itemId, options, cancellationToken).ConfigureAwait(false),
            GachaCardGame.ZZZ => await ResolveZzzItemAsync(itemId, options, cancellationToken).ConfigureAwait(false),
            GachaCardGame.GenshinBeyond => await ResolveBeyondItemAsync(itemId, options, cancellationToken).ConfigureAwait(false),
            _ => null,
        };
    }

    /// <summary>
    /// Validates that all ItemIds present in the user's pulls exist in cached metadata.
    /// </summary>
    public async Task<List<int>> FindMissingMetadataIdsAsync(
        GachaCardGame game,
        IEnumerable<int> itemIds,
        GachaCardOptions options,
        CancellationToken cancellationToken = default)
    {
        var distinctIds = itemIds.Where(id => id > 0).Distinct().ToList();
        if (distinctIds.Count == 0)
        {
            return [];
        }

        switch (game)
        {
            case GachaCardGame.Genshin:
            {
                var chars = await GetNanokaDictAsync<NanokaGenshinCharacter>("gi", "character.json", cancellationToken).ConfigureAwait(false);
                var weapons = await GetNanokaDictAsync<NanokaGenshinWeapon>("gi", "weapon.json", cancellationToken).ConfigureAwait(false);
                return distinctIds.Where(id =>
                {
                    string key = id.ToString(CultureInfo.InvariantCulture);
                    return !chars.ContainsKey(key) && !weapons.ContainsKey(key);
                }).ToList();
            }
            case GachaCardGame.StarRail:
            {
                var chars = await GetNanokaDictAsync<NanokaHsrCharacter>("hsr", "character.json", cancellationToken).ConfigureAwait(false);
                var lightCones = await GetNanokaDictAsync<NanokaHsrLightCone>("hsr", "lightcone.json", cancellationToken).ConfigureAwait(false);
                return distinctIds.Where(id =>
                {
                    string key = id.ToString(CultureInfo.InvariantCulture);
                    return !chars.ContainsKey(key) && !lightCones.ContainsKey(key);
                }).ToList();
            }
            case GachaCardGame.ZZZ:
            {
                var chars = await GetNanokaDictAsync<NanokaZzzCharacter>("zzz", "character.json", cancellationToken).ConfigureAwait(false);
                var weapons = await GetNanokaDictAsync<NanokaZzzWeapon>("zzz", "weapon.json", cancellationToken).ConfigureAwait(false);
                var bangboos = await GetNanokaDictAsync<NanokaZzzBangboo>("zzz", "bangboo.json", cancellationToken).ConfigureAwait(false);
                return distinctIds.Where(id =>
                {
                    string key = id.ToString(CultureInfo.InvariantCulture);
                    return !chars.ContainsKey(key) && !weapons.ContainsKey(key) && !bangboos.ContainsKey(key);
                }).ToList();
            }
            case GachaCardGame.GenshinBeyond:
            {
                var beyond = await GetBeyondItemsAsync(options.Language, options.BeyondMetadataSource, cancellationToken: cancellationToken).ConfigureAwait(false);
                return distinctIds.Where(id => !beyond.ContainsKey(id)).ToList();
            }
            default:
                return [];
        }
    }

    private async Task<ResolvedGachaItemMetadata?> ResolveGenshinItemAsync(int itemId, GachaCardOptions options, CancellationToken cancellationToken)
    {
        string key = itemId.ToString(CultureInfo.InvariantCulture);
        var chars = await GetNanokaDictAsync<NanokaGenshinCharacter>("gi", "character.json", cancellationToken).ConfigureAwait(false);
        if (chars.TryGetValue(key, out var ch) && !string.IsNullOrWhiteSpace(ch.Icon))
        {
            string splashIcon = ch.Icon.Replace("AvatarIcon", "Gacha_AvatarImg", StringComparison.Ordinal);
            string smallIcon = options.PreferGenshinSideIcons
                ? ch.Icon.Replace("AvatarIcon", "AvatarIcon_Side", StringComparison.Ordinal)
                : ch.Icon;

            return new ResolvedGachaItemMetadata
            {
                ItemId = itemId,
                Name = ch.GetLocalizedName(options.Language),
                Rarity = ch.Rank?.Contains("ORANGE", StringComparison.OrdinalIgnoreCase) == true ? 5 : 4,
                IsCharacter = true,
                SplashImageUrl = $"{NanokaAssetsGiBase}/{splashIcon}.webp",
                SmallIconUrl = $"{NanokaAssetsGiBase}/{smallIcon}.webp",
            };
        }

        var weapons = await GetNanokaDictAsync<NanokaGenshinWeapon>("gi", "weapon.json", cancellationToken).ConfigureAwait(false);
        if (weapons.TryGetValue(key, out var wp) && !string.IsNullOrWhiteSpace(wp.Icon))
        {
            string splashIcon = wp.Icon.Replace("UI_", "UI_Gacha_", StringComparison.Ordinal);
            return new ResolvedGachaItemMetadata
            {
                ItemId = itemId,
                Name = wp.GetLocalizedName(options.Language),
                Rarity = wp.Rank,
                IsWeapon = true,
                SplashImageUrl = $"{NanokaAssetsGiBase}/{splashIcon}.webp",
                SmallIconUrl = $"{NanokaAssetsGiBase}/{wp.Icon}.webp",
            };
        }

        return null;
    }

    private async Task<ResolvedGachaItemMetadata?> ResolveStarRailItemAsync(int itemId, GachaCardOptions options, CancellationToken cancellationToken)
    {
        // Star Rail asset URLs resolve directly via item_id without leaking unreleased content.
        // Metadata JSON is still consulted for localized display names and completeness validation.
        string key = itemId.ToString(CultureInfo.InvariantCulture);
        var chars = await GetNanokaDictAsync<NanokaHsrCharacter>("hsr", "character.json", cancellationToken).ConfigureAwait(false);
        if (chars.TryGetValue(key, out var ch))
        {
            return new ResolvedGachaItemMetadata
            {
                ItemId = itemId,
                Name = ch.GetLocalizedName(options.Language),
                Rarity = ch.Rank?.EndsWith('5') == true ? 5 : 4,
                IsCharacter = true,
                SplashImageUrl = $"{NanokaAssetsHsrBase}/avatardrawcard/{itemId}.webp",
                SmallIconUrl = $"{NanokaAssetsHsrBase}/avatarroundicon/{itemId}.webp",
            };
        }

        var lightCones = await GetNanokaDictAsync<NanokaHsrLightCone>("hsr", "lightcone.json", cancellationToken).ConfigureAwait(false);
        if (lightCones.TryGetValue(key, out var lc))
        {
            int rarity = lc.Rank?.EndsWith('5') == true ? 5 : lc.Rank?.EndsWith('4') == true ? 4 : 3;
            return new ResolvedGachaItemMetadata
            {
                ItemId = itemId,
                Name = lc.GetLocalizedName(options.Language),
                Rarity = rarity,
                IsWeapon = true,
                SplashImageUrl = $"{NanokaAssetsHsrBase}/lightconemaxfigures/{itemId}.webp",
                SmallIconUrl = $"{NanokaAssetsHsrBase}/lightconemediumicon/{itemId}.webp",
            };
        }

        bool isLightConeById = itemId >= 20000;
        return new ResolvedGachaItemMetadata
        {
            ItemId = itemId,
            IsCharacter = !isLightConeById,
            IsWeapon = isLightConeById,
            SplashImageUrl = isLightConeById
                ? $"{NanokaAssetsHsrBase}/lightconemaxfigures/{itemId}.webp"
                : $"{NanokaAssetsHsrBase}/avatardrawcard/{itemId}.webp",
            SmallIconUrl = isLightConeById
                ? $"{NanokaAssetsHsrBase}/lightconemediumicon/{itemId}.webp"
                : $"{NanokaAssetsHsrBase}/avatarroundicon/{itemId}.webp",
        };
    }

    private async Task<ResolvedGachaItemMetadata?> ResolveZzzItemAsync(int itemId, GachaCardOptions options, CancellationToken cancellationToken)
    {
        string key = itemId.ToString(CultureInfo.InvariantCulture);
        var chars = await GetNanokaDictAsync<NanokaZzzCharacter>("zzz", "character.json", cancellationToken).ConfigureAwait(false);
        if (chars.TryGetValue(key, out var ch) && !string.IsNullOrWhiteSpace(ch.Icon))
        {
            string selectIcon = ch.Icon.Replace("IconRole", "IconRoleSelect", StringComparison.Ordinal);
            return new ResolvedGachaItemMetadata
            {
                ItemId = itemId,
                Name = ch.GetLocalizedName(options.Language),
                Rarity = ch.Rank,
                IsCharacter = true,
                SplashImageUrl = $"{NanokaAssetsZzzBase}/{ch.Icon}.webp",
                SmallIconUrl = $"{NanokaAssetsZzzBase}/{selectIcon}.webp",
            };
        }

        var weapons = await GetNanokaDictAsync<NanokaZzzWeapon>("zzz", "weapon.json", cancellationToken).ConfigureAwait(false);
        if (weapons.TryGetValue(key, out var wp) && !string.IsNullOrWhiteSpace(wp.Icon))
        {
            return new ResolvedGachaItemMetadata
            {
                ItemId = itemId,
                Name = wp.GetLocalizedName(options.Language),
                Rarity = wp.Rank,
                IsWeapon = true,
                SplashImageUrl = $"{NanokaAssetsZzzBase}/{wp.Icon}.webp",
                SmallIconUrl = $"{NanokaAssetsZzzBase}/{wp.Icon}.webp",
            };
        }

        var bangboos = await GetNanokaDictAsync<NanokaZzzBangboo>("zzz", "bangboo.json", cancellationToken).ConfigureAwait(false);
        if (bangboos.TryGetValue(key, out var bb) && !string.IsNullOrWhiteSpace(bb.Icon))
        {
            string iconName = Path.GetFileNameWithoutExtension(bb.Icon);
            return new ResolvedGachaItemMetadata
            {
                ItemId = itemId,
                Name = bb.GetLocalizedName(options.Language),
                Rarity = bb.Rank,
                IsBangboo = true,
                SplashImageUrl = $"{NanokaAssetsZzzBase}/{iconName}.webp",
                SmallIconUrl = $"{NanokaAssetsZzzBase}/{iconName}.webp",
            };
        }

        return null;
    }

    private async Task<ResolvedGachaItemMetadata?> ResolveBeyondItemAsync(int itemId, GachaCardOptions options, CancellationToken cancellationToken)
    {
        var items = await GetBeyondItemsAsync(options.Language, options.BeyondMetadataSource, cancellationToken: cancellationToken).ConfigureAwait(false);
        if (!items.TryGetValue(itemId, out var item) || string.IsNullOrWhiteSpace(item.Icon))
        {
            return null;
        }

        string url = $"{NanokaAssetsGiBase}/{item.Icon}.webp";
        return new ResolvedGachaItemMetadata
        {
            ItemId = itemId,
            Name = item.Name,
            Rarity = item.RankLevel,
            SplashImageUrl = url,
            SmallIconUrl = url,
        };
    }

    public async Task<IReadOnlyDictionary<int, BeyondMetadataItem>> GetBeyondItemsAsync(
        string? language,
        BeyondMetadataSource primarySource = BeyondMetadataSource.GitHub,
        bool forceRefresh = false,
        CancellationToken cancellationToken = default)
    {
        string langCode = GenshinBeyondGachaMetadata.GetLanguageCode(language);
        string cacheKey = $"beyond:{langCode}";

        if (!forceRefresh && _memoryCaches.TryGetValue(cacheKey, out var cachedObj) && cachedObj is IReadOnlyDictionary<int, BeyondMetadataItem> memDict)
        {
            return memDict;
        }

        var bucketLock = _bucketLocks.GetOrAdd(cacheKey, _ => new SemaphoreSlim(1, 1));
        await bucketLock.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            if (!forceRefresh && _memoryCaches.TryGetValue(cacheKey, out cachedObj) && cachedObj is IReadOnlyDictionary<int, BeyondMetadataItem> memDict2)
            {
                return memDict2;
            }

            string gitHubUrl = string.Format(CultureInfo.InvariantCulture, BeyondGitHubTemplate, langCode);
            string gitCodeUrl = string.Format(CultureInfo.InvariantCulture, BeyondGitCodeTemplate, langCode);
            string[] urls = primarySource == BeyondMetadataSource.GitCode
                ? [gitCodeUrl, gitHubUrl]
                : [gitHubUrl, gitCodeUrl];

            string cacheFile = Path.Combine(GachaJsonCacheHelper.GetCacheDirectory("beyond"), $"BeyondItem_{langCode}.json");
            var client = _httpClientFactory.CreateClient();
            var list = await GachaJsonCacheHelper.FetchJsonWithFallbackAsync<List<BeyondMetadataItem>>(
                client,
                _logger,
                urls,
                cacheFile,
                BeyondCacheAge,
                forceRefresh,
                cancellationToken: cancellationToken).ConfigureAwait(false);

            var dict = (list ?? [])
                .GroupBy(x => x.Id)
                .ToDictionary(g => g.Key, g => g.First());

            if (dict.Count > 0)
            {
                _memoryCaches[cacheKey] = dict;
            }

            return dict;
        }
        finally
        {
            bucketLock.Release();
        }
    }

    private async Task<IReadOnlyDictionary<string, T>> GetNanokaDictAsync<T>(
        string nanokaGameKey,
        string fileName,
        CancellationToken cancellationToken)
    {
        var manifest = await GetManifestAsync(cancellationToken: cancellationToken).ConfigureAwait(false);
        string? liveVersion = nanokaGameKey switch
        {
            "gi" => manifest?.Gi?.Live,
            "hsr" => manifest?.Hsr?.Live,
            "zzz" => manifest?.Zzz?.Live,
            _ => null,
        };

        if (string.IsNullOrWhiteSpace(liveVersion))
        {
            return new Dictionary<string, T>();
        }

        string cacheKey = $"nanoka:{nanokaGameKey}:{liveVersion}:{fileName}";
        if (_memoryCaches.TryGetValue(cacheKey, out var cachedObj) && cachedObj is IReadOnlyDictionary<string, T> memDict)
        {
            return memDict;
        }

        var bucketLock = _bucketLocks.GetOrAdd(cacheKey, _ => new SemaphoreSlim(1, 1));
        await bucketLock.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            if (_memoryCaches.TryGetValue(cacheKey, out cachedObj) && cachedObj is IReadOnlyDictionary<string, T> memDict2)
            {
                return memDict2;
            }

            string url = $"https://static.nanoka.cc/{nanokaGameKey}/{liveVersion}/{fileName}";
            string safeVersion = liveVersion.Replace('/', '_').Replace('\\', '_');
            string cacheFile = Path.Combine(GachaJsonCacheHelper.GetCacheDirectory("nanoka", nanokaGameKey, safeVersion), fileName);

            var client = _httpClientFactory.CreateClient();
            var dict = await GachaJsonCacheHelper.FetchJsonWithFallbackAsync<Dictionary<string, T>>(
                client,
                _logger,
                [url],
                cacheFile,
                VersionedMetadataCacheAge,
                cancellationToken: cancellationToken).ConfigureAwait(false);

            var result = dict ?? new Dictionary<string, T>();
            if (result.Count > 0)
            {
                _memoryCaches[cacheKey] = result;
            }

            return result;
        }
        finally
        {
            bucketLock.Release();
        }
    }
}
