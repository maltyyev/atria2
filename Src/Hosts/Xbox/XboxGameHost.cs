using System.Text;
using Atria.Core;
using Atria.Core.Contracts.Host;
using Atria.Core.Resources;
using Atria.Core.Resources.Localization;
using Atria.Core.Runtime;
using Atria.Core.Runtime.Input;
using Atria.Platforms.Xbox;
using Atria.Infrastructure.Persistence;
using Windows.System;
using Windows.UI.Xaml.Controls;
using Windows.UI.Xaml.Media.Imaging;

namespace Atria.Hosts.Xbox;

/// <summary>Owns one persistent worker session and serializes focus with XAudio2 shutdown.</summary>
internal sealed class XboxGameHost
{
    private readonly object sync = new();
    private readonly string assetsRoot;
    private readonly string outputDirectory;
    private readonly string packageRoot;
    private readonly DispatcherQueue dispatcher;
    private readonly XboxGamepadDevice gamepads;
    private readonly XboxGameWindow window;
    private readonly XboxGameFramePresenter presenter;
    private readonly XboxMoviePlayer movies;
    private readonly Action<string> log;
    private readonly Action<Exception> reportFailure;
    private readonly Action<int> sessionEnded;
    private Thread? worker;
    private XboxAudioDevice? audioDevice;
    private bool focused = true;
    private bool stopping;
    private Exception? failure;

    public string SessionId { get; } = Guid.NewGuid().ToString("N");
    public int WorkerThreadId { get; private set; }
    public Exception? Failure { get { lock (sync) return failure; } }

    public XboxGameHost(string assetsRoot, string outputDirectory, string packageRoot, DispatcherQueue dispatcher,
        MediaPlayerElement movieElement, Action<WriteableBitmap> setBitmap, Action<Exception> reportFailure,
        Action<int> sessionEnded, Action<string> log)
    {
        this.assetsRoot = assetsRoot;
        this.outputDirectory = outputDirectory;
        this.packageRoot = packageRoot;
        this.dispatcher = dispatcher;
        this.reportFailure = reportFailure;
        this.sessionEnded = sessionEnded;
        this.log = log;
        gamepads = new XboxGamepadDevice();
        window = new XboxGameWindow();
        presenter = new XboxGameFramePresenter(dispatcher, setBitmap, OnFrameFailure);
        movies = new XboxMoviePlayer(dispatcher, movieElement, window, Path.Combine(assetsRoot, "Movies"), log);
    }

    public void Start()
    {
        lock (sync)
        {
            if (worker is not null)
                return;
            worker = new Thread(Run) { IsBackground = true, Name = "Atria Xbox game session" };
            worker.SetApartmentState(ApartmentState.MTA);
            worker.Start();
        }
        log($"Session {SessionId} worker started; pid={Environment.ProcessId}; thread={worker.ManagedThreadId}; focus={focused}.");
    }

    public void SetSurface(int width, int height) => window.SetSurface(width, height);

    public void RequestStop(Exception? reason = null)
    {
        lock (sync)
        {
            if (reason is not null)
                failure ??= reason;
            if (stopping)
                return;
            stopping = true;
            focused = false;
            window.SetFocused(false);
            window.RequestClose();
            audioDevice?.Suspend();
        }
        log($"Session {SessionId} stop requested; pid={Environment.ProcessId}; worker={WorkerThreadId}.");
    }

    public void SetFocused(bool value)
    {
        lock (sync)
        {
            if (value && (stopping || failure is not null))
                return;
            if (focused == value)
                return;
            focused = value;
            window.SetFocused(value);
            if (value)
                audioDevice?.Resume();
            else
                audioDevice?.Suspend();
        }
        log($"Session {SessionId} focus={(value ? "active" : "inactive")}; worker={WorkerThreadId}.");
    }

