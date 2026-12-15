using Glowworm.Features.GachaCard.Models;
using System.Threading;
using System.Threading.Tasks;

namespace Glowworm.Features.GachaCard.Services;

/// <summary>
/// Extensible hook for UID-based profile lookup (planned for Enka.Dotnet integration).
/// </summary>
public interface IEnkaProfileProvider
{
    bool IsAvailable { get; }

    bool SupportsGame(GachaCardGame game);

    Task<EnkaProfileResult?> GetProfileByUidAsync(
        GachaCardGame game,
        long uid,
        CancellationToken cancellationToken = default);
}

/// <summary>
/// Default no-op implementation used until Enka.Dotnet is integrated.
/// </summary>
public sealed class NullEnkaProfileProvider : IEnkaProfileProvider
{
    public bool IsAvailable => false;

    public bool SupportsGame(GachaCardGame game) => false;

    public Task<EnkaProfileResult?> GetProfileByUidAsync(
        GachaCardGame game,
        long uid,
        CancellationToken cancellationToken = default)
        => Task.FromResult<EnkaProfileResult?>(null);
}
