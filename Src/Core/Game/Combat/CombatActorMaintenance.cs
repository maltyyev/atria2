using Atria.Core.Resources;
using Atria.Core.Resources.Codecs;

namespace Atria.Core.Game.Combat;

/// <summary>Small recovered per-actor stages; caller owns native actor visitation/order.</summary>
public static class CombatActorMaintenance
{
    /// <summary>Resolve the selected actor's ring after the step has captured the visible bars.</summary>
    internal static void RestoreRingMana(CombatActorState actor, uint milliseconds)
    {
        int now = unchecked((int)milliseconds);
        if (actor.ManaRecoveryDeadline >= now || !actor.Equipment.AsSpan().Contains(ItemIds.ManaRing))
            return;

        if (actor.Mana < actor.MaximumMana) actor.Mana++;
        // Even a full bar spends this tick. Spending mana later cannot revive it.
        actor.ManaRecoveryDeadline = unchecked(now + 1_000);
    }

    public static void RegenerateAndUpdateDisplay(CombatActorState actor, uint milliseconds)
    {
        unchecked
        {
            int now = (int)milliseconds;
            if (actor.RecoverableHealth > 0 && actor.HealthRecoveryDeadline < now)
            {
                actor.Health = actor.Health + 1;
                actor.RecoverableHealth = actor.RecoverableHealth - 1;
                actor.HealthRecoveryDeadline = actor.HealthRecoveryInterval + now;
            }

            int shown = actor.DisplayedHealth, hp = actor.Health;
            if (hp + 10 < shown)
            {
                actor.DisplayedHealth = shown - 10;
            }
            else if (hp < shown)
            {
                actor.DisplayedHealth = shown - 1;
            }
        }
    }

    public static int ModifyActionInterval(CombatActorState actor, int interval)
    {
        return actor.Haste != 0 ? interval >> 1 : interval;
    }

    public static void CaptureSecondaryAction(CombatActorState actor, AnimationFrame frame)
    {
        if (frame.Words.Length != Atria.Core.Resources.Codecs.AnimationFrame.WordCount)
        {
            throw new ArgumentException("Incomplete combat animation frame.");
        }

        if (unchecked((short)frame.SecondaryEffect) == 0)
        {
            return;
        }

        actor.SecondaryEffectDuration = frame.EffectDuration;
        actor.SecondaryEffect = frame.SecondaryEffect;
    }

}
