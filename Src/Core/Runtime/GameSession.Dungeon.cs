using System.Buffers.Binary;
using Atria.Core.Game;
using Atria.Core.Game.ActionMenu;
using Atria.Core.Game.Dungeon;
using Atria.Core.Game.Exploration;
using Atria.Core.Game.Navigation;
using Atria.Core.Game.State;
using Atria.Core.Game.World;
using Atria.Core.Presentation.ActionMenu;
using Atria.Core.Presentation.Dungeon;
using Atria.Core.Presentation.Exploration;
using Atria.Core.Resources;
using Atria.Core.Resources.Localization;
using Atria.Core.Runtime.Input;
using Atria.Core.Resources.World;

namespace Atria.Core.Runtime;

public sealed partial class GameSession
{
    private DungeonEntryPlan? dungeonEntry;
    private LocationTitle dungeonTitle;
    private DungeonController? dungeon;
    private DungeonComposer? dungeonComposer;
    private byte[] dungeonReturnMap = [], dungeonReturnTown = [], dungeonReturnTownScript = [];
    //464020 is retained ending-text storage; termination211d0 updates these aliased first12 bytes.
    private readonly byte[] dungeonEndingTextPrefix = new byte[12];
    private const bool InitialDungeonHudVisible = true; //immutable EXE DWORD44d5a0=1.
    private int dungeonPadding = 0; //464014 BSS: no writes in complete export; retained, never replaced with a gameplay value.
    private int dungeonHudY, dungeonTreasureKind, dungeonTreasureAmount, dungeonTreasureItem;
    private bool dungeonHudEnabled;
    private bool DungeonHudVisible => dungeon?.HudVisible ?? false;

    private void StartDungeonFromWorld(bool scriptOverride = false)
    {
        PrepareDungeon(scriptOverride);
        CommitLocation(LocationKind.Dungeon);
    }

    //Town InitializeEncounter calls this BEFORE its existing ChangeMode330 command.
    private void StartDungeonFromTown() => PrepareDungeon(false);
    private void PrepareDungeon(bool scriptOverride)
    {
        var current = map ?? throw new InvalidOperationException("Dungeon entry requires source AMF context.");
        var plan = DungeonEntry.Prepare(state, current, scriptOverride);
        byte[] raw = Read("AT2AMF.000", plan.MapMember.Span);
        var decoded = AmfMap.Parse(raw);
        var loaded = WorldMapContext.Parse(raw);
        var nextMap = new DungeonMap(loaded);
        AuthoredDungeons.ApplyProgress(nextMap, state);
        var assets = DungeonSceneAssets.Load(root, loaded, raw);
        var functionMember = DungeonEntry.ResolveScript(plan, decoded);
        if (functionMember.IsEmpty)
        {
            throw new InvalidDataException("Dungeon entry lacks an actual script member.");
        }

        if (plan.CaptureArea is { } area)
        {
            areas.Capture(area, current);
        }

        dungeonReturnMap = returnMap.ToArray();
        dungeonReturnTown = townFile.ToArray();
        dungeonReturnTownScript = scriptMember.ToArray();
        int ring = dungeon?.Visibility.NextTorch ?? 0;
        int[] scratch = dungeon?.Visibility.GetScratchNeighbors() ?? new int[9];
        int cost = dungeon?.TorchCost ?? 0, adjust = dungeon?.AdjustmentCounter ?? 0;
        bool hudVisible = dungeon?.HudVisible ?? InitialDungeonHudVisible;
        DungeonTorch[] torchBank = dungeon?.Visibility.GetTorchBank() ?? new DungeonTorch[20];
        byte[] retainedMessage = dungeonComposer?.DynamicText.ToArray() ?? [];
        if (nextMap.FindEntrance() is { } entrance)
        {
            state.WorldX = entrance.X;
            state.WorldY = entrance.Y;
        }

        map = loaded;
        dungeonEntry = plan;
        scriptMember = functionMember.ToArray();
        state.ScriptActive = 0;
        pendingHandler = [];
        state.ModeStackDepth = -1;
        saveDisabled = false;
        dungeon = new(state, nextMap, assets.Base.CharacterAnimation, random, hudVisible, ring, scratch, cost, adjust, torchBank, dungeonTreasureKind);
        dungeonComposer = new(
            state,
            dungeon,
            nextMap,
            assets,
            smallFont,
            displayMessages,
            GameText.ItemNames(items),
            retainedMessage
        );
        dungeonTitle = LocationTitle.Dungeon(decoded);
        townName = messages[dungeonTitle.MessageId].ToArray();
    }

