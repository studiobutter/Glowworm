using Glowworm.Features.GachaCard.Models;
using Microsoft.Extensions.Logging;
using System;
using System.Collections.Generic;
using System.IO;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;

namespace Glowworm.Features.GachaCard.Services;

/// <summary>
/// Manages remote feature flags (flags.json) and ZZZ agent layout positioning config (zzz_agent_pos.json).
/// </summary>
public sealed class GachaCardConfigService
{
    public const string FlagsUrl = "https://gacha.studiobutter.io.vn/card-config/flags.json";
    public const string ZzzAgentPosUrl = "https://gacha.studiobutter.io.vn/card-config/zzz_agent_pos.json";

    private static readonly TimeSpan FlagsCacheAge = TimeSpan.FromMinutes(15);
    private static readonly TimeSpan LayoutCacheAge = TimeSpan.FromHours(6);

    private readonly IHttpClientFactory _httpClientFactory;
    private readonly ILogger<GachaCardConfigService> _logger;
    private readonly SemaphoreSlim _flagsLock = new(1, 1);
    private readonly SemaphoreSlim _layoutLock = new(1, 1);

    private GachaCardFeatureFlagsRoot? _cachedFlags;
    private DateTimeOffset _flagsFetchedAt;

    private Dictionary<string, ZZZAgentLayoutConfig>? _cachedZzzLayouts;
    private DateTimeOffset _layoutsFetchedAt;

    public GachaCardConfigService(IHttpClientFactory httpClientFactory, ILogger<GachaCardConfigService> logger)
    {
        _httpClientFactory = httpClientFactory;
        _logger = logger;
    }

    public async Task<GachaCardFeatureFlagsRoot?> GetFeatureFlagsAsync(bool forceRefresh = false, CancellationToken cancellationToken = default)
    {
        if (!forceRefresh && _cachedFlags is not null && DateTimeOffset.UtcNow - _flagsFetchedAt < FlagsCacheAge)
        {
            return _cachedFlags;
        }

        await _flagsLock.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            if (!forceRefresh && _cachedFlags is not null && DateTimeOffset.UtcNow - _flagsFetchedAt < FlagsCacheAge)
            {
                return _cachedFlags;
            }

            string cacheFile = Path.Combine(GachaJsonCacheHelper.GetCacheDirectory("config"), "flags.json");
            var client = _httpClientFactory.CreateClient();
            var result = await GachaJsonCacheHelper.FetchJsonWithFallbackAsync<GachaCardFeatureFlagsRoot>(
                client,
                _logger,
                [FlagsUrl],
                cacheFile,
                FlagsCacheAge,
                forceRefresh,
                cancellationToken: cancellationToken).ConfigureAwait(false);

            if (result is not null)
            {
                _cachedFlags = result;
                _flagsFetchedAt = DateTimeOffset.UtcNow;
            }

            return _cachedFlags;
        }
        finally
        {
            _flagsLock.Release();
        }
    }

    public async Task<GachaCardFeatureFlagStatus> GetGameFlagStatusAsync(
        GachaCardGame game,
        bool forceRefresh = false,
        CancellationToken cancellationToken = default)
    {
        var flags = await GetFeatureFlagsAsync(forceRefresh, cancellationToken).ConfigureAwait(false);
        if (flags?.FeatureFlags is null)
        {
            return GachaCardFeatureFlagStatus.Enabled;
        }

        string key = game.ToFlagKey();
        if (!flags.FeatureFlags.TryGetValue(key, out var entries) || entries is null || entries.Count == 0)
        {
            return GachaCardFeatureFlagStatus.Enabled;
        }

        foreach (var entry in entries)
        {
            if (entry.Disable)
            {
                return new GachaCardFeatureFlagStatus
                {
                    IsDisabled = true,
                    Reason = entry.Reason,
                };
            }
        }

        return GachaCardFeatureFlagStatus.Enabled;
    }

    public async Task<IReadOnlyDictionary<string, ZZZAgentLayoutConfig>> GetZzzAgentLayoutsAsync(
        bool forceRefresh = false,
        CancellationToken cancellationToken = default)
    {
        if (!forceRefresh && _cachedZzzLayouts is not null && DateTimeOffset.UtcNow - _layoutsFetchedAt < LayoutCacheAge)
        {
            return _cachedZzzLayouts;
        }

        await _layoutLock.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            if (!forceRefresh && _cachedZzzLayouts is not null && DateTimeOffset.UtcNow - _layoutsFetchedAt < LayoutCacheAge)
            {
                return _cachedZzzLayouts;
            }

            string cacheFile = Path.Combine(GachaJsonCacheHelper.GetCacheDirectory("config"), "zzz_agent_pos.json");
            var client = _httpClientFactory.CreateClient();
            var result = await GachaJsonCacheHelper.FetchJsonWithFallbackAsync<Dictionary<string, ZZZAgentLayoutConfig>>(
                client,
                _logger,
                [ZzzAgentPosUrl],
                cacheFile,
                LayoutCacheAge,
                forceRefresh,
                cancellationToken: cancellationToken).ConfigureAwait(false);

            if (result is not null)
            {
                _cachedZzzLayouts = result;
                _layoutsFetchedAt = DateTimeOffset.UtcNow;
            }

            return _cachedZzzLayouts ?? new Dictionary<string, ZZZAgentLayoutConfig>();
        }
        finally
        {
            _layoutLock.Release();
        }
    }

    public async Task<ZZZAgentLayoutConfig> GetZzzAgentLayoutAsync(
        int itemId,
        bool forceRefresh = false,
        CancellationToken cancellationToken = default)
    {
        var layouts = await GetZzzAgentLayoutsAsync(forceRefresh, cancellationToken).ConfigureAwait(false);
        if (layouts.TryGetValue(itemId.ToString(), out var specific))
        {
            return specific;
        }

        if (layouts.TryGetValue("fallback", out var remoteFallback))
        {
            return new ZZZAgentLayoutConfig
            {
                Anchor = remoteFallback.Anchor,
                OffsetX = remoteFallback.OffsetX,
                OffsetY = remoteFallback.OffsetY,
                Scale = remoteFallback.Scale,
                Bounds = remoteFallback.Bounds,
                Source = remoteFallback.Source,
                IsFallback = true,
            };
        }

        return ZZZAgentLayoutConfig.CreateDefaultFallback();
    }
}
