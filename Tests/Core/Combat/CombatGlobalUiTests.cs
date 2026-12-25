using Atria.Core.Game.Combat;
using Atria.Core.Presentation.Combat;
using Atria.Core.Resources.Localization;

namespace Tests.Core.Combat;

public static class CombatGlobalUiTests
{
    public static string Run(string root)
    {
        var assets = CombatGlobalUiAssets.Load(root);
        var schedule = new CombatRenderSchedule(0);
        var ui = new CombatGlobalUiRuntime(schedule, assets.Messages);
        var queried = new List<byte>();
        bool EandQ(byte scan)
        {
            queried.Add(scan);
            return scan is 0x12 or 0x10;
        }

        Check(ui.Advance(EandQ, 1, 1) == 0 && schedule.Period == 25 && queried.SequenceEqual(new byte[] { 0x12, 0x10 }), "E and Q independently win their lazy branches; bounded speed still refreshes settings.");
        Check(schedule.SettingsNoticeDeadline == 5001 && ui.SettingsNoticeVisible, "Speed/detail share the same notice deadline.");
        queried.Clear();
        bool RandW(byte scan)
        {
            queried.Add(scan);
            return scan is 0x13 or 0x11;
        }

        Check(ui.Advance(RandW, 2, 0) == 1 && schedule.Period == 45 && queried.SequenceEqual(new byte[] { 0x12, 0x13, 0x10, 0x11 }), "R/W are queried only when the preceding key returns false.");
        bool None(byte _) => false;
        ui.Advance(None, 5002, 1);
        Check(!ui.SettingsNoticeVisible, "Settings notice excludes its exact deadline.");
        Check(ui.ShowRankNotice(3) && ui.NoticeText.Span.SequenceEqual(assets.Messages.Ranks[3].Span) && ui.NoticeX == 410 && ui.NoticeY == 70, "Rank notice selects the exact first BATTLE group and restarts the shared slider.");
        Check(!ui.ShowRankNotice(5) && ui.NoticePhase == 1, "Native out-of-range upper bound preserves existing notice.");
        ui.Advance(None, 0, 1);
        Check(ui.NoticeX == 410, "Notice deadline equality does not move.");
        uint now = 1;
        int oldX = 410;
        while (ui.NoticePhase == 1)
        {
            oldX = ui.NoticeX;
            ui.Advance(None, now, 1);
            if (ui.NoticePhase == 1)
            {
                int x = ui.NoticeX;
                ui.Advance(None, ui.NoticeDeadline, 1);
                Check(ui.NoticeX == x, "Movement deadline comparison is strict.");
            }

            now += 31;
        }

        int threshold = (80 - assets.Messages.Ranks[3].Length) * 4;
        Check(ui.NoticePhase == 2 && ui.NoticeX <= threshold && oldX > threshold, "Slider stops on the first ten-pixel step crossing byte-length centering threshold.");
        uint dwell = ui.NoticeDeadline;
        int dwellX = ui.NoticeX;
        ui.Advance(None, dwell, 1);
        Check(ui.NoticePhase == 2 && ui.NoticeX == dwellX, "Dwell includes deadline equality.");
        ui.Advance(None, dwell + 1, 1);
        Check(ui.NoticePhase == 3 && ui.NoticeX == dwellX, "Dwell expiry switches phase without moving.");
        ui.Advance(None, dwell + 1, 1);
        Check(ui.NoticeX == dwellX - 10, "Next exiting opportunity moves with the retained elapsed deadline.");
        now = dwell + 32;
        while (ui.NoticePhase != 0)
        {
            ui.Advance(None, now, 1);
            now += 31;
        }

        Check(ui.NoticeX < 10, "Exiting notice clears only after passing x10.");
        Check(ui.ShowConsumedItemNotice(5) && ui.NoticeText.Span.SequenceEqual(assets.Messages.Items[5].Span) && ui.NoticeDeadline == 0, "Item notice replaces rank notice using BATTLE group1 slot5, resetting its deadline.");
        ushort[] image = new ushort[640 * 480];
        var raster = new CombatGlobalUiRaster(assets);
        int phase = ui.NoticePhase, xBefore = ui.NoticeX;
        raster.Draw(ui.Capture(true, true), image);
        ushort[] cached = image.ToArray();
        Array.Clear(image);
        raster.Draw(ui.Capture(true, true), image);
        Check(image.SequenceEqual(cached) && image.Any(p => p == 0xffe0) && phase == ui.NoticePhase && xBefore == ui.NoticeX, "Actual small-font automation/pause rendering repeats without advancing UI state.");
        Array.Clear(image);
        raster.Draw(ui.Capture(true, false), image);
        Check(!image.SequenceEqual(cached), "Pause label follows the externally owned native pause flag.");
        string text = CombatGlobalUiRaster.FormatSettings(3, 225);
        Check(text == "Детализация 3  Интервал 225", "Localized settings retain distinct detail and interval values.");
        CheckSettings(root, raster, image);
        return "Combat global UI: lazy speed/detail priority, shared deadline, strict sliding/dwell phases, pause and actual BATTLE/ENG1 raster passed.";
    }

    private static void CheckSettings(string root, CombatGlobalUiRaster raster, ushort[] image)
    {
        var frame = new CombatUiFrame(default, 0, 0, false, false, true, 3, 225);
        Array.Clear(image);
        raster.Draw(frame, image);
        var first = image.ToArray();
        Check(first.Contains((ushort)0xffe0), "Settings notice must be visible.");
        long start = GC.GetAllocatedBytesForCurrentThread();
        for (int i = 0; i < 200; i++)
            raster.Draw(frame, image);
        long bytes = GC.GetAllocatedBytesForCurrentThread() - start;
        Check(bytes == 0, $"200 unchanged settings draws allocated {bytes} bytes.");

        bool MatchesFirst(CombatUiFrame current)
        {
            Array.Clear(image);
            raster.Draw(current, image);
            return image.AsSpan().SequenceEqual(first);
        }

        Check(!MatchesFirst(frame with { VisualDetail = 2 }) && MatchesFirst(frame), "Detail refreshes the notice.");
        Check(!MatchesFirst(frame with { Period = 205 }) && MatchesFirst(frame), "Interval refreshes the notice.");
        var previous = GameText.Current;
        try
        {
            GameText.Use(new LocalizationCatalog(Path.Combine(root, "..", "Localization"), LocalizationCatalog.BelarusianLanguage));
            Check(!MatchesFirst(frame), "A language switch refreshes the visible settings.");
        }
        finally
        {
            GameText.Use(previous);
        }
        Check(MatchesFirst(frame), "Switching back restores the same pixels.");
    }

    private static void Check(bool condition, string message)
    {
        if (!condition)
        {
            throw new InvalidOperationException(message);
        }
    }
}
