using Glowworm.Core;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using System.Text.Json;

namespace Glowworm.Features.GachaCard;

public sealed class GachaCardAssetProvider
{
    private const string NanokaBaseUrl = "https://static.nanoka.cc";
    private const string ManifestUrl = "https://static.nanoka.cc/manifest.json";
    private const string ZZZLayoutUrl = "https://gacha.studiobutter.io.vn/card-config/zzz_agent_pos.json";
    private const string FeatureFlagsUrl = "https://gacha.studiobutter.io.vn/flags.json";

    private readonly HttpClient _httpClient;
    private readonly JsonSerializerOptions _jsonOptions = new() { PropertyNameCaseInsensitive = true };
    private readonly SemaphoreSlim _refreshLock = new(1, 1);

    private IReadOnlyDictionary<string, string>? _liveVersions;
    private IReadOnlyDictionary<int, ZZZAgentLayout>? _zzzLayouts;
    private GachaCardFeatureFlags? _featureFlags;

    public GachaCardAssetProvider(IHttpClientFactory httpClientFactory)
    {
        _httpClient = httpClientFactory.CreateClient();
    }

    public async Task<GachaCardFeatureFlags> GetFeatureFlagsAsync(CancellationToken cancellationToken = default)
    {
        if (_featureFlags is not null)
        {
            return _featureFlags;
        }

        await _refreshLock.WaitAsync(cancellationToken);
        try
        {
            if (_featureFlags is not null)
            {
                return _featureFlags;
            }

            using var document = await GetJsonDocumentAsync(FeatureFlagsUrl, cancellationToken);
            if (document is null)
            {
                return _featureFlags = new GachaCardFeatureFlags();
            }

            var root = document.RootElement;
            _featureFlags = new GachaCardFeatureFlags
            {
                GachaCardEnabled = GetFlag(root, "gacha_card", "gachaCard", "enabled"),
                GenshinEnabled = GetFlag(root, "gi", "genshin"),
                StarRailEnabled = GetFlag(root, "hsr", "starRail", "starrail"),
                ZZZEnabled = GetFlag(root, "zzz", "zenless"),
                MiliastraEnabled = GetFlag(root, "miliastra", "beyond"),
                GachaLogCollectionEnabled = GetFlag(root, "gacha_log_collection", "gachaLogCollection"),
                ImageExportEnabled = GetFlag(root, "image_export", "imageExport", "card_export"),
            };
            return _featureFlags;
        }
        finally
        {
            _refreshLock.Release();
        }
    }

    public async Task<IReadOnlyDictionary<string, string>> GetLiveVersionsAsync(CancellationToken cancellationToken = default)
    {
        if (_liveVersions is not null)
        {
            return _liveVersions;
        }

        await _refreshLock.WaitAsync(cancellationToken);
        try
        {
            if (_liveVersions is not null)
            {
                return _liveVersions;
            }

            using var document = await GetJsonDocumentAsync(ManifestUrl, cancellationToken);
            var result = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            if (document is not null)
            {
                foreach (var property in document.RootElement.EnumerateObject())
                {
                    if (property.Value.TryGetProperty("live", out var live) &&
                        live.ValueKind == JsonValueKind.String)
                    {
                        result[property.Name] = live.GetString()!;
                    }
                }
            }
            _liveVersions = result;
            return _liveVersions;
        }
        finally
        {
            _refreshLock.Release();
        }
    }

