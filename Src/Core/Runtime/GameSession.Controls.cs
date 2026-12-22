using Atria.Core.Contracts.Input;
using Atria.Core.Contracts.Host;
using Atria.Core.Contracts.Window;
using Atria.Core.Game;
using Atria.Core.Game.Combat;
using Atria.Core.Game.Dialogue;
using Atria.Core.Game.Menu;
using Atria.Core.Game.Navigation;
using Atria.Core.Game.Progression;
using Atria.Core.Game.State;
using Atria.Core.Game.Town;
using Atria.Core.Persistence.Controls;
using Atria.Core.Presentation.Combat;
using Atria.Core.Presentation.Controls;
using Atria.Core.Presentation.Dialogue;
using Atria.Core.Resources;
using Atria.Core.Resources.Localization;
using Atria.Core.Resources.Sprites;
using Atria.Core.Runtime.Input;
using Atria.Core.Runtime.Timing;

namespace Atria.Core.Runtime;

public sealed partial class GameSession
{
    private InputRouter controls = null!;
    private MoveCatalog? moveCatalog;
    private CombatExecutionHost? currentCombat;
    private CombatControlOverlay? combatControls;
    private bool blockingControls;
    private MoveCatalog Moves => moveCatalog ??= new(root, state.HeroCatalog);

    private void InitializeModernControls(ControlBindings original)
    {
        ReplaceInputRouter(new(initialControlProfile ?? ControlProfile.Defaults(original), bindings, hostServices.Gamepads));
        Console.WriteLine("Controls: semantic input, profiles=" + string.Join(",", controls.Profile.Players.Select(p => p.Preset)) + "; XInput enabled.");
    }

    /// <summary>Installs a router and redirects session/menu input while detaching the previous router.</summary>
    private void ReplaceInputRouter(InputRouter next)
    {
        var previous = controls;
        if (previous is not null)
            previous.InputSourceChanged -= OnInputSourceChanged;
        controls = next;
        host.Controls = next;
        menuNavigation = new(bindings, next.MenuInput);
        inputHintsDirty = true;
        next.InputSourceChanged += OnInputSourceChanged;
        try
        {
            previous?.Dispose();
        }
        catch
        {
            next.InputSourceChanged -= OnInputSourceChanged;
            controls = null!;
            host.Controls = null;
            try
            {
                next.Dispose();
            }
            catch
            {
                // Preserve the original disposal failure; this replacement is no longer session-owned.
            }
            throw;
        }
    }

    /// <summary>Detaches input notifications and disposes the router owned by this session.</summary>
    private void DisposeInputRouter()
    {
        var current = controls;
        controls = null!;
        host.Controls = null;
        if (current is null)
            return;

        current.InputSourceChanged -= OnInputSourceChanged;
        current.Dispose();
    }

    /// <summary>Marks the cached input hint for refresh after the active input source changes.</summary>
    private void OnInputSourceChanged(InputActivity _) => inputHintsDirty = true;

    private readonly record struct NavigationScopeKey(int Depth, int Type, bool Dialogue, NavigationWindow Window);

    private NavigationScopeKey CurrentNavigationScope(MobileMenuSnapshot? mobileMenu = null,
        MobileTextRequest? textRequest = null, NavigationWindow? windowOverride = null)
    {
        int depth = actions.RenderEnabled ? actions.Depth : -1;
        int type = depth >= 0 ? actions.ContextType : state.Mode;
        return new(depth, type, dialogueActive, CurrentNavigationWindow(mobileMenu, textRequest, windowOverride));
    }

