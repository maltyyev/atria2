using Atria.Core;
using Windows.ApplicationModel;
using Windows.ApplicationModel.Activation;
using Windows.Storage;
using Windows.System;
using Windows.UI;
using Windows.UI.Core;
using Windows.UI.Xaml;
using Windows.UI.Xaml.Controls;
using Windows.UI.Xaml.Media;

namespace Atria.Hosts.Xbox;

/// <summary>Composes the UWP window and preserves one game session across focus changes.</summary>
public sealed partial class App : Application
{
    private DispatcherQueue dispatcher = null!;
    private string appSessionId = "pending";
    private Image gameImage = null!;
    private MediaPlayerElement movieElement = null!;
    private TextBlock version = null!;
    private TextBlock errorText = null!;
    private XboxGameHost? gameHost;
    private XboxMenuText? menuText;
    private int launchCounted;
    private int suspended;
    private int windowFocused = 1;
    private string startupLanguage = "ru-RU";
    private bool uiCompositionComplete;

    public App(DispatcherQueue dispatcher)
    {
        Log($"App constructor entered; dispatcherArgumentNull={dispatcher is null}; context={SynchronizationContext.Current?.GetType().FullName ?? "none"}.");
        try
        {
            Step("assign dispatcher queue", () => this.dispatcher = dispatcher ?? throw new ArgumentNullException(nameof(dispatcher)));
            Step("create app session identifier", () => appSessionId = Guid.NewGuid().ToString("N"));
            InitializeUiObjects();

            Step("set Application.RequiresPointerMode", () => RequiresPointerMode = ApplicationRequiresPointerMode.WhenRequested);
            Step("register Application.Suspending handler", () => Suspending += OnSuspending);
            Step("register Application.Resuming handler", () => Resuming += OnResuming);
            Step("register Application.UnhandledException handler", () => UnhandledException += OnUnhandledException);

            Window window = null!;
            Step("resolve current Window for activation registration", () => window = Window.Current);
            Step("register Window.Activated handler", () => window.Activated += OnWindowActivated);

            Log($"App constructor complete; dispatcherAccess={dispatcher?.HasThreadAccess ?? false}; context={SynchronizationContext.Current?.GetType().FullName ?? "none"}.");
        }
        catch (Exception error)
        {
            Log($"App constructor failed; rethrowing original exception: {error}");
            throw;
        }
    }

    private void InitializeUiObjects()
    {
        Step("create game Image control", () => gameImage = new Image());
        Step("set game Image.Stretch", () => gameImage.Stretch = Stretch.Uniform);

        Step("create movie MediaPlayerElement control", () => movieElement = new MediaPlayerElement());
        Step("set movie transport controls", () => movieElement.AreTransportControlsEnabled = false);
        Step("set movie element stretch", () => movieElement.Stretch = Windows.UI.Xaml.Media.Stretch.Uniform);
        Step("set movie element initial visibility", () => movieElement.Visibility = Visibility.Collapsed);

        Step("create version TextBlock control", () => version = new TextBlock());
        Step("set version text", () => version.Text = BuildInfo.Version);
        Step("set version font size", () => version.FontSize = 16);
        Step("set version font weight", () => version.FontWeight = Windows.UI.Text.FontWeights.Bold);
        Step("set version foreground", () => version.Foreground = new SolidColorBrush(Color.FromArgb(255, 211, 211, 211)));
        Step("set version margin", () => version.Margin = new Thickness(22));
        Step("set version horizontal alignment", () => version.HorizontalAlignment = HorizontalAlignment.Left);
        Step("set version vertical alignment", () => version.VerticalAlignment = VerticalAlignment.Bottom);
        Step("set version hit testing", () => version.IsHitTestVisible = false);

        Step("create error TextBlock control", () => errorText = new TextBlock());
        Step("set error font size", () => errorText.FontSize = 20);
        Step("set error foreground", () => errorText.Foreground = new SolidColorBrush(Colors.White));
        Step("set error text wrapping", () => errorText.TextWrapping = TextWrapping.Wrap);
        Step("set error margin", () => errorText.Margin = new Thickness(22));
        Step("set error horizontal alignment", () => errorText.HorizontalAlignment = HorizontalAlignment.Center);
        Step("set error vertical alignment", () => errorText.VerticalAlignment = VerticalAlignment.Center);
        Step("set error initial visibility", () => errorText.Visibility = Visibility.Collapsed);
        Step("set error hit testing", () => errorText.IsHitTestVisible = false);
    }

