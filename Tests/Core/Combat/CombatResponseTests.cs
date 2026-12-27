#if ATRIA_FRAME_STATS
using Atria.Core.Contracts.Host;
using Atria.Core.Contracts.Input;
using Atria.Core.Game.Combat;
using Atria.Core.Runtime.Input;
using Tests.Core.Input;

namespace Tests.Core.Combat;

internal static class CombatResponseTests
{
    private sealed class Pad : IGamepadDevice
    {
        internal PadSample State = new(true, 0, 0, 0, 0, 0, 0, 0);
        public PadSample Read(int slot) => slot == 0 ? State : default;
        public void Vibrate(int slot, ushort left, ushort right) { }
    }

    internal static void Run(string root)
    {
        var probe = new CombatResponseProbe();
        using var trial = new CombatBurstComparison.Trial(root, 1_839_214_261);
        var pad = new Pad();
        var window = new InputTestWindow();
        using var router = new InputRouter(ControlProfile.Defaults(trial.Bindings), trial.Bindings, pad)
            { InBattle = true, CombatRead = probe.Read };
        router.SetMobileContext(9, MobileOverlayKind.Combat);
        trial.Input.Modern = router.CombatInput;
        var host = CombatReplay.Open(root, trial, false);
        host.Execution.Controller.Responses = probe;
        host.Ui.Schedule.Diagnostic80Hz = true;
        for (int i = 0; i < 440; i++)
        {
            pad.State = pad.State with { Buttons = i is 4 or 200 ? (ushort)GamepadButtons.X : (ushort)0,
                LX = i is >= 152 and < 199 ? (short)30000 : (short)0 };
            if (i == 340) window.SubmitTouchState(new(9, 0, 0, MobileTouchButtons.A));
            router.Poll(window);
            trial.Now = CombatBurstComparison.Start + (uint)(i * 25 / 2);
            if (!host.OuterOpportunity().LogicalFrameProduced) throw new InvalidDataException($"Step {i} missing.");
            probe.Published(i + 1, Environment.TickCount64);
            if (i % 2 == 0) continue;
            probe.Acquired(i + 1, Environment.TickCount64);
            if (probe.Acquired(i + 1, Environment.TickCount64)) throw new InvalidDataException("Duplicate copy.");
        }
        using var output = new StringWriter();
        probe.Report(output);
        var rows = output.ToString().Split('\n');
        if (!rows.Any(r => r.Contains("action=Attack ") && r.Contains("outcome=discarded"))
            || !rows.Any(r => r.Contains("first=201 ") && r.Contains("sequence=202 ")))
            throw new InvalidDataException(output.ToString());
        foreach (var (source, action) in new[] { ("Gamepad", "Attack"), ("Gamepad", "Right"), ("Touch", "Jump") })
            if (rows.Count(r => r.Contains($"device={source} ") && r.Contains($"action={action} ")
                    && r.Contains("outcome=copied")) != 1)
                throw new InvalidDataException(output.ToString());
    }
}
#endif
