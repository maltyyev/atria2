using Atria.Core.Persistence.Profiles;

namespace Atria.Core.Contracts.Persistence;

/// <summary>Persists the Core-owned player-profile model and its active profile ID.</summary>
public interface IPlayerProfileStore
{
    IReadOnlyList<PlayerProfile> Profiles { get; }
    string ActiveId { get; }
    PlayerProfile Active { get; }
    string NextName(Func<long, string> defaultName);
    PlayerProfile Create(string name);
    void Rename(string id, string name);
    void Select(string id);
}
