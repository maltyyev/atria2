namespace Atria.Core.Game.Combat;

/// <summary>Bar values as displayed before the end-of-step mana ring update.</summary>
internal readonly record struct CombatBar(int Effective, int Maximum, int Recoverable)
{
    internal static CombatBar Health(CombatActorState actor) =>
        new(Math.Max(actor.Health, actor.DisplayedHealth), actor.HealthBarMaximum, actor.RecoverableHealth);
}

/// <summary>Resolve the current actor and advance blinking once per logical step, independent of drawing.</summary>
internal sealed class CombatHudFrame
{
    internal (int Code, bool Far)?[] Global { get; } = new (int, bool)?[CombatStatusSlots.GlobalCount];
    internal int?[] Personal { get; } = new int?[CombatStatusSlots.PersonalCount];
    internal int[] Equipment { get; } = new int[3];
    internal CombatInfoCharacter? Info { get; private set; }
    internal int? Portrait { get; private set; }
    internal CombatBar Health { get; private set; }
    internal CombatBar Mana { get; private set; }
    internal CombatBar? Target { get; private set; }
    internal int CurrentActorIndex { get; private set; } = -1;
    internal bool Commands { get; private set; }
    internal int CommandCategory { get; private set; }
    internal int CommandScroll { get; private set; }
    internal int CommandSelection { get; private set; }
    internal int MagicRank { get; private set; }

    internal void Advance(CombatSceneRuntime runtime, CombatStatusSlot[] globalStatus, uint milliseconds, bool commands)
    {
        if (globalStatus.Length != Global.Length)
            throw new ArgumentException("Combat global status bank must contain ten slots.");

        bool Visible(ref CombatStatusSlot slot) => unchecked((int)milliseconds) < slot.Deadline
            && CombatStatusRuntime.AdvanceVisible(ref slot, milliseconds);

        for (int i = 0; i < globalStatus.Length; i++)
        {
            ref var slot = ref globalStatus[i];
            Global[i] = Visible(ref slot) ? (slot.Code, slot.TeamSide != 0) : null;
        }

        Info = null;
        Target = null;
        // With no leader, the original scan leaves the last party slot selected for ring recovery.
        CurrentActorIndex = runtime.Actors.Count - 1;
        for (int i = runtime.Scene.PartyStartIndex; i < runtime.Actors.Count; i++)
        {
            var image = runtime.Actors[i];
            var actor = image.State;
            if (actor.ControlRole == 0) continue;

            Info = image.Binding!.Info;
            int party = i - runtime.Scene.PartyStartIndex;
            Portrait = party < runtime.Scene.HeroCatalog.Count ? runtime.Scene.HeroCatalog[party].Portrait : null;
            Health = CombatBar.Health(actor);
            Mana = new(Math.Max(actor.Mana, actor.DisplayedMana), actor.ManaBarMaximum, actor.RecoverableMana);
            actor.Equipment.AsSpan(0, Equipment.Length).CopyTo(Equipment);
            CurrentActorIndex = i;
            int target = runtime.TargetIndices[i];
            if (target >= 0 && unchecked((int)milliseconds) < actor.TargetBarDeadline)
            {
                CurrentActorIndex = target;
                Target = CombatBar.Health(runtime.Actors[target].State);
            }

            Commands = commands && Info.Commands.Count != 0;
            if (Commands)
            {
                CommandCategory = actor.CommandCategory;
                CommandScroll = actor.CommandScroll;
                CommandSelection = actor.CommandSelection;
                MagicRank = actor.MagicRank;
            }
            else
            {
                for (int j = 0; j < Personal.Length; j++)
                {
                    ref var slot = ref actor.StatusBank[j];
                    Personal[j] = Visible(ref slot) ? slot.Code : null;
                }
            }
            return;
        }
    }
}
