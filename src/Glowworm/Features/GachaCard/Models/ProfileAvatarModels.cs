using System.Collections.Generic;
using System.Text.Json.Serialization;

namespace Glowworm.Features.GachaCard.Models;

/// <summary>
/// Available profile avatar sources for the dynamic Profile Selector.
/// </summary>
public enum ProfileAvatarSourceKind
{
    None = 0,
    HoYoLab = 1,
    MiYouShe = 2,
    MiliastraLocal = 3,
    CustomFile = 4,
    UidLookup = 5,
}

#region HoYoLAB / miYouShe avatar_set API Schemas

public class AvatarSetApiResponse
{
    [JsonPropertyName("retcode")]
    public int Retcode { get; set; }

    [JsonPropertyName("message")]
    public string? Message { get; set; }

    [JsonPropertyName("data")]
    public AvatarSetData? Data { get; set; }
}

public class AvatarSetData
{
    [JsonPropertyName("list")]
    public List<AvatarSetCategory> List { get; set; } = [];
}

public class AvatarSetCategory
{
    [JsonPropertyName("id")]
    public long Id { get; set; }

    [JsonPropertyName("name")]
    public string? Name { get; set; }

    [JsonPropertyName("num")]
    public int Num { get; set; }

    [JsonPropertyName("sort_order")]
    public int SortOrder { get; set; }

    [JsonPropertyName("icon")]
    public string? Icon { get; set; }

    [JsonPropertyName("status")]
    public string? Status { get; set; }

    [JsonPropertyName("list")]
    public List<AvatarSetItem> List { get; set; } = [];
}

public class AvatarSetItem
{
    [JsonPropertyName("id")]
    public long Id { get; set; }

    [JsonPropertyName("name")]
    public string? Name { get; set; }

    [JsonPropertyName("icon")]
    public string? Icon { get; set; }

    [JsonPropertyName("sort_order")]
    public int SortOrder { get; set; }

    [JsonPropertyName("status")]
    public string? Status { get; set; }

    [JsonPropertyName("game_ids")]
    public string? GameIds { get; set; }
}

#endregion

#region Normalized Selector & Profile DTOs

/// <summary>
/// Normalized profile avatar item exposed to the UI selector.
/// </summary>
public class ProfileAvatarEntry
{
    public long Id { get; set; }

    public string Name { get; set; } = string.Empty;

    /// <summary>
    /// Remote HTTP(S) URL or local file path depending on <see cref="IsLocalFile"/>.
    /// </summary>
    public string Source { get; set; } = string.Empty;

    public ProfileAvatarSourceKind SourceKind { get; set; }

    public string CategoryName { get; set; } = string.Empty;

    public GachaCardGame? MappedGame { get; set; }

    public bool IsLocalFile { get; set; }
}

/// <summary>
/// Grouped category of profile avatars within a selector tab.
/// </summary>
public class ProfileAvatarCategoryGroup
{
    public string Name { get; set; } = string.Empty;

    public GachaCardGame? MappedGame { get; set; }

    public List<ProfileAvatarEntry> Items { get; set; } = [];
}

/// <summary>
/// Descriptor for a single tab in the dynamic Profile Selector UI.
/// </summary>
public class ProfileAvatarTabDescriptor
{
    public ProfileAvatarSourceKind SourceKind { get; set; }

    public string Title { get; set; } = string.Empty;

    public bool IsVisible { get; set; }

    public string? UnavailableReason { get; set; }

    public List<ProfileAvatarCategoryGroup> Categories { get; set; } = [];
}

/// <summary>
/// Profile metadata returned by an optional UID lookup provider (e.g., Enka.Dotnet).
/// </summary>
public class EnkaProfileResult
{
    public long Uid { get; set; }

    public string? Nickname { get; set; }

    public string? AvatarUrl { get; set; }

    public string? Signature { get; set; }
}

#endregion