    private NavigationWindow CurrentNavigationWindow(MobileMenuSnapshot? mobileMenu = null,
        MobileTextRequest? textRequest = null, NavigationWindow? windowOverride = null)
    {
        if (windowOverride is { } window) return window;
        if (mobileMoviePlaying) return NavigationWindow.Movie;
        if (mobileOverlayOverride == MobileOverlayKind.CombatSelection) return NavigationWindow.CombatSelection;
        if (mobileOverlayOverride == MobileOverlayKind.ExperienceAllocation) return NavigationWindow.ExperienceAllocation;
        if (mobileSettingsMenu is not null) return NavigationWindow.Settings;
        if (blockingControls) return NavigationWindow.Pause;
        if (mobileOverlayOverride == MobileOverlayKind.Navigation) return NavigationWindow.ControlReference;
        if (textRequest is not null || mobileProfileRequestId is not null) return NavigationWindow.ProfileName;
        if (mobileProfilesOpen) return string.IsNullOrEmpty(mobileProfileNotice) ? NavigationWindow.ProfileList : NavigationWindow.NativeNotice;
        if (mobileMenu?.Modal?.Kind == MobileMenuModalKind.Confirmation) return NavigationWindow.NativeConfirmation;
        if (mobileMenu?.Modal?.Kind == MobileMenuModalKind.Notice || !string.IsNullOrEmpty(mobileMenu?.Notice))
            return NavigationWindow.NativeNotice;
        if (dialogueActive) return NavigationWindow.None;
        if (battleActive) return NavigationWindow.Combat;

        return state.Mode switch
        {
            GameMode.MainMenu when menu.Confirmation => NavigationWindow.MainMenuConfirmation,
            GameMode.Town when town.LeaveConfirmation => NavigationWindow.TownLeaveConfirmation,
            GameMode.Shop when trade?.InsufficientFunds == true => NavigationWindow.ShopInsufficientFunds,
            GameMode.Shop when trade?.QuantityActive == true => NavigationWindow.ShopQuantity,
            GameMode.Shop => NavigationWindow.ShopList,
            GameMode.Status when statusRuntime.Menu.DetailActive && statusRuntime.Menu.Page == 0 && statusRuntime.Equipment.Conflict
                => NavigationWindow.StatusEquipmentConflict,
            GameMode.Status when statusRuntime.Menu.DetailActive && statusRuntime.Menu.Page == 0 && statusRuntime.Equipment.Unavailable
                => NavigationWindow.StatusEquipmentUnavailable,
            GameMode.Status when statusRuntime.Menu.DetailActive && statusRuntime.Menu.Page == 0 && statusRuntime.Equipment.Dialog == 1
                => NavigationWindow.StatusEquipmentDialog,
            GameMode.Status when statusRuntime.Menu.DetailActive && statusRuntime.Menu.Page == 0 && statusRuntime.Equipment.ListActive
                => NavigationWindow.StatusEquipmentList,
            GameMode.Status when statusRuntime.Menu.DetailActive && statusRuntime.Menu.Page is 1 or 3 or 4
                && statusRuntime.TextList?.DescriptionOpen == true => NavigationWindow.StatusTextDescription,
            GameMode.Status when statusRuntime.Menu.DetailActive => NavigationWindow.StatusDetail,
            GameMode.Status => NavigationWindow.Status,
            GameMode.Save or GameMode.Load when persistenceMenu.Failure is not null || persistenceMenu.EmptyNotice
                => NavigationWindow.SaveLoadNotice,
            GameMode.Save or GameMode.Load when persistenceMenu.Confirmation => NavigationWindow.SaveLoadConfirmation,
            GameMode.Dungeon when dungeon is { Modal: not 0 } => NavigationWindow.DungeonModal,
            GameMode.Settings => NavigationWindow.Settings,
            _ when actions.RenderEnabled && actions.Depth >= 0 => NavigationWindow.ActionMenu,
            _ => NavigationWindow.None
        };
    }

    private void PollSessionInput()
    {
        CheckLifetime();
        clock.SetSuspended(!host.Focused);
        var mobileChannel = window as IMobileUiChannel;
        if (mobileChannel is not null) PublishMobileUiSnapshot(mobileChannel);
        // Retire the previous owner's edges before polling any fresh samples for the new view.
        var navigationScope = CurrentNavigationScope(mobileUiSnapshot?.Menu, mobileUiSnapshot?.TextRequest);
        SetNavigationScope(navigationScope);
        controls?.Poll(window);
        if (mobileChannel is not null)
        {
            // Native menus use the freshly sampled input source for hints and scrolling.
            if (mobileUiSnapshot?.Menu is not null) PublishMobileUiSnapshot(mobileChannel);
            if (PollMobileCommand(mobileChannel)) SetNavigationScope(CurrentNavigationScope(mobileUiSnapshot?.Menu, mobileUiSnapshot?.TextRequest));
        }
#if ATRIA_FRAME_STATS
        if (benchmarkScene is not null)
        {
            if (benchmarkCancelled || !host.Focused || controls?.FocusPauseRequested == true)
                throw new OperationCanceledException("Combat benchmark interrupted.");
            return;
        }
#endif

        if (controls?.FocusPauseRequested == true)
        {
            clock.Pause();
        }

        if (controls?.FocusPauseRequested == true && host.Focused && !blockingControls)
        {
            ShowPause(battleActive, currentCombat);
        }
        else if (controls is not null
            && !blockingControls
            && !battleActive
            && host.Focused
            && actions.Depth < 0
            && (dialogueActive
                || state.Mode is GameMode.World or GameMode.WorldEntry or GameMode.Dungeon or GameMode.Town or GameMode.Interior or GameMode.Inn)
            && (state.Mode is GameMode.World or GameMode.WorldEntry or GameMode.Dungeon
                ? controls.WorldInput.Press(0, WorldAction.Pause) || controls.WorldInput.Press(1, WorldAction.Pause)
                : controls.TownInput.Press(0, TownAction.Pause) || controls.TownInput.Press(1, TownAction.Pause)))
        {
            ShowPause(false);
        }
    }

