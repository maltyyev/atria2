using Atria.Core.Game;
using Atria.Core.Game.Navigation;
using Atria.Core.Game.Progression;
using Atria.Core.Game.State;
using Atria.Core.Game.Town;
using Atria.Core.Persistence;
using Atria.Core.Presentation.Artwork;
using Atria.Core.Presentation.Scenes;
using Atria.Core.Presentation.Town;
using Atria.Core.Resources;

namespace Atria.Core.Runtime;

public sealed partial class GameSession
{
    private readonly SessionNavigation navigation = new();
    private uint worldScreenOpenedAt;

    private void OpenScreen(UiScreen screen)
    {
        if (navigation.ScreenDepth == 0)
            worldScreenOpenedAt = gate.LastFrameMilliseconds;

        navigation.Open(screen, musicId);
        actions.SetRenderEnabled(false);
        SetVisibleMode(navigation.Mode);
        InitializeScreen(screen);
    }

    private void InitializeScreen(UiScreen screen)
    {
        switch (screen)
        {
            case UiScreen.MainMenu:
                menuSpriteActive = true;
                menu.Enter();
                break;
            case UiScreen.Status: EnterStatus(); break;
            case UiScreen.Settings: EnterSettings(); break;
            case UiScreen.Credits: EnterCredits(); break;
            case UiScreen.Save:
            case UiScreen.Load: EnterPersistence((int)screen); break;
            case UiScreen.Quit: EnterQuitConfirmation(); break;
            default: throw new ArgumentOutOfRangeException(nameof(screen));
        }
    }

    private bool CloseScreen()
    {
        if (!navigation.TryClose(out var resumed))
            return false;

        SetVisibleMode(resumed.Mode);
        actions.SetRenderEnabled(navigation.ScreenDepth == 0);
        if (navigation.ScreenDepth == 0)
        {
            uint elapsed = unchecked(gate.LastFrameMilliseconds - worldScreenOpenedAt);
            if (navigation.Location == LocationKind.World)
                exploration?.DelayMovement(elapsed);
            else if (navigation.Location == LocationKind.Dungeon)
                dungeon?.Motion.DelayMovement(elapsed);
        }
        if (resumed.Mode == GameMode.MainMenu)
            InitializeScreen(UiScreen.MainMenu);

        if (musicId != resumed.MusicTrack)
        {
            musicId = resumed.MusicTrack;
            music.Update(musicId);
        }

        return true;
    }

    private void SetVisibleMode(int mode)
    {
        controls.Clear();
        state.Mode = mode;
        state.ModeStackDepth = navigation.ScreenDepth;
        hasFrame = false;
    }

    private void CommitLocation(LocationKind destination, bool townArrival = true)
    {
        TownSceneAssets? prepared = destination switch
        {
            LocationKind.Town => TownSceneAssets.Load(root,
                (location ?? throw new InvalidOperationException("No current town reference.")).SceneMember.Span),
            LocationKind.Interior or LocationKind.Inn or LocationKind.Shop => TownSceneAssets.Load(root,
                town.Scene.GetObject(town.Selection).GetString(0).Span, loadObjects: destination != LocationKind.Inn),
            LocationKind.World or LocationKind.Dungeon => null,
            _ => throw new ArgumentOutOfRangeException(nameof(destination))
        };
        bool hadLocation = navigation.Location is not null;
        navigation.RestoreLocation(destination);
        SetVisibleMode(navigation.Mode);
        switch (destination)
        {
            case LocationKind.Town:
                InitializeTown(prepared!, townArrival);
                break;
            case LocationKind.World: EnterExploration(GameMode.World); break;
            case LocationKind.Dungeon: EnterDungeon(); break;
            case LocationKind.Interior:
            case LocationKind.Inn:
            case LocationKind.Shop: EnterInterior((int)destination, prepared!); break;
            default: throw new ArgumentOutOfRangeException(nameof(destination));
        }

        if (hadLocation)
            RequestAutosave(Persistence.AutosaveReason.Location);
    }

    private void InitializeTown(TownSceneAssets prepared, bool arrival)
    {
        var selected = location ?? throw new InvalidOperationException("No current town reference.");
        townAssets = prepared;
        SetTownArtwork(prepared, selected.SceneIndex);
        town.Initialize(townAssets.Scene, townAssets.Objects, selected.SceneIndex, selected.SceneMember,
            TownCatalog.Name(messages, selected.SceneIndex), TownCatalog.Get(selected.SceneIndex).MusicTrack, HandleTown);
        if (arrival)
            town.QueueArrival(HandleTown);
    }

    private void SetTownArtwork(TownSceneAssets? prepared, int townId)
    {
        townArtworkTick = 0;
        presentedTownFrame = null;
        string interfaceRoot = Path.Combine(hostServices.InterfaceRoot, "interface");
        townArtwork = prepared is null ? null : ArtworkSceneAssets.LoadOptional(interfaceRoot, prepared.ResourceId, Console.WriteLine);
        if (townArtwork is not null && !TownArtworkLayout.IsAnimationCompatible(townArtwork.Manifest, townId, out string animationError))
        {
            Console.WriteLine($"Town artwork '{prepared!.ResourceId}' has incompatible animation bindings; using the original scene: {animationError}");
            townArtwork = null;
        }
        townArtworkLayout = townArtwork is null ? null : TownArtworkLayout.LoadOptional(
            interfaceRoot, prepared!.ResourceId,
            townArtwork.Manifest.Width, townArtwork.Manifest.Height, Console.WriteLine);
        if (townArtworkLayout is not null && prepared is not null)
        {
            int selectable = SodScenePresentation.SelectableCount(prepared.Scene);
            if (townArtworkLayout.Manifest.Objects.Length != selectable
                || townArtworkLayout.Manifest.Objects.Any(item => item.Index >= selectable))
            {
                Console.WriteLine($"Town artwork layout '{prepared.ResourceId}' does not match its selectable objects; using the original scene.");
                townArtworkLayout = null;
            }
        }
        if (townArtworkLayout is null) townArtwork = null;
        townArtworkBuffer = townArtwork is null ? null : new(townArtwork);
    }

    private void ShowTermination(int mode)
    {
        navigation.Reset();
        SetVisibleMode(mode);
        if (mode == GameMode.Defeat)
            EnterDefeat();
        else if (mode == GameMode.Ending)
            EnterEnding();
        else
            throw new ArgumentOutOfRangeException(nameof(mode));
    }
}
