using Microsoft.Extensions.Logging;
using System;
using System.Collections.Generic;
using System.IO;
using System.Net.Http;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace Glowworm.Features.GachaCard.Services;

/// <summary>
/// Shared HTTP + disk JSON caching helper with ordered mirror fallback and offline disk fallback.
/// </summary>
internal static class GachaJsonCacheHelper
{
    public static string GetCacheDirectory(params string[] subFolders)
    {
        string baseFolder = string.IsNullOrWhiteSpace(AppConfig.CacheFolder)
            ? Path.Combine(Path.GetTempPath(), "GlowwormCache")
            : AppConfig.CacheFolder;

        string path = Path.Combine(baseFolder, "gacha_card");
        foreach (string sub in subFolders)
        {
            if (!string.IsNullOrWhiteSpace(sub))
            {
                path = Path.Combine(path, sub);
            }
        }

        Directory.CreateDirectory(path);
        return path;
    }

    public static async Task<T?> FetchJsonWithFallbackAsync<T>(
        HttpClient httpClient,
        ILogger logger,
        IReadOnlyList<string> urls,
        string cacheFilePath,
        TimeSpan cacheMaxAge,
        bool forceRefresh = false,
        JsonSerializerOptions? serializerOptions = null,
        CancellationToken cancellationToken = default)
    {
        if (!forceRefresh && TryReadFromDisk<T>(cacheFilePath, cacheMaxAge, serializerOptions, logger, out var freshCached))
        {
            return freshCached;
        }

        foreach (string url in urls)
        {
            try
            {
                using var response = await httpClient.GetAsync(url, cancellationToken).ConfigureAwait(false);
                if (!response.IsSuccessStatusCode)
                {
                    logger.LogWarning("GachaCard metadata request failed ({StatusCode}) for {Url}", (int)response.StatusCode, url);
                    continue;
                }

                string json = await response.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);
                var parsed = JsonSerializer.Deserialize<T>(json, serializerOptions);
                if (parsed is null)
                {
                    logger.LogWarning("GachaCard metadata deserialized to null for {Url}", url);
                    continue;
                }

                await WriteCacheSafeAsync(cacheFilePath, json, logger, cancellationToken).ConfigureAwait(false);
                return parsed;
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (Exception ex)
            {
                logger.LogWarning(ex, "GachaCard failed fetching {Url}", url);
            }
        }

        // Fallback to stale local cache if all remote endpoints failed
        if (TryReadFromDisk<T>(cacheFilePath, TimeSpan.MaxValue, serializerOptions, logger, out var staleCached))
        {
            logger.LogInformation("GachaCard falling back to cached file {CacheFile}", cacheFilePath);
            return staleCached;
        }

        return default;
    }

    private static bool TryReadFromDisk<T>(
        string cacheFilePath,
        TimeSpan maxAge,
        JsonSerializerOptions? serializerOptions,
        ILogger logger,
        out T? result)
    {
        result = default;
        try
        {
            if (!File.Exists(cacheFilePath))
            {
                return false;
            }

            if (maxAge != TimeSpan.MaxValue)
            {
                DateTime lastWrite = File.GetLastWriteTimeUtc(cacheFilePath);
                if (DateTime.UtcNow - lastWrite > maxAge)
                {
                    return false;
                }
            }

            string json = File.ReadAllText(cacheFilePath);
            result = JsonSerializer.Deserialize<T>(json, serializerOptions);
            return result is not null;
        }
        catch (Exception ex)
        {
            logger.LogWarning(ex, "Failed reading GachaCard cache file {CacheFile}", cacheFilePath);
            return false;
        }
    }

    private static async Task WriteCacheSafeAsync(string cacheFilePath, string json, ILogger logger, CancellationToken cancellationToken)
    {
        try
        {
            string? dir = Path.GetDirectoryName(cacheFilePath);
            if (!string.IsNullOrWhiteSpace(dir))
            {
                Directory.CreateDirectory(dir);
            }

            string tempFile = cacheFilePath + ".tmp";
            await File.WriteAllTextAsync(tempFile, json, cancellationToken).ConfigureAwait(false);
            File.Move(tempFile, cacheFilePath, overwrite: true);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            logger.LogWarning(ex, "Failed writing GachaCard cache file {CacheFile}", cacheFilePath);
        }
    }
}
