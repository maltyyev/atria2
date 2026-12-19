using System.Buffers.Binary;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using Atria.Core.Contracts.Audio;
using Atria.Core.Game.Combat;
using Atria.Core.Game.Exploration;
using Atria.Core.Game.Progression;
using Atria.Core.Game.State;
using Atria.Core.Presentation.Combat;
using Atria.Core.Presentation.Exploration;
using Atria.Core.Resources;
using Atria.Core.Resources.Audio;
using Atria.Core.Runtime.Audio;

namespace Tests.Core.Combat;

// Diagnostic observation of actual resources and connected logic; not a reference-parity assertion.
public static class CombatEncounterDiagnostic
{
    public static string Run(string root, bool diagnostic = true)
    {
        var random = new LegacyRandom(1);
        var held = new HashSet<byte>();
        uint now = 1000;
        using var entry = Open(root, random, 123);
        var host = Start(root, entry, random, held, () => now);
        if (diagnostic)
        {
            Console.WriteLine("Diagnostic: scripted scene2, native initial party, both members selected, seed123, supplied 1ms opportunities; NOT original cadence evidence.");
        }

        var observer = new HitObserver(host, entry.Runtime, diagnostic);
        var coordinator = new CombatSerialCoordinator(observer, host.Ui.Schedule);
        held.Add(30);
        coordinator.OuterOpportunity(() => now);
        held.Clear();
        int[] attacks = new int[entry.Runtime.Actors.Count];
        int[] previousHp = entry.Runtime.Actors.Select(a => Read(a.State, 0x170)).ToArray();
        bool enemyDamaged = false, partyDamaged = false;
        uint limit = diagnostic ? 601000u : 121000u;
        for (now = 1001; now <= limit && !coordinator.Completed; now++)
        {
            coordinator.OuterOpportunity(() => now);
            for (int i = 0; i < previousHp.Length; i++)
            {
                int hp = Read(entry.Runtime.Actors[i].State, 0x170);
                if (hp < previousHp[i])
                {
                    if (i < entry.Runtime.Scene.PartyStartIndex)
                    {
                        enemyDamaged = true;
                    }
                    else
                    {
                        partyDamaged = true;
                    }
                }

                previousHp[i] = hp;
            }

            if (!diagnostic && enemyDamaged && partyDamaged)
            {
                break;
            }

            for (int i = 0; i < attacks.Length; i++)
            {
                if (Read(entry.Runtime.Actors[i].State, 0xb1) == 6)
                {
                    attacks[i]++;
                }
            }

            if (!diagnostic || now % 10000 != 0)
            {
                continue;
            }

            Console.WriteLine($"time={now} frames={coordinator.FrameSerial} randomCalls={random.Calls} result={coordinator.TerminalResult}");
            for (int i = 0; i < attacks.Length; i++)
            {
                var a = entry.Runtime.Actors[i];
                if (a.Binding is null)
                {
                    continue;
                }

                CombatActorState f = a.State;
                Console.WriteLine($"actor={i} type={a.Binding.Info.Type} active={Read(f, 0x224)} hp={Read(f, 0x170)} x={Read(f, 0x98)} y={Read(f, 0x78)} ad={Read(f, 0xad):X} motion={Read(f, 0xb1)} frame={a.Animation!.FrameIndex} target={entry.Runtime.TargetIndices[i]} attackSamples={attacks[i]} atkDeadline={Read(f, 0x329)} alive={Read(f, 0x1ec)} dd={f.HitLatch}");
            }
        }

        if (diagnostic)
        {
            Console.WriteLine($"Diagnostic finished time={now} result={coordinator.TerminalResult} hitCandidates={observer.Candidates} eligible={observer.Eligible}");
        }

        if (!enemyDamaged || !partyDamaged)
        {
            throw new InvalidOperationException("Actual-resource encounter did not produce both enemy and party damage through the connected animation/geometry/hit pipeline.");
        }

        return "Actual SBATTL02 encounter: ordinary AI/animation/hit execution damages both teams; no injected damage or outcome. Cadence/reference parity remains unverified.";
    }

    private static CombatEntryPreparation Open(string root, LegacyRandom random, uint seed) =>
        new(root, new(FixedEncounterKind.Scripted, 2), random, () => seed, 1000, _ => new Voice(), _ => { });

