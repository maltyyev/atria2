using Atria.Core.Contracts.Presentation;
using Atria.Core.Contracts.Input;
using Atria.Core.Game.Progression;
using Atria.Core.Presentation.Menu;
using Atria.Core.Presentation.Scenes;
using Atria.Core.Presentation.UI;
using Atria.Core.Resources;
using Atria.Core.Resources.Localization;
using Atria.Core.Runtime.Input;
using Atria.Platforms.Xbox;

namespace Atria.Hosts.Xbox;

/// <summary>Composes the shared main-menu controller and presentation with Xbox input and media.</summary>
internal sealed class XboxMenuHost : IDisposable
{
    private static readonly MainMenuPresentationPolicy policy = MainMenuPresentationPolicy.Mobile(canContinue: false);
    private readonly string assetsRoot;
    private readonly XboxMenuSettings settings;
    private readonly XboxMenuText text;
    private readonly XboxMenuWindow window;
    private readonly IFramePresenter presenter;
    private readonly IXboxMenuAudio audio;
    private readonly InputRouter input;
    private readonly IGamepadDevice gamepads;
    private readonly MainMenuController menu = new();
    private readonly MainMenuView view;
    private readonly Action<string> statusChanged;
    private readonly Action<string> log;
    private bool noticeVisible;
    private bool unavailablePending;
    private bool audioSuspended;
    private bool musicStarted;
    private bool disposed;
    private readonly DirectWriteMaskRasterizer textRasterizer = new();

    public XboxMenuHost(string assetsRoot, XboxMenuSettings settings, XboxMenuText text,
        XboxMenuWindow window, IFramePresenter presenter, IXboxMenuAudio audio, Action<string> statusChanged,
        Action<string> log, IGamepadDevice? gamepads = null)
    {
        this.assetsRoot = assetsRoot;
        this.settings = settings;
        this.text = text;
        this.window = window;
        this.presenter = presenter;
        this.audio = audio;
        this.statusChanged = statusChanged;
        this.log = log;

        string gameRoot = Path.Combine(assetsRoot, "Game");
        ControlBindings legacy = ControlBindings.Parse(File.ReadAllBytes(Path.Combine(gameRoot, "BATTLE.CFG")));
        var profile = ControlProfile.Defaults(legacy);
        profile.Players[1].PadSlot = -1;
        this.gamepads = gamepads ?? new XboxGamepadDevice();
        input = new(profile, legacy, this.gamepads);
        GameText.Use(new LocalizationCatalog(Path.Combine(assetsRoot, "Localization"), settings.Language));
        UnicodeText.UseRasterizer(textRasterizer);
        view = new MainMenuView(assetsRoot, mobile: true);
        menu.Enter();
    }

    public int Selection => menu.Selection;
    public bool Confirmation => menu.Confirmation;
    public bool YesSelected => menu.YesSelected;
    public bool NoticeVisible => noticeVisible;
    public string Language => settings.Language;

    public void Start()
    {
        RenderMenu();
        if (window.Focused)
        {
            audio.Play(1);
            musicStarted = true;
        }
        else
        {
            SuspendAudio();
        }
        RefreshStatus();
    }