    private void EnterDungeon()
    {
        if (dungeon is null || dungeonComposer is null)
        {
            throw new InvalidOperationException("330 entry requires native dungeon preparation.");
        }

        town.SetSavedSelection(0);
        // A physical dungeon arrival refreshes its raster; UI resume retains it.
        dungeonComposer.ApplyRasterCommand(new(DungeonCommandKind.RebuildObjects));
        musicId = NativeModeEntry.MusicId(GameMode.Dungeon, musicId, 0, random.Next);
        music.Update(musicId);
    }

    private void RefreshAuthoredDungeon()
    {
        if (state.Mode == GameMode.Dungeon && dungeon is not null
            && AuthoredDungeons.ApplyProgress(dungeon.RuntimeMap, state))
            dungeonComposer!.ApplyRasterCommand(new(DungeonCommandKind.RebuildObjects));
    }

    private void HandleDungeonInput()
    {
        var current = dungeon ?? throw new InvalidOperationException("Dungeon controller absent.");
        var input = new DungeonBindings(bindings.Previous, bindings.Next, bindings.Up, bindings.Down, bindings.Confirm, bindings.Cancel, bindings[0, 7]);
        Func<byte, bool> query = current.Modal == 0 ? QueryLegacyWorldScan : QueryDungeonMenuScan;
        Func<byte, bool> held = current.Modal == 0 ? HeldLegacyWorldScan : HeldDungeonMenuScan;
        foreach (var command in current.Input(input, query, held))
        {
            HandleDungeonCommand(command);
        }
    }

    private bool QueryDungeonMenuScan(byte scan) => scan switch
    {
        var value when value == bindings.Up => controls.MenuInput.Menu(MenuAction.Up),
        var value when value == bindings.Down => controls.MenuInput.Menu(MenuAction.Down),
        _ => controls.MenuInput.QueryLegacyMenuScan(scan)
    };

    private bool HeldDungeonMenuScan(byte scan) => scan switch
    {
        var value when value == bindings.Up => controls.HeldMenuDirection(GameAction.MenuUp),
        var value when value == bindings.Down => controls.HeldMenuDirection(GameAction.MenuDown),
        _ => controls.MenuInput.HeldLegacyMenuScan(scan)
    };

    private void HandleDungeonCommand(DungeonCommand command)
    {
        switch (command.Kind)
        {
            case DungeonCommandKind.Sound:
                Sound(command.Value);
                break;
            case DungeonCommandKind.RebuildObjects:
                saveDisabled = dungeon!.SaveGate;
                dungeonComposer!.ApplyRasterCommand(command);
                break;
            case DungeonCommandKind.RefreshVisibility:
                dungeonComposer!.ApplyRasterCommand(command);
                break;
            case DungeonCommandKind.RunPendingScript:
                pendingHandler = dungeon!.PendingFunction.ToArray();
                break;
            case DungeonCommandKind.Leave:
                LeaveDungeon();
                break;
            case DungeonCommandKind.OpenActionMenu:
                actions.OpenDungeon(dungeon!.ActionTileIsSwitch, displayMessages);
                break;
            case DungeonCommandKind.ToggleHud:
            case DungeonCommandKind.WalkStarted:
                break; //Controller owns completed flag/movement mutation.
            case DungeonCommandKind.Arrival:
                var effect = command.Arrival ?? throw new InvalidDataException("Dungeon arrival command lacks effect.");
                if (effect.Kind == DungeonArrivalEffectKind.TreasureMoney)
                {
                    dungeonTreasureKind = 1;
                }
                else if (effect.Kind == DungeonArrivalEffectKind.TreasureItem)
                {
                    dungeonTreasureKind = 2;
                    dungeonTreasureItem = effect.Value;
                    dungeonTreasureAmount = effect.Value2;
                }
                else if (effect.Kind == DungeonArrivalEffectKind.TreasureTorch)
                {
                    dungeonTreasureKind = 2;
                    dungeonTreasureAmount = effect.Value;
                }

                //BattlePending is actual shared state mutation; normal dispatcher must invoke the combat subsystem next.
                break;
            default:
                throw new InvalidDataException("Unknown dungeon command.");
        }
    }