    protected override void OnLaunched(LaunchActivatedEventArgs args)
    {
        Log($"OnLaunched callback entered; previousExecutionState={args.PreviousExecutionState}; dispatcherAccess={dispatcher.HasThreadAccess}.");
        try
        {
            Window window = null!;
            Step("resolve current Window during launch", () => window = Window.Current);
            bool needsContent = false;
            Step("inspect current Window content", () => needsContent = window.Content is null);
            if (needsContent)
                CreateWindowContent(window);
            Step("activate current Window", window.Activate);

            if (Interlocked.Exchange(ref launchCounted, 1) != 0)
            {
                Log("OnLaunched ignored because this app session already counted its launch.");
                return;
            }

            Step("register system back navigation", RegisterBackRequestedHandler);
            Step("count app launch", () => CountLaunch(args.PreviousExecutionState));
            Step("create and start game host", StartGameHost);
        }
        catch (Exception error)
        {
            Log($"OnLaunched callback failed: {error}");
            if (!uiCompositionComplete)
                throw;

            try
            {
                ShowFailure(error);
            }
            catch (Exception displayError)
            {
                Log($"Startup failure display also failed; preserving original launch exception: {displayError}");
                System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(error).Throw();
                throw;
            }
        }
    }

    /// <summary>Registers B/system back handling after the current window is activated.</summary>
    private void RegisterBackRequestedHandler()
    {
        SystemNavigationManager navigation = null!;
        Step("resolve SystemNavigationManager for activated Window", () =>
            navigation = SystemNavigationManager.GetForCurrentView());
        Step("register SystemNavigationManager.BackRequested handler", () => navigation.BackRequested += OnBackRequested);
        Log("System back navigation registration complete.");
    }

    private void CreateWindowContent(Window window)
    {
        Log("Window UI composition entered.");
        Grid root = null!;
        Step("create root Grid", () => root = new Grid());
        Step("set root Grid background", () => root.Background = new SolidColorBrush(Colors.Black));
        Step("add game Image to root Grid", () => root.Children.Add(gameImage));
        Step("add movie element to root Grid", () => root.Children.Add(movieElement));
        Step("add version TextBlock to root Grid", () => root.Children.Add(version));
        Step("add error TextBlock to root Grid", () => root.Children.Add(errorText));

        Page page = null!;
        Step("create Page", () => page = new Page());
        Step("set Page content", () => page.Content = root);
        Step("set Page background", () => page.Background = new SolidColorBrush(Colors.Black));
        Step("register Page.SizeChanged handler", () => page.SizeChanged += (_, eventArgs) =>
            gameHost?.SetSurface((int)eventArgs.NewSize.Width, (int)eventArgs.NewSize.Height));
        Step("assign Page to Window.Content", () => window.Content = page);
        uiCompositionComplete = true;
        Log("Window UI composition complete.");
    }