    public async Task<GachaCardItem?> ResolveItemAsync(
        GameBiz gameBiz,
        int itemId,
        string name,
        int rankType,
        CancellationToken cancellationToken = default)
    {
        if (gameBiz.ToGame() == GameBiz.hk4e)
        {
            var versions = await GetLiveVersionsAsync(cancellationToken);
            if (!versions.TryGetValue("gi", out var version))
            {
                return null;
            }

            var character = await FindMetadataItemAsync(
                $"{NanokaBaseUrl}/gi/{version}/character.json",
                itemId,
                cancellationToken);
            if (character is not null)
            {
                var avatarIcon = GetMetadataIcon(character.Value);
                var fullIcon = avatarIcon.Replace("AvatarIcon", "Gacha_AvatarImg");
                return new GachaCardItem(itemId, name, rankType, GachaCardItemKind.Character,
                    BuildGenshinAssetUrl(avatarIcon),
                    BuildGenshinAssetUrl(fullIcon));
            }

            var weapon = await FindMetadataItemAsync(
                $"{NanokaBaseUrl}/gi/{version}/weapon.json",
                itemId,
                cancellationToken);
            if (weapon is not null)
            {
                var icon = GetMetadataIcon(weapon.Value);
                var fullIcon = icon.Replace("UI_", "UI_Gacha_", StringComparison.Ordinal);
                return new GachaCardItem(itemId, name, rankType, GachaCardItemKind.Weapon,
                    BuildGenshinAssetUrl(icon),
                    BuildGenshinAssetUrl(fullIcon));
            }
        }
        else if (gameBiz.ToGame() == GameBiz.hkrpg)
        {
            var kind = rankType == 5 || rankType == 4
                ? GachaCardItemKind.Character
                : GachaCardItemKind.Character;

            // Star Rail character data is keyed directly by item ID. The caller can
            // distinguish light cones from pull data; item-ID-only URLs still avoid beta metadata.
            var isLightCone = name.Contains("cone", StringComparison.OrdinalIgnoreCase);
            if (isLightCone)
            {
                return new GachaCardItem(itemId, name, rankType, GachaCardItemKind.LightCone,
                    $"{NanokaBaseUrl}/assets/hsr/lightconemediumicon/{itemId}.webp",
                    $"{NanokaBaseUrl}/assets/hsr/lightconemaxfigures/{itemId}.webp");
            }

            return new GachaCardItem(itemId, name, rankType, kind,
                $"{NanokaBaseUrl}/assets/hsr/avatarroundicon/{itemId}.webp",
                $"{NanokaBaseUrl}/assets/hsr/avatardrawcard/{itemId}.webp");
        }
        else if (gameBiz.ToGame() == GameBiz.nap)
        {
            var kind = await ResolveZZZKindAsync(itemId, name, cancellationToken);
            var metadataIcon = await ResolveZZZIconAsync(itemId, cancellationToken);
            if (kind == GachaCardItemKind.WEngine)
            {
                return new GachaCardItem(itemId, name, rankType, kind,
                    metadataIcon is null ? null : $"{NanokaBaseUrl}/assets/zzz/{metadataIcon}.webp",
                    null);
            }

            return new GachaCardItem(itemId, name, rankType, GachaCardItemKind.Character,
                $"{NanokaBaseUrl}/assets/zzz/{metadataIcon?.Replace("IconRole", "IconRoleSelect")}.webp",
                $"{NanokaBaseUrl}/assets/zzz/{metadataIcon}.webp");
        }

        return null;
    }

    public async Task<IReadOnlyDictionary<int, ZZZAgentLayout>> GetZZZLayoutsAsync(CancellationToken cancellationToken = default)
    {
        if (_zzzLayouts is not null)
        {
            return _zzzLayouts;
        }

        await _refreshLock.WaitAsync(cancellationToken);
        try
        {
            if (_zzzLayouts is not null)
            {
                return _zzzLayouts;
            }

            using var document = await GetJsonDocumentAsync(ZZZLayoutUrl, cancellationToken);
            var layouts = new Dictionary<int, ZZZAgentLayout>();
            if (document is not null)
            {
                foreach (var property in document.RootElement.EnumerateObject())
                {
                    if (int.TryParse(property.Name, out var itemId))
                    {
                        try
                        {
                            var layout = property.Value.Deserialize<ZZZAgentLayout>(_jsonOptions);
                            if (layout is not null)
                            {
                                layouts[itemId] = layout;
                            }
                        }
                        catch (JsonException)
                        {
                        }
                    }
                }
            }
            _zzzLayouts = layouts;
            return _zzzLayouts;
        }
        finally
        {
            _refreshLock.Release();
        }
    }

    public async Task<IReadOnlyList<int>> FindMissingItemIdsAsync(
        GameBiz gameBiz,
        IEnumerable<int> itemIds,
        CancellationToken cancellationToken = default)
    {
        var ids = itemIds.Where(id => id > 0).Distinct().ToArray();
        var missing = new List<int>();
        foreach (var id in ids)
        {
            if (await ResolveItemAsync(gameBiz, id, string.Empty, 0, cancellationToken) is null)
            {
                missing.Add(id);
            }
        }
        return missing;
    }

    private async Task<JsonElement?> FindMetadataItemAsync(
        string url,
        int itemId,
        CancellationToken cancellationToken)
    {
        using var document = await GetJsonDocumentAsync(url, cancellationToken);
        if (document is null)
        {
            return null;
        }

        foreach (var item in document.RootElement.EnumerateArray())
        {
            if (TryGetInt(item, "id", out var id) && id == itemId)
            {
                return item.Clone();
            }
        }
        return null;
    }

