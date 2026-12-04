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
    private const string FeatureFlagsUrl = "https://gacha.studiobutter.io.vn/card-config/flags.json";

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
                return new GachaCardFeatureFlags();
            }

            var root = document.RootElement;
            var genshin = GetFlag(root, "hk4e");
            var starRail = GetFlag(root, "hkrpg");
            var zzz = GetFlag(root, "nap");
            var miliastra = GetFlag(root, "hk4e_beyond");
            _featureFlags = new GachaCardFeatureFlags
            {
                GachaCardEnabled = GetFlag(root, "gacha_card").Enabled,
                GenshinEnabled = genshin.Enabled,
                GenshinDisabledReason = genshin.DisabledReason,
                StarRailEnabled = starRail.Enabled,
                StarRailDisabledReason = starRail.DisabledReason,
                ZZZEnabled = zzz.Enabled,
                ZZZDisabledReason = zzz.DisabledReason,
                MiliastraEnabled = miliastra.Enabled,
                MiliastraDisabledReason = miliastra.DisabledReason,
                GachaLogCollectionEnabled = GetFlag(root, "gacha_log_collection").Enabled,
                ImageExportEnabled = GetFlag(root, "image_export").Enabled,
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
            if (document?.RootElement.ValueKind == JsonValueKind.Object)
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
            if (document is not null && result.Count > 0)
            {
                _liveVersions = result;
                return _liveVersions;
            }
            return result;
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
        return await ResolveItemAsync(gameBiz, itemId, name, rankType, string.Empty, 0, cancellationToken);
    }

    public async Task<GachaCardItem?> ResolveItemAsync(
        GameBiz gameBiz,
        GachaCardPull pull,
        bool isBeyond = false,
        CancellationToken cancellationToken = default)
    {
        if (isBeyond)
        {
            if (string.IsNullOrWhiteSpace(pull.Icon))
            {
                return null;
            }

            var iconUrl = BuildGenshinAssetUrl(pull.Icon);
            return new GachaCardItem(
                pull.ItemId,
                pull.Name,
                pull.RankType,
                GachaCardItemKind.BeyondItem,
                iconUrl,
                iconUrl);
        }

        return await ResolveItemAsync(
            gameBiz,
            pull.ItemId,
            pull.Name,
            pull.RankType,
            pull.ItemType,
            pull.GachaType,
            cancellationToken);
    }

    private async Task<GachaCardItem?> ResolveItemAsync(
        GameBiz gameBiz,
        int itemId,
        string name,
        int rankType,
        string itemType,
        int gachaType,
        CancellationToken cancellationToken)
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
            var isLightCone = itemType.Contains("light cone", StringComparison.OrdinalIgnoreCase)
                || itemType.Contains("lightcone", StringComparison.OrdinalIgnoreCase)
                || itemType.Contains("光锥", StringComparison.Ordinal)
                || itemType.Contains("光円錐", StringComparison.Ordinal)
                || itemType.Contains("광추", StringComparison.Ordinal)
                || gachaType is 12 or 22;
            if (isLightCone)
            {
                return new GachaCardItem(itemId, name, rankType, GachaCardItemKind.LightCone,
                    $"{NanokaBaseUrl}/assets/hsr/lightconemediumicon/{itemId}.webp",
                    $"{NanokaBaseUrl}/assets/hsr/lightconemaxfigures/{itemId}.webp");
            }

            return new GachaCardItem(itemId, name, rankType, GachaCardItemKind.Character,
                $"{NanokaBaseUrl}/assets/hsr/avatarroundicon/{itemId}.webp",
                $"{NanokaBaseUrl}/assets/hsr/avatardrawcard/{itemId}.webp");
        }
        else if (gameBiz.ToGame() == GameBiz.nap)
        {
            var metadata = await FindZZZMetadataAsync(itemId, cancellationToken);
            if (metadata is null)
            {
                return null;
            }

            string iconUrl = $"{NanokaBaseUrl}/assets/zzz/{metadata.Value.Icon}.webp";
            if (metadata.Value.Kind == GachaCardItemKind.WEngine)
            {
                return new GachaCardItem(itemId, name, rankType, metadata.Value.Kind, iconUrl, null);
            }

            string selectIcon = metadata.Value.Icon.Replace("IconRole", "IconRoleSelect", StringComparison.Ordinal);
            return new GachaCardItem(itemId, name, rankType, GachaCardItemKind.Character,
                $"{NanokaBaseUrl}/assets/zzz/{selectIcon}.webp",
                iconUrl);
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
            if (document?.RootElement.ValueKind == JsonValueKind.Object)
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
            if (document is not null)
            {
                _zzzLayouts = layouts;
                return _zzzLayouts;
            }
            return layouts;
        }
        finally
        {
            _refreshLock.Release();
        }
    }

    public async Task<IReadOnlyList<int>> FindMissingItemIdsAsync(
        GameBiz gameBiz,
        IEnumerable<GachaCardPull> pulls,
        bool isBeyond = false,
        CancellationToken cancellationToken = default)
    {
        var missing = new List<int>();
        foreach (var pull in pulls.Where(pull => pull.ItemId > 0).DistinctBy(pull => pull.ItemId))
        {
            if (await ResolveItemAsync(gameBiz, pull, isBeyond, cancellationToken) is null)
            {
                missing.Add(pull.ItemId);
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
        if (document?.RootElement.ValueKind != JsonValueKind.Array)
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

    private async Task<(GachaCardItemKind Kind, string Icon)?> FindZZZMetadataAsync(
        int itemId,
        CancellationToken cancellationToken)
    {
        var versions = await GetLiveVersionsAsync(cancellationToken);
        if (!versions.TryGetValue("zzz", out var version))
        {
            return null;
        }

        foreach (var (fileName, kind) in new[]
        {
            ("character.json", GachaCardItemKind.Character),
            ("weapon.json", GachaCardItemKind.WEngine),
        })
        {
            var item = await FindMetadataItemAsync(
                $"{NanokaBaseUrl}/zzz/{version}/{fileName}",
                itemId,
                cancellationToken);
            if (item is not null && TryGetString(item.Value, "icon", out var icon))
            {
                return (kind, icon);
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

    private static FeatureFlagState GetFlag(JsonElement root, string name)
    {
        if (!TryGetProperty(root, "featureFlags", out var flags) ||
            !TryGetProperty(flags, name, out var entries))
        {
            return new FeatureFlagState(true, null);
        }

        var isDisabled = false;
        var reasons = new List<string>();
        if (entries.ValueKind == JsonValueKind.Array)
        {
            foreach (var entry in entries.EnumerateArray())
            {
                ReadFlagEntry(entry, ref isDisabled, reasons);
            }
        }
        else
        {
            ReadFlagEntry(entries, ref isDisabled, reasons);
        }

        return new FeatureFlagState(!isDisabled, isDisabled && reasons.Count > 0
            ? string.Join(Environment.NewLine, reasons)
            : null);
    }

    private static void ReadFlagEntry(JsonElement entry, ref bool isDisabled, List<string> reasons)
    {
        if (!TryGetProperty(entry, "disable", out var disabled) ||
            disabled.ValueKind != JsonValueKind.True)
        {
            return;
        }

        isDisabled = true;
        if (TryGetProperty(entry, "reason", out var reason) &&
            reason.ValueKind == JsonValueKind.String &&
            !string.IsNullOrWhiteSpace(reason.GetString()))
        {
            reasons.Add(reason.GetString()!);
        }
    }

    private static bool TryGetProperty(JsonElement element, string propertyName, out JsonElement value)
    {
        if (element.ValueKind == JsonValueKind.Object)
        {
            foreach (var property in element.EnumerateObject())
            {
                if (property.Name.Equals(propertyName, StringComparison.OrdinalIgnoreCase))
                {
                    value = property.Value;
                    return true;
                }
            }
        }

        value = default;
        return false;
    }

    private readonly record struct FeatureFlagState(bool Enabled, string? DisabledReason);
}