    private void Run()
    {
        WorkerThreadId = Environment.CurrentManagedThreadId;
        TextWriter previousOut = Console.Out;
        TextWriter previousError = Console.Error;
        using var diagnostics = new XboxDiagnosticWriter(log);
        Console.SetOut(diagnostics);
        Console.SetError(diagnostics);

        XboxAudioDevice? audio = null;
        XboxFileMusicTransport? music = null;
        DirectWriteMaskRasterizer? text = null;
        int sessionResult = -1;
        bool sessionReturned = false;
        try
        {
            Directory.CreateDirectory(outputDirectory);
            GameText.Use(new LocalizationCatalog(Path.Combine(assetsRoot, "Localization"), LocalizationCatalog.BaseLanguage));
            audio = new XboxAudioDevice();
            music = new XboxFileMusicTransport(audio, Path.Combine(assetsRoot, "Music"));
            lock (sync)
            {
                audioDevice = audio;
                if (!focused)
                    audio.Suspend();
            }

            text = new DirectWriteMaskRasterizer();
            using var sampledPads = new Atria.Infrastructure.Input.SampledGamepads(gamepads, window);
            var services = new GameHostServices(assetsRoot, sampledPads, movies.Play, text,
                new FileGamePersistenceServices(outputDirectory, Path.Combine(assetsRoot, "Game"), packageRoot, outputDirectory));
            log($"Session {SessionId} entering GameSession.RunHosted; pid={Environment.ProcessId}; thread={WorkerThreadId}; focused={window.Focused}.");
            sessionResult = GameSession.RunHosted(Path.Combine(assetsRoot, "Game"), outputDirectory,
                window, presenter, audio, music, services);
            sessionReturned = true;
            log($"Session {SessionId} exited GameSession.RunHosted with {sessionResult}.");
        }
        catch (Exception error)
        {
            lock (sync) failure = error;
            log($"Session {SessionId} failed on worker {WorkerThreadId}: {error}");
            reportFailure(error);
        }
        finally
        {
            try { music?.Dispose(); }
            catch (Exception error) { log($"Session {SessionId} music cleanup failed: {error}"); }
            lock (sync)
            {
                audioDevice = null;
                try { audio?.Dispose(); }
                catch (Exception error) { log($"Session {SessionId} audio cleanup failed: {error}"); }
            }
            try { text?.Dispose(); }
            catch (Exception error) { log($"Session {SessionId} text cleanup failed: {error}"); }
            presenter.Dispose();
            window.RequestClose();
            diagnostics.Flush();
            Console.SetOut(previousOut);
            Console.SetError(previousError);
            log($"Session {SessionId} worker finished; pid={Environment.ProcessId}; thread={WorkerThreadId}; failed={Failure is not null}.");
            if (sessionReturned && Failure is null)
            {
                if (!dispatcher.TryEnqueue(() => sessionEnded(sessionResult)))
                    log($"Session {SessionId} ended but its completion could not be queued because the dispatcher is shutting down.");
            }
        }
    }

    private void OnFrameFailure(Exception error)
    {
        log($"Session {SessionId} frame presentation failed: {error}");
        RequestStop(error);
        reportFailure(error);
    }
}

/// <summary>Writes Core's Console diagnostics to app-local logging without sharing a file handle.</summary>
internal sealed class XboxDiagnosticWriter(Action<string> log) : TextWriter
{
    private readonly object sync = new();
    private readonly StringBuilder line = new();
    public override Encoding Encoding => new UTF8Encoding(false);

    public override void Write(char value)
    {
        string? completed = null;
        lock (sync)
        {
            if (value == '\n')
            {
                completed = line.ToString();
                line.Clear();
            }
            else if (value != '\r')
            {
                line.Append(value);
            }
        }
        if (completed is not null)
            log(completed);
    }

    public override void Write(string? value)
    {
        if (value is null)
            return;
        foreach (char character in value)
            Write(character);
    }

    public override void Flush()
    {
        string pending;
        lock (sync)
        {
            pending = line.ToString();
            line.Clear();
        }
        if (pending.Length > 0)
            log(pending);
    }
}