    private async Task<GachaCardItemKind> ResolveZZZKindAsync(
        int itemId,
        string name,
        CancellationToken cancellationToken)
    {
        var versions = await GetLiveVersionsAsync(cancellationToken);
        if (!versions.TryGetValue("zzz", out var version))
        {
            return GachaCardItemKind.Character;
        }

        using var document = await GetJsonDocumentAsync(
            $"{NanokaBaseUrl}/zzz/{version}/weapon.json",
            cancellationToken);
        if (document is not null)
        {
            foreach (var item in document.RootElement.EnumerateArray())
            {
                if (TryGetInt(item, "id", out var id) && id == itemId)
                {
                    return GachaCardItemKind.WEngine;
                }
            }
        }
        return GachaCardItemKind.Character;
    }

    private async Task<string?> ResolveZZZIconAsync(int itemId, CancellationToken cancellationToken)
    {
        var versions = await GetLiveVersionsAsync(cancellationToken);
        if (!versions.TryGetValue("zzz", out var version))
        {
            return null;
        }

        foreach (var fileName in new[] { "character.json", "weapon.json" })
        {
            using var document = await GetJsonDocumentAsync(
                $"{NanokaBaseUrl}/zzz/{version}/{fileName}",
                cancellationToken);
            if (document is null)
            {
                continue;
            }

            foreach (var item in document.RootElement.EnumerateArray())
            {
                if (TryGetInt(item, "id", out var id) && id == itemId)
                {
                    if (TryGetString(item, "icon", out var icon))
                    {
                        return icon;
                    }
                }
            }
        }
        return null;
    }

    private async Task<JsonDocument?> GetJsonDocumentAsync(string url, CancellationToken cancellationToken)
    {
        try
        {
            using var response = await _httpClient.GetAsync(url, cancellationToken);
            if (!response.IsSuccessStatusCode)
            {
                return null;
            }
            return JsonDocument.Parse(await response.Content.ReadAsStreamAsync(cancellationToken));
        }
        catch (HttpRequestException)
        {
            return null;
        }
        catch (TaskCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            return null;
        }
    }

    private static bool TryGetInt(JsonElement element, string propertyName, out int value)
    {
        value = 0;
        if (!element.TryGetProperty(propertyName, out var property))
        {
            return false;
        }
        return property.ValueKind == JsonValueKind.Number
            ? property.TryGetInt32(out value)
            : int.TryParse(property.GetString(), out value);
    }

    private static bool TryGetString(JsonElement element, string propertyName, out string value)
    {
        value = string.Empty;
        if (!element.TryGetProperty(propertyName, out var property) ||
            property.ValueKind != JsonValueKind.String)
        {
            return false;
        }
        value = property.GetString() ?? string.Empty;
        return !string.IsNullOrWhiteSpace(value);
    }

    private static string GetMetadataIcon(JsonElement item)
    {
        if (TryGetString(item, "icon", out var icon))
        {
            return icon;
        }
        TryGetString(item, "AvatarIcon", out icon);
        return icon;
    }

    private static string BuildGenshinAssetUrl(string icon)
    {
        return $"{NanokaBaseUrl}/assets/gi/{Uri.EscapeDataString(icon)}.webp";
    }

    private static bool GetFlag(JsonElement root, params string[] names)
    {
        foreach (var name in names)
        {
            if (TryGetFlag(root, name, out var value))
            {
                return value;
            }
        }

        if (root.ValueKind == JsonValueKind.Object &&
            root.TryGetProperty("gacha_card", out var gachaCard))
        {
            foreach (var name in names)
            {
                if (TryGetFlag(gachaCard, name, out var value))
                {
                    return value;
                }
            }
        }
        return true;
    }

    private static bool TryGetFlag(JsonElement root, string name, out bool value)
    {
        value = true;
        if (root.ValueKind != JsonValueKind.Object)
        {
            return false;
        }

        foreach (var property in root.EnumerateObject())
        {
            if (!property.Name.Equals(name, StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }
            if (property.Value.ValueKind == JsonValueKind.True)
            {
                value = true;
                return true;
            }
            if (property.Value.ValueKind == JsonValueKind.False)
            {
                value = false;
                return true;
            }
        }
        return false;
    }
}
