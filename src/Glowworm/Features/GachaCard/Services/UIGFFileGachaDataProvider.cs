using Glowworm.Core.Gacha;
using Glowworm.Core.Gacha.Genshin;
using Glowworm.Core.Gacha.StarRail;
using Glowworm.Core.Gacha.ZZZ;
using Glowworm.Features.Gacha.UIGF;
using Glowworm.Features.GachaCard.Models;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;

namespace Glowworm.Features.GachaCard.Services;

/// <summary>
/// Standalone IGachaDataProvider backed by imported UIGF 3.0, SRGF 1.0, or UIGF 4.2/4.2a JSON files.
/// </summary>
public sealed class UIGFFileGachaDataProvider : IGachaDataProvider
{
    private readonly Dictionary<(GachaCardGame Game, long Uid), List<GachaLogItem>> _standardArchives = new();
    private readonly Dictionary<(GachaCardGame Game, long Uid), List<GenshinBeyondGachaItem>> _beyondArchives = new();

    public bool IsLocalAppDataAvailable => false;

    public void Clear()
    {
        _standardArchives.Clear();
        _beyondArchives.Clear();
    }

    /// <summary>
    /// Loads a UIGF 3.0, SRGF 1.0, or UIGF 4.2/4.2a JSON file into memory.
    /// </summary>
    public void LoadFromFile(string filePath)
    {
        string json = File.ReadAllText(filePath);
        LoadFromJson(json);
    }

    /// <summary>
    /// Parses a UIGF 3.0, SRGF 1.0, or UIGF 4.2/4.2a JSON payload into memory.
    /// </summary>
    public void LoadFromJson(string json)
    {
        using var doc = JsonDocument.Parse(json);
        var root = doc.RootElement;

        if (root.TryGetProperty("list", out _))
        {
            LoadLegacyV3OrSrgf(root, json);
            return;
        }

        var uigf4 = JsonSerializer.Deserialize<UIGF4File>(json);
        if (uigf4 is null)
        {
            throw new InvalidDataException("Invalid UIGF 4.x JSON file.");
        }

        if (uigf4.hk4eGachaArchives is not null)
        {
            foreach (var archive in uigf4.hk4eGachaArchives)
            {
                AddStandardArchive(GachaCardGame.Genshin, archive.Uid, archive.Lang, archive.List);
            }
        }

        if (uigf4.hkrpgGachaArchives is not null)
        {
            foreach (var archive in uigf4.hkrpgGachaArchives)
            {
                AddStandardArchive(GachaCardGame.StarRail, archive.Uid, archive.Lang, archive.List);
            }
        }

        if (uigf4.napGachaArchives is not null)
        {
            foreach (var archive in uigf4.napGachaArchives)
            {
                AddStandardArchive(GachaCardGame.ZZZ, archive.Uid, archive.Lang, archive.List);
            }
        }

        if (uigf4.hk4eUgcGachaArchives is not null)
        {
            foreach (var archive in uigf4.hk4eUgcGachaArchives)
            {
                AddBeyondArchive(archive.Uid, archive.List);
            }
        }
    }

    public IReadOnlyList<long> GetAvailableUids(GachaCardGame game)
    {
        if (game == GachaCardGame.GenshinBeyond)
        {
            return _beyondArchives.Keys.Where(k => k.Game == game).Select(k => k.Uid).Distinct().ToList();
        }

        return _standardArchives.Keys.Where(k => k.Game == game).Select(k => k.Uid).Distinct().ToList();
    }