    /// <summary>Both diagnostic paths use the starting party, real controls and a silent presentation host.</summary>
    private static CombatExecutionHost Start(string root, CombatEntryPreparation entry, LegacyRandom random,
        HashSet<byte> held, Func<uint> clock)
    {
        var items = ItemCatalog.Parse(File.ReadAllBytes(Path.Combine(root, "ATITEM.DAT")));
        var state = InitialGameState.Create(items, LegacyTextTables.ParseMessages(File.ReadAllBytes(Path.Combine(root, "TEXTmsg.dat"))));
        var selection = new CombatPartySelection(state, 1);
        foreach (var command in new[] { CombatSelectionInput.Toggle, CombatSelectionInput.Next,
                     CombatSelectionInput.Toggle, CombatSelectionInput.Finish })
            selection.ApplyInput((_, key) => key == command, _ => { });
        selection.Commit(state);
        entry.BindSelectedParty(selection, 0, clock());
        var bindings = ControlBindings.Parse(File.ReadAllBytes(Path.Combine(root, "BATTLE.CFG")));
        return new CombatExecutionHost(root, entry, state, random, bindings, new CombatScanInput(held.Contains),
            () => -10000, new Transport(), clock, clock());
    }

    /// <summary>Record fifteen simulated seconds per seed. One opening input, then no player actions.</summary>
    public static void RecordBaseline(string root, TextWriter output)
    {
        output.WriteLine("seed,step_ms,passes,cached_ms,frames,cached_presents,first_damage_ms,party_damage,enemy_damage,rng_calls,frame_sha256,state_sha256");
        string reference = Replay(123);
        if (Replay(123, waitForIdle: true) != reference)
            throw new InvalidOperationException("Waiting in idle periods changed combat.");
        if (Replay(123, passes: 8, writeRow: false) != Replay(123, passes: 8, waitForIdle: true))
            throw new InvalidOperationException("Waiting between repeated passes changed combat.");
        foreach (int period in new[] { 8, 16, 33 })
            if (Replay(123, cached: period) != reference)
                throw new InvalidOperationException($"Cached redraws every {period} ms changed combat.");
        Replay(123, passes: 2);
        Replay(123, step: 5);
        if (Replay(123) != reference) throw new InvalidOperationException("Identical combat inputs diverged.");
        for (uint seed = 1; seed <= 100; seed++) Replay(seed);

        string Replay(uint seed, int step = 1, int passes = 1, int cached = 0, bool waitForIdle = false, bool writeRow = true)
        {
            var random = new LegacyRandom(1);
            var held = new HashSet<byte>();
            uint now = 1000;
            using var entry = Open(root, random, seed);
            var host = Start(root, entry, random, held, () => now);
            held.Add(30);
            var actors = entry.Runtime.Actors;
            int[] previous = actors.Select(actor => actor.State.Health).ToArray();
            int party = 0, enemies = 0, first = -1, presented = 0;
            using var frames = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
            using var states = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
            bool afterRender = false;
            bool waitedBetweenPasses = false;
            int resumeAt = 0;
            for (int t = 0; t <= 15000 && !host.Coordinator.Completed; t += step)
            {
                if (t < resumeAt) continue;
                now = 1000 + (uint)t;
                for (int pass = 0; pass < passes && !host.Coordinator.Completed && t >= resumeAt; pass++)
                {
                    var result = host.OuterOpportunity();
                    held.Clear();
                    if (waitForIdle && !result.LogicalFrameProduced)
                    {
                        int budget = afterRender ? host.IdleWaitBudget(now) : host.SettledWaitBudget(now);
                        if (budget > 0)
                        {
                            resumeAt = t + budget;
                            waitedBetweenPasses |= !afterRender;
                        }
                    }
                    afterRender = result.LogicalFrameProduced;
                    if (result.LogicalFrameProduced)
                        frames.AppendData(MemoryMarshal.AsBytes(host.Execution.CachedFrame.Span));
                    for (int i = 0; i < actors.Count; i++)
                    {
                        var actor = actors[i].State;
                        int damage = Math.Max(0, previous[i] - actor.Health);
                        if (first < 0 && damage > 0) first = t;
                        if (i >= entry.Runtime.Scene.PartyStartIndex) party += damage;
                        else enemies += damage;
                        previous[i] = actor.Health;
                        if (!result.LogicalFrameProduced) continue;
                        ReadOnlySpan<int> sample = [t, i, actor.Health, actor.DisplayedHealth, actor.Mana, actor.AnchorX,
                            actor.Depth, actor.Motion, actor.ActionFlags, actor.Active, entry.Runtime.TargetIndices[i], unchecked((int)random.State)];
                        states.AppendData(MemoryMarshal.AsBytes(sample));
                    }
                }
                if (cached > 0 && t % cached == 0 && host.PresentCached()) presented++;
            }
            string digest = $"{first},{party},{enemies},{random.Calls},{Convert.ToHexString(frames.GetHashAndReset())},{Convert.ToHexString(states.GetHashAndReset())}";
            if (waitForIdle && resumeAt == 0) throw new InvalidOperationException("Replay never exercised an idle wait.");
            if (waitForIdle && passes > 1 && !waitedBetweenPasses)
                throw new InvalidOperationException("Replay never exercised a repeated-pass wait.");
            if (!waitForIdle && writeRow) output.WriteLine($"{seed},{step},{passes},{cached},{host.Coordinator.FrameSerial},{presented},{digest}");
            return digest;
        }
    }