    private void SetNavigationScope(NavigationScopeKey scope) =>
        controls?.SetNavigationScope(scope.Depth, scope.Type, scope.Dialogue, scope.Window);

    private void ShowPause(bool battle, CombatExecutionHost? combat = null)
    {
        blockingControls = true;
        clock.Pause();
        controls.StopVibration();
        controls.Clear();
        var panel = new ControlPanel(etc, smallFont);
        bool done = false, openMenu = false;
        var previousOverlay = host.Overlay;
        host.Overlay = null;
        ushort[] background = host.FrameBuffer.ToArray();
        try
        {
            RunControlModal(() => done, () =>
            {
                var rows = new List<ControlRow>
                {
                    new(GameText.Get("ui.pause.resume"), "", () => done = true),
                    new(GameText.Get("ui.settings.title"), "", () => ShowSettingsModal(background)),
                    new(GameText.Get("ui.controls.reference"), "", () => ShowMoveReference(0, alreadyPaused: true))
                };
                if (!battle && !dialogueActive && actions.Depth < 0
&& state.Mode is GameMode.World or GameMode.WorldEntry or GameMode.Dungeon or GameMode.Town or GameMode.Interior or GameMode.Inn)
                {
                    rows.Add(new(GameText.Get("ui.pause.gameMenu"), "", () =>
                    {
                        openMenu = true;
                        done = true;
                    }));
                }

                if (battle && combat is not null)
                {
                    rows.Add(new(
                        GameText.Get("ui.controls.automation"),
                        combat.Execution.Controller.AutomationEnabled ? GameText.Get("ui.common.on") : GameText.Get("ui.common.off"),
                        () => combat.Execution.Controller.SetAutomation(!combat.Execution.Controller.AutomationEnabled)
                    ));
                    rows.Add(new(
                        GameText.Get("ui.combat.detail"),
                        combat.Execution.VisualDetail.ToString(),
                        Adjust: d => combat.Execution.VisualDetail = Math.Clamp(combat.Execution.VisualDetail + d, 0, 3)
                    ));
#if ATRIA_FRAME_STATS
                    if (!combat.Ui.Schedule.Diagnostic80Hz)
#endif
                    {
                        rows.Add(new(
                            GameText.Get("ui.combat.legacyFramePeriod"),
                            GameText.Format("ui.units.milliseconds", ("amount", combat.Ui.Schedule.Period)),
                            Adjust: d => combat.Ui.Schedule.PollSpeedKeys(scan => scan == (d < 0 ? 0x12 : 0x13), gate.Clock.Milliseconds)
                        ));
                    }
                }

                if (panel.Input(controls, rows))
                {
                    done = true;
                }

                background.CopyTo(host.FrameBuffer);
                panel.Draw(
                    host.FrameBuffer,
                    controls.FocusPauseRequested ? GameText.Get("ui.pause.focusLost") : GameText.Get("ui.pause.title"),
                    rows,
                    GameText.Get("ui.pause.timersStopped")
                );
            }, MobileOverlayKind.Navigation);
        }
        finally
        {
            blockingControls = false;
            controls.FocusPauseRequested = false;
            controls.Clear();
            background.CopyTo(host.FrameBuffer);
            host.Overlay = previousOverlay;
            clock.Continue();
            gate.Resume();
        }

        if (openMenu)
        {
            OpenScreen(UiScreen.MainMenu);
        }
    }

    private void ShowSettingsModal(ushort[] background)
    {
        var screen = CreateModernSettings();
        controls.Clear();
        ControlSettingsMenu? previousMobileSettings = SetMobileSettingsMenu(screen);
        try
        {
            RunControlModal(() => screen.Closed, () =>
            {
                screen.Update();
                background.CopyTo(host.FrameBuffer);
                screen.Draw(host.FrameBuffer);
            }, MobileOverlayKind.None, NavigationWindow.Settings);
        }
        finally
        {
            SetMobileSettingsMenu(previousMobileSettings);
        }
        controls.Clear();
    }

