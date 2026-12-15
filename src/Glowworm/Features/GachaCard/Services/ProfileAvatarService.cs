using Glowworm.Features.GachaCard.Models;
using Glowworm.Helpers;
using Microsoft.Extensions.Logging;
using Microsoft.Graphics.Canvas.Text;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;

namespace Glowworm.Features.GachaCard.Services;

/// <summary>
/// Manages HoYoLAB / miYouShe avatar sets, local official Miliastra Wonderland avatars,
/// dynamic Profile Selector tab visibility, avatar file caching, and system/user font enumeration.
/// </summary>
public sealed class ProfileAvatarService
{
    public const string HoYoLabAvatarSetUrl = "https://bbs-api-os.hoyolab.com/community/misc/api/avatar_set";
    public const string MiYouSheAvatarSetUrl = "https://bbs-api-static.miyoushe.com/misc/wapi/avatar_set";

    private static readonly TimeSpan AvatarSetCacheAge = TimeSpan.FromHours(24);

    private readonly IHttpClientFactory _httpClientFactory;
    private readonly IEnkaProfileProvider _enkaProfileProvider;
    private readonly ILogger<ProfileAvatarService> _logger;

    private readonly SemaphoreSlim _hoyolabLock = new(1, 1);
    private readonly SemaphoreSlim _miyousheLock = new(1, 1);

    private AvatarSetApiResponse? _cachedHoYoLab;
    private DateTimeOffset _hoyolabFetchedAt;

    private AvatarSetApiResponse? _cachedMiYouShe;
    private DateTimeOffset _miyousheFetchedAt;

    public ProfileAvatarService(
        IHttpClientFactory httpClientFactory,
        IEnkaProfileProvider enkaProfileProvider,
        ILogger<ProfileAvatarService> logger)
    {
        _httpClientFactory = httpClientFactory;
        _enkaProfileProvider = enkaProfileProvider;
        _logger = logger;
    }

    public Task<IReadOnlyList<ProfileAvatarCategoryGroup>> GetHoYoLabAvatarsAsync(
        GachaCardGame? prioritizeGame = null,
        bool forceRefresh = false,
        CancellationToken cancellationToken = default)
        => GetRemoteAvatarCategoriesAsync(
            ProfileAvatarSourceKind.HoYoLab,
            HoYoLabAvatarSetUrl,
            "hoyolab_avatar_set.json",
            _hoyolabLock,
            () => (_cachedHoYoLab, _hoyolabFetchedAt),
            res =>
            {
                _cachedHoYoLab = res;
                _hoyolabFetchedAt = DateTimeOffset.UtcNow;
            },
            prioritizeGame,
            forceRefresh,
            cancellationToken);

    public Task<IReadOnlyList<ProfileAvatarCategoryGroup>> GetMiYouSheAvatarsAsync(
        GachaCardGame? prioritizeGame = null,
        bool forceRefresh = false,
        CancellationToken cancellationToken = default)
        => GetRemoteAvatarCategoriesAsync(
            ProfileAvatarSourceKind.MiYouShe,
            MiYouSheAvatarSetUrl,
            "miyoushe_avatar_set.json",
            _miyousheLock,
            () => (_cachedMiYouShe, _miyousheFetchedAt),
            res =>
            {
                _cachedMiYouShe = res;
                _miyousheFetchedAt = DateTimeOffset.UtcNow;
            },
            prioritizeGame,
            forceRefresh,
            cancellationToken);