    private static int Read(object f, int at) => LegacyActorFixture.ReadInt32LittleEndian(f.FixtureSpan(at, 4));
    private sealed class Transport : ICombatPresentationHost
    {
        public void PumpEventsAndMusic()
        {
        }

        public void BeginInputSample(uint milliseconds)
        {
        }

        public void CompleteFrameInput()
        {
        }

        public void Present(ReadOnlySpan<ushort> pixels)
        {
        }
    }

    private sealed class Voice : IBufferedSoundEffect
    {
        public void SetCurrentVolume(int value)
        {
        }

        public void Play()
        {
        }

        public void StopAll()
        {
        }

        public void Dispose()
        {
        }
    }

    private sealed class HitObserver(ICombatSerialHost inner, CombatSceneRuntime runtime, bool verbose) : ICombatSerialHost
    {
        public long Candidates, Eligible;
        public bool ActiveMagic => inner.ActiveMagic;

        public void PumpEventsAndMusic() => inner.PumpEventsAndMusic();
        public CombatFrameResult ActorPass(uint now) => inner.ActorPass(now);
        public void HitPass(uint now)
        {
            for (int i = 0; i < runtime.Actors.Count; i++)
            {
                var a = runtime.Actors[i];
                var f = a.State;
                if (a.Animation is null || f.HitLatch == 0 || Read(f, 0xb1) != 6)
                {
                    continue;
                }

                Candidates++;
                if (verbose && Candidates <= 10)
                {
                    Console.WriteLine($"HIT time={now} actor={i} frame={a.Animation.BoundFrameIndex} ad={Read(f, 0xad):X} team={f.Team} rect={Short(f, 0xff)},{Short(f, 0x101)},{Short(f, 0x103)},{Short(f, 0x105)} flags={a.Animation.CurrentFrame.FinalDword:X} priority={a.Animation.CurrentFrame.Words[9]}");
                }

                for (int j = 0; j < runtime.Actors.Count; j++)
                {
                    var d = runtime.Actors[j];
                    if (d.Animation is null)
                    {
                        continue;
                    }

                    if (CombatHitEligibility.CanHit(i, j, f, a.Binding!.Info.Type, a.Animation.CurrentFrame, d.State, d.Animation.CurrentFrame))
                    {
                        Eligible++;
                    }

                    if (verbose && Candidates <= 10 && f.Team != d.State.Team)
                    {
                        Console.WriteLine($" target={j} hurt={Short(d.State, 0x107)},{Short(d.State, 0x109)},{Short(d.State, 0x10b)},{Short(d.State, 0x10d)} dy={Read(d.State, 0x78) - Read(f, 0x78)} priority={Read(d.State, 0x11c)} flags={d.Animation.CurrentFrame.FinalDword:X}");
                    }
                }
            }

            inner.HitPass(now);
        }

        private static short Short(object f, int at) => LegacyActorFixture.ReadInt16LittleEndian(f.FixtureSpan(at, 2));
        public void ProcessDebugHeldKeys(uint now) => inner.ProcessDebugHeldKeys(now);
        public bool QueryNativePauseToggle() => inner.QueryNativePauseToggle();
        public void AdvanceVisualState(uint now, bool presenting) => inner.AdvanceVisualState(now, presenting);
        public void ProcessFrameInput(uint now, CombatRenderSchedule schedule) => inner.ProcessFrameInput(now, schedule);
        public void PresentCachedFrame() => inner.PresentCachedFrame();
    }
}
