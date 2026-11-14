using Atria.Core.Contracts.Persistence;
using Atria.Core.Game;
using Atria.Core.Game.Progression;
using Atria.Core.Game.State;
using Atria.Core.Game.World;
using Atria.Core.Persistence;
using Atria.Core.Persistence.Controls;
using Atria.Core.Persistence.Profiles;
using Atria.Core.Persistence.Settings;
using Atria.Core.Resources;
using Atria.Core.Resources.Localization;
using Atria.Core.Resources.World;
using Atria.Core.Runtime.Input;
using Atria.Infrastructure.Persistence;
using Atria.Infrastructure.Persistence.Settings;

namespace Tests.Infrastructure.Persistence;

internal static class InfrastructurePersistenceTests
{
    public static string Run(string resourceRoot)
    {
        string fixtureParent = Path.Combine(AppContext.BaseDirectory, "infrastructure-fixtures");
        string fixtureRoot = Path.Combine(fixtureParent, Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(fixtureRoot);
        LocalizationCatalog previous = GameText.Current;
        string localizationRoot = Path.Combine(Directory.GetParent(Path.GetFullPath(resourceRoot))!.FullName, "Localization");
        GameText.Use(new LocalizationCatalog(localizationRoot));
        try
        {
            TestDesktopStores(fixtureRoot, resourceRoot);
            TestProfileMigration(fixtureRoot, resourceRoot);
            TestXboxProvider(fixtureRoot, resourceRoot);
            TestUnsafeRoots(fixtureRoot, resourceRoot);
            return "Infrastructure persistence passed: default and saved preferences, profile migration, atomic settings, controls, Xbox LocalState provider, autosave rotation and sandbox path guards.";
        }
        finally
        {
            GameText.Use(previous);
            string resolved = Path.GetFullPath(fixtureRoot);
            string allowed = Path.GetFullPath(fixtureParent).TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;
            if (!resolved.StartsWith(allowed, StringComparison.OrdinalIgnoreCase))
            {
                throw new InvalidOperationException("Infrastructure fixture cleanup escaped its owned directory.");
            }

            if (Directory.Exists(resolved))
            {
                Directory.Delete(resolved, recursive: true);
            }
        }
    }

    private static void TestDesktopStores(string fixtureRoot, string resourceRoot)
    {
        string dataRoot = Path.Combine(fixtureRoot, "desktop-data");
        var services = new FileGamePersistenceServices(dataRoot, resourceRoot);
        IPlayerProfileStore profiles = services.OpenPlayerProfiles(number => "Profile" + number);
        string profileId = profiles.ActiveId;
        string configDirectory = Path.Combine(dataRoot, "profiles", profileId, "config");
        string preferencesPath = Path.Combine(configDirectory, "preferences.json");
        var bindings = ControlBindings.Parse(File.ReadAllBytes(Path.Combine(resourceRoot, "BATTLE.CFG")));
        IUserPreferencesStore preferences = services.OpenPreferences(profileId);
        UserPreferences defaults = preferences.Read(bindings);
        Check(defaults.Language == LocalizationCatalog.BaseLanguage && !File.Exists(preferencesPath),
            "absent preferences keep Russian defaults without writing during read");

        var selected = defaults with { Language = LocalizationCatalog.BelarusianLanguage };
        preferences.Write(selected);
        Check(services.OpenPreferences(profileId).Read(bindings).Language == LocalizationCatalog.BelarusianLanguage,
            "saved Belarusian preference survives provider reopen");
        byte[] corrupt = "{ invalid preference"u8.ToArray();
        File.WriteAllBytes(preferencesPath, corrupt);
        UserPreferences recovered = preferences.Read(bindings);
        Check(recovered.Language == LocalizationCatalog.BaseLanguage
            && File.ReadAllBytes(preferencesPath).AsSpan().SequenceEqual(corrupt),
            "corrupt preferences fall back without modifying recovery evidence");

        var settings = new LocalSettingsStore(configDirectory, resourceRoot, new DesktopStoragePathPolicy());
        var audio = new NativeSettingsState(1, 3, 2);
        settings.Write(audio, bindings);
        Check(settings.Read()?.Settings.Encode().AsSpan().SequenceEqual(audio.Encode()) == true,
            "legacy settings store preserves existing fields through atomic write");

        string controlsPath = Path.Combine(configDirectory, "controls.json");
        var controls = ControlProfile.Defaults(bindings);
        ControlProfileFileStore.Write(controlsPath, controls, new DesktopStoragePathPolicy());
        Check(ControlProfileStore.Encode(ControlProfileFileStore.Read(controlsPath, ControlProfile.Defaults(bindings),
                new DesktopStoragePathPolicy())).AsSpan().SequenceEqual(ControlProfileStore.Encode(controls)),
            "control profile file adapter uses the Core codec");

        PlayerProfile second = profiles.Create("Святлана");
        profiles.Rename(second.Id, "Святлана 🌿");
        profiles.Select(second.Id);
        var reopened = services.OpenPlayerProfiles(number => "Profile" + number);
        Check(reopened.ActiveId == second.Id && reopened.Active.Name == "Святлана 🌿" && reopened.Profiles.Count == 2,
            "profile create, rename and selection persist through the provider");

        ISaveGameStore saves = services.OpenSaves(profileId);
        NativeSaveImage image = CreateImage();
        saves.WriteNative(0, image);
        saves.WriteAutomatic(image, 2);
        Check(saves.ReadSlot(0)?.Native?.State.Money == image.State.Money
            && saves.InspectLibrary(false).Count(slot => slot.Automatic && slot.Status == SaveSlotStatus.Native) == 1,
            "desktop save and autosave stores round-trip through the Core contract");
        var reopenedSave = services.OpenSaves(profileId).ReadSlot(0)?.Native;
        Check(reopenedSave?.State.Money == image.State.Money, "save slot survives provider reopen");
    }

    private static void TestProfileMigration(string fixtureRoot, string resourceRoot)
    {
        string dataRoot = Path.Combine(fixtureRoot, "legacy-profile-data");
        string legacyConfig = Path.Combine(dataRoot, "config");
        string legacySaves = Path.Combine(dataRoot, "saves");
        Directory.CreateDirectory(legacyConfig);
        Directory.CreateDirectory(legacySaves);
        byte[] controls = ControlProfileStore.Encode(ControlProfile.Defaults(
            ControlBindings.Parse(File.ReadAllBytes(Path.Combine(resourceRoot, "BATTLE.CFG")))));
        byte[] save = [0x41, 0x54, 0x52, 0x49, 0x41, 0x2d, 0x46, 0x49, 0x58, 0x54, 0x55, 0x52, 0x45];
        File.WriteAllBytes(Path.Combine(legacyConfig, "controls.json"), controls);
        File.WriteAllBytes(Path.Combine(legacySaves, "atria000.sav"), save);

        var services = new FileGamePersistenceServices(dataRoot, resourceRoot);
        IPlayerProfileStore profiles = services.OpenPlayerProfiles(number => "Profile" + number);
        string firstProfile = Path.Combine(dataRoot, "profiles", PlayerProfileRules.FirstId);
        Check(File.ReadAllBytes(Path.Combine(firstProfile, "config", "controls.json")).AsSpan().SequenceEqual(controls)
            && File.ReadAllBytes(Path.Combine(firstProfile, "saves", "atria000.sav")).AsSpan().SequenceEqual(save)
            && File.ReadAllBytes(Path.Combine(legacySaves, "atria000.sav")).AsSpan().SequenceEqual(save)
            && profiles.ActiveId == PlayerProfileRules.FirstId,
            "first profile migration copies exact source bytes and preserves the original recovery folders");
    }

    private static void TestXboxProvider(string fixtureRoot, string resourceRoot)
    {
        string packageRoot = Path.Combine(fixtureRoot, "package");
        string gameRoot = Path.Combine(packageRoot, "Assets", "Game");
        string localState = Path.Combine(fixtureRoot, "LocalState");
        Directory.CreateDirectory(gameRoot);
        Directory.CreateDirectory(localState);
        var probes = new List<string>();
        var policy = new XboxSandboxStoragePathPolicy(packageRoot, localState, path =>
        {
            string full = Path.GetFullPath(path);
            if (!IsStrictChild(full, localState))
            {
                throw new UnauthorizedAccessException("The Xbox storage policy probed outside LocalState: " + full);
            }

            probes.Add(full);
            return File.GetAttributes(full);
        });
        var services = new FileGamePersistenceServices(localState, gameRoot, policy);
        IPlayerProfileStore profiles = services.OpenPlayerProfiles(number => "Profile" + number);
        string profileId = profiles.ActiveId;
        var bindings = ControlBindings.Parse(File.ReadAllBytes(Path.Combine(resourceRoot, "BATTLE.CFG")));
        IUserPreferencesStore preferences = services.OpenPreferences(profileId);
        Check(preferences.Read(bindings).Language == LocalizationCatalog.BaseLanguage,
            "Xbox profile catalog and default preferences open when LocalState itself is the data root");
        preferences.Write(preferences.Read(bindings) with { Language = LocalizationCatalog.BelarusianLanguage });

        string saveDirectory = Path.Combine(localState, "profiles", profileId, "saves");
        Directory.CreateDirectory(saveDirectory);
        // A corrupt existing slot exercises recovery-backup creation without the legacy schema migration branch.
        File.WriteAllBytes(Path.Combine(saveDirectory, "atria000.sav"), [0x41, 0x54, 0x52, 0x49, 0x41, 0x00]);
        ISaveGameStore saves = services.OpenSaves(profileId);
        NativeSaveImage image = CreateImage();
        saves.WriteNative(0, image);
        saves.WriteNative(0, image);
        saves.WriteAutomatic(image, 1);
        saves.WriteAutomatic(image, 1);
        Check(saves.ReadSlot(0)?.Native?.State.Money == image.State.Money
            && services.OpenSaves(profileId).ReadSlot(0)?.Native?.State.Money == image.State.Money
            && saves.InspectLibrary(false).Count(slot => slot.Automatic && slot.Status == SaveSlotStatus.Native) == 1
            && Directory.GetFiles(Path.Combine(saveDirectory, "recovery-backups"), "atria000-*.sav").Length == 1
            && preferences.Read(bindings).Language == LocalizationCatalog.BelarusianLanguage,
            "Xbox provider reopens saves/preferences, preserves overwrite backups and rotates autosaves");
        Check(probes.Count > 0 && probes.All(path => IsStrictChild(path, localState)),
            "Xbox validation probes only strict descendants of LocalState, never the OS root or protected package ancestors");

        var deniedPolicy = new XboxSandboxStoragePathPolicy(packageRoot, localState, path =>
        {
            if (Path.GetFullPath(path).Contains("\\config", StringComparison.OrdinalIgnoreCase))
            {
                throw new UnauthorizedAccessException("Fixture descendant denied.");
            }

            return File.GetAttributes(path);
        });
        var deniedServices = new FileGamePersistenceServices(localState, gameRoot, deniedPolicy);
        bool denied = false;
        try
        {
            _ = deniedServices.OpenPreferences(profileId).Read(bindings);
        }
        catch (UnauthorizedAccessException)
        {
            denied = true;
        }

        Check(denied, "app-local descendant access errors remain visible");

        string outsideControlPath = Path.Combine(fixtureRoot, "outside-control", "controls.json");
        denied = false;
        try
        {
            ControlProfileFileStore.Write(outsideControlPath, ControlProfile.Defaults(bindings), policy);
        }
        catch (InvalidOperationException)
        {
            denied = true;
        }

        Check(denied && !Directory.Exists(Path.GetDirectoryName(outsideControlPath)),
            "Xbox control-profile writes reject paths outside LocalState before creating directories");
    }

    private static void TestUnsafeRoots(string fixtureRoot, string resourceRoot)
    {
        bool rejected = false;
        try
        {
            _ = new FileGamePersistenceServices(resourceRoot, resourceRoot);
        }
        catch (InvalidOperationException)
        {
            rejected = true;
        }

        Check(rejected && !File.Exists(Path.Combine(resourceRoot, "profiles.json")),
            "desktop provider rejects original resources as writable root before any profile writes");

        string originalChild = Path.Combine(resourceRoot, "userdata-from-invalid-host");
        rejected = false;
        try
        {
            _ = new FileGamePersistenceServices(originalChild, resourceRoot);
        }
        catch (InvalidOperationException)
        {
            rejected = true;
        }

        Check(rejected && !Directory.Exists(originalChild),
            "desktop provider rejects a writable child of original resources before creating it");

        string packageRoot = Path.Combine(fixtureRoot, "unsafe-package");
        string localState = Path.Combine(fixtureRoot, "unsafe-local-state");
        string outside = Path.Combine(fixtureRoot, "outside-resources");
        Directory.CreateDirectory(packageRoot);
        Directory.CreateDirectory(localState);
        Directory.CreateDirectory(outside);
        rejected = false;
        try
        {
            _ = new FileGamePersistenceServices(localState, outside, packageRoot, localState);
        }
        catch (InvalidDataException)
        {
            rejected = true;
        }

        Check(rejected && !File.Exists(Path.Combine(localState, "profiles.json")),
            "Xbox provider rejects source resources outside its trusted package before profile creation");
    }

    private static NativeSaveImage CreateImage()
    {
        var state = new GameState { Mode = 400, Money = 321, Year = 1450, Month = 3, Day = 14 };
        var metadata = LegacySlotMetadata.Empty([]).WithCurrent("Town"u8, "Area"u8, 400, 0, 1, 1, []);
        return NativeSaveImage.Capture(state, 400, new WorldAreaStore(),
            LegacyShopProjection.DecodeAll(new byte[30 * 612]), metadata, new("infrastructure-test", 1, [1]));
    }

    private static bool IsSameOrChild(string path, string root)
    {
        string fullRoot = Path.GetFullPath(root).TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;
        string fullPath = Path.GetFullPath(path);
        return fullPath.Equals(fullRoot.TrimEnd(Path.DirectorySeparatorChar), StringComparison.OrdinalIgnoreCase)
            || fullPath.StartsWith(fullRoot, StringComparison.OrdinalIgnoreCase);
    }

    private static bool IsStrictChild(string path, string root) =>
        !Path.GetFullPath(path).Equals(Path.GetFullPath(root), StringComparison.OrdinalIgnoreCase)
        && IsSameOrChild(path, root);

    private static void Check(bool condition, string message)
    {
        if (!condition)
        {
            throw new InvalidOperationException("Infrastructure persistence: " + message);
        }
    }
}
