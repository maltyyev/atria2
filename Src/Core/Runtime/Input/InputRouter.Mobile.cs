using Atria.Core.Contracts.Input;
using Atria.Core.Contracts.Host;
using Atria.Core.Contracts.Presentation;
using Atria.Core.Game.Combat;
using Atria.Core.Game.Progression;
using Atria.Core.Resources;

namespace Atria.Core.Runtime.Input;

public sealed partial class InputRouter
{
#if ATRIA_FRAME_STATS
    private readonly Edge[] touchMovementEdges = new Edge[4];
    private readonly bool[] touchDirections = new bool[4];
#endif
    /// <summary>Sets the Core-selected mobile scene context and its semantic touch layout.</summary>
    public void SetMobileContext(ulong contextId, MobileOverlayKind overlay, bool directionsAreMenu = false)
    {
        if (mobileContextId == contextId && mobileOverlay == overlay && mobileDirectionsAreMenu == directionsAreMenu) return;
        mobileContextId = contextId;
        mobileOverlay = overlay;
        mobileDirectionsAreMenu = directionsAreMenu;
        ResetMobileTouch(blockHeld: true);
    }

    private void ResetMobileTouch(bool blockHeld)
    {
        if (blockHeld)
        {
            mobileBlockedButtons |= mobileTouch.Buttons;
            mobileAxisBlocked |= mobileTouch.LeftX != 0 || mobileTouch.LeftY != 0;
        }
        else
        {
            mobileTouch = new(mobileContextId, 0, 0, MobileTouchButtons.None);
            mobileBlockedButtons = MobileTouchButtons.None;
            mobileAxisBlocked = false;
        }
        mobileQuickSector = -1;
#if ATRIA_FRAME_STATS
        Array.Clear(touchMovementEdges);
        Array.Clear(touchDirections);
#endif
        Array.Clear(mobilePendingActions);
        Array.Clear(mobilePendingQuick);
        Array.Clear(mobilePendingSelection);
        Array.Clear(mobilePendingExperience);
    }

    private void ApplyMobileTouchState(MobileTouchState state)
    {
        if (state.ContextId != mobileContextId) return;
        touchTime = state.CapturedAt ?? Now;
        mobileBlockedButtons &= state.Buttons;
        if (state.LeftX == 0 && state.LeftY == 0) mobileAxisBlocked = false;

        MobileTouchButtons pressed = state.Buttons & ~mobileTouch.Buttons & ~mobileBlockedButtons;
        if (mobileOverlay == MobileOverlayKind.Navigation)
        {
            QueueNavigationDirections(pressed, mobileDirectionsAreMenu);
            if ((pressed & MobileTouchButtons.A) != 0) QueueMobileAction(GameAction.Confirm);
            if ((pressed & MobileTouchButtons.B) != 0) QueueMobileAction(GameAction.Back);
        }
        else if (mobileOverlay == MobileOverlayKind.Combat)
        {
            if ((pressed & MobileTouchButtons.X) != 0) QueueMobileAction(GameAction.Attack);
            if ((pressed & MobileTouchButtons.A) != 0) QueueMobileAction(GameAction.Jump);
            int sector = (state.Buttons & MobileTouchButtons.B) != 0 && (mobileBlockedButtons & MobileTouchButtons.B) == 0
                ? TouchSector(state.LeftX, state.LeftY) : -1;
            if (sector >= 0 && sector != mobileQuickSector) mobilePendingQuick[sector].Add(Capture(touchTime));
            mobileQuickSector = sector;
        }
        else if (mobileOverlay == MobileOverlayKind.CombatSelection)
        {
            if ((pressed & (MobileTouchButtons.Up | MobileTouchButtons.Left)) != 0) QueueMobileSelection(CombatSelectionInput.Previous);
            if ((pressed & (MobileTouchButtons.Down | MobileTouchButtons.Right)) != 0) QueueMobileSelection(CombatSelectionInput.Next);
            if ((pressed & MobileTouchButtons.X) != 0) QueueMobileSelection(CombatSelectionInput.Toggle);
            if ((pressed & MobileTouchButtons.A) != 0) QueueMobileSelection(CombatSelectionInput.Finish);
        }
        else if (mobileOverlay == MobileOverlayKind.ExperienceAllocation)
        {
            if ((pressed & MobileTouchButtons.Up) != 0) QueueMobileExperience(ExperienceInput.PreviousMember);
            if ((pressed & MobileTouchButtons.Down) != 0) QueueMobileExperience(ExperienceInput.NextMember);
            if ((pressed & MobileTouchButtons.Left) != 0) QueueMobileExperience(ExperienceInput.GiveFromSelectedHeld);
            if ((pressed & MobileTouchButtons.Right) != 0) QueueMobileExperience(ExperienceInput.TakeFromOthersHeld);
            if ((pressed & MobileTouchButtons.A) != 0) QueueMobileExperience(ExperienceInput.CycleMode);
            if ((pressed & MobileTouchButtons.B) != 0) QueueMobileExperience(ExperienceInput.Finish);
        }

        bool axisMoved = Math.Abs((int)state.LeftX - mobileTouch.LeftX) >= AxisHysteresis && Math.Abs((int)state.LeftX) >= Profile.DeadZone
            || Math.Abs((int)state.LeftY - mobileTouch.LeftY) >= AxisHysteresis && Math.Abs((int)state.LeftY) >= Profile.DeadZone;
        if (pressed != MobileTouchButtons.None || axisMoved)
            RecordInputActivity(InputSourceKind.Touch, 0, touchTime);
        mobileTouch = state;
#if ATRIA_FRAME_STATS
        if (CombatRead != null)
            for (int i = 0; i < touchDirections.Length; i++)
            {
                bool down = TouchMovement((GameAction)i);
                if (down != touchDirections[i]) touchMovementEdges[i] = down ? Capture(touchTime) : default;
                touchDirections[i] = down;
            }
#endif
    }

