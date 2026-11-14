namespace Atria.Core.Contracts.Persistence;

/// <summary>Opens profile-scoped persistence without exposing host filesystem paths to Core.</summary>
public interface IGamePersistenceServices
{
    IPlayerProfileStore OpenPlayerProfiles(Func<long, string> defaultName);
    IUserPreferencesStore OpenPreferences(string profileId);
    ISaveGameStore OpenSaves(string profileId);
}
