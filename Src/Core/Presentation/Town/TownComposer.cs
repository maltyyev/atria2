using Atria.Core.Game.State;
using Atria.Core.Presentation.Artwork;
using Atria.Core.Game.Town;
using Atria.Core.Presentation.Scenes;
using Atria.Core.Presentation.Sprites;
using Atria.Core.Resources;
using Atria.Core.Resources.Codecs;
using Atria.Core.Resources.Localization;

namespace Atria.Core.Presentation.Town;

public delegate void TownLeaveRenderer(TownFrame frame, Span<ushort> target, Span<uint> overlay);
public static class TownComposer
{
    public static void Draw(
        TownSceneAssets assets,
        TownFrame frame,
        int townId,
        SpriteFile etc,
        BitmapFont smallFont,
        AnimationFile effectAnimation,
        SpriteFile effectSprites,
        Span<ushort> target,
        TownLeaveRenderer? leaveRenderer = null,
        Span<uint> overlay = default,
        bool artworkBackground = false
    )
    {
        if (target.Length != 640 * 480 || assets.Background565.Length != target.Length)
        {
            throw new ArgumentException("Town requires native640x480 framebuffer.");
        }

        if (frame.LeaveConfirmation && leaveRenderer is null)
        {
            throw new NotSupportedException("Town leave confirmation needs a recovered renderer.");
        }

        if (artworkBackground) target.Clear(); else assets.Background565.CopyTo(target);
        if (frame.DrawObjects && !artworkBackground)
        {
            SodScenePresentation.DrawSelected(assets.Scene, assets.Objects ?? throw new InvalidDataException("Missing town objects."), frame.Selection, target, 640, 480, 640);
        }

        if (frame.DrawEffects && !artworkBackground)
        {
            TownEffectCatalog.Draw565(townId, effectAnimation, effectSprites, frame.EffectFrames, target, 640, 480, 640, overlay: overlay);
        }

        if (frame.DrawLabel && !artworkBackground)
        {
            string? key = ResourceLabelKeys.Scene(assets.ResourceId, frame.Selection);
            string label = key is null ? GameText.Decode(assets.Scene.GetObject(frame.Selection).GetString(4).Span) : GameText.Get(key);
            SodScenePresentation.DrawSelectionLabel(assets.Scene, assets.Objects!, etc, smallFont, frame.Selection, label, frame.MotionX, frame.MotionY, target, 640, 480, 640);
        }

        if (frame.LeaveConfirmation)
        {
            leaveRenderer!(frame, target, overlay);
        }
    }
}
