using Atria.Core.Contracts.Presentation;
using Atria.Core.Contracts.Window;
using Atria.Core.Game.Settings;
using Atria.Core.Contracts.Persistence;
using Atria.Core.Persistence.Controls;
using Atria.Core.Persistence.Profiles;
using Atria.Core.Persistence.Settings;
using Atria.Core.Presentation;
using Atria.Core.Presentation.Controls;
using Atria.Core.Presentation.Settings;
using Atria.Core.Resources;
using Atria.Core.Runtime.Input;
using Atria.Core.Runtime.Timing;
using Atria.Platforms.Windows.Render;
using Atria.Platforms.Windows.Win32;
using Atria.Infrastructure.Persistence;
using Tests.Windows.Combat;
using Tests.Windows.Controls;

namespace Tests.Windows;

internal static class RefactoringTests
{
    public static string Run(string resourceRoot)
    {
        var bindings = ControlBindings.Parse(File.ReadAllBytes(Path.Combine(resourceRoot, "BATTLE.CFG")));
        string parent = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "probe"));
        string directory = Path.Combine(parent, "preferences-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        try
        {
            var services = new FileGamePersistenceServices(directory, resourceRoot);
            var profiles = services.OpenPlayerProfiles(number => "Profile" + number);
            const string profileId = PlayerProfileRules.FirstId;
            string profileDirectory = Path.Combine(directory, "profiles", profileId, "config");
            string preferencesPath = Path.Combine(profileDirectory, "preferences.json");
            Directory.CreateDirectory(profileDirectory);
            var audio = new NativeSettingsState();
            audio.Set(1, 2, 2);
            byte[] legacySettings = LocalSettingsCodec.Encode(audio, bindings);
            string legacySettingsPath = Path.Combine(profileDirectory, "atria.settings");
            File.WriteAllBytes(legacySettingsPath, legacySettings);
            var controls = ControlProfile.Defaults(bindings);
            controls.DeadZone = 12000;
            string controlsPath = Path.Combine(profileDirectory, "controls.json");
            File.WriteAllBytes(controlsPath, ControlProfileStore.Encode(controls));
            byte[] legacyBefore = File.ReadAllBytes(legacySettingsPath);
            var store = services.OpenPreferences(profiles.ActiveId);
            var migrated = store.Read(bindings);
            Check(migrated.Audio.Music == 1 && migrated.Controls.DeadZone == 12000, "both legacy settings files migrate");
            audio.Set(3, 4, 1);
            controls.AutosaveLimit = 5;
            store.Write(new(controls, audio, bindings));
            var saved = store.Read(bindings);
            Check(saved.Audio.Music == 3 && saved.Controls.AutosaveLimit == 5, "audio and controls commit together");
            Check(File.ReadAllBytes(legacySettingsPath).AsSpan().SequenceEqual(legacyBefore), "migration preserves original config");
            byte[] before = File.ReadAllBytes(preferencesPath);
            bool rejected = false;
            using (var locked = new FileStream(preferencesPath, FileMode.Open, FileAccess.Read, FileShare.None))
            {
                try
                {
                    store.Write(new(controls, audio, bindings));
                }
                catch (IOException)
                {
                    rejected = true;
                }
                catch (UnauthorizedAccessException)
                {
                    rejected = true;
                }
            }

            Check(rejected && File.ReadAllBytes(preferencesPath).AsSpan().SequenceEqual(before), "failed replacement preserves the complete old document");
            Check(Directory.GetFiles(profileDirectory, "*.tmp").Length == 0, "failed save leaves no temporary file");
            File.Delete(preferencesPath);
            File.WriteAllText(controlsPath, "{\"version\":999}");
            Check(store.Read(bindings).Controls.DeadZone == ControlProfile.Defaults(bindings).DeadZone,
                "unsupported controls fall back after bypassing the valid preferences document");
            File.WriteAllText(preferencesPath, "{\"version\":999}");
            Check(store.Read(bindings).Audio.Music == 1, "corrupt preferences recover legacy settings");
            File.WriteAllBytes(legacySettingsPath, [1, 2]);
            Check(store.Read(bindings).Audio.Music == new NativeSettingsState().Music,
                "truncated old settings fall back to default audio settings");
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }

        Check(D3D11Presenter.IsDeviceLost(unchecked((int)0x887A0005)), "device removal is recoverable");
        Check(!D3D11Presenter.IsDeviceLost(unchecked((int)0x80070057)), "invalid arguments are not swallowed as device loss");
        using var window = new NativeWindow("Atria renderer lifecycle verification", 640, 480);
        using var presenter = new D3D11Presenter(window.Handle, 640, 480);
        presenter.SetFrameSize(380, 240);
        presenter.Present(new uint[380 * 240]);
        var viewport = presenter.ContentViewport;
        presenter.RecreateDevice();
        Check(presenter.ContentViewport == viewport, "device recreation preserves source dimensions and viewport");
        presenter.Present(new uint[380 * 240]);
        presenter.SetFrameSize(640, 480);
        presenter.Present(new uint[640 * 480]);
        return "Refactoring: legacy migration, atomic combined settings, corrupt-config fallback, failed-write preservation and real D3D11 recreation passed.";
    }

    private static void Check(bool condition, string message)
    {
        if (!condition)
        {
            throw new InvalidOperationException("Refactoring: " + message);
        }
    }
}
