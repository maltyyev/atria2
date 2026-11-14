using Atria.Core.Contracts.Persistence;
using Atria.Core.Persistence.Profiles;
using Atria.Infrastructure.Persistence.Profiles;
using Atria.Infrastructure.Persistence.Settings;

namespace Atria.Infrastructure.Persistence;

/// <summary>Creates the existing file-backed stores under a host-selected writable root.</summary>
public sealed class FileGamePersistenceServices : IGamePersistenceServices
{
    private readonly string userDataRoot;
    private readonly string originalResourceRoot;
    private readonly IStoragePathPolicy pathPolicy;

    /// <summary>Uses the desktop path protections for Windows and iOS-provided canonical roots.</summary>
    public FileGamePersistenceServices(string userDataRoot, string originalResourceRoot)
        : this(userDataRoot, originalResourceRoot, new DesktopStoragePathPolicy())
    {
    }

    /// <summary>Uses trusted package and LocalState roots for an app-container host.</summary>
    public FileGamePersistenceServices(string userDataRoot, string originalResourceRoot, string packageRoot, string localStateRoot)
        : this(userDataRoot, originalResourceRoot, new XboxSandboxStoragePathPolicy(packageRoot, localStateRoot))
    {
    }

    internal FileGamePersistenceServices(string userDataRoot, string originalResourceRoot, IStoragePathPolicy pathPolicy)
    {
        this.userDataRoot = Path.GetFullPath(userDataRoot);
        this.originalResourceRoot = Path.GetFullPath(originalResourceRoot);
        this.pathPolicy = pathPolicy;
        this.pathPolicy.EnsureUserDataRoot(this.userDataRoot, this.originalResourceRoot);
    }

    public IPlayerProfileStore OpenPlayerProfiles(Func<long, string> defaultName) =>
        new FilePlayerProfileStore(userDataRoot, defaultName, pathPolicy);

    public IUserPreferencesStore OpenPreferences(string profileId) =>
        new FileUserPreferencesStore(ProfileConfigDirectory(profileId), originalResourceRoot, pathPolicy);

    public ISaveGameStore OpenSaves(string profileId) =>
        new NativeSaveStore(Path.Combine(ProfileDirectory(profileId), "saves"), originalResourceRoot, pathPolicy);

    private string ProfileDirectory(string profileId)
    {
        PlayerProfileRules.ValidateId(profileId);
        return Path.Combine(userDataRoot, "profiles", profileId);
    }

    private string ProfileConfigDirectory(string profileId) => Path.Combine(ProfileDirectory(profileId), "config");
}
