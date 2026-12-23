using System.Buffers.Binary;
using Atria.Core.Contracts.Host;
using Atria.Core.Contracts.Input;
using Atria.Core.Game.Interiors;
using Atria.Core.Game.State;
using Atria.Core.Resources;
using Atria.Core.Runtime.Input;

namespace Tests.Core.Input;

public static class ShopNavigationScopeTests
{
    private sealed class Pads : IGamepadChanges
    {
        private readonly PadChangeBuffer[] changes = Enumerable.Range(0, 4).Select(_ => new PadChangeBuffer()).ToArray();
        private readonly PadSample[] current = new PadSample[4];

        public PadSample Read(int slot) => current[slot];
        public PadChange ReadChange(int slot, out bool more) => changes[slot].Read(out more);
        public void Submit(int slot, PadSample sample, long time)
        {
            current[slot] = sample;
            changes[slot].Submit(sample, time);
        }
        public void DiscardChanges()
        {
            foreach (var change in changes) change.Reset();
        }
        public void Vibrate(int slot, ushort left, ushort right) { }
    }

    public static string Run()
    {
        QuantityRepeatUsesTime();
        SaleQuantityAndBackHandoff();
        InsufficientFundsHandoff();
        KeyboardTapsRearmWithinWindow();
        NestedWindowsRetireHeldDirections();
        return "Shop navigation: buffered pad/touch steps, held quantity input and modal handoffs passed.";
    }

    private static void QuantityRepeatUsesTime()
    {
        var bindings = ControlBindings.Parse(new byte[64]);
        var pads = new Pads();
        using var router = new InputRouter(ControlProfile.Defaults(bindings), bindings, pads);
        var keys = new bool[256];
        var mouse = new bool[3];
        int Read(long now, bool focused = true)
        {
            router.Poll(keys, keys, mouse, focused, now);
            return router.TownInput.TakeQuantityAdjustment();
        }

        router.SetNavigationScope(0, 5, false, NavigationWindow.ShopQuantity);
        pads.Submit(0, Neutral, 0);
        Check(Read(0) == 0, "Neutral pad changed quantity.");
        var up = Neutral with { Buttons = (ushort)GamepadButtons.DpadUp };
        var down = Neutral with { Buttons = (ushort)GamepadButtons.DpadDown };
        pads.Submit(0, up, 10);
        Check(Read(10) == 1, "DPad did not step immediately.");
        for (int t = 11; t < 360; t++)
            Check(Read(t) == 0, "Fast polling repeated a short quantity press.");
        Check(Read(360) == 1 && Read(449) == 0 && Read(450) == 1, "Wrong timed quantity repeat.");
        Check(Read(1200) == 1 && Read(1200) == 0 && Read(1201) == 0, "Late poll replayed missed repeats.");
        pads.Submit(0, Neutral, 1202);
        pads.Submit(0, down, 1203);
        pads.Submit(0, Neutral, 1204);
        pads.Submit(0, down, 1205);
        pads.Submit(0, Neutral, 1206);
        Check(Read(1210) == -1 && Read(1210) == -1 && Read(1210) == 0 && Read(1600) == 0,
            "Two quick DPad taps merged or repeated after release.");
        pads.Submit(0, Neutral with { LY = 30000 }, 1700);
        Check(Read(1700) == 1 && Read(2049) == 0 && Read(2050) == 1, "Stick hold did not follow the same timer.");
        Check(Read(2060, false) == 0 && Read(3000) == 0, "Focus loss leaked a quantity repeat.");
    }

