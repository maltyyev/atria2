using Atria.Core.Contracts.Input;
using Atria.Core.Game.State;
using Atria.Core.Persistence;
using Atria.Core.Persistence.Profiles;
using Atria.Core.Presentation.Controls;
using Atria.Core.Presentation.Profiles;
using Atria.Core.Resources;
using Atria.Core.Runtime;
using Atria.Core.Runtime.Input;
using Tests.Core.Input;
using Tests.Core.Persistence;

namespace Tests.Core;

public static class CoreProbeChecks
{
    public static void Run()
    {
        Timing.SceneSchedulerTests.Run();
        Console.WriteLine(Tests.Core.Presentation.ArtworkSceneAssetsTests.Run());
        InputEdges();
        Console.WriteLine(GamepadRearmTests.Run());
        Console.WriteLine(ShopNavigationScopeTests.Run());
        MenuRowActions();
        MobileProfileNameAndStaleAction();
        SaveCodec();
        Console.WriteLine("Core-only checks passed.");
    }

    private static void InputEdges()
    {
        var legacy = ControlBindings.Parse(new byte[64]);
        var profile = new ControlProfile();
        profile.Players[0].PadSlot = -1;
        profile.Players[0].Set(GameAction.Attack, InputBinding.Key(30));
        using var input = new InputRouter(profile, legacy, new DisconnectedGamepads());
        var keys = new bool[256];
        var pressed = new bool[256];
        var mouse = new bool[3];

        keys[30] = true;
        input.Poll(keys, pressed, mouse, true, 1);
        if (!input.Press(0, GameAction.Attack) || input.Press(0, GameAction.Attack))
            throw new InvalidOperationException("Input edge was not consumed once.");
        keys[30] = false;
        input.Poll(keys, pressed, mouse, true, 2);
        keys[30] = true;
        input.Poll(keys, pressed, mouse, true, 3);
        if (!input.Press(0, GameAction.Attack))
            throw new InvalidOperationException("Input edge did not re-arm after release.");
    }

    private static void SaveCodec()
    {
        var state = new GameState { Money = 1234, Score = 5678, Mode = 300 };
        state.Globals[999] = -123;
        state.Events[999] = 456;
        byte[] image = NativeGameStateCodec.Encode(state);
        GameState decoded = NativeGameStateCodec.Decode(image);
        if (decoded.Money != state.Money || decoded.Score != state.Score || decoded.Mode != state.Mode || decoded.Globals[999] != -123 || decoded.Events[999] != 456)
            throw new InvalidOperationException("Core save codec did not preserve representative state.");

        image[0] = 0;
        try
        {
            NativeGameStateCodec.Decode(image);
            throw new InvalidOperationException("Core save codec accepted an invalid scalar schema.");
        }
        catch (InvalidDataException)
        {
        }
    }

    private static void MenuRowActions()
    {
        var panel = new ControlPanel(null!, null!);
        int value = 0;
        ControlRow[] rows =
        [
            new("Action", "", () => value = 7, Id: "action"),
            new("Selector", "0", Adjust: direction => value += direction, Id: "selector")
        ];

        if (!panel.SelectRow(rows, "selector") || panel.Selection != 1
            || !panel.AdjustRow(rows, "selector", 1) || value != 1
            || !panel.ActivateRow(rows, "selector") || value != 2
            || !panel.ActivateRow(rows, "action") || value != 7
            || panel.ActivateRow(rows, "") || panel.SelectRow(rows, "missing"))
            throw new InvalidOperationException("Control panel stable row actions failed.");

        var longRows = Enumerable.Range(0, 15).Select(i => new ControlRow("Row", "", Id: $"row.{i}")).ToArray();
        if (!panel.SelectRow(longRows, "row.14") || panel.Selection != 14 || panel.Scroll != 3)
            throw new InvalidOperationException("Control panel row selection did not keep the selected row visible.");

        try
        {
            panel.AdjustRow(rows, "selector", 0);
            throw new InvalidOperationException("Control panel accepted a non-step adjustment.");
        }
        catch (ArgumentOutOfRangeException)
        {
        }
    }