    private void ComposeDungeon(Span<ushort> target)
    {
        (dungeonComposer ?? throw new InvalidOperationException("Dungeon composer absent.")).Compose(target, () => gate.LastFrameMilliseconds, ReadDungeonVisibilityAlias, dungeonHudY, dungeonHudEnabled, HandleDungeonCommand);
    }

    private int ReadDungeonVisibilityAlias(int index)
    {
        var current = dungeon ?? throw new InvalidOperationException("Dungeon absent.");
        var entry = dungeonEntry ?? throw new InvalidOperationException("Dungeon source absent.");
        return DungeonVisibilityAliases.Read(
            index,
            current,
            entry.ReturnX,
            entry.ReturnY,
            dungeonComposer!.Raster.TorchAnimationCounter,
            dungeonTreasureKind,
            dungeonTreasureAmount,
            dungeonTreasureItem,
            dungeonPadding,
            current.ActionTileIsSwitch ? 1 : 0,
            current.AdjustmentCounter,
            dungeonEndingTextPrefix
        );
    }

    private void RecordDungeonHudContext(GameState value, bool modal, int townAnchor)
    {
        if (navigation.ScreenDepth != 0)
            return;

        int? origin = WorldHudRenderer.OriginY(value.Mode, value.WorldY, modal, townAnchor, dungeonHudEnabled: DungeonHudVisible);
        dungeonHudY = origin ?? 420;
        dungeonHudEnabled = origin.HasValue;
    }

    private void CopyDungeonStaticBackdrop(Span<ushort> target) => (dungeonComposer ?? throw new InvalidOperationException("Dungeon composer absent.")).Raster.CopyStaticBackdrop(target);
    private bool TryHandleDungeonAction(ActionMenuCommand command)
    {
        if (command.Kind != ActionMenuEffect.InvokeChoice || command.MenuType != 9)
        {
            return false;
        }

        var current = dungeon ?? throw new InvalidOperationException("Dungeon absent.");
        if (command.Value == 0)
        {
            actions.CloseAll();
            state.Mode = GameMode.Dungeon;
            current.OpenTorch();
        }
        else if (command.Value == 1)
        {
            actions.SetRenderEnabled(false);
            OpenScreen(UiScreen.Status);
        }
        else if (command.Value == 2)
        {
            actions.CloseAll();
            actions.SetRenderEnabled(false);
            current.OpenSwitch();
        }
        else
        {
            throw new InvalidDataException("Native dungeon action has no handler for row.");
        }

        return true;
    }

    private void LeaveDungeon()
    {
        var entry = dungeonEntry ?? throw new InvalidOperationException("Dungeon return source absent.");
        Sound(2);
        state.WorldX = entry.ReturnX;
        state.WorldY = entry.ReturnY;
        saveDisabled = false;
        state.ModeStackDepth = -1;
        if (entry.Source == DungeonEntrySource.TownScript)
        {
            state.DungeonEntryPending = 0;
            townFile = dungeonReturnTown.ToArray();
            scriptMember = dungeonReturnTownScript.ToArray();
            CommitLocation(LocationKind.Town);
        }
        else
        {
            LoadExplorationReturnMap(dungeonReturnMap);
            CommitLocation(LocationKind.World);
            exploration!.RefreshPending = true;
        }
    }
}
