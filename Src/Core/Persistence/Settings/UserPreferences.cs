using Atria.Core.Game.Progression;
using Atria.Core.Resources;
using Atria.Core.Resources.Localization;
using Atria.Core.Runtime.Input;

namespace Atria.Core.Persistence.Settings;

/// <summary>Existing profile preference values; language defaults to Russian unless saved otherwise.</summary>
public sealed record UserPreferences(ControlProfile Controls, NativeSettingsState Audio, ControlBindings LegacyBindings,
    string Language = LocalizationCatalog.BaseLanguage);