    private void StartGameHost()
    {
        if (!dispatcher.HasThreadAccess)
            throw new InvalidOperationException("The Xbox game host must be composed on the UWP dispatcher thread.");

        Log($"Game host startup entered; dispatcherAccess={dispatcher.HasThreadAccess}.");
        string packageRoot = string.Empty;
        Step("resolve installed package root", () => packageRoot = Package.Current.InstalledLocation.Path);
        string assetsRoot = string.Empty;
        Step("resolve packaged Assets root", () => assetsRoot = Path.Combine(packageRoot, "Assets"));
        string localFolder = string.Empty;
        Step("resolve ApplicationData.LocalFolder", () => localFolder = ApplicationData.Current.LocalFolder.Path);
        Log($"Runtime paths; package={packageRoot}; assets={assetsRoot}; localFolder={localFolder}; pid={Environment.ProcessId}.");

        Step("load localized Xbox menu messages", () => menuText = XboxMenuText.Load());

        XboxGameHost? createdHost = null;
        Step("construct XboxGameHost", () => createdHost = new XboxGameHost(assetsRoot, localFolder, packageRoot, dispatcher, movieElement,
            bitmap => gameImage.Source = bitmap,
            ShowFailureFromWorker,
            OnGameSessionEnded,
            Log));
        gameHost = createdHost ?? throw new InvalidOperationException("XboxGameHost construction returned no instance.");

        Windows.Foundation.Rect bounds = default;
        Step("read initial Window bounds", () => bounds = Window.Current.Bounds);
        Step("set initial game surface dimensions", () => gameHost.SetSurface((int)bounds.Width, (int)bounds.Height));
        Step("apply initial game focus state", () =>
            gameHost.SetFocused(Volatile.Read(ref windowFocused) != 0 && Volatile.Read(ref suspended) == 0));
        Log($"Starting game host {BuildInfo.Version}; gameSession={gameHost.SessionId}; worker not started yet.");
        Step("start XboxGameHost worker", gameHost.Start);
    }

    private void CountLaunch(ApplicationExecutionState previousExecutionState)
    {
        Log($"Launch counter callback entered; previousExecutionState={previousExecutionState}.");
        try
        {
            string path = Path.Combine(ApplicationData.Current.LocalFolder.Path, "run-count.txt");
            int runCount = PersistentRunCounter.Increment(path);
            Log($"Launch counter increment complete; run={runCount}; version={BuildInfo.Version}; previousExecutionState={previousExecutionState}.");
        }
        catch (Exception error)
        {
            Log($"Launch counter failed: {error}");
        }
    }

    private void OnWindowActivated(object sender, WindowActivatedEventArgs args)
    {
        _ = sender;
        Log($"Window.Activated callback entered; state={args.WindowActivationState}.");
        try
        {
            int focused = args.WindowActivationState == CoreWindowActivationState.Deactivated ? 0 : 1;
            Interlocked.Exchange(ref windowFocused, focused);
            UpdateFocus("window activation");
            Log("Window.Activated callback complete.");
        }
        catch (Exception error)
        {
            Log($"Window.Activated callback failed; rethrowing original exception: {error}");
            throw;
        }
    }

    private void OnBackRequested(object? sender, BackRequestedEventArgs args)
    {
        _ = sender;
        Log("SystemNavigationManager.BackRequested callback entered.");
        args.Handled = true;
        Log("System back request consumed.");
    }

    private void OnSuspending(object sender, SuspendingEventArgs args)
    {
        _ = sender;
        Log("Application.Suspending callback entered.");
        Interlocked.Exchange(ref suspended, 1);
        var deferral = args.SuspendingOperation.GetDeferral();
        try
        {
            Log($"Suspending; appSession={appSessionId}; gameSession={gameHost?.SessionId ?? "none"}; pid={Environment.ProcessId}; dispatcherAccess={dispatcher.HasThreadAccess}; worker={gameHost?.WorkerThreadId ?? 0}.");
            gameHost?.SetFocused(false);
        }
        catch (Exception error)
        {
            Log($"Suspend transition failed: {error}");
        }
        finally
        {
            deferral.Complete();
            Log("Application.Suspending callback complete.");
        }
    }

    private void OnResuming(object? sender, object args)
    {
        _ = sender;
        _ = args;
        Log("Application.Resuming callback entered.");
        Interlocked.Exchange(ref suspended, 0);
        Log($"Resume state; gameSession={gameHost?.SessionId ?? "none"}; dispatcherAccess={dispatcher.HasThreadAccess}; worker={gameHost?.WorkerThreadId ?? 0}.");
        if (dispatcher.HasThreadAccess)
        {
            UpdateFocus("resume");
            Log("Application.Resuming callback complete on dispatcher.");
            return;
        }

        try
        {
            if (!dispatcher.TryEnqueue(() =>
                {
                    Log("Resume focus dispatcher callback entered.");
                    UpdateFocus("resume dispatch");
                    Log("Resume focus dispatcher callback complete.");
                }))
                Log("Resume focus transition could not be queued because the dispatcher is shutting down.");
            else
                Log("Resume focus transition queued.");
        }
        catch (Exception error)
        {
            Log($"Application.Resuming dispatch failed: {error}");
        }
    }

