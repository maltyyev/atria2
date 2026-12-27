using Atria.Core.Contracts.Input;

namespace Atria.Core.Runtime.Input;

public sealed partial class InputRouter
{
    internal bool Press(int player, GameAction action, bool allowRepeat = false)
        => Press(player, Profile.Players[player].Bindings[(int)action], allowRepeat, action) ||
           player == 0 && TakeMobileAction(action);
    internal bool PressQuick(int player, int slot, bool assigning = false)
    {
        if (!assigning && TakeTouchQuick(player, slot)) return true;
        int padSlot = Profile.Players[player].PadSlot;
        foreach (var b in Profile.Players[player].Bindings[(int)GameAction.Quick1 + slot])
        {
            int token = Token(player, b);
            if (b.Kind != InputKind.Pad || b.Code is < DpadUp or > DpadLeft)
            {
                if (Take(token, action: GameAction.Quick1 + slot)) return true;
                continue;
            }

            if (token < 0) continue;

            int chord = QuickChordTokenStart + padSlot * DpadDirectionCount + b.Code - DpadUp;
            int rt = PadTokenStart + padSlot * PadTokenStride + RightTrigger;
            if (assigning)
            {
                Take(chord);
                if (Take(token)) return true;
                continue;
            }

            Take(token);
            if (!Take(chord, action: GameAction.Quick1 + slot)) continue;
            Take(rt);
            return true;
        }

        return false;
    }

    public static string QuickBindingHint(InputBinding binding) => binding.Kind == InputKind.Pad && binding.Code is >= DpadUp and <= DpadLeft ? "RT+" + binding : binding.ToString();
    internal bool Press(int player, InputBinding[] row, bool allowRepeat = false, GameAction action = GameAction.Count)
    {
        foreach (var b in row)
        {
            int t = Token(player, b);
            if (Take(t, allowRepeat, action))
            {
                return true;
            }
        }

        return false;
    }

    internal bool Take(int token, bool allowRepeat = false, GameAction action = GameAction.Count)
    {
        if (token < 0 || blocked[token])
        {
            return false;
        }

        if (Consume(ref pending[token], token, action)) return true;

        if (allowRepeat && held[token] && repeat[token] != 0 && Now >= repeat[token])
        {
            repeat[token] = Now + RepeatIntervalMilliseconds;
            return true;
        }

        return false;
    }

    internal bool RawHeld(int token) => held[token] && !blocked[token];
}