    private static void SaleQuantityAndBackHandoff()
    {
        var bindings = ControlBindings.Parse(new byte[64]);
        var pads = new Pads();
        var window = new InputTestWindow();
        using var router = new InputRouter(ControlProfile.Defaults(bindings), bindings, pads);
        router.SetMobileContext(1, MobileOverlayKind.Navigation, directionsAreMenu: true);
        pads.Submit(0, Neutral, Environment.TickCount64);
        router.Poll(window);

        var state = new GameState();
        state.OwnedItems[0] = state.AvailableItems[0] = 10;
        var shop = new ShopSession(state, TestItems());
        shop.BeginSell();
        Check(shop.HandleInput(new(Confirm: true)).Sound == 3 && shop.QuantityActive,
            "The real sale session did not open its quantity window.");
        router.SetNavigationScope(0, 5, false, NavigationWindow.ShopQuantity);

        // A short physical press and a held touch press arrive in the same pump.
        window.SubmitTouchState(new(1, 0, 0, MobileTouchButtons.Up));
        long tapTime = Environment.TickCount64;
        pads.Submit(0, new(true, (ushort)GamepadButtons.DpadUp, 0, 0, 0, 0, 0, 0), tapTime);
        pads.Submit(0, Neutral, tapTime + 1);
        router.Poll(window);
        Check(router.TownInput.TakeQuantityAdjustment() == 1, "A DPad tap queued before release did not reach the quantity view.");
        shop.HandleInput(new(Up: true));
        Check(router.TownInput.TakeQuantityAdjustment() == 1, "The simultaneous touch Up was merged into the DPad step.");
        shop.HandleInput(new(Up: true));
        Check(shop.Quantity == 3, "The physical and touch presses did not produce two separate quantity steps.");
        Check(router.TownInput.TakeQuantityAdjustment() == 0, "A released DPad or held touch repeated.");

        router.Poll(window);
        Check(router.TownInput.TakeQuantityAdjustment() == 0, "A held touch Up repeated after its queued edge was consumed.");
        shop.HandleInput(new());
        Check(shop.Quantity == 3, "A held touch Up repeated on the next pump.");

        // A physical stick hold remains visible while the touch direction stays down.
        pads.Submit(0, Neutral with { LY = 30000 }, Environment.TickCount64);
        router.Poll(window);
        int stickPress = router.TownInput.TakeQuantityAdjustment();
        shop.HandleInput(new(Up: stickPress > 0, Down: stickPress < 0));
        Check(shop.Quantity == 4 && stickPress == 1,
            "The left stick did not make one quantity step beside a held touch button.");

        // Leave a DPad edge unread in the quantity view. Back changes the owning window.
        pads.Submit(0, Neutral with { Buttons = (ushort)GamepadButtons.DpadLeft }, Environment.TickCount64);
        window.SubmitTouchState(new(1, 0, 0, MobileTouchButtons.B));
        router.Poll(window);
        Check(router.TownInput.Menu(TownAction.Back), "Touch B did not reach the real sale input view.");
        Check(shop.HandleInput(new(Cancel: true)).Sound == 4 && !shop.QuantityActive,
            "Touch B did not return from sale quantity to its list.");

        router.SetNavigationScope(0, 5, false, NavigationWindow.ShopList);
        router.SetMobileContext(2, MobileOverlayKind.Navigation, directionsAreMenu: true);
        window.SubmitTouchState(new(2, 0, 0, MobileTouchButtons.None));
        router.Poll(window);
        bool staleListDirection = router.TownInput.Menu(TownAction.Left);
        Check(!staleListDirection, "An unread DPad edge crossed from quantity to the sale list.");
        shop.HandleInput(new(Left: staleListDirection));
        Check(shop.Category == 0, "Returning from quantity caused a phantom category change.");

        router.Poll(window);
        Check(!router.TownInput.Menu(TownAction.Left, allowRepeat: true),
            "A held direction escaped the window block before physical release.");
        pads.Submit(0, Neutral, Environment.TickCount64);
        router.Poll(window);
        Check(!router.TownInput.Menu(TownAction.Left), "Releasing a blocked direction emitted an action.");
        pads.Submit(0, Neutral with { Buttons = (ushort)GamepadButtons.DpadLeft }, Environment.TickCount64);
        router.Poll(window);
        Check(router.TownInput.Menu(TownAction.Left), "A fresh DPad command stayed blocked after release.");
        shop.HandleInput(new(Left: true));
        Check(shop.Category == 2, "A fresh list direction did not change the real sale category.");

        pads.Submit(0, Neutral, Environment.TickCount64);
        router.Poll(window);
        window.SubmitTouchState(new(2, 0, 0, MobileTouchButtons.Right));
        router.Poll(window);
        Check(router.TownInput.Menu(TownAction.Right), "A fresh touch direction did not reach the sale list.");
        shop.HandleInput(new(Right: true));
        Check(shop.Category == 0, "A single touch step did not update the sale list category.");
        router.Poll(window);
        Check(!router.TownInput.Menu(TownAction.Right), "A held touch list direction repeated.");
    }

    private static void InsufficientFundsHandoff()
    {
        var bindings = ControlBindings.Parse(new byte[64]);
        var pads = new Pads();
        var window = new InputTestWindow();
        using var router = new InputRouter(ControlProfile.Defaults(bindings), bindings, pads);
        pads.Submit(0, Neutral, Environment.TickCount64);
        router.Poll(window);

        var shop = new ShopSession(new GameState(), TestItems());
        shop.BeginBuy(TestStock());
        Check(shop.HandleInput(new(Confirm: true)).Sound == 3 && shop.QuantityActive,
            "The real buy session did not open its quantity window.");
        router.SetNavigationScope(0, 5, false, NavigationWindow.ShopQuantity);

        pads.Submit(0, Neutral with { Buttons = (ushort)GamepadButtons.DpadRight }, Environment.TickCount64);
        router.Poll(window);
        shop.HandleInput(new(Confirm: true));
        Check(shop.QuantityActive && shop.InsufficientFunds, "The real buy session did not open its insufficient funds state.");
        router.SetNavigationScope(0, 5, false, NavigationWindow.ShopInsufficientFunds);
        router.Poll(window);
        Check(!router.TownInput.Menu(TownAction.Right, allowRepeat: true),
            "A held direction crossed from quantity into the insufficient funds message.");

        pads.Submit(0, Neutral, Environment.TickCount64);
        router.Poll(window);
        Check(!router.TownInput.Menu(TownAction.Right), "Releasing the blocked direction created an action in the message.");
        pads.Submit(0, Neutral with { Buttons = (ushort)GamepadButtons.DpadRight }, Environment.TickCount64);
        router.Poll(window);
        Check(router.TownInput.Menu(TownAction.Right), "A fresh direction stayed blocked after leaving quantity.");
    }