    /// <summary>
    /// Discovers local Miliastra Wonderland avatars taken on the official full PC client.
    /// Returns an empty list when running in standalone mode (<paramref name="isLocalAppDataAvailable"/> is false).
    /// Cloud game avatars are intentionally unsupported and never scanned.
    /// </summary>
    public IReadOnlyList<ProfileAvatarEntry> GetLocalMiliastraAvatars(bool isLocalAppDataAvailable)
    {
        if (!isLocalAppDataAvailable)
        {
            return [];
        }

        var entriesByKey = new Dictionary<string, (ProfileAvatarEntry Entry, DateTime Timestamp)>(StringComparer.OrdinalIgnoreCase);

        string? backupFolder = ResolveBackupFolder();
        if (!string.IsNullOrWhiteSpace(backupFolder) && Directory.Exists(backupFolder))
        {
            TryAddLocalAvatarFiles(
                Directory.EnumerateFiles(backupFolder, "*.png", SearchOption.TopDirectoryOnly),
                entriesByKey,
                overwriteExisting: true);
        }

        string localAppDataLow = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),
            "AppData",
            "LocalLow");

        string[] officialClientFolders =
        [
            Path.Combine(localAppDataLow, "miHoYo", "Genshin Impact", "webres", "BeyondSelfProfile"),
            Path.Combine(localAppDataLow, "miHoYo", "原神", "webres", "BeyondSelfProfile"),
        ];

        foreach (string folder in officialClientFolders)
        {
            if (!Directory.Exists(folder))
            {
                continue;
            }

            try
            {
                var files = Directory.EnumerateFiles(folder, "NormalSizeBeyondProfile_*", SearchOption.TopDirectoryOnly)
                    .Where(f => string.IsNullOrEmpty(Path.GetExtension(f)));
                TryAddLocalAvatarFiles(files, entriesByKey, overwriteExisting: false);
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "Failed scanning official BeyondSelfProfile folder {Folder}", folder);
            }
        }

        return entriesByKey.Values
            .OrderByDescending(x => x.Timestamp)
            .Select(x => x.Entry)
            .ToList();
    }

    /// <summary>
    /// Builds the dynamic Profile Selector tab descriptors based on runtime context,
    /// available local Miliastra avatars, and Enka.Dotnet provider availability.
    /// </summary>
    public async Task<IReadOnlyList<ProfileAvatarTabDescriptor>> GetSelectorTabsAsync(
        GachaCardGame game,
        IGachaDataProvider dataProvider,
        bool forceRefresh = false,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(dataProvider);

        var hoyolabTask = GetHoYoLabAvatarsAsync(game, forceRefresh, cancellationToken);
        var miyousheTask = GetMiYouSheAvatarsAsync(game, forceRefresh, cancellationToken);
        var miliastraItems = GetLocalMiliastraAvatars(dataProvider.IsLocalAppDataAvailable);

        var hoyolabCategories = await hoyolabTask.ConfigureAwait(false);
        var miyousheCategories = await miyousheTask.ConfigureAwait(false);

        bool hasMiliastra = dataProvider.IsLocalAppDataAvailable && miliastraItems.Count > 0;
        bool hasEnka = _enkaProfileProvider.IsAvailable && _enkaProfileProvider.SupportsGame(game);

        var tabs = new List<ProfileAvatarTabDescriptor>
        {
            new()
            {
                SourceKind = ProfileAvatarSourceKind.HoYoLab,
                Title = "HoYoLAB",
                IsVisible = hoyolabCategories.Count > 0,
                UnavailableReason = hoyolabCategories.Count == 0 ? "HoYoLAB avatar catalog unavailable." : null,
                Categories = hoyolabCategories.ToList(),
            },
            new()
            {
                SourceKind = ProfileAvatarSourceKind.MiYouShe,
                Title = "miYouShe",
                IsVisible = miyousheCategories.Count > 0,
                UnavailableReason = miyousheCategories.Count == 0 ? "miYouShe avatar catalog unavailable." : null,
                Categories = miyousheCategories.ToList(),
            },
            new()
            {
                SourceKind = ProfileAvatarSourceKind.MiliastraLocal,
                Title = "Miliastra Avatar",
                IsVisible = hasMiliastra,
                UnavailableReason = !dataProvider.IsLocalAppDataAvailable
                    ? "Miliastra local avatars are unavailable in standalone mode."
                    : miliastraItems.Count == 0
                        ? "No local Miliastra Wonderland avatars found from the official PC client."
                        : null,
                Categories = hasMiliastra
                    ? [new ProfileAvatarCategoryGroup { Name = "Miliastra Wonderland", MappedGame = GachaCardGame.GenshinBeyond, Items = miliastraItems.ToList() }]
                    : [],
            },
            new()
            {
                SourceKind = ProfileAvatarSourceKind.UidLookup,
                Title = "UID Profile (Enka)",
                IsVisible = hasEnka,
                UnavailableReason = hasEnka ? null : "UID profile lookup is not enabled.",
            },
            new()
            {
                SourceKind = ProfileAvatarSourceKind.CustomFile,
                Title = "Custom Image",
                IsVisible = true,
            },
        };

        return tabs;
    }

    public Task<EnkaProfileResult?> TryLookupUidProfileAsync(
        GachaCardGame game,
        long uid,
        CancellationToken cancellationToken = default)
    {
        if (uid <= 0 || !_enkaProfileProvider.IsAvailable || !_enkaProfileProvider.SupportsGame(game))
        {
            return Task.FromResult<EnkaProfileResult?>(null);
        }

        return _enkaProfileProvider.GetProfileByUidAsync(game, uid, cancellationToken);
    }

    /// <summary>
    /// Resolves a remote URL or local file path (including extensionless Miliastra files)
    /// into a ready-to-load local image path.
    /// </summary>
    public async Task<string?> ResolveAvatarLocalPathAsync(
        string? avatarSource,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(avatarSource))
        {
            return null;
        }

        if (Uri.TryCreate(avatarSource, UriKind.Absolute, out var uri) &&
            (uri.Scheme.Equals(Uri.UriSchemeHttp, StringComparison.OrdinalIgnoreCase) ||
             uri.Scheme.Equals(Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase)))
        {
            try
            {
                return await FileCache.GetFromCacheAsync(uri, throwOnError: false, cancellationToken).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "Failed caching profile avatar URL {Url}", avatarSource);
                return null;
            }
        }

        try
        {
            if (!File.Exists(avatarSource))
            {
                return null;
            }

            if (string.IsNullOrEmpty(Path.GetExtension(avatarSource)))
            {
                string cacheDir = GachaJsonCacheHelper.GetCacheDirectory("miliastra_avatars");
                string cachedPng = Path.Combine(cacheDir, Path.GetFileName(avatarSource) + ".png");
                if (!File.Exists(cachedPng))
                {
                    File.Copy(avatarSource, cachedPng, overwrite: true);
                }

                return cachedPng;
            }

            return avatarSource;
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Failed resolving local profile avatar {Path}", avatarSource);
            return null;
        }
    }

    /// <summary>
    /// Returns all system and user-installed font family names available via DirectWrite.
    /// </summary>
    public IReadOnlyList<string> GetInstalledFontFamilies()
    {
        try
        {
            return CanvasTextFormat.GetSystemFontFamilies()
                .Where(f => !string.IsNullOrWhiteSpace(f))
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .OrderBy(f => f, StringComparer.OrdinalIgnoreCase)
                .ToList();
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Failed enumerating installed system font families");
            return [];
        }
    }

    private async Task<IReadOnlyList<ProfileAvatarCategoryGroup>> GetRemoteAvatarCategoriesAsync(
        ProfileAvatarSourceKind sourceKind,
        string url,
        string cacheFileName,
        SemaphoreSlim gate,
        Func<(AvatarSetApiResponse? Response, DateTimeOffset FetchedAt)> getCache,
        Action<AvatarSetApiResponse> setCache,
        GachaCardGame? prioritizeGame,
        bool forceRefresh,
        CancellationToken cancellationToken)
    {
        var (cached, fetchedAt) = getCache();
        if (forceRefresh || cached is null || DateTimeOffset.UtcNow - fetchedAt >= AvatarSetCacheAge)
        {
            await gate.WaitAsync(cancellationToken).ConfigureAwait(false);
            try
            {
                (cached, fetchedAt) = getCache();
                if (forceRefresh || cached is null || DateTimeOffset.UtcNow - fetchedAt >= AvatarSetCacheAge)
                {
                    string cacheFile = Path.Combine(GachaJsonCacheHelper.GetCacheDirectory("avatars"), cacheFileName);
                    var client = _httpClientFactory.CreateClient();
                    var result = await GachaJsonCacheHelper.FetchJsonWithFallbackAsync<AvatarSetApiResponse>(
                        client,
                        _logger,
                        [url],
                        cacheFile,
                        AvatarSetCacheAge,
                        forceRefresh,
                        cancellationToken: cancellationToken).ConfigureAwait(false);

                    if (result is { Retcode: 0, Data: not null })
                    {
                        setCache(result);
                        cached = result;
                    }
                }
            }
            finally
            {
                gate.Release();
            }
        }

        if (cached?.Data?.List is null)
        {
            return [];
        }

        var groups = new List<ProfileAvatarCategoryGroup>();
        foreach (var category in cached.Data.List)
        {
            string categoryName = string.IsNullOrWhiteSpace(category.Name) ? "Other" : category.Name.Trim();
            GachaCardGame? mappedGame = MapCategoryNameToGame(categoryName);

            var items = category.List
                .Where(i => !string.IsNullOrWhiteSpace(i.Icon) &&
                            (string.IsNullOrWhiteSpace(i.Status) || i.Status.Equals("published", StringComparison.OrdinalIgnoreCase)))
                .Select(i => new ProfileAvatarEntry
                {
                    Id = i.Id,
                    Name = string.IsNullOrWhiteSpace(i.Name) ? $"#{i.Id}" : i.Name.Trim(),
                    Source = i.Icon!.Trim(),
                    SourceKind = sourceKind,
                    CategoryName = categoryName,
                    MappedGame = mappedGame,
                    IsLocalFile = false,
                })
                .ToList();

            if (items.Count > 0)
            {
                groups.Add(new ProfileAvatarCategoryGroup
                {
                    Name = categoryName,
                    MappedGame = mappedGame,
                    Items = items,
                });
            }
        }

        if (prioritizeGame is not null)
        {
            GachaCardGame target = prioritizeGame.Value == GachaCardGame.GenshinBeyond
                ? GachaCardGame.Genshin
                : prioritizeGame.Value;

            groups = groups
                .OrderByDescending(g => g.MappedGame == target)
                .ToList();
        }

        return groups;
    }

    private void TryAddLocalAvatarFiles(
        IEnumerable<string> files,
        Dictionary<string, (ProfileAvatarEntry Entry, DateTime Timestamp)> entriesByKey,
        bool overwriteExisting)
    {
        foreach (string file in files)
        {
            try
            {
                string key = Path.GetFileNameWithoutExtension(file);
                if (string.IsNullOrWhiteSpace(key))
                {
                    continue;
                }

                if (!overwriteExisting && entriesByKey.ContainsKey(key))
                {
                    continue;
                }

                DateTime timestamp = File.GetCreationTimeUtc(file);
                entriesByKey[key] = (new ProfileAvatarEntry
                {
                    Id = 0,
                    Name = key,
                    Source = file,
                    SourceKind = ProfileAvatarSourceKind.MiliastraLocal,
                    CategoryName = "Miliastra Wonderland",
                    MappedGame = GachaCardGame.GenshinBeyond,
                    IsLocalFile = true,
                }, timestamp);
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "Failed inspecting local Miliastra avatar file {File}", file);
            }
        }
    }

    private static string? ResolveBackupFolder()
    {
        if (!string.IsNullOrWhiteSpace(AppConfig.BeyondProfilePicturesBackupFolder))
        {
            return AppConfig.BeyondProfilePicturesBackupFolder;
        }

        return string.IsNullOrWhiteSpace(AppConfig.UserDataFolder)
            ? null
            : Path.Combine(AppConfig.UserDataFolder, "BeyondProfilePictures");
    }

    private static GachaCardGame? MapCategoryNameToGame(string categoryName)
    {
        if (categoryName.Contains("原神", StringComparison.OrdinalIgnoreCase) ||
            categoryName.Contains("Genshin", StringComparison.OrdinalIgnoreCase))
        {
            return GachaCardGame.Genshin;
        }

        if (categoryName.Contains("星穹", StringComparison.OrdinalIgnoreCase) ||
            categoryName.Contains("崩坏RPG", StringComparison.OrdinalIgnoreCase) ||
            categoryName.Contains("Star Rail", StringComparison.OrdinalIgnoreCase))
        {
            return GachaCardGame.StarRail;
        }

        if (categoryName.Contains("绝区零", StringComparison.OrdinalIgnoreCase) ||
            categoryName.Contains("Zenless", StringComparison.OrdinalIgnoreCase))
        {
            return GachaCardGame.ZZZ;
        }

        return null;
    }
}
