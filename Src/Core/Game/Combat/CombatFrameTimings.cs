#if ATRIA_FRAME_STATS
using System.Diagnostics;
using Atria.Core.Game.Exploration;

namespace Atria.Core.Game.Combat;

/// <summary>Measures completed game frames by net HP loss without logging or allocating during hits.</summary>
internal sealed class CombatFrameTimings
{
    private readonly Group damage = new(), other = new();
    private readonly long initialHeap = GC.GetTotalMemory(false);
    private readonly int initialCollections = GC.CollectionCount(0);
    private readonly long initialThreadBytes = GC.GetAllocatedBytesForCurrentThread();
    private int[]? health;
    private long previous, drawing, audio, audioBeforeDraw, longestSound;
    private int soundId, collections;
    private long stamp, window, focus, music, status, input, actors, hits, composed, handoff, presenting;
    private int countdown, samples, actorSamples, randomPasses, repeated, renders;
    private ulong initialCalls;
    private long idleTicks, idleBudget;
    private int idleWaits;
    internal bool Sampling { get; private set; }

    // Use a different pass from CombatSamples so timing individual actors does not inflate actorsUs.
    internal bool SampleDecisions => countdown == 128;
    private int decisions, spellChecks, airChecks, airEngaged, targets;
    private long decisionStart, decisionTicks, longestDecision, spellTicks, airTicks, targetTicks;

    internal void BeginDecision()
    {
        decisions++;
        decisionStart = stamp = Stopwatch.GetTimestamp();
    }

    internal void SpellChecked()
    {
        spellTicks += Split();
        spellChecks++;
    }

    internal void AirChecked(bool engaged)
    {
        airTicks += Split();
        airChecks++;
        if (engaged) airEngaged++;
    }

    internal void TargetSelected()
    {
        targetTicks += Split();
        targets++;
    }

    internal void EndDecision()
    {
        long elapsed = Stopwatch.GetTimestamp() - decisionStart;
        longestDecision = Math.Max(longestDecision, elapsed);
        decisionTicks += elapsed;
    }

    internal void IdleWait(long start, int milliseconds)
    {
        idleTicks += Stopwatch.GetTimestamp() - start;
        idleBudget += milliseconds;
        idleWaits++;
    }

    /// <summary>Use an odd stride to sample both phases of the alternating music update.</summary>
    internal void BeginPass()
    {
        Sampling = --countdown <= 0;
        if (!Sampling) return;
        countdown = 257;
        samples++;
        stamp = Stopwatch.GetTimestamp();
    }

    private long Split()
    {
        long now = Stopwatch.GetTimestamp(), ticks = now - stamp;
        stamp = now;
        return ticks;
    }

    internal void WindowPolled() => window += Split();
    internal void ControlsPolled() => focus += Split();
    internal void PumpFinished() => music += Split();
    internal void StatusUpdated() => status += Split();

    internal void InputSampled(uint now, uint previousSample, LegacyRandom random)
    {
        input += Split();
        if (now == previousSample) repeated++;
        initialCalls = random.Calls;
    }

    internal void ActorsUpdated(LegacyRandom random)
    {
        actors += Split();
        actorSamples++;
        if (random.Calls != initialCalls) randomPasses++;
    }

    internal void HitsChecked() => hits += Split();

    internal void BeginPresent()
    {
        if (drawing == 0) return;
        presenting = Stopwatch.GetTimestamp();
        composed += presenting - drawing;
        renders++;
    }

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
        handoff += end - presenting;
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
        static long Us(long ticks) => (long)(ticks * (1_000_000d / Stopwatch.Frequency));
        long threadBytes = GC.GetAllocatedBytesForCurrentThread() - initialThreadBytes;
        Console.WriteLine($"CombatMemory startBytes={initialHeap} endBytes={GC.GetTotalMemory(false)} collections={GC.CollectionCount(0) - initialCollections} threadBytes={threadBytes}.");
        Console.WriteLine($"CombatSamples passes={samples} sameMs={repeated} actorPasses={actorSamples} actorRng={randomPasses} windowUs={Us(window)} controlsUs={Us(focus)} musicUs={Us(music)} statusUs={Us(status)} inputUs={Us(input)} actorsUs={Us(actors)} hitsUs={Us(hits)}.");
        Console.WriteLine($"CombatRender frames={renders} composeUs={Us(composed)} presentUs={Us(handoff)}.");
        Console.WriteLine($"CombatIdle polls={idleWaits} budgetMs={idleBudget} waitedUs={Us(idleTicks)}.");
        Console.WriteLine($"CombatDecisions samples={decisions} totalUs={Us(decisionTicks)} maxUs={Us(longestDecision)} " +
            $"spellChecks={spellChecks} spellsUs={Us(spellTicks)} airChecks={airChecks} engaged={airEngaged} " +
            $"airUs={Us(airTicks)} targets={targets} targetUs={Us(targetTicks)}.");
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