    public IReadOnlyList<GachaCardBannerInfo> GetBannerTypes(GachaCardGame game, long uid)
    {
        if (game == GachaCardGame.GenshinBeyond)
        {
            if (!_beyondArchives.TryGetValue((game, uid), out var beyondItems))
            {
                return [];
            }

            return beyondItems
                .GroupBy(x => GachaCardRecordCalculator.NormalizeBannerType(game, x.OpGachaType))
                .Select(g => new GachaCardBannerInfo
                {
                    GachaType = g.Key,
                    Name = GachaCardRecordCalculator.GetBannerDisplayName(game, g.Key),
                    PullCount = g.Count(),
                })
                .OrderBy(x => x.GachaType)
                .ToList();
        }

        if (!_standardArchives.TryGetValue((game, uid), out var items))
        {
            return [];
        }

        return items
            .GroupBy(x => GachaCardRecordCalculator.NormalizeBannerType(game, x.GachaType))
            .Select(g => new GachaCardBannerInfo
            {
                GachaType = g.Key,
                Name = GachaCardRecordCalculator.GetBannerDisplayName(game, g.Key),
                PullCount = g.Count(),
            })
            .OrderBy(x => x.GachaType)
            .ToList();
    }

    public IReadOnlyList<GachaCardRecord> GetBannerRecords(GachaCardGame game, long uid, int gachaType)
    {
        if (game == GachaCardGame.GenshinBeyond)
        {
            if (!_beyondArchives.TryGetValue((game, uid), out var beyondItems))
            {
                return [];
            }

            return GachaCardRecordCalculator.BuildBeyondPoolRecords(gachaType, beyondItems);
        }

        if (!_standardArchives.TryGetValue((game, uid), out var items))
        {
            return [];
        }

        return GachaCardRecordCalculator.BuildPoolRecords(game, gachaType, items);
    }

    public int GetLifetimePullCount(GachaCardGame game, long uid)
    {
        if (game == GachaCardGame.GenshinBeyond)
        {
            return _beyondArchives.TryGetValue((game, uid), out var beyondItems) ? beyondItems.Count : 0;
        }

        return _standardArchives.TryGetValue((game, uid), out var items) ? items.Count : 0;
    }

    private void LoadLegacyV3OrSrgf(JsonElement root, string json)
    {
        if (!root.TryGetProperty("info", out var info))
        {
            throw new InvalidDataException("Missing 'info' object in UIGF/SRGF file.");
        }

        if (info.TryGetProperty("srgf_version", out _))
        {
            var srgf = JsonSerializer.Deserialize<UIGF3File<StarRailGachaItem>>(json);
            if (srgf?.Info is not null && srgf.List is not null)
            {
                AddStandardArchive(GachaCardGame.StarRail, srgf.Info.Uid, srgf.Info.Lang, srgf.List);
            }
            return;
        }

        var uigf3 = JsonSerializer.Deserialize<UIGF3File<UIGFGenshinGachaItem>>(json);
        if (uigf3?.Info is not null && uigf3.List is not null)
        {
            foreach (var item in uigf3.List)
            {
                if (item.GachaType == 0 && item.UIGFGachaType != 0)
                {
                    item.GachaType = item.UIGFGachaType;
                }
            }

            AddStandardArchive(GachaCardGame.Genshin, uigf3.Info.Uid, uigf3.Info.Lang, uigf3.List);
        }
    }

    private void AddStandardArchive<T>(GachaCardGame game, long uid, string? defaultLang, IEnumerable<T>? list) where T : GachaLogItem
    {
        if (list is null)
        {
            return;
        }

        var normalized = new List<GachaLogItem>();
        foreach (var item in list)
        {
            if (item.Uid == 0)
            {
                item.Uid = uid;
            }
            if (string.IsNullOrWhiteSpace(item.Lang))
            {
                item.Lang = defaultLang ?? string.Empty;
            }
            normalized.Add(item);
        }

        _standardArchives[(game, uid)] = normalized;
    }

    private void AddBeyondArchive(long uid, IEnumerable<GenshinBeyondGachaItem>? list)
    {
        if (list is null)
        {
            return;
        }

        var normalized = new List<GenshinBeyondGachaItem>();
        foreach (var item in list)
        {
            if (item.Uid == 0)
            {
                item.Uid = uid;
            }
            normalized.Add(item);
        }

        _beyondArchives[(GachaCardGame.GenshinBeyond, uid)] = normalized;
    }
}