    private void UpdateFocus(string reason)
    {
        bool focused = Volatile.Read(ref windowFocused) != 0 && Volatile.Read(ref suspended) == 0;
        try
        {
            gameHost?.SetFocused(focused);
            Log($"Focus state applied; reason={reason}; focused={focused}; appSession={appSessionId}; gameSession={gameHost?.SessionId ?? "none"}; pid={Environment.ProcessId}; dispatcherAccess={dispatcher.HasThreadAccess}.");
        }
        catch (Exception error)
        {
            Log($"Focus transition failed; reason={reason}: {error}");
            ShowFailure(error);
        }
    }

    private void ShowFailureFromWorker(Exception error)
    {
        gameHost?.RequestStop(error);
        if (dispatcher.HasThreadAccess)
            ShowFailure(error);
        else if (!dispatcher.TryEnqueue(() => ShowFailure(error)))
            Log($"Game failure could not be displayed because the dispatcher is shutting down: {error}");
    }

    private void OnGameSessionEnded(int result)
    {
        Log($"Game session ended callback entered; result={result}; gameSession={gameHost?.SessionId ?? "none"}.");
        try
        {
            Exit();
            Log("Application.Exit invoked after game session ended.");
        }
        catch (Exception error)
        {
            Log($"Game session completion callback failed: {error}");
            throw;
        }
    }

    private void ShowFailure(Exception error)
    {
        gameHost?.RequestStop(error);
        Log($"Visible game failure; appSession={appSessionId}; gameSession={gameHost?.SessionId ?? "none"}; pid={Environment.ProcessId}: {error}");
        if (errorText is not null)
        {
            string message;
            try { message = menuText?.Get(startupLanguage, "runtimeFailure") ?? "Atria could not continue; see xbox-probe.log."; }
            catch (KeyNotFoundException) { message = "Atria could not continue; see xbox-probe.log."; }
            errorText.Text = $"{message}\n{error.Message}";
            errorText.Visibility = Visibility.Visible;
        }
    }

    private void OnUnhandledException(object sender, Windows.UI.Xaml.UnhandledExceptionEventArgs args)
    {
        _ = sender;
        Exception original = args.Exception;
        Log($"Application.UnhandledException callback entered; gameSession={gameHost?.SessionId ?? "none"}; exception={original}");
        try
        {
            gameHost?.RequestStop(original);
            if (!uiCompositionComplete || errorText is null)
            {
                Log("Unhandled XAML exception occurred before UI composition completed; leaving it unhandled.");
                args.Handled = false;
                return;
            }

            if (dispatcher.HasThreadAccess)
            {
                ShowFailure(original);
                args.Handled = true;
                Log("Unhandled XAML exception was displayed and marked handled.");
                return;
            }

            if (dispatcher.TryEnqueue(() =>
                {
                    Log("Unhandled XAML failure display callback entered.");
                    try
                    {
                        ShowFailure(original);
                        Log("Unhandled XAML failure display callback complete.");
                    }
                    catch (Exception displayError)
                    {
                        Log($"Unhandled XAML failure display callback failed: {displayError}");
                    }
                }))
            {
                args.Handled = true;
                Log("Unhandled XAML exception display queued; marked handled.");
            }
            else
            {
                args.Handled = false;
                Log("Unhandled XAML failure could not be queued; leaving it unhandled.");
            }
        }
        catch (Exception handlerError)
        {
            Log($"UnhandledException handler failed while preserving original error {original}: {handlerError}");
            args.Handled = false;
        }
    }

    private void Step(string name, Action action)
        => XboxDiagnosticLog.RunStep(name, action, Log);

    private void Log(string message) => XboxDiagnosticLog.Write($"appSession={appSessionId}; {message}");
}
