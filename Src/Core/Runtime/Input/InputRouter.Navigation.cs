using Atria.Core.Contracts.Input;
using Atria.Core.Contracts.Host;

namespace Atria.Core.Runtime.Input;

public sealed partial class InputRouter
{
    /// <summary>Keep navigation presses local to the menu or dialogue that received them.
    /// A world step reads the stick as a held axis, leaving its press available to a later menu.</summary>
    internal void SetNavigationScope(int depth, int type, bool dialogue, NavigationWindow window = default)
    {
        if (navigationScope == (depth, type, dialogue, window)) return;
        bool dungeonModalChanged = navigationScope.Window == NavigationWindow.DungeonModal || window == NavigationWindow.DungeonModal;
        navigationScope = (depth, type, dialogue, window);
        ClearNavigation();
        if (dungeonModalChanged)
        {
            for (int player = 0; player < Profile.Players.Length; player++)
                for (GameAction action = GameAction.Left; action <= GameAction.Down; action++)
                    foreach (var binding in Profile.Players[player].Bindings[(int)action])
                        Retire(Token(player, binding), resetRepeat: true);
        }
    }

    internal void ClearNavigation()
    {
        for (GameAction action = GameAction.MenuLeft; action <= GameAction.Back; action++)
            Retire(MenuFallback(action), resetRepeat: true);

        for (int player = 0; player < Profile.Players.Length; player++)
        {
            var profile = Profile.Players[player];
            for (GameAction action = GameAction.MenuLeft; action <= GameAction.Back; action++)
            {
                foreach (var binding in profile.Bindings[(int)action])
                    Retire(Token(player, binding), resetRepeat: true);
            }
            if (profile.PadSlot >= 0)
                for (int axis = LeftStickLeft; axis <= LeftStickDown; axis++)
                    Retire(PlayerStickToken(player, axis), resetRepeat: true);
        }
    }

    internal bool HeldMenuDirection(GameAction action)
    {
        int stick = MenuStick(action);
        if (stick < 0) return false;
        for (int player = 0; player < Profile.Players.Length; player++)
            if (Held(player, Profile.Players[player].Bindings[(int)action])) return true;

        for (int player = 0; player < Profile.Players.Length; player++)
        {
            int token = PlayerStickToken(player, stick);
            if (token >= 0 && RawHeld(token)) return true;
        }

        int fallback = MenuFallback(action);
        return fallback >= 0 && RawHeld(fallback);
    }

    internal bool PlayerMenu(int player, GameAction action, bool repeat = false)
    {
        if (Press(player, action, repeat)) return true;
        return Take(PlayerStickToken(player, MenuStick(action)), repeat, action);
    }

    internal bool Menu(GameAction action, bool repeat = false)
    {
        for (int p = 0; p < 2; p++)
        {
            if (Press(p, action, repeat))
            {
                return true;
            }
        }

        if (Take(MenuFallback(action), repeat, action)) return true;

        int stick = MenuStick(action);
        for (int player = 0; stick >= 0 && player < 2; player++)
            if (Take(PlayerStickToken(player, stick), repeat, action)) return true;
        return false;
    }

    private int PlayerStickToken(int player, int stick)
    {
        int slot = Profile.Players[player].PadSlot;
        return slot >= 0 && stick >= 0 ? PadTokenStart + slot * PadTokenStride + stick : -1;
    }

    private static int MenuStick(GameAction action) => action switch
    {
        GameAction.MenuLeft => LeftStickLeft,
        GameAction.MenuRight => LeftStickRight,
        GameAction.MenuUp => LeftStickUp,
        GameAction.MenuDown => LeftStickDown,
        _ => -1
    };

    /// <summary>Keep the always-available menu keys in sync with navigation cleanup.</summary>
    private static int MenuFallback(GameAction action) => action switch
    {
        GameAction.MenuLeft => 203,
        GameAction.MenuRight => 205,
        GameAction.MenuUp => 200,
        GameAction.MenuDown => 208,
        GameAction.Confirm => 28,
        GameAction.Back => 1,
        _ => -1
    };

    internal bool QueryLegacyMenuScan(byte scan) => LegacyMenuScan(scan, true);
    internal bool HeldLegacyMenuScan(byte scan) => LegacyMenuScan(scan, false);

    private bool LegacyMenuScan(byte scan, bool query)
    {
        for (int p = 0; p < 2; p++)
        {
            for (int a = 0; a < 8; a++)
            {
                if (scan == legacy[p, a])
                {
                    GameAction action = a switch
                    {
                        0 => GameAction.MenuLeft,
                        1 => GameAction.MenuRight,
                        2 => GameAction.MenuUp,
                        3 => GameAction.MenuDown,
                        4 => GameAction.Confirm,
                        5 => GameAction.Back,
                        7 => GameAction.Switch,
                        _ => GameAction.Execute
                    };
                    if (query)
                    {
                        return ControlProfile.IsMenu(action) ? Menu(action, a < 4) : Press(p, action);
                    }

                    if (p == 0 && mobileOverlay == MobileOverlayKind.Navigation && ControlProfile.IsMenu(action) && TakeMobileAction(action))
                        return true;
                    return Held(p, action);
                }
            }
        }

        return query ? Take(scan) : RawHeld(scan);
    }

    internal bool QueryLegacyWorldScan(byte scan) => LegacyWorldScan(scan, true);
    internal bool HeldLegacyWorldScan(byte scan) => LegacyWorldScan(scan, false);

    private bool LegacyWorldScan(byte scan, bool query)
    {
        for (int player = 0; player < 2; player++)
        {
            for (int direction = 0; direction < 4; direction++)
            {
                if (scan != legacy[player, direction]) continue;
                GameAction movement = direction switch
                {
                    0 => GameAction.Left,
                    1 => GameAction.Right,
                    2 => GameAction.Up,
                    _ => GameAction.Down
                };
                if (query) return Press(player, movement, true);
                if (player == 0 && mobileOverlay == MobileOverlayKind.Navigation && TakeMobileAction(movement)) return true;
                return Held(player, movement, worldMovement: true);
            }
        }

        return LegacyMenuScan(scan, query);
    }
}
