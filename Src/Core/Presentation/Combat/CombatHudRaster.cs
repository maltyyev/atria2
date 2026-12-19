using Atria.Core.Game.Combat;
using Atria.Core.Game.State;
using Atria.Core.Presentation.Exploration;
using Atria.Core.Presentation.Sprites;
using Atria.Core.Resources;
using Atria.Core.Resources.Codecs;

namespace Atria.Core.Presentation.Combat;

/// <summary>Draws the captured bars, equipment and visible effects without querying the live party.</summary>
internal sealed class CombatHudRaster(CombatBattleAssets assets)
{
    internal void Draw(CombatHudFrame hud, ushort[] target)
    {
        if (target.Length != 640 * 480)
        {
            throw new ArgumentException("Combat HUD target must be640x480.");
        }

        int left = 10, right = 500;
        for (int i = 0; i < hud.Global.Length; i++)
        {
            if (hud.Global[i] is not { } icon) continue;
            bool far = icon.Far;
            int x = far ? right : left;
            Sprite(assets.MagicIcons, icon.Code, x, 360, target);
            if (far)
            {
                right += 35;
            }
            else
            {
                left += 35;
            }
        }

        if (hud.Info is not { } info) return;

        Bar(hud.Health, 0, 153, 448, target);
        var panels = assets.Artwork?.Panels;
        bool extra = NecromancerCombatAssets.IsInfo(info) && assets.AdditionalHeroFace is not null;
        if (panels is not null && hud.Portrait is int portrait)
        {
            var face = extra ? assets.AdditionalHeroFace! : assets.Faces.Frames[info.Type];
            panels.Portrait(target, face, portrait, 30, extra ? 420 : 425,
                extra ? SpriteBlend.AlphaPercent : SpriteBlend.Copy, battle: true);
        }
        else if (extra)
        {
            SpriteRaster.Draw565(assets.AdditionalHeroFace!, target, 640, 480, 640, 30, 420, SpriteBlend.AlphaPercent);
        }
        else
        {
            Sprite(assets.Faces, info.Type, 30, 425, target);
        }

        ReadOnlySpan<int> equipmentX = [160, 214, 266];
        for (int i = 0; i < 3; i++)
        {
            int item = hud.Equipment[i];
            if (item != -1)
            {
                int icon = checked(item + 10);
                if (panels is not null && (uint)icon < (uint)assets.Items.Frames.Length)
                    panels.Item(target, assets.Items.Frames[icon], icon, equipmentX[i], 411);
                else
                    Sprite(assets.Items, icon, equipmentX[i], 411, target);
            }
        }

        if (!hud.Commands)
        {
            for (int i = 0; i < 3; i++)
            {
                if (hud.Personal[i] is int code)
                {
                    Sprite(assets.MagicIcons, code, 369 + i * 35, 424, target);
                }
            }
        }
        else
        {
            DrawCommands(hud, info, target);
        }

        Bar(hud.Mana, 1, 153, 463, target);
        if (hud.Target is { } enemy) Bar(enemy, 2, 20, 10, target);
    }

    private void Bar(CombatBar bar, int kind, int x, int y, ushort[] target)
    {
        bool mana = kind == 1;
        int effective = bar.Effective;
        if (effective < 0)
        {
            throw new InvalidDataException("Combat bar effective value is negative.");
        }

        int digit = Math.Min(9, effective / 163), maximum = Math.Min(163, bar.Maximum);
        Gradient(target, x, y, x + maximum, y + 8, CombatHudPalette.Background);
        int filled = effective % 163;
        if (filled != 0)
        {
            Gradient(target, x, y, x + filled, y + 8, kind == 1 ? CombatHudPalette.MagicPoints : CombatHudPalette.HitPoints);
        }

        Sprite(assets.Numbers, digit, x - 15, y, target);
        int tailEnd = Math.Min(unchecked(x + filled + bar.Recoverable), unchecked(x + maximum));
        if (x + filled < tailEnd)
        {
            Fill(target, x + filled, y, unchecked(tailEnd + 1), y + 8, kind == 1 ? (ushort)0x000f : (ushort)0x7be0);
        }
    }

    private void DrawCommands(CombatHudFrame a, CombatInfoCharacter info, ushort[] target)
    {
        int category = a.CommandCategory;
        if ((uint)category >= 10)
        {
            throw new InvalidDataException("Combat HUD command category exceeds native table.");
        }

        int matched = 0, drawn = 0, x = 368;
        for (int i = 0; i < info.Commands.Count; i++)
        {
            if (info.Commands[i].Category != category)
            {
                continue;
            }

            matched++;
            if (a.CommandScroll <= matched)
            {
                Sprite(assets.MagicIcons, info.Commands[i].Icon - 1, x + 1, 424, target);
                if (drawn == a.CommandSelection)
                {
                    Outline(target, x, 423, x + 33, 458, 0xffe0);
                }

                drawn++;
                x += 40;
            }

            if (x == 568)
            {
                break;
            }
        }

        if (matched < info.CommandCounts[category])
        {
            Sprite(assets.Arrows, 2, 566, 437, target);
        }

        if (matched != drawn)
        {
            Sprite(assets.Arrows, 0, 354, 437, target);
        }

        if (category > 0)
        {
            Sprite(assets.Arrows, 1, 458, 412, target);
        }

        if (category < 9 && info.CommandCounts[category + 1] > 0 && category < a.MagicRank)
        {
            Sprite(assets.Arrows, 3, 458, 460, target);
        }
    }

    private static void Sprite(SpriteFile bank, int frame, int x, int y, ushort[] target)
    {
        if ((uint)frame >= (uint)bank.Frames.Length)
        {
            throw new InvalidDataException("Combat HUD sprite index exceeds actual bank.");
        }

        SpriteRaster.Draw565(bank.Frames[frame], target, 640, 480, 640, x, y);
    }

    private static void Gradient(ushort[] target, int left, int top, int right, int bottom, ReadOnlySpan<ushort> palette)
    {
        for (int y = top; y <= bottom; y++)
        {
            Fill(target, left, y, right, y, palette[(y - top) % 32]);
        }
    }

    private static void Fill(ushort[] target, int left, int top, int right, int bottom, ushort color)
    {
        left = Math.Clamp(left, 0, 640);
        right = Math.Clamp(right, 0, 640);
        top = Math.Clamp(top, 0, 480);
        bottom = Math.Clamp(bottom, 0, 479);
        if (right <= left)
        {
            return;
        }

        for (int y = top; y <= bottom; y++)
        {
            target.AsSpan(y * 640 + left, right - left).Fill(color);
        }
    }

    private static void Outline(ushort[] target, int left, int top, int right, int bottom, ushort color)
    {
        if (left == right)
        {
            right += 2;
        }

        if (top == bottom)
        {
            bottom += 2;
        }

        Fill(target, left, top, right, top, color);
        Fill(target, left, bottom, right, bottom, color);
        Fill(target, left, top, left + 1, bottom - 1, color);
        Fill(target, right - 1, top, right, bottom - 1, color);
    }

}
