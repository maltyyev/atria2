using Atria.Core.Persistence.Settings;
using Atria.Core.Resources;

namespace Atria.Core.Contracts.Persistence;

/// <summary>Reads and writes a profile's existing controls, audio, bindings and language document.</summary>
public interface IUserPreferencesStore
{
    UserPreferences Read(ControlBindings originalBindings);
    void Write(UserPreferences preferences);
}