    private static void MobileProfileNameAndStaleAction()
    {
        var editor = new ProfileNameEditor("Profile1");
            editor.ReplaceText("");
            editor.Accept();
            Check(!editor.Closed && editor.Text == "" && editor.Error.Length > 0,
                "an empty native profile submit replaces the previous name and keeps the editor open");
            editor.ReplaceText("   ");
            editor.Accept();
            Check(!editor.Closed && editor.Text == "   ",
                "a whitespace-only native profile submit remains visible for correction");

            string fortyGraphemes = string.Concat(Enumerable.Repeat("я\u0301", PlayerProfileRules.MaximumNameLength));
            editor.ReplaceText(fortyGraphemes);
            editor.Accept();
            Check(editor.Closed && editor.Result is not null
                && new System.Globalization.StringInfo(editor.Result).LengthInTextElements == PlayerProfileRules.MaximumNameLength,
                "a Unicode name at the forty-grapheme limit is accepted");

            editor = new ProfileNameEditor("Old name");
            string tooLong = string.Concat(Enumerable.Repeat("я\u0301", PlayerProfileRules.MaximumNameLength + 1));
            editor.ReplaceText(tooLong);
            editor.Accept();
            Check(!editor.Closed && editor.Text == tooLong && editor.Error.Length > 0,
                "an overlong Unicode submit keeps the full field value and editor open");
            editor.ReplaceText("Ёлка 🌿");
            editor.Accept();
            Check(editor.Closed && editor.Result == "Ёлка 🌿",
                "a full-text Unicode profile submit preserves valid non-ASCII text");

            editor = new ProfileNameEditor("Do not write");
            var bindings = ControlBindings.Parse(new byte[64]);
            using (var input = new InputRouter(ControlProfile.Defaults(bindings), bindings, new DisconnectedGamepads()))
            {
                var keys = new bool[256];
                var pressed = new bool[256];
                keys[1] = true;
                input.Poll(keys, pressed, new bool[3], true, 1);
                editor.Update(input, "");
            }

            Check(editor.Closed && editor.Result is null,
                "canceling profile name entry closes without producing a profile name");

            var controller = new SaveLoadMenuController();
            var emitted = new List<SaveLoadMenuCommand>();
            controller.Enter(SaveLoadMenuKind.Save, 0, emitted.Add);
            controller.SetCount(1);
            var slots = new[] { LegacySlotMetadata.Empty(ReadOnlySpan<byte>.Empty) };
            controller.Input(new(Accept: true), slots, emitted.Add); // First Activate opens confirmation.
            var guard = new MobileMenuCommandGuard();
            const ulong staleContext = 41;
            Check(guard.Allows(staleContext) && controller.Confirmation,
                "the first save-row tap enters confirmation in its original context");
            guard.Invalidate(staleContext); // The modal has opened before the new snapshot is published.
            if (guard.Allows(staleContext))
            {
                controller.Input(new(Accept: true), slots, emitted.Add);
            }

            Check(controller.Confirmation && !controller.PendingOperation
                && emitted.All(command => command.Kind != SaveLoadMenuEffect.SaveSlot),
                "a stale second Activate cannot confirm or write the selected save");
        static void Check(bool value, string message)
        {
            if (!value) throw new InvalidOperationException("Mobile menu: " + message);
        }
    }

    private sealed class DisconnectedGamepads : IGamepadDevice
    {
        public PadSample Read(int slot) => default;
        public void Vibrate(int slot, ushort left, ushort right) { }
    }
}

internal static class Program
{
    private static void Main(string[] args)
    {
        if (args is ["--scheduler-cost"])
        {
            Timing.SceneSchedulerTests.Measure();
            return;
        }
#if ATRIA_FRAME_STATS
        if (args is [var interfaceRoot, "--scene-pixel-cost"])
        {
            Presentation.ScenePixelCost.Run(interfaceRoot);
            return;
        }
        if (args is [var pixelAssets, "--combat-pixel-cost", var pixelTrace, "all" or "60" or "none" or "send-all" or "send-60"])
        {
            Combat.CombatReplay.MeasurePixels(pixelAssets, pixelTrace, args[3]);
            return;
        }
        if (args is [var assets, "--record-combat-b"])
        {
            Combat.CombatReplay.Record(assets, Console.Out);
            return;
        }
        if (args is [var replayAssets, "--replay-combat-b" or "--combat-display-rates", var trace])
        {
            Combat.CombatReplay.Replay(replayAssets, trace, args[1] == "--combat-display-rates");
            return;
        }
#endif
        if (args is [var costAssets, "--combat-cost"])
        {
            Combat.CombatReplay.Measure(costAssets);
            return;
        }
        if (args is [var root, "--combat-bursts", var seed, var passes, var seconds, "auto" or "manual"])
        {
            Combat.CombatBurstComparison.Run(root, uint.Parse(seed), int.Parse(passes), int.Parse(seconds), args[5] == "auto");
            return;
        }
        CoreProbeChecks.Run();
        if (args.Length == 0)
        {
            return;
        }

        if (args.Length != 2)
        {
            throw new ArgumentException("Pass the original resource and music roots.");
        }

#if ATRIA_FRAME_STATS
        Combat.CombatResponseTests.Run(args[0]);
#endif
        PortableTestSuite.Run(args[0], args[1]);
    }
}
