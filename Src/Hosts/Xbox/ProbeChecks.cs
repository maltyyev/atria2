using System.Globalization;
using System.Diagnostics;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Atria.Core;
using Atria.Core.Game.State;
using Atria.Core.Contracts.Audio;
using Atria.Core.Contracts.Host;
using Atria.Core.Contracts.Input;
using Atria.Core.Contracts.Presentation;
using Atria.Core.Contracts.Persistence;
using Atria.Core.Contracts.Video;
using Atria.Core.Contracts.Window;
using Atria.Core.Presentation.Menu;
using Atria.Core.Presentation.Scenes;
using Atria.Core.Presentation.UI;
using Atria.Core.Resources;
using Atria.Core.Resources.Audio;
using Atria.Core.Persistence;
using Atria.Core.Resources.Localization;
using Atria.Core.Resources.World;
using Atria.Core.Runtime.Input;
using Atria.Core.Runtime;
using Atria.Infrastructure.Persistence;
using Atria.Platforms.Xbox;
using SharedButtons = Atria.Core.Contracts.Input.GamepadButtons;

namespace Atria.Hosts.Xbox;

/// <summary>Runs the native runtime, Core resource, UTF-8 JSON and sandbox persistence checks.</summary>
internal static class ProbeChecks
{
    private static readonly (string Name, Func<string?, string> Run)[] checks =
    [
        ("AOT", _ => CheckNativeAot()),
        ("Startup diagnostic log", CheckStartupDiagnostics),
        ("GC", _ => CheckGarbageCollection()),
        ("JSON RU/BE", _ => CheckEmbeddedJson()),
        ("Core", _ => CheckCoreLocalization()),
        ("Core menu RU/BE frames", _ => CheckMenuFrames()),
        ("Menu PCM resources", _ => CheckMenuAudioAssets()),
        ("Xbox menu routing/lifecycle", CheckMenuHost),
        ("Sandbox save/load/autosave", CheckSandboxSaveStore),
        ("Hosted game session", CheckHostedSession),
        ("Pad disconnect/rearm", _ => CheckPadDisconnectRearm())
    ];

    public static string RussianText { get; private set; } = "RU resource unavailable";
    public static string BelarusianText { get; private set; } = "BE resource unavailable";

    /// <summary>Requires an MTA entry thread before UWP XAML activation.</summary>
    public static void RequireMtaThread()
    {
        ApartmentState apartment = Thread.CurrentThread.GetApartmentState();
        if (apartment != ApartmentState.MTA)
        {
            throw new InvalidOperationException($"UWP XAML startup requires MTA; current apartment is {apartment}.");
        }
    }

    /// <summary>Returns visible results and validates the current app-local run counter without changing it.</summary>
    public static ProbeResult[] Run(string? counterPath)
    {
        var results = new ProbeResult[checks.Length + 1];
        for (int index = 0; index < checks.Length; index++)
        {
            try
            {
                results[index] = new(checks[index].Name, true, checks[index].Run(counterPath));
            }
            catch (Exception error)
            {
                results[index] = new(checks[index].Name, false, error.Message);
            }
        }

        try
        {
            if (counterPath is null)
            {
                throw new IOException("The app-local run counter is unavailable.");
            }

            results[^1] = new("File", true, $"run={PersistentRunCounter.Read(counterPath)}");
        }
        catch (Exception error)
        {
            results[^1] = new("File", false, error.Message);
        }

        return results;
    }

    /// <summary>Runs the same checks in an isolated build-output folder and writes a diagnostic report.</summary>
    public static int RunSelfTest(string token)
    {
        if (!Guid.TryParseExact(token, "N", out _)) return 1;

        string baseDirectory = Path.GetFullPath(AppContext.BaseDirectory);
        string directory = Path.Combine(baseDirectory, "native-smoke-data-" + token);
        string reportPath = Path.Combine(baseDirectory, "native-smoke-" + token + ".txt");
        if (Directory.Exists(directory) || File.Exists(reportPath)) return 1;

        try
        {
            Directory.CreateDirectory(directory);
            string counterPath = Path.Combine(directory, "run-count.txt");
            int first = PersistentRunCounter.Increment(counterPath);
            int second = PersistentRunCounter.Increment(counterPath);
            string apartment = CheckApartment();
            var results = Run(counterPath);
            var report = new StringBuilder()
                .AppendLine($"NativeAOT self-test; version={BuildInfo.Version}; pid={Environment.ProcessId}; run1={first}; run2={second}");
            report.AppendLine($"Apartment: PASS - {apartment}");
            foreach (var result in results)
            {
                report.AppendLine($"{result.Name}: {(result.Passed ? "PASS" : "FAIL")} - {result.Detail}");
            }

            bool passed = first == 1 && second == 2 && results.All(result => result.Passed);
            File.WriteAllText(reportPath, report.ToString(), new UTF8Encoding(false));
            if (!passed) return 1;

            File.WriteAllText(counterPath, "invalid", new UTF8Encoding(false));
            try
            {
                _ = PersistentRunCounter.Increment(counterPath);
                File.AppendAllText(reportPath, $"Corrupt counter preserved: FAIL{Environment.NewLine}", new UTF8Encoding(false));
                return 1;
            }
            catch (FormatException)
            {
                bool preserved = File.ReadAllText(counterPath) == "invalid";
                File.AppendAllText(reportPath, $"Corrupt counter preserved: {(preserved ? "PASS" : "FAIL")}{Environment.NewLine}", new UTF8Encoding(false));
                return preserved ? 0 : 1;
            }
        }
        catch (Exception error)
        {
            try
            {
                File.WriteAllText(reportPath, error.ToString(), new UTF8Encoding(false));
            }
            catch (Exception)
            {
                // Keep the failing process exit code if the report folder is unavailable.
            }

            return 1;
        }
    }

