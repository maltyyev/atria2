using System.Text.Json;
using Atria.Core.Contracts.Input;
using Atria.Core.Contracts.Persistence;
using Atria.Core.Game.Progression;
using Atria.Core.Persistence;
using Atria.Core.Persistence.Controls;
using Atria.Core.Persistence.Profiles;
using Atria.Core.Persistence.Settings;
using Atria.Core.Presentation.Controls;
using Atria.Core.Presentation.Persistence;
using Atria.Core.Presentation.Profiles;
using Atria.Core.Resources;
using Atria.Core.Resources.Localization;
using Atria.Core.Runtime.Input;
using Atria.Infrastructure.Persistence;
using Atria.Platforms.Windows.Win32;
using Tests.Core.Localization;
using Tests.Core.Persistence;
using Tests.Core.Script;

namespace Tests.Windows.Profiles;

public static class PlayerProfileTests
{
    private sealed class Pads : IGamepadDevice
    {
        public ushort Buttons;
        public PadSample Read(int slot) => new(slot == 0, Buttons, 0, 0, 0, 0, 0, 0);
        public void Vibrate(int slot, ushort left, ushort right) { }
    }

    public static string Run(string resourceRoot)
    {
        string testRoot = Path.Combine(Path.GetTempPath(), "AtriaProfiles-" + Guid.NewGuid().ToString("N"));
        string tempRoot = Path.GetFullPath(Path.GetTempPath()).TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;
        string disposableRoot = Path.GetFullPath(testRoot);
        if (!disposableRoot.StartsWith(tempRoot, StringComparison.OrdinalIgnoreCase)
            || !Path.GetFileName(disposableRoot).StartsWith("AtriaProfiles-", StringComparison.Ordinal))
            throw new InvalidOperationException("Profile test root is outside its disposable temp directory.");

        try
        {
            string root = Path.Combine(disposableRoot, "LocalState");
            string packageRoot = Path.Combine(disposableRoot, "Package");
            string packageResources = Path.Combine(packageRoot, "Assets", "Game");
            Directory.CreateDirectory(Path.Combine(root, "config"));
            Directory.CreateDirectory(Path.Combine(root, "saves"));
            Directory.CreateDirectory(packageResources);
            string Default(long number) => "Профиль" + number;
            var bindings = ControlBindings.Parse(File.ReadAllBytes(Path.Combine(resourceRoot, "BATTLE.CFG")));
            var controls = ControlProfile.Defaults(bindings);
            var legacyAudio = new NativeSettingsState();
            byte[] legacyPreferences = EncodePreferences(controls, legacyAudio, bindings, LocalizationCatalog.BelarusianLanguage);
            byte[] legacyControls = ControlProfileStore.Encode(controls);
            byte[] legacySave = [1, 2, 3];
            byte[] legacyAutosave = [4, 5, 6];
            string preferencesPath = Path.Combine(root, "config", "preferences.json");
            string controlsPath = Path.Combine(root, "config", "controls.json");
            string savePath = Path.Combine(root, "saves", "atria005.sav");
            string autosavePath = Path.Combine(root, "saves", "auto003.sav");
            File.WriteAllBytes(preferencesPath, legacyPreferences);
            File.WriteAllBytes(controlsPath, legacyControls);
            File.WriteAllBytes(savePath, legacySave);
            File.WriteAllBytes(autosavePath, legacyAutosave);

            var persistence = new FileGamePersistenceServices(root, packageResources, packageRoot, root);
            var store = persistence.OpenPlayerProfiles(Default);
            var first = store.Active;
            string original = Path.Combine(root, "profiles", first.Id);
            Check(first.Id == PlayerProfileRules.FirstId && first.Name == "Профиль1",
                "sandbox migration keeps the stable first profile identity");
            Check(File.ReadAllBytes(Path.Combine(original, "config", "preferences.json")).AsSpan().SequenceEqual(legacyPreferences)
                && File.ReadAllBytes(Path.Combine(original, "config", "controls.json")).AsSpan().SequenceEqual(legacyControls),
                "legacy LocalState settings migrate byte for byte");
            Check(File.ReadAllBytes(Path.Combine(original, "saves", "atria005.sav")).AsSpan().SequenceEqual(legacySave)
                && File.ReadAllBytes(Path.Combine(original, "saves", "auto003.sav")).AsSpan().SequenceEqual(legacyAutosave),
                "legacy LocalState saves migrate byte for byte");
            Check(File.ReadAllBytes(preferencesPath).AsSpan().SequenceEqual(legacyPreferences)
                && File.ReadAllBytes(controlsPath).AsSpan().SequenceEqual(legacyControls)
                && File.ReadAllBytes(savePath).AsSpan().SequenceEqual(legacySave)
                && File.ReadAllBytes(autosavePath).AsSpan().SequenceEqual(legacyAutosave),
                "legacy LocalState files remain as recovery copies");
            Check(File.ReadAllText(Path.Combine(root, "profiles.json"))
                .Contains($"\"active\": \"{PlayerProfileRules.FirstId}\"", StringComparison.Ordinal),
                "profile catalog selects the stable first ID");
            var previousLanguage = GameText.Current;
            GameText.Use(new LocalizationCatalog(Path.Combine(Directory.GetParent(resourceRoot)!.FullName, "Localization")));
            try
            {
                Check(persistence.OpenPreferences(first.Id).Read(bindings).Language == LocalizationCatalog.BelarusianLanguage,
                    "Belarusian preference survives sandbox migration");
        }
        finally
        {
            GameText.Use(previousLanguage);
        }

        // Recover interruption after directory commit but before catalog commit.
        File.Delete(Path.Combine(root, "profiles.json"));
        store = persistence.OpenPlayerProfiles(Default);
        Check(store.Active.Id == first.Id, "migration retry keeps the original profile identity");
        var second = store.Create(store.NextName(Default));
        Check(second.Name == "Профиль2" && persistence.OpenSaves(second.Id).InspectLibrary(false).Length == 0,
            "new profile has no inherited saves");
        store.Rename(second.Id, "Святлана / Роланд");
        store.Select(second.Id);
        store = persistence.OpenPlayerProfiles(Default);
        Check(store.Active.Name == "Святлана / Роланд" && store.Active.Id == second.Id,
            "Unicode rename and selected profile survive restart; display name is not a path");
        string profileSavePath = Path.Combine(original, "saves", "atria005.sav");
        File.WriteAllBytes(profileSavePath, [9]);
        store = persistence.OpenPlayerProfiles(Default);
        Check(File.ReadAllBytes(profileSavePath).SequenceEqual(new byte[] { 9 })
            && File.ReadAllBytes(savePath).AsSpan().SequenceEqual(legacySave),
            "later startups never overwrite current profile saves from stale legacy copies");
        for (int i = 0; i < 40; i++) store.Create(store.NextName(Default));
        Check(persistence.OpenPlayerProfiles(Default).Profiles.Count == 42, "no five-profile or one-screen cap");

        string catalog = Path.Combine(root, "profiles.json");
        string good = File.ReadAllText(catalog);
        File.WriteAllText(catalog, good.Replace(first.Id, "../escape"));
        bool rejected = false;
        try { _ = persistence.OpenPlayerProfiles(Default); } catch (InvalidDataException) { rejected = true; }
        Check(rejected && File.ReadAllText(catalog).Contains("../escape"), "invalid IDs are rejected without overwriting the catalog");
        File.WriteAllText(catalog, good);
        var editor = new ProfileNameEditor("Профиль3");
        editor.Type("Святлана");
        editor.Accept();
        Check(editor.Result == "Святлана", "typing replaces the suggested name and preserves Cyrillic");
        editor = new("старое");
        editor.Type("е\u0301🙂");
        editor.Erase();
        Check(editor.Text == "е\u0301", "backspace erases a whole Unicode text element");
        editor = new("   ");
        editor.Accept();
        Check(!editor.Closed && editor.Result is null, "empty names stay in editor");

        var legacy = ControlBindings.Parse(File.ReadAllBytes(Path.Combine(resourceRoot, "BATTLE.CFG")));
        var pads = new Pads();
        using var input = new InputRouter(ControlProfile.Defaults(legacy), legacy, pads);
        bool[] keys = new bool[256], pressed = new bool[256], mouse = new bool[3];
        long clock = 0;
        void Poll() => input.Poll(keys, pressed, mouse, true, clock++);
        Poll();
        keys[0x3c] = true; Poll();
        Check(input.ProfileMenuPressed() && !input.ProfileMenuPressed(), "F2 edge opens profiles once");
        keys[0x3c] = false; Poll();
        pads.Buttons = (ushort)GamepadButtons.Y; Poll();
        Check(input.ProfileMenuPressed(), "physical Xbox Y opens profiles");
        pads.Buttons = 0; Poll();
        editor = new("Профиль4");
        pads.Buttons = (ushort)GamepadButtons.Start; Poll();
        editor.Update(input, "");
        Check(editor.Result == "Профиль4", "controller can accept the default name without keyboard");
        editor = new("Профиль5");
        pads.Buttons = 0; Poll();
        pads.Buttons = (ushort)GamepadButtons.Y; Poll(); editor.Update(input, "");
        pads.Buttons = 0; Poll();
        pads.Buttons = (ushort)GamepadButtons.A; Poll(); editor.Update(input, "");
        pads.Buttons = 0; Poll();
        pads.Buttons = (ushort)GamepadButtons.Start; Poll(); editor.Update(input, "");
        Check(editor.Result == "а", "controller can change alphabet, enter a letter and save");
        return "Player profiles PASS: safe sandbox migration/retry, isolation, persistent selection/Unicode names, 42 profiles, invalid catalog preservation, F2/Y and name input.";
        }
        finally
        {
            if (Directory.Exists(disposableRoot))
                Directory.Delete(disposableRoot, recursive: true);
        }
    }

    private static byte[] EncodePreferences(ControlProfile controls, NativeSettingsState audio,
        ControlBindings bindings, string language)
    {
        using var buffer = new MemoryStream();
        using (var writer = new Utf8JsonWriter(buffer))
        {
            writer.WriteStartObject();
            writer.WriteNumber("version", 1);
            writer.WriteString("language", language);
            writer.WritePropertyName("controls");
            writer.WriteRawValue(ControlProfileStore.Encode(controls));
            writer.WriteBase64String("legacySettings", LocalSettingsCodec.Encode(audio, bindings));
            writer.WriteEndObject();
        }

        return buffer.ToArray();
    }

    private static void Check(bool ok, string message)
    {
        if (!ok) throw new InvalidOperationException("Player profiles: " + message);
    }
}