    private void QueueNavigationDirections(MobileTouchButtons pressed, bool menu)
    {
        QueueDirection(pressed, MobileTouchButtons.Left, menu ? GameAction.MenuLeft : GameAction.Left);
        QueueDirection(pressed, MobileTouchButtons.Right, menu ? GameAction.MenuRight : GameAction.Right);
        QueueDirection(pressed, MobileTouchButtons.Up, menu ? GameAction.MenuUp : GameAction.Up);
        QueueDirection(pressed, MobileTouchButtons.Down, menu ? GameAction.MenuDown : GameAction.Down);
    }

    private void QueueDirection(MobileTouchButtons pressed, MobileTouchButtons button, GameAction action)
    {
        if ((pressed & button) == 0) return;
        QueueMobileAction(action);
    }

    private void QueueMobileAction(GameAction action) => mobilePendingActions[(int)action].Add(Capture(touchTime));

    private bool TakeMobileAction(GameAction action) => Consume(ref mobilePendingActions[(int)action], action: action);

    internal bool TakeMobileTownPrevious() => mobileOverlay == MobileOverlayKind.Navigation && mobileDirectionsAreMenu
        && (TakeMobileAction(GameAction.MenuLeft) || TakeMobileAction(GameAction.MenuUp));

    internal bool TakeMobileTownNext() => mobileOverlay == MobileOverlayKind.Navigation && mobileDirectionsAreMenu
        && (TakeMobileAction(GameAction.MenuRight) || TakeMobileAction(GameAction.MenuDown));

    private void QueueMobileSelection(CombatSelectionInput input) => mobilePendingSelection[(int)input].Add(Capture(touchTime));

    internal bool TakeMobileCombatSelectionInput(CombatSelectionInput input)
        => mobileOverlay == MobileOverlayKind.CombatSelection && Consume(ref mobilePendingSelection[(int)input]);

    private void QueueMobileExperience(ExperienceInput input) => mobilePendingExperience[(int)input].Add(Capture(touchTime));

    internal bool TakeMobileExperienceInput(ExperienceInput input)
    {
        if (mobileOverlay != MobileOverlayKind.ExperienceAllocation) return false;
        bool pressed = Consume(ref mobilePendingExperience[(int)input]);
        return pressed || (input switch
        {
            ExperienceInput.GiveFromSelectedHeld => IsMobileTouchHeld(MobileTouchButtons.Left),
            ExperienceInput.TakeFromOthersHeld => IsMobileTouchHeld(MobileTouchButtons.Right),
            _ => false
        });
    }

    internal bool IsMobileExperienceFinishHeld() => mobileOverlay == MobileOverlayKind.ExperienceAllocation
        && IsMobileTouchHeld(MobileTouchButtons.B);

    private bool IsMobileTouchHeld(MobileTouchButtons button) =>
        (mobileTouch.Buttons & button) != 0 && (mobileBlockedButtons & button) == 0;

    private int TouchSector(short x, short y)
    {
        long lx = x, ly = y, deadZone = Profile.DeadZone;
        if (lx * lx + ly * ly < deadZone * deadZone) return -1;
        double degrees = Math.Atan2(x, y) * 180 / Math.PI;
        if (degrees < 0) degrees += 360;
        return degrees < 45 || degrees >= 315 ? 0 : degrees < 135 ? 1 : degrees < 225 ? 2 : 3;
    }

    private bool TouchMovement(GameAction action)
    {
        if (mobileAxisBlocked || mobileOverlay != MobileOverlayKind.Combat || (mobileTouch.Buttons & MobileTouchButtons.B) != 0) return false;
        return action switch
        {
            GameAction.Left => mobileTouch.LeftX < -Profile.DeadZone,
            GameAction.Right => mobileTouch.LeftX > Profile.DeadZone,
            GameAction.Up => mobileTouch.LeftY > Profile.DeadZone,
            GameAction.Down => mobileTouch.LeftY < -Profile.DeadZone,
            _ => false
        };
    }

    private bool TouchHeld(GameAction action)
    {
        if (mobileOverlay != MobileOverlayKind.Combat) return false;
        MobileTouchButtons button = action switch
        {
            GameAction.Attack => MobileTouchButtons.X,
            GameAction.Jump => MobileTouchButtons.A,
            _ => MobileTouchButtons.None
        };
        return button != MobileTouchButtons.None && (mobileTouch.Buttons & button) != 0 && (mobileBlockedButtons & button) == 0;
    }

    private bool? TouchRun(int player)
    {
        if (player != 0 || mobileAxisBlocked || mobileOverlay != MobileOverlayKind.Combat ||
            (mobileTouch.Buttons & MobileTouchButtons.B) != 0 ||
            Math.Abs((int)mobileTouch.LeftX) < Profile.DeadZone && Math.Abs((int)mobileTouch.LeftY) < Profile.DeadZone)
            return null;
        long x = mobileTouch.LeftX, y = mobileTouch.LeftY;
        return x * x + y * y >= (long)TouchRunThreshold * TouchRunThreshold;
    }

    internal bool? Run(int player)
    {
        bool? physicalRun = Profile.Players[player].Classic ? null : Held(player, GameAction.Run);
        bool? touchRun = TouchRun(player);
        if (!touchRun.HasValue) return physicalRun;
        return touchRun.Value || physicalRun == true;
    }

    private bool TakeTouchQuick(int player, int slot)
        => player == 0 && mobileOverlay == MobileOverlayKind.Combat
            && Consume(ref mobilePendingQuick[slot], action: GameAction.Quick1 + slot);
}