    private static string CheckNativeAot()
    {
        if (RuntimeFeature.IsDynamicCodeSupported || RuntimeInformation.ProcessArchitecture != Architecture.X64)
        {
            throw new InvalidOperationException($"dynamicCode={RuntimeFeature.IsDynamicCodeSupported}, arch={RuntimeInformation.ProcessArchitecture}");
        }

        return "dynamicCode=false; x64";
    }

    private static string CheckStartupDiagnostics(string? counterPath)
    {
        string directory = Path.GetDirectoryName(counterPath
            ?? throw new InvalidOperationException("The diagnostic self-test needs its isolated smoke directory."))!;
        return XboxDiagnosticLog.RunSelfTest(directory);
    }

    private static string CheckApartment()
    {
        RequireMtaThread();
        Exception? staError = null;
        var staThread = new Thread(() =>
        {
            try
            {
                RequireMtaThread();
            }
            catch (Exception error)
            {
                staError = error;
            }
        });
        staThread.SetApartmentState(ApartmentState.STA);
        staThread.Start();
        staThread.Join();
        if (staError is not InvalidOperationException)
        {
            throw new InvalidOperationException("The MTA guard did not reject an STA thread.", staError);
        }

        return "entry MTA; STA rejected";
    }

    private static string CheckGarbageCollection()
    {
        WeakReference reference = CreateCollectible();
        GC.Collect(GC.MaxGeneration, GCCollectionMode.Forced, blocking: true, compacting: true);
        GC.WaitForPendingFinalizers();
        if (reference.IsAlive)
        {
            throw new InvalidOperationException("A short-lived object remained rooted after a full collection.");
        }

        return "full collection reclaimed a weakly held object";
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static WeakReference CreateCollectible()
    {
        object value = new();
        return new WeakReference(value);
    }

    private static string CheckEmbeddedJson()
    {
        using Stream stream = typeof(ProbeChecks).Assembly.GetManifestResourceStream("Atria.Hosts.Xbox.Resources.ProbeText.json")
            ?? throw new FileNotFoundException("Embedded probe JSON is missing.");
        using JsonDocument json = JsonDocument.Parse(stream);
        RussianText = json.RootElement.GetProperty("ru-RU").GetString() ?? throw new InvalidDataException("Russian text is empty.");
        BelarusianText = json.RootElement.GetProperty("be-BY").GetString() ?? throw new InvalidDataException("Belarusian text is empty.");
        if (RussianText != "Русский ресурс Atria прочитан" || BelarusianText != "Беларускі ўзор рэсурсу Atria прачытаны")
        {
            throw new InvalidDataException("Embedded RU/BE text did not preserve its UTF-8 characters.");
        }

        return "ru-RU and be-BY parsed with Cyrillic intact";
    }

    private static string CheckCoreLocalization()
    {
        string text = GameText.Get("ui.mainMenu.new");
        if (text != "НОВАЯ ИГРА")
        {
            throw new InvalidDataException($"Core localization returned unexpected text: {text}");
        }

        return "embedded Core Russian menu text loaded";
    }

    private static string CheckMenuFrames()
    {
        string assetsRoot = Path.Combine(AppContext.BaseDirectory, "Assets");
        string localizationRoot = Path.Combine(assetsRoot, "Localization");
        var rasterizer = new DirectWriteMaskRasterizer();
        UnicodeText.UseRasterizer(rasterizer);
        try
        {
            var view = new MainMenuView(assetsRoot, mobile: true);
            var policy = MainMenuPresentationPolicy.Mobile(canContinue: false);
            var ru = new LocalizationCatalog(localizationRoot, LocalizationCatalog.BaseLanguage);
            GameText.Use(ru);
            var ruMask = rasterizer.Render(GameText.Get("ui.mainMenu.new"), 78, "Palatino Linotype");
            ValidateGlyphMask(ruMask, "Russian");
            GC.Collect(GC.MaxGeneration, GCCollectionMode.Forced, blocking: true, compacting: true);
            var ruFrame = view.Render(0, saveDisabled: true, confirmation: false, yes: true, quit: false, profile: string.Empty, policy);
            byte[] ruHash = SHA256.HashData(MemoryMarshal.AsBytes(ruFrame));
            WriteMenuBitmap(Path.Combine(AppContext.BaseDirectory, "native-menu-ru.bmp"), ruFrame);

            var be = new LocalizationCatalog(localizationRoot, LocalizationCatalog.BelarusianLanguage);
            GameText.Use(be);
            var beMask = rasterizer.Render(GameText.Get("ui.mainMenu.new"), 78, "Palatino Linotype");
            ValidateGlyphMask(beMask, "Belarusian");
            GC.Collect(GC.MaxGeneration, GCCollectionMode.Forced, blocking: true, compacting: true);
            var beFrame = view.Render(0, saveDisabled: true, confirmation: false, yes: true, quit: false, profile: string.Empty, policy);
            byte[] beHash = SHA256.HashData(MemoryMarshal.AsBytes(beFrame));
            WriteMenuBitmap(Path.Combine(AppContext.BaseDirectory, "native-menu-be.bmp"), beFrame);
            if (ruHash.AsSpan().SequenceEqual(beHash))
                throw new InvalidDataException("Russian and Belarusian menu frames were identical.");

            string repeatedText = string.Concat(Enumerable.Repeat("Беларусь Atria menu 1234 ", 48));
            using var cancellation = new CancellationTokenSource();
            Task collector = Task.Run(() =>
            {
                while (!cancellation.IsCancellationRequested)
                {
                    GC.Collect(GC.MaxGeneration, GCCollectionMode.Forced, blocking: true, compacting: true);
                    Thread.Yield();
                }
            });
            try
            {
                for (int i = 0; i < 32; i++)
                {
                    TextMask stress = rasterizer.Render(repeatedText, 32, "Segoe UI", wrapWidth: 4096);
                    if (stress.Coverage.Length == 0 || stress.MissingGlyphs != 0)
                        throw new InvalidDataException("DirectWrite failed while another thread forced collections.");
                }
            }
            finally
            {
                cancellation.Cancel();
                collector.GetAwaiter().GetResult();
            }

            return $"2560x1440 Core menu rendered in RU/BE; text GC loop=32; RU={Convert.ToHexString(ruHash.AsSpan(0, 8))}; BE={Convert.ToHexString(beHash.AsSpan(0, 8))}";
        }
        finally
        {
            UnicodeText.ReleaseRasterizer(rasterizer);
        }
    }

    private static string CheckMenuHost(string? counterPath)
    {
        string smokeDirectory = Path.GetDirectoryName(counterPath ?? throw new InvalidOperationException("Menu host test needs its isolated smoke folder."))!;
        string settingsPath = Path.Combine(smokeDirectory, "xbox-menu-settings.txt");
        var settings = XboxMenuSettings.Load(settingsPath);
        string assetsRoot = Path.Combine(AppContext.BaseDirectory, "Assets");
        var window = new XboxMenuWindow();
        window.SetSurface(1280, 720);
        var presenter = new RecordingMenuPresenter();
        var audio = new SilentMenuAudio();
        var pads = new FakeXboxGamepads { Current = new(true, 0, 0, 0, 0, 0, 0, 0) };
        string status = string.Empty;
        using var host = new XboxMenuHost(assetsRoot, settings, XboxMenuText.Load(), window, presenter, audio,
            value => status = value, _ => { }, pads);
        host.Start();
        if (presenter.FrameCount != 1 || audio.PlayedTrack != 1)
            throw new InvalidOperationException("The host did not present its opening menu and start logical music track 1.");

        host.Tick();
        if (presenter.FrameCount != 1)
            throw new InvalidOperationException("An idle input tick uploaded an unchanged menu frame.");

        pads.Set(SharedButtons.A);
        host.Tick();
        if (!host.Confirmation || presenter.FrameCount != 2)
            throw new InvalidOperationException("A did not open and present the Core new-game confirmation.");
        host.Tick();
        if (presenter.FrameCount != 2)
            throw new InvalidOperationException("A held across polls repeated the Core menu action.");

        pads.Set(0);
        host.Tick();
        pads.Set(SharedButtons.DpadRight);
        host.Tick();
        if (host.YesSelected || presenter.FrameCount != 3)
            throw new InvalidOperationException("Right did not update and present the confirmation answer.");
        pads.Set(0);
        host.Tick();
        pads.Set(SharedButtons.DpadLeft);
        host.Tick();
        if (!host.YesSelected || presenter.FrameCount != 4)
            throw new InvalidOperationException("Left did not restore and present the confirmation answer.");
        pads.Set(0);
        host.Tick();
        pads.Set(SharedButtons.B);
        host.Tick();
        if (host.Confirmation || presenter.FrameCount != 5)
            throw new InvalidOperationException("B did not close the Core confirmation and present the menu.");

        pads.Set(0);
        host.Tick();
        int beforeNewConfirm = presenter.FrameCount;
        pads.Set(SharedButtons.A);
        host.Tick();
        if (!host.Confirmation || presenter.FrameCount != beforeNewConfirm + 1)
            throw new InvalidOperationException("A did not reopen the Core new-game confirmation.");
        pads.Set(0);
        host.Tick();
        pads.Set(SharedButtons.A);
        host.Tick();
        if (!host.NoticeVisible || presenter.FrameCount != beforeNewConfirm + 2)
            throw new InvalidOperationException("Accepting New did not gate its multi-effect gameplay chain in one frame.");
        host.Tick();
        if (presenter.FrameCount != beforeNewConfirm + 2)
            throw new InvalidOperationException("The accepted New notice uploaded a duplicate frame.");
        pads.Set(0);
        host.Tick();
        pads.Set(SharedButtons.B);
        host.Tick();
        if (host.NoticeVisible || presenter.FrameCount != beforeNewConfirm + 2)
            throw new InvalidOperationException("B did not dismiss the New notice without an unchanged upload.");

        pads.Set(0);
        host.Tick();
        int beforeLoad = presenter.FrameCount;
        pads.Set(SharedButtons.DpadDown);
        host.Tick();
        if (host.Selection != 1)
            throw new InvalidOperationException("D-pad navigation did not use the Core menu order.");
        pads.Set(0);
        host.Tick();
        pads.Set(SharedButtons.A);
        host.Tick();
        if (!host.NoticeVisible || presenter.FrameCount != beforeLoad + 2 || !status.Contains("недоступно", StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("The unavailable Load action was not gated with a localized notice.");
        host.Tick();
        if (presenter.FrameCount != beforeLoad + 2)
            throw new InvalidOperationException("An idle notice tick uploaded a duplicate frame.");
        pads.Set(0);
        host.Tick();
        pads.Set(SharedButtons.B);
        host.Tick();
        if (host.NoticeVisible || presenter.FrameCount != beforeLoad + 2)
            throw new InvalidOperationException("B did not dismiss the notice without uploading an unchanged frame.");

        pads.Set(0);
        host.Tick();
        pads.Set(SharedButtons.Back);
        host.Tick();
        if (host.Language != LocalizationCatalog.BelarusianLanguage
            || File.ReadAllText(settingsPath, Encoding.UTF8) != LocalizationCatalog.BelarusianLanguage
            || presenter.FrameCount != beforeLoad + 3)
            throw new InvalidOperationException("View did not switch and persist the Belarusian menu.");

        pads.Set(0);
        host.Tick();
        host.SetFocused(false);
        host.SetFocused(false);
        pads.Set(SharedButtons.A);
        host.Tick();
        host.SetFocused(true);
        host.SetFocused(true);
        int beforeResumeTick = presenter.FrameCount;
        host.Tick();
        if (host.Confirmation || host.NoticeVisible || presenter.FrameCount != beforeResumeTick
            || audio.SuspendCount != 1 || audio.ResumeCount != 1)
            throw new InvalidOperationException("Repeated focus transitions failed to pause once or rearm held input.");

        pads.Set(0);
        host.Tick();
        pads.Set(SharedButtons.A);
        host.Tick();
        if (!host.NoticeVisible)
            throw new InvalidOperationException("A fresh press after neutral release was not rearmed.");

        return $"confirm/cancel, gated action, language persistence and focus rearm PASS; frames={presenter.FrameCount}";
    }

    private static string CheckMenuAudioAssets()
    {
        string assetsRoot = Path.Combine(AppContext.BaseDirectory, "Assets");
        string musicRoot = Path.Combine(assetsRoot, "Music");
        var catalog = new MusicCatalog(musicRoot);
        string openingTrack = catalog.GetPath(1);
        if (Path.GetFileName(openingTrack) != "Track02.wav")
            throw new InvalidDataException("Menu music logical track 1 does not resolve to Track02.wav.");
        using (var stream = File.OpenRead(openingTrack))
        {
            if (PcmWaveInfo.Read(stream).FrameCount <= 0)
                throw new InvalidDataException("Menu music has no PCM frames.");
        }

        using var archive = BinderArchive.Open(Path.Combine(assetsRoot, "Game", "AT2WAV.000"));
        foreach (string name in new[] { "MAINMENU", "POPMENU", "CHIPINS", "SELECT", "CANCEL" })
        {
            int index = archive.FindResource(Encoding.ASCII.GetBytes(name));
            if (index < 0 || PcmWaveInfo.Parse(archive.ReadMember(index)).FrameCount <= 0)
                throw new InvalidDataException($"Menu effect {name} has no PCM frames.");
        }
        return "Track02 and five original button samples are readable PCM in AT2WAV.000";
    }

    private static string CheckHostedSession(string? counterPath)
    {
        string smokeDirectory = Path.GetDirectoryName(counterPath ?? throw new InvalidOperationException("Game host test needs its isolated smoke folder."))!;
        string outputDirectory = Path.Combine(smokeDirectory, "game-session-output");
        if (Directory.Exists(outputDirectory) || File.Exists(outputDirectory))
            throw new IOException("The isolated game-session output path already exists.");

        string assetsRoot = Path.Combine(AppContext.BaseDirectory, "Assets");
        string gameRoot = Path.Combine(assetsRoot, "Game");
        var localization = new LocalizationCatalog(Path.Combine(assetsRoot, "Localization"), LocalizationCatalog.BelarusianLanguage);
        GameText.Use(localization);
        var persistence = new FileGamePersistenceServices(outputDirectory, gameRoot, assetsRoot, outputDirectory);
        var profile = persistence.OpenPlayerProfiles(number => "Profile" + number).Active;
        var bindings = ControlBindings.Parse(File.ReadAllBytes(Path.Combine(gameRoot, "BATTLE.CFG")));
        IUserPreferencesStore profilePreferences = persistence.OpenPreferences(profile.Id);
        profilePreferences.Write(profilePreferences.Read(bindings) with { Language = LocalizationCatalog.BelarusianLanguage });

        var audio = new XboxAudioDevice();
        var music = new XboxFileMusicTransport(audio, Path.Combine(assetsRoot, "Music"));
        var gamepads = new HostedSmokeGamepads();
        var window = new HostedSmokeWindow(focused =>
        {
            if (focused) audio.Resume(); else audio.Suspend();
        });
        var presenter = new HostedSmokePresenter();
        using var text = new DirectWriteMaskRasterizer();
        int moviesPlayed = 0;
        var services = new GameHostServices(assetsRoot, gamepads, (path, skip, volume, maximumSeconds) =>
        {
            _ = skip;
            _ = volume;
            _ = maximumSeconds;
            if (Path.GetFileName(path) != "jamie1.jad" || !File.Exists(path))
                throw new FileNotFoundException("The shared new-game flow requested an unexpected startup movie.", path);
            Interlocked.Increment(ref moviesPlayed);
            window.SetMovieStarted();
            presenter.MovieStarted = true;
            return new MoviePlaybackResult(0, 0, 0, Skipped: false, TimedOut: false);
        }, text, persistence);

        TextWriter previousOut = Console.Out;
        using var trace = new StringWriter(CultureInfo.InvariantCulture);
        try
        {
            music.SetVolume(0);
            Console.SetOut(trace);
            int result = GameSession.RunHosted(Path.Combine(assetsRoot, "Game"), outputDirectory,
                window, presenter, audio, music, services, maximumSeconds: 15, muted: true);
            string summary = trace.ToString();
            if (presenter.LastGameplayFrame is { } gameplayFrame)
                WriteMenuBitmap(Path.Combine(smokeDirectory, "native-gameplay-town-2560x1440.bmp"), gameplayFrame, 2560, 1440);
            string savedLanguage = persistence.OpenPreferences(profile.Id).Read(bindings).Language;
            if (result != 0 || moviesPlayed != 1 || !presenter.SawMenu
                || window.FocusPauseCount != 1 || window.FocusResumeCount != 1
                || savedLanguage != LocalizationCatalog.BelarusianLanguage
                || presenter.LastGameplayFrame is null
                || !summary.Contains("Session: mode=400", StringComparison.Ordinal)
                || !summary.Contains("Scenario started: 01MERCEN/enter", StringComparison.Ordinal))
            {
                throw new InvalidOperationException($"Game host smoke did not reach and resume the initial town scenario or preserve the stored profile language. result={result}, movies={moviesPlayed}, sizes={presenter.SeenSizeSummary}, focus={window.FocusPauseCount}/{window.FocusResumeCount}, savedLanguage={savedLanguage}; {summary}");
            }

            return $"RunHosted reached Town and started 01MERCEN/enter with native muted XAudio2; preserved stored language={savedLanguage}; movie request={moviesPlayed}; dimensions={presenter.SeenSizeSummary}; same worker={window.WorkerThreadId}; focus pause/resume={window.FocusPauseCount}/{window.FocusResumeCount}; saved native-gameplay-town-2560x1440.bmp; video delegate intentionally fake";
        }
        finally
        {
            Console.SetOut(previousOut);
            music.Dispose();
            audio.Dispose();
            UnicodeText.ReleaseRasterizer(text);
        }
    }

    private static string CheckSandboxSaveStore(string? counterPath)
    {
        string smokeDirectory = Path.GetDirectoryName(counterPath ?? throw new InvalidOperationException("Sandbox store check needs its isolated smoke folder."))!;
        string localState = Path.Combine(smokeDirectory, "sandbox-local-state");
        Directory.CreateDirectory(localState);
        string assetsRoot = Path.Combine(AppContext.BaseDirectory, "Assets");
        string gameRoot = Path.Combine(assetsRoot, "Game");
        var persistence = new FileGamePersistenceServices(localState, gameRoot, assetsRoot, localState);
        var profiles = persistence.OpenPlayerProfiles(number => "Profile" + number);
        string profileId = profiles.ActiveId;
        string saves = Path.Combine(localState, "profiles", profileId, "saves");
        Directory.CreateDirectory(saves);
        // A malformed prior slot verifies the sandbox recovery-backup path independently of schema migration.
        File.WriteAllBytes(Path.Combine(saves, "atria000.sav"), [0x41, 0x54, 0x52, 0x49, 0x41, 0x00]);
        var store = persistence.OpenSaves(profileId);
        var state = new GameState { Mode = 400, Money = 321, Year = 1450, Month = 3, Day = 14 };
        var metadata = LegacySlotMetadata.Empty([]).WithCurrent("Town"u8, "Area"u8, 400, 0, 1, 1, []);
        var image = NativeSaveImage.Capture(state, 400, new WorldAreaStore(),
            LegacyShopProjection.DecodeAll(new byte[30 * 612]), metadata, new("xbox-storage-smoke", 1, [1]));

        store.WriteNative(0, image);
        store.WriteNative(0, image);
        store.WriteAutomatic(image, 1);
        store.WriteAutomatic(image, 1);
        NativeSaveImage manual = store.ReadSlot(0)?.Native ?? throw new InvalidDataException("Sandbox manual save did not round-trip.");
        SaveSlotInfo[] slots = store.InspectLibrary(false);
        SaveSlotInfo automaticSlot = slots.Single(slot => slot.Automatic && slot.Status == SaveSlotStatus.Native);
        NativeSaveImage automatic = store.ReadSlot(automaticSlot.Index)?.Native ?? throw new InvalidDataException("Sandbox autosave did not round-trip.");
        if (manual.State.Money != 321 || automatic.State.Money != 321
            || slots.Count(slot => slot.Automatic && slot.Status == SaveSlotStatus.Native) != 1
            || Directory.GetFiles(Path.Combine(saves, "recovery-backups"), "atria000-*.sav").Length != 1)
        {
            throw new InvalidDataException("Sandbox save/backup state differs after local overwrite and autosave rotation.");
        }

        NativeSaveImage reopened = persistence.OpenSaves(profileId).ReadSlot(0)?.Native
            ?? throw new InvalidDataException("Sandbox save did not reopen through the provider.");
        if (reopened.State.Money != 321)
            throw new InvalidDataException("Sandbox save changed after reopening its profile store.");

        return $"provider profile catalog, manual overwrite, recovery backup and rotating autosave passed in LocalState; files={slots.Length}; root={Path.GetFullPath(localState)}";
    }

    private static string CheckPadDisconnectRearm()
    {
        var legacy = ControlBindings.Parse(new byte[64]);
        var profile = ControlProfile.Defaults(legacy);
        var pads = new FakeXboxGamepads();
        using var input = new InputRouter(profile, legacy, pads);
        bool[] keys = new bool[256], pressed = new bool[256], mouse = new bool[3];
        bool PressAt(long now, SharedButtons buttons)
        {
            pads.Current = new(true, (ushort)buttons, 0, 0, 0, 0, 0, 0);
            input.Poll(keys, pressed, mouse, focused: true, now);
            return input.MenuInput.Menu(MenuAction.Confirm);
        }

        _ = PressAt(1000, 0);
        if (!PressAt(1016, SharedButtons.A))
            throw new InvalidOperationException("The fake pad A edge was not routed through InputRouter.");
        pads.Current = default;
        input.Poll(keys, pressed, mouse, focused: true, now: 1032);
        _ = input.MenuInput.Menu(MenuAction.Confirm);
        if (PressAt(2600, SharedButtons.A))
            throw new InvalidOperationException("A held through disconnect fired on reconnection.");
        if (PressAt(2616, 0) || !PressAt(2632, SharedButtons.A))
            throw new InvalidOperationException("The reconnected pad did not rearm after neutral input.");

        var windowPads = new FakeXboxGamepads { Current = new(true, 0, 0, 0, 0, 0, 0, 0) };
        using var windowInput = new InputRouter(profile, legacy, windowPads);
        var window = new XboxGameWindow();
        window.Pump();
        windowInput.Poll(window);
        windowPads.Current = new(true, (ushort)SharedButtons.A, 0, 0, 0, 0, 0, 0);
        window.SetFocused(false);
        window.SetFocused(true);
        window.Pump();
        windowInput.Poll(window);
        window.Pump();
        windowInput.Poll(window);
        if (!windowInput.Connected(0) || windowInput.MenuInput.Menu(MenuAction.Confirm))
            throw new InvalidOperationException("Focus lost and restored before one pump did not rearm the held gamepad.");
        windowPads.Current = new(true, 0, 0, 0, 0, 0, 0, 0);
        window.Pump();
        windowInput.Poll(window);
        windowPads.Current = new(true, (ushort)SharedButtons.A, 0, 0, 0, 0, 0, 0);
        window.Pump();
        windowInput.Poll(window);
        if (!windowInput.MenuInput.Menu(MenuAction.Confirm))
            throw new InvalidOperationException("Xbox focus rearm did not allow a fresh press after neutral.");
        return "disconnect-held input blocked; neutral-release press routed; Xbox focus pulse preserved through pump";
    }

    private static void ValidateGlyphMask(TextMask mask, string language)
    {
        if (mask.Coverage.Length == 0 || !mask.Coverage.Any(alpha => alpha != 0) || mask.MissingGlyphs != 0)
            throw new InvalidDataException($"DirectWrite returned an empty or incomplete {language} menu label.");
    }

    private static void WriteMenuBitmap(string path, ReadOnlySpan<uint> pixels, int width = MainMenuLayout.Width, int height = MainMenuLayout.Height)
    {
        const int headerBytes = 54;
        if (pixels.Length != checked(width * height))
            throw new ArgumentException("Bitmap pixel count does not match its dimensions.", nameof(pixels));
        int dataBytes = checked(pixels.Length * sizeof(uint));
        using var stream = new FileStream(path, FileMode.Create, FileAccess.Write, FileShare.Read);
        using var writer = new BinaryWriter(stream, Encoding.UTF8, leaveOpen: true);
        writer.Write((ushort)0x4d42);
        writer.Write(headerBytes + dataBytes);
        writer.Write((ushort)0);
        writer.Write((ushort)0);
        writer.Write((uint)headerBytes);
        writer.Write(40);
        writer.Write(width);
        writer.Write(-height);
        writer.Write((ushort)1);
        writer.Write((ushort)32);
        writer.Write(0);
        writer.Write(dataBytes);
        writer.Write(2835);
        writer.Write(2835);
        writer.Write(0);
        writer.Write(0);
        writer.Write(MemoryMarshal.AsBytes(pixels));
    }
}

/// <summary>One visible smoke-check result.</summary>
internal readonly record struct ProbeResult(string Name, bool Passed, string Detail);

internal sealed class RecordingMenuPresenter : IFramePresenter
{
    public int FrameCount { get; private set; }
    public void Resize(int width, int height) { }
    public void SetFrameSize(int width, int height)
    {
        if (width != MainMenuLayout.Width || height != MainMenuLayout.Height)
            throw new InvalidOperationException("The menu host sent an unexpected frame size.");
    }
    public void Present(ReadOnlySpan<uint> pixels)
    {
        if (pixels.Length != MainMenuLayout.Width * MainMenuLayout.Height)
            throw new InvalidOperationException("The menu host sent an incomplete frame.");
        FrameCount++;
    }
}

internal sealed class SilentMenuAudio : IXboxMenuAudio
{
    private bool suspended;
    public bool HasFailures => false;
    public int PlayedTrack { get; private set; }
    public int SuspendCount { get; private set; }
    public int ResumeCount { get; private set; }
    public MusicPlaybackState State { get; private set; } = MusicPlaybackState.Stopped;
    public int CapturePlayingTrack() => State == MusicPlaybackState.Playing ? PlayedTrack : 0;
    public void ValidateTrack(int logicalTrack)
    {
        if (logicalTrack != 1) throw new ArgumentOutOfRangeException(nameof(logicalTrack));
    }
    public void SetVolume(float value) { }
    public void Play(int logicalTrack) { ValidateTrack(logicalTrack); PlayedTrack = logicalTrack; State = MusicPlaybackState.Playing; }
    public void Stop() => State = MusicPlaybackState.Stopped;
    public void PlayEffect(int effectId) { }
    public void Suspend() { if (suspended) return; suspended = true; SuspendCount++; State = MusicPlaybackState.Stopped; }
    public void Resume() { if (!suspended) return; suspended = false; ResumeCount++; State = PlayedTrack == 1 ? MusicPlaybackState.Playing : MusicPlaybackState.Stopped; }
    public void Dispose() { }
}

internal sealed class FakeXboxGamepads : IGamepadDevice
{
    public PadSample Current { get; set; }
    public PadSample Read(int slot) => slot == 0 ? Current : default;
    public void Vibrate(int slot, ushort left, ushort right) { }
    public void Set(SharedButtons buttons) => Current = new(true, (ushort)buttons, 0, 0, 0, 0, 0, 0);
}

/// <summary>Feeds two short A presses into the real Core menu and supports focus rearming.</summary>
internal sealed class HostedSmokeGamepads : IGamepadDevice
{
    private long startedAt;

    public PadSample Read(int slot)
    {
        if (slot != 0)
            return default;
        long started = Volatile.Read(ref startedAt);
        if (started == 0)
        {
            Interlocked.CompareExchange(ref startedAt, Stopwatch.GetTimestamp(), 0);
            started = Volatile.Read(ref startedAt);
        }
        TimeSpan elapsed = Stopwatch.GetElapsedTime(started);
        bool pressed = elapsed >= TimeSpan.FromMilliseconds(350) && elapsed < TimeSpan.FromMilliseconds(600)
            || elapsed >= TimeSpan.FromMilliseconds(800) && elapsed < TimeSpan.FromMilliseconds(1050)
            || elapsed >= TimeSpan.FromMilliseconds(1500) && elapsed < TimeSpan.FromMilliseconds(1700)
            || elapsed >= TimeSpan.FromMilliseconds(2100) && elapsed < TimeSpan.FromMilliseconds(2300)
            || elapsed >= TimeSpan.FromMilliseconds(2800) && elapsed < TimeSpan.FromMilliseconds(3000)
            || elapsed >= TimeSpan.FromMilliseconds(3600) && elapsed < TimeSpan.FromMilliseconds(3800);
        var sample = new PadSample(true, pressed ? (ushort)SharedButtons.A : (ushort)0, 0, 0, 0, 0, 0, 0);
        return sample;
    }

    public void Vibrate(int slot, ushort left, ushort right) { }
}

/// <summary>Runs one session on the calling worker while simulating suspend and same-process resume.</summary>
internal sealed class HostedSmokeWindow(Action<bool> audioFocus) : IGameWindow
{
    private readonly Stopwatch movieClock = new();
    private readonly Stopwatch lifetime = Stopwatch.StartNew();
    private int workerThreadId;
    private int focusPaused, focusResumed;
    private volatile bool focused = true;
    private volatile bool closed;

    public bool Closed => closed;
    public bool Focused => focused;
    public (int Width, int Height) ClientSize => (1280, 720);
    public bool[] ScanKeys { get; } = new bool[256];
    public bool[] ScanPressed { get; } = new bool[256];
    public int MouseX => -1;
    public int MouseY => -1;
    public bool LeftButton => false;
    public bool RightButton => false;
    public bool MiddleButton => false;
    public bool[] MousePressed { get; } = new bool[3];
    public int MouseWheelDelta => 0;
    public uint InputClockMilliseconds => unchecked((uint)Environment.TickCount64);
    public int WorkerThreadId => Volatile.Read(ref workerThreadId);
    public int FocusPauseCount => Volatile.Read(ref focusPaused);
    public int FocusResumeCount => Volatile.Read(ref focusResumed);

    public void SetMovieStarted() => movieClock.Restart();

    public void Pump()
    {
        int current = Environment.CurrentManagedThreadId;
        int owner = Interlocked.CompareExchange(ref workerThreadId, current, 0);
        if (owner != 0 && owner != current)
            throw new InvalidOperationException("The hosted game session moved between worker threads.");
        if (!movieClock.IsRunning)
        {
            if (lifetime.Elapsed >= TimeSpan.FromSeconds(12))
                closed = true;
            return;
        }

        TimeSpan elapsed = movieClock.Elapsed;
        if (elapsed >= TimeSpan.FromMilliseconds(2200) && elapsed < TimeSpan.FromMilliseconds(2700))
            SetFocused(false);
        else if (elapsed >= TimeSpan.FromMilliseconds(2700))
            SetFocused(true);
        if (elapsed >= TimeSpan.FromSeconds(4.5))
            closed = true;
    }

    public void SetFocused(bool value)
    {
        if (focused == value)
            return;
        focused = value;
        audioFocus(value);
        if (value) Interlocked.Increment(ref focusResumed);
        else Interlocked.Increment(ref focusPaused);
    }

    public bool TryDequeueScanInput(out TimestampedScanInput input) { input = default; return false; }
    public string TakeTextInput() => string.Empty;
    public void RequestClose() => closed = true;
}

/// <summary>Validates Core frames without requiring a XAML dispatcher during desktop NativeAOT smoke.</summary>
internal sealed class HostedSmokePresenter : IFramePresenter
{
    private readonly HashSet<(int Width, int Height)> sizes = [];
    private int width, height;
    private int threadId;
    private uint[]? lastGameplayFrame;

    public bool MovieStarted { private get; set; }
    public bool SawMenu { get; private set; }
    public string SeenSizeSummary => string.Join(",", sizes.OrderBy(size => size.Width).Select(size => $"{size.Width}x{size.Height}"));
    public uint[]? LastGameplayFrame => lastGameplayFrame;

    public void Resize(int width, int height) { }

    public void SetFrameSize(int width, int height)
    {
        this.width = width;
        this.height = height;
    }

    public void Present(ReadOnlySpan<uint> pixels)
    {
        int current = Environment.CurrentManagedThreadId;
        int owner = Interlocked.CompareExchange(ref threadId, current, 0);
        if (owner != 0 && owner != current)
            throw new InvalidOperationException("Game frames arrived on different worker threads.");
        if (pixels.Length != checked(width * height))
            throw new InvalidDataException($"Core presented {pixels.Length} pixels for a {width}x{height} frame.");
        sizes.Add((width, height));
        if (pixels.Length > XboxGameFramePresenter.MaximumPixels)
            throw new InvalidDataException("Frame exceeds the Xbox presenter capacity.");
        if ((width, height) == (2560, 1440) && !MovieStarted) SawMenu = true;
        if ((width, height) == (2560, 1440) && MovieStarted)
        {
            lastGameplayFrame ??= new uint[pixels.Length];
            pixels.CopyTo(lastGameplayFrame);
        }
        Thread.Sleep(16);
    }
}

/// <summary>Persists one counter increment per new app launch using an atomic same-folder replace.</summary>
internal static class PersistentRunCounter
{
    public static int Read(string path)
    {
        string value = File.ReadAllText(path, Encoding.UTF8).Trim();
        if (!int.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out int current) || current < 0)
        {
            throw new FormatException("The persisted run counter is invalid.");
        }

        return current;
    }

    public static int Increment(string path)
    {
        int next = File.Exists(path) ? checked(Read(path) + 1) : 1;
        string temporary = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            File.WriteAllText(temporary, next.ToString(CultureInfo.InvariantCulture), new UTF8Encoding(false));
            File.Move(temporary, path, overwrite: true);
            return next;
        }
        finally
        {
            if (File.Exists(temporary))
            {
                File.Delete(temporary);
            }
        }
    }
}