    public void Tick()
    {
        ObjectDisposedException.ThrowIf(disposed, this);
        window.Pump();
        input.Poll(window);
        if (!window.Focused)
        {
            SuspendAudio();
            return;
        }
        ResumeAudio();

        var actions = input.MenuInput;
        if (actions.Menu(MenuAction.Reference))
            CycleLanguage();

        if (noticeVisible)
        {
            bool back = actions.Menu(MenuAction.Back);
            _ = actions.Menu(MenuAction.Confirm);
            Drain(actions);
            if (back)
            {
                noticeVisible = false;
                RefreshStatus();
            }
            return;
        }

        bool next = actions.Menu(MenuAction.Down, allowRepeat: true);
        next |= actions.Menu(MenuAction.Right, allowRepeat: true);
        bool previous = actions.Menu(MenuAction.Up, allowRepeat: true);
        previous |= actions.Menu(MenuAction.Left, allowRepeat: true);
        bool accept = actions.Menu(MenuAction.Confirm);
        bool cancel = actions.Menu(MenuAction.Back);
        var before = (menu.Selection, menu.Confirmation, menu.YesSelected);
        unavailablePending = false;
        menu.Input(new(next, previous, accept, cancel), saveDisabled: true, HandleMenu, policy);
        bool unavailable = unavailablePending;
        if (unavailable)
            ShowUnavailable();
        unavailablePending = false;
        var after = (menu.Selection, menu.Confirmation, menu.YesSelected);
        if (before != after || unavailable)
            RenderMenu();
    }

    public void SetSurface(int width, int height) => window.SetSurface(width, height);

    public void SetFocused(bool focused)
    {
        window.SetFocused(focused);
        if (!focused)
        {
            input.Poll(window);
            SuspendAudio();
        }
        else
        {
            ResumeAudio();
        }
    }

    public void RefreshStatus()
    {
        string value = text.Get(settings.Language, "hint");
        if (noticeVisible)
            value = text.Get(settings.Language, "unavailable") + "\n" + value;
        else if (audio.HasFailures)
            value = text.Get(settings.Language, "audioFailure") + "\n" + value;
        statusChanged(value);
    }

    public void Dispose()
    {
        if (disposed)
            return;
        disposed = true;
        input.Dispose();
        audio.Dispose();
        UnicodeText.ReleaseRasterizer(textRasterizer);
    }

    private void HandleMenu(MenuCommand command)
    {
        switch (command.Effect)
        {
            case MenuEffect.Sound:
                audio.PlayEffect(command.Value);
                break;
            case MenuEffect.ReleaseMenuSprite:
            case MenuEffect.TryReturnToPreviousMode:
                break;
            default:
                unavailablePending = true;
                break;
        }
    }

    private void ShowUnavailable()
    {
        int selection = menu.Selection;
        menu.Enter();
        menu.PointerSelect(selection, saveDisabled: true, policy);
        noticeVisible = true;
        RefreshStatus();
    }

    private void CycleLanguage()
    {
        string next = settings.Language == LocalizationCatalog.BaseLanguage
            ? LocalizationCatalog.BelarusianLanguage
            : LocalizationCatalog.BaseLanguage;
        try
        {
            settings.SetLanguage(next);
            GameText.Use(new LocalizationCatalog(Path.Combine(assetsRoot, "Localization"), next));
            RenderMenu();
            RefreshStatus();
        }
        catch (Exception error)
        {
            log($"Menu language setting failed: {error}");
        }
    }

    private void RenderMenu()
    {
        var size = window.ClientSize;
        var frame = view.Render(menu.Selection, saveDisabled: true, menu.Confirmation, menu.YesSelected,
            quit: false, profile: string.Empty, policy);
        presenter.Resize(size.Width, size.Height);
        presenter.SetFrameSize(MainMenuLayout.Width, MainMenuLayout.Height);
        presenter.Present(frame);
    }

    private void SuspendAudio()
    {
        if (audioSuspended)
            return;
        audio.Suspend();
        audioSuspended = true;
    }

    private void ResumeAudio()
    {
        if (!audioSuspended)
            return;
        audio.Resume();
        audioSuspended = false;
        if (!musicStarted)
        {
            audio.Play(1);
            musicStarted = true;
        }
    }

    private static void Drain(MenuInputView actions)
    {
        _ = actions.Menu(MenuAction.Down, allowRepeat: true);
        _ = actions.Menu(MenuAction.Right, allowRepeat: true);
        _ = actions.Menu(MenuAction.Up, allowRepeat: true);
        _ = actions.Menu(MenuAction.Left, allowRepeat: true);
    }
}
