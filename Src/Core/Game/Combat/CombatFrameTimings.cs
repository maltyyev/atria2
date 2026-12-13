#if ATRIA_FRAME_STATS
using System.Diagnostics;

namespace Atria.Core.Game.Combat;

/// <summary>Measures completed game frames by net HP loss without logging or allocating during hits.</summary>
internal sealed class CombatFrameTimings
{
    private readonly Group damage = new(), other = new();
    private int[]? health;
    private long previous, drawing, audio, audioBeforeDraw, longestSound;
    private int soundId, collections;

    internal void Sound(int id, long started)
    {
        long elapsed = Stopwatch.GetTimestamp() - started;
        audio += elapsed;
        if (elapsed <= longestSound) return;
        longestSound = elapsed;
        soundId = id;
    }

    internal void BeginDraw()
    {
        drawing = Stopwatch.GetTimestamp();
        audioBeforeDraw = audio;
    }

    internal void EndDraw(IReadOnlyList<CombatActorImage> actors)
    {
        if (drawing == 0) return; // Cached presentation without a logical update.
        long end = Stopwatch.GetTimestamp();
        int currentCollections = GC.CollectionCount(0);
        health ??= new int[actors.Count];
        bool lostHealth = false;
        for (int i = 0; i < actors.Count; i++)
        {
            int current = actors[i].State.Health;
            lostHealth |= current < health[i];
            health[i] = current;
        }

        if (previous != 0)
        {
            // Some particle sounds are triggered inside drawing. Count them in audio only.
            long draw = end - drawing - (audio - audioBeforeDraw);
            (lostHealth ? damage : other).Record(end - previous, audio, draw, currentCollections != collections, longestSound, soundId);
        }

        collections = currentCollections;
        previous = end;
        drawing = audio = longestSound = 0;
    }

    internal void Report()
    {
        damage.Report("hpLoss");
        other.Report("other");
    }

    private sealed class Group
    {
        private int frames, slow, slowAudio, slowDraw, slowGc, soundId;
        private long maxGap, maxDraw, maxAudio, maxSound;

        internal void Record(long gap, long audio, long draw, bool collected, long sound, int id)
        {
            frames++;
            if (gap > Stopwatch.Frequency / 20)
            {
                slow++;
                if (audio > Stopwatch.Frequency / 100) slowAudio++;
                if (draw > Stopwatch.Frequency / 40) slowDraw++;
                if (collected) slowGc++;
            }

            maxGap = Math.Max(maxGap, gap);
            maxDraw = Math.Max(maxDraw, draw);
            maxAudio = Math.Max(maxAudio, audio);
            if (sound <= maxSound) return;
            maxSound = sound;
            soundId = id;
        }

        internal void Report(string group)
        {
            static long Ms(long ticks) => ticks * 1000 / Stopwatch.Frequency;
            Console.WriteLine($"CombatStats group={group} frames={frames} over50={slow} slowAudioOver10={slowAudio} slowDrawOver25={slowDraw} slowGc={slowGc} maxMs={Ms(maxGap)} maxDrawMs={Ms(maxDraw)} maxAudioMs={Ms(maxAudio)} maxSoundMs={Ms(maxSound)} soundId={soundId}.");
        }
    }
}
#endif