    private void ShowMoveReference(int party, bool alreadyPaused = false)
    {
        clock.Pause();
        controls.StopVibration();
        controls.Clear();
        var prior = host.Overlay;
        host.Overlay = null;
        ushort[] background = host.FrameBuffer.ToArray();
        var panel = new ControlPanel(etc, smallFont);
        int form = 1;
        bool done = false;
        try
        {
            RunControlModal(() => done, () =>
            {
                var rows = new List<ControlRow>
                {
                    new(GameText.Get("ui.common.hero"), state.HeroCatalog[party].Name, Adjust: d =>
                    {
                        party = (party + d + state.HeroCatalog.Count) % state.HeroCatalog.Count;
                    }),
                    new(GameText.Get("ui.controls.form"), form + " / 5", Adjust: d => form = Math.Clamp(form + d, 1, 5)),
                    new(GameText.Get("ui.controls.basicAttacks"), controls.Hint(0, GameAction.Attack)),
                    new(GameText.Get("ui.controls.jumpAttack"), controls.Hint(0, GameAction.Jump) + " / " + controls.Hint(0, GameAction.Attack)),
                    new(GameText.Get("ui.controls.runningAttack"), controls.Hint(0, GameAction.Run) + " / " + controls.Hint(0, GameAction.Attack))
                };
                foreach (var move in MoveCatalog.FromInfo(Moves.Info(party, form), form))
                {
                    rows.Add(new(move.Name, move.IsMagic ? GameText.Format("ui.units.mana", ("amount", move.Cost)) : move.IsStrategy ? GameText.Get("ui.combat.party") : ""));
                }

                done = panel.Input(controls, rows) || controls.MenuInput.Press(0, MenuAction.Reference);
                background.CopyTo(host.FrameBuffer);
                panel.Draw(
                    host.FrameBuffer,
                    GameText.Format("ui.controls.movesFor", ("character", state.HeroCatalog[party].Name)),
                    rows,
                    GameText.Format("ui.controls.shortcutsHelpDynamic",
                        ("selector", controls.Hint(0, GameAction.Selector)),
                        ("quick1", controls.Hint(0, GameAction.Quick1)),
                        ("quick4", controls.Hint(0, GameAction.Quick4))),
                    GameText.Get("ui.controls.shortcutsExplanation")
                );
            }, MobileOverlayKind.Navigation, NavigationWindow.ControlReference);
        }
        finally
        {
            background.CopyTo(host.FrameBuffer);
            host.Overlay = prior;
            controls.Clear();
            if (!alreadyPaused)
            {
                controls.FocusPauseRequested = false;
                clock.Continue();
                gate.Resume();
            }
        }
    }

    private void RunControlModal(Func<bool> closed, Action updateAndDraw, MobileOverlayKind? overlayOverride = null,
        NavigationWindow? navigationWindow = null)
    {
        var customPresentation = host.PresentCustomFrame;
        using IDisposable? mobileInputScope = host.BeginMobileOverlayScope?.Invoke(overlayOverride);
        host.PresentCustomFrame = null;
        try
        {
            if (window is IMobileUiChannel initialMobileChannel) PublishMobileUiSnapshot(initialMobileChannel);
            while (!closed())
            {
                window.Pump();
                clock.SetSuspended(!host.Focused);
                CheckLifetime();
                if (window is IMobileUiChannel mobileChannel) PublishMobileUiSnapshot(mobileChannel);
                var navigationScope = CurrentNavigationScope(mobileUiSnapshot?.Menu, mobileUiSnapshot?.TextRequest, navigationWindow);
                SetNavigationScope(navigationScope);
                controls.Poll(window);
                if (PollMobileUi())
                    SetNavigationScope(CurrentNavigationScope(mobileUiSnapshot?.Menu, mobileUiSnapshot?.TextRequest, navigationWindow));
                if (!host.Focused)
                {
                    Thread.Sleep(15);
                    continue;
                }

                updateAndDraw();
                if (window is IMobileUiChannel updatedMobileChannel) PublishMobileUiSnapshot(updatedMobileChannel);
                host.Present();
                if (window is IInputWait waiter) waiter.WaitForInput(8);
                else Thread.Sleep(8);
            }
        }
        finally
        {
            host.PresentCustomFrame = customPresentation;
        }
    }
}
