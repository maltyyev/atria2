using System.Text;
using Atria.Core.Game.Combat;
using Atria.Core.Game.Progression;
using Atria.Core.Game.State;
using Atria.Core.Presentation.Combat;
using Atria.Core.Presentation.Sprites;
using Atria.Core.Resources;
using Atria.Core.Resources.Codecs;
using Atria.Core.Runtime.Timing;

namespace Tests.Core.Combat;

public static class CombatFrameSoundTests
{
    public static string Run(string resourceRoot)
    {
        CombatAnimationAssets assets = CombatAnimationAssets.Load(resourceRoot, "WARRIOR.ANI"u8);
        AnimationFrame strike = assets.Animation.Sequences[27].Frames[10];
        foreach ((string resource, int expectedSound) in new[] { ("50.inf", 7), ("TIGER4.inf", 4), ("TIGER5.inf", 4) })
        {
            CombatInfoCharacter info = CombatInfoDefinition.Load(resourceRoot, Encoding.ASCII.GetBytes(resource)).Characters[0];
            Check(Play(info, strike).SequenceEqual(new[] { expectedSound }), $"{resource}: defective strike preserves original effective sound.");
            Check(Play(info, assets.Animation.Sequences[27].Frames[6]).SequenceEqual(new[] { 181 }), "Valid character sound lookup remains unchanged.");

            var actor = new CombatActorImage { Binding = new CombatInfoBinding(0, 0, info, assets) };
            actor.Animation = new CombatAnimationCursor(actor.State, info, assets);
            actor.Animation.BeginSequenceCommand(27, 32, 0);
            actor.State.FrameIndex = 10;
            actor.Animation.RebindFromFrameCounter();
            List<int> runtimeSounds = [];
            var markers = new SceneScheduler(1);
            markers.Schedule(markers.Owner(0), actor.State.AnimationDeadline * 1000L, StepPhase.Actors, ScheduledAction.AttackMarker);
            Check(!markers.TryTake(31_999, out _), "Strike started early.");
            // The display missed several frames. Execute the original marker at its own time once.
            markers.RunBatch(100_000, step => CombatAnimationRuntime.Advance(actor, new GameState(),
                (uint)(step.DueUs / 1000), 0, () => 0, runtimeSounds.Add,
                _ => { }, (_, _) => { }, _ => { }, () => { }, new CombatCameraShake()));
            Check(runtimeSounds.SequenceEqual(new[] { expectedSound }) && actor.State.FrameIndex == 11 &&
                actor.State.HitLatch == 1 && actor.State.AnimationDeadline == 64 && !markers.TryTake(100_000, out _),
                "A skipped display lost, duplicated or retimed the real strike marker.");
            CheckSkippedPoses(actor, expectedSound);
        }

        using var archive = BinderArchive.Open(Path.Combine(resourceRoot, "ANI.000"));
        int invalidSlots = 0;
        foreach (BinderEntry entry in archive.Entries)
        {
            AnimationFile raw = AnimationFile.Decode(archive.ReadMember(entry.Index));
            foreach (AnimationSequence sequence in raw.Sequences)
            {
                foreach (AnimationFrame frame in sequence.Frames)
                {
                    if (frame.CharacterSoundSlot < 9)
                    {
                        continue;
                    }

                    invalidSlots++;
                    Check(entry.Name == "WARRIOR" && ReferenceEquals(frame, raw.Sequences[27].Frames[10]), "Only the verified WARRIOR frame has an invalid slot in the original archive.");
                    CombatInfoCharacter info = CombatInfoDefinition.Load(resourceRoot, "50.inf"u8).Characters[0];
                    bool rejected = false;
                    try
                    {
                        Play(info, frame);
                    }
                    catch (InvalidDataException)
                    {
                        rejected = true;
                    }
                    Check(rejected, "Uncorrected invalid sound slots must still fail validation.");
                    Check(frame.Words.SequenceEqual(strike.Words) && frame.FinalDword == strike.FinalDword,
                        "Combat correction must not alter animation timing, effects, motion or original words.");
                }
            }
        }
        Check(invalidSlots == 1, "Complete animation corpus contains exactly one known defective sound slot.");
        return "Combat frame sound regression: real WARRIOR strike, three INF variants, valid sound slot, complete ANI corpus and strict invalid-slot rejection passed.";
    }

    private static void CheckSkippedPoses(CombatActorImage actor, int strikeSound)
    {
        var cursor = actor.Animation!;
        var state = new GameState();
        var camera = new CombatCameraShake();
        var queue = new SceneScheduler(1);
        var sounds = new List<int>();
        void Begin()
        {
            cursor.BeginSequenceCommand(27, 32, 0);
            actor.State.FrameIndex = 6;
            for (int i = 1; i <= 5; i++)
                queue.Schedule(queue.Owner(0), 32_000 * i, StepPhase.Actors, ScheduledAction.AttackMarker);
        }
        void Advance(ScheduledStep step)
        {
            cursor.RebindFromFrameCounter();
            CombatAnimationRuntime.Advance(actor, state, (uint)(step.DueUs / 1000), 0, () => 0,
                sounds.Add, _ => { }, (_, _) => { }, _ => { }, () => { }, camera);
        }

        Begin();
        queue.RunBatch(160_000, Advance);
        Check(sounds.SequenceEqual([181, strikeSound]) && cursor.BoundFrameIndex == 10 && cursor.FrameIndex == 11,
            "Missed intermediate poses must preserve the order and count of the WARRIOR sounds.");
        sounds.Clear();
        Begin();
        var old = queue.Owner(0);
        queue.RunBatch(96_000, Advance);
        queue.Invalidate(0);
        Check(!queue.Schedule(old, 128_000, StepPhase.Actors, ScheduledAction.AttackMarker),
            "An interrupted attack cannot schedule a strike for the new occupant.");
        queue.RunBatch(160_000, Advance);
        Check(sounds.SequenceEqual([181]) && cursor.FrameIndex == 9, "An interrupted strike played its remaining markers.");
    }

    private static List<int> Play(CombatInfoCharacter info, AnimationFrame frame)
    {
        List<int> sounds = [];
        CombatAnimationFrameEffects.ApplyEvents(new CombatActorState(), info, frame, 0, () => 0, sounds.Add, _ => { }, (_, _) => { });
        return sounds;
    }

    private static void Check(bool condition, string message)
    {
        if (!condition)
        {
            throw new InvalidOperationException(message);
        }
    }
}