    private static void KeyboardTapsRearmWithinWindow()
    {
        var bindings = ControlBindings.Parse(new byte[64]);
        var pads = new Pads();
        var window = new InputTestWindow();
        using var router = new InputRouter(ControlProfile.Defaults(bindings), bindings, pads);
        pads.Submit(0, Neutral, Environment.TickCount64);
        router.Poll(window);
        router.SetNavigationScope(0, 5, false, NavigationWindow.ShopQuantity);

        window.ScanKeys[200] = true;
        window.ScanPressed[200] = true;
        router.Poll(window);
        Check(router.TownInput.Menu(TownAction.Up), "The first keyboard Up tap did not reach the unchanged quantity window.");
        Array.Clear(window.ScanKeys);
        Array.Clear(window.ScanPressed);
        router.Poll(window);
        Check(!router.TownInput.Menu(TownAction.Up), "The keyboard Up repeated after release.");
        window.ScanKeys[200] = true;
        window.ScanPressed[200] = true;
        router.Poll(window);
        Check(router.TownInput.Menu(TownAction.Up), "A fresh keyboard Up tap was blocked in the same window.");
    }

    private static ShopStock TestStock()
    {
        byte[] image = new byte[ShopCatalog.Count * ShopCatalog.RecordSize];
        BinaryPrimitives.WriteInt32LittleEndian(image, 1);
        BinaryPrimitives.WriteInt32LittleEndian(image.AsSpan(4), 0);
        BinaryPrimitives.WriteInt32LittleEndian(image.AsSpan(104), 10);
        return ShopStock.FromCatalog(ShopCatalog.Parse(image), 0);
    }

    private static void NestedWindowsRetireHeldDirections()
    {
        var bindings = ControlBindings.Parse(new byte[64]);
        var pads = new Pads();
        var window = new InputTestWindow();
        using var router = new InputRouter(ControlProfile.Defaults(bindings), bindings, pads);
        pads.Submit(0, Neutral, Environment.TickCount64);
        router.Poll(window);
        CheckNestedBoundary(router, window, pads, NavigationWindow.StatusEquipmentList, NavigationWindow.StatusEquipmentDialog,
            Neutral with { Buttons = (ushort)GamepadButtons.DpadDown }, TownAction.Down, Environment.TickCount64 - 1000);
        CheckNestedBoundary(router, window, pads, NavigationWindow.StatusDetail, NavigationWindow.StatusTextDescription,
            Neutral with { LX = -30000 }, TownAction.Left, Environment.TickCount64 - 1000);
    }

    private static void CheckNestedBoundary(
        InputRouter router,
        InputTestWindow window,
        Pads pads,
        NavigationWindow parent,
        NavigationWindow child,
        PadSample heldSample,
        TownAction menuAction,
        long time)
    {
        router.SetNavigationScope(0, 5, false, parent);
        pads.Submit(0, heldSample, time);
        router.Poll(window);
        router.SetNavigationScope(0, 5, false, child);
        router.Poll(window);
        Check(!router.TownInput.Menu(menuAction, allowRepeat: true),
            $"A held direction crossed {parent} into {child}.");
        pads.Submit(0, Neutral, time + 1);
        router.Poll(window);
        pads.Submit(0, heldSample, time + 2);
        router.Poll(window);
        Check(router.TownInput.Menu(menuAction), $"A fresh direction did not work in {child} after release.");
    }

    private static ItemCatalog TestItems()
    {
        byte[] image = new byte[ItemCatalog.DescriptionOffset + ItemCatalog.Count * 310];
        BinaryPrimitives.WriteInt32LittleEndian(image.AsSpan(30, 4), 0);
        BinaryPrimitives.WriteInt32LittleEndian(image.AsSpan(46, 4), 20);
        return ItemCatalog.Parse(image);
    }

    private static PadSample Neutral => new(true, 0, 0, 0, 0, 0, 0, 0);

    private static void Check(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException("Shop navigation: " + message);
    }
}
