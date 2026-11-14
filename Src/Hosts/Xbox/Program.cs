using Atria.Core;
using Windows.UI.Xaml;
using Windows.System;

namespace Atria.Hosts.Xbox;

/// <summary>Starts the UWP XAML application on the framework-owned UI thread.</summary>
internal static class Program
{
    [System.MTAThread]
    private static int Main(string[] args)
    {
        bool winRtInitialized = false;
        try
        {
            BuildInfo.UseHostAssembly(typeof(Program).Assembly);
            if (args is ["--self-test", string token] && Guid.TryParseExact(token, "N", out _))
            {
                return ProbeChecks.RunSelfTest(token);
            }
            if (args is ["--extract-menu-effects", string archivePath, string destination])
                return XboxMenuFiles.ExtractEffects(archivePath, destination);

            ProbeChecks.RequireMtaThread();
            WinRT.ComWrappersSupport.InitializeComWrappers();
            winRtInitialized = true;
            XboxDiagnosticLog.Write($"Native startup initialized; version={BuildInfo.Version}; args={args.Length}; apartment={Thread.CurrentThread.GetApartmentState()}; dynamicCode={System.Runtime.CompilerServices.RuntimeFeature.IsDynamicCodeSupported}.");
            XboxDiagnosticLog.Write($"Starting {BuildInfo.Version}; process={Environment.ProcessId}.");
            XboxDiagnosticLog.Write("Calling Windows.UI.Xaml.Application.Start.");
            Application.Start(static parameters =>
            {
                XboxDiagnosticLog.Write($"Application.Start callback entered; parameterType={parameters?.GetType().FullName ?? "none"}.");
                try
                {
                    DispatcherQueue dispatcher = null!;
                    RunStep("Get callback dispatcher queue", () => dispatcher = DispatcherQueue.GetForCurrentThread()
                        ?? throw new InvalidOperationException("UWP did not provide its dispatcher queue."));
                    RunStep("Install dispatcher synchronization context", () =>
                        SynchronizationContext.SetSynchronizationContext(new DispatcherQueueSynchronizationContext(dispatcher)));
                    XboxDiagnosticLog.Write($"Dispatcher queue ready; hasThreadAccess={dispatcher.HasThreadAccess}; context={SynchronizationContext.Current?.GetType().FullName ?? "none"}.");
                    XboxDiagnosticLog.Write("App construction begin.");
                    _ = new App(dispatcher);
                    XboxDiagnosticLog.Write("App construction returned to Application.Start callback.");
                }
                catch (Exception error)
                {
                    XboxDiagnosticLog.Write($"Application.Start callback failed; rethrowing original exception: {error}");
                    throw;
                }
            });
            XboxDiagnosticLog.Write("Windows.UI.Xaml.Application.Start returned.");
            return 0;
        }
        catch (Exception error)
        {
            if (winRtInitialized)
                XboxDiagnosticLog.Write($"Main startup boundary failed: {error}");
            else
                XboxDiagnosticLog.WriteBeforeWinRt($"Main startup failed before WinRT initialization: {error}");
            return 1;
        }
    }

    private static void RunStep(string name, Action action)
        => XboxDiagnosticLog.RunStep(name, action, XboxDiagnosticLog.Write);
}
