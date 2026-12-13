using Atria.Core.Presentation.Artwork;
using Atria.Core.Presentation.Town;
using Atria.Core.Presentation.UI;
using Atria.Core.Game;
using Atria.Core.Presentation.Sprites;
using Atria.Core.Presentation.Scenes;
using Atria.Core.Contracts.Presentation;
using Atria.Core.Resources.Localization;
using Atria.Core.Game.Dialogue;
using Atria.Core.Presentation.Combat;
using System.Text;

namespace Atria.Core.Runtime;

public sealed partial class GameSession
{
    private uint townArtworkTick;
    private readonly DialogueArtwork portraits;
    private string? endingPlate, staticPlate;
    private ArtworkFrameBuffer? staticSurface;
    private TownSceneAssets? paintedInterior;
    private string? interiorPlate;

    private bool CanPresentScene => !blockingControls && !battleActive && host.Overlay is null;

    /// <summary>Retain one shared interior or ending backdrop while its source stays unchanged.</summary>
    private void PrepareStaticArtwork(int mode)
    {
        if (paintedInterior != interiorAssets)
        {
            paintedInterior = interiorAssets;
            interiorPlate = interiorAssets is null ? null
                : ArtworkSceneAssets.NormalizeResourceId(Encoding.ASCII.GetString(interiorAssets.Scene.BackgroundReference.Span).TrimEnd('\0'));
        }
        string? plate = !CanPresentScene ? null : mode switch
        {
            GameMode.Interior or GameMode.Inn or GameMode.Shop => interiorPlate,
            GameMode.Ending => endingPlate,
            _ => null
        };
        if (plate == staticPlate) return;
        staticPlate = plate;
        staticSurface = null;
        if (plate is null) return;
        var art = ArtworkSceneAssets.LoadOptional(Path.Combine(hostServices.InterfaceRoot, "interface"), plate, Console.WriteLine);
        if (art is not null) staticSurface = new(art);
    }

    private bool PreparePortrait(DialogueRequest request, int offset)
    {
        if (!CanPresentScene || !portraits.Prepare(request, offset, host.FrameBuffer, host.CaptureOverlay)) return false;
        if (!host.CaptureOverlay)
        {
            host.CaptureOverlay = true;
            host.OverlayPixels.Clear();
        }
        return true;
    }

    private bool PresentArtwork(ReadOnlySpan<uint> pixels, int width, int height)
    {
        var size = window.ClientSize;
        if (size.Width > 0 && size.Height > 0)
        {
            presenter.Resize(size.Width, size.Height);
            presenter.SetFrameSize(width, height);
            presenter.Present(pixels);
        }
        return true;
    }

    private bool IsArtworkTownActive => townArtworkBuffer is not null && townArtworkLayout is not null && state.Mode == GameMode.Town
        && navigation.ScreenDepth == 0 && !blockingControls && !battleActive && host.Overlay is null;

    private bool PresentCustomSceneFrame()
    {
        if (battleArtwork is not null && !blockingControls)
        {
            ReadOnlySpan<uint> ui = default;
            if (awardingBattleExperience && battleUi is not null)
                ui = battleUi.Pixels;
            else if (host.Overlay is not null && combatControls is { ShowingHints: true })
            {
                battleUi ??= new();
                combatControls.DrawHints(battleUi.BeginIsolatedDraw(), battleUi.Pixels);
                ui = battleUi.Pixels;
            }
            var world = ui.IsEmpty ? host.WithOverlay() : host.FrameBuffer;
            return PresentArtwork(battleArtwork.Compose(world, ui), CombatArtwork.OutputWidth, CombatArtwork.OutputHeight);
        }
        if (PresentMainMenu()) return true;
        if (!CanPresentScene) return false;
        if (state.Mode == GameMode.Status && !dialogueActive && statusRenderer?.Panels is { } panels)
            return PresentArtwork(panels.ComposeStatus(host.FrameBuffer), PanelArtwork.OutputWidth, PanelArtwork.OutputHeight);
        if (staticSurface is not null && host.CaptureOverlay && state.Mode is GameMode.Interior or GameMode.Inn or GameMode.Shop or GameMode.Ending)
        {
            staticSurface.Begin(host.OverlayPixels, [], false, 0, portraits);
            return PresentArtwork(staticSurface.Finish(), staticSurface.Width, staticSurface.Height);
        }
        if (!IsArtworkTownActive && portraits.Visible && dialogueActive)
        {
            var scene = portraits.Composite(host.OverlayPixels, out int width, out int height);
            return PresentArtwork(scene, width, height);
        }
        if (!IsArtworkTownActive || presentedTownFrame is not { } frame) return false;

        var surface = townArtworkBuffer!;
        int artworkWidth = townArtwork!.Manifest.Width, artworkHeight = townArtwork.Manifest.Height;
        var feather = etc.Frames[13];
        int scale = Math.Max(1, artworkHeight / 720);
        int markerX = 0, markerY = 0, labelHeight = 0;
        TextMask? mask = null;
        if (frame.DrawLabel)
        {
            TownArtworkObject selected = townArtworkLayout!.Find(frame.Selection)
                ?? throw new InvalidDataException("Town artwork layout has no selected object.");
            string? key = ResourceLabelKeys.Scene(townAssets!.ResourceId, frame.Selection);
            string label = key is null ? GameText.Decode(townAssets.Scene.GetObject(frame.Selection).GetString(4).Span) : GameText.Get(key);
            mask = UnicodeText.Layout(label, Math.Max(16, artworkHeight / 45), bold: true);
            markerX = selected.LabelX + frame.MotionX * scale;
            markerY = selected.LabelY + frame.MotionY * scale;
            labelHeight = Math.Max(mask.Height + scale, feather.Height * scale);
            surface.Invalidate(markerY, labelHeight);
        }

        var target = surface.Begin(host.OverlayPixels, frame.EffectFrames, frame.DrawEffects, townArtworkTick, portraits);
        if (mask is not null)
        {
            SpriteRaster.DrawBgra32(feather, target, artworkWidth, artworkHeight, artworkWidth, markerX, markerY, scale);
            int textX = markerX + (feather.Width + 2) * scale;
            if (textX + mask.Width + scale > artworkWidth)
                textX = Math.Max(0, markerX - mask.Width - 2 * scale);
            DrawArtworkMask(target, artworkWidth, artworkHeight, mask, 0, textX + scale, markerY + scale);
            DrawArtworkMask(target, artworkWidth, artworkHeight, mask, SpriteRaster.ToBgra32(0xffe0), textX, markerY);
            surface.Invalidate(markerY, labelHeight);
        }

        return PresentArtwork(surface.Finish(), artworkWidth, artworkHeight);
    }

    private static void DrawArtworkMask(Span<uint> target, int width, int height, TextMask mask, uint color, int left, int top)
    {
        for (int row = 0; row < mask.Height; row++)
        {
            int py = top + row;
            if ((uint)py >= (uint)height) continue;
            for (int column = 0; column < mask.Width; column++)
            {
                int px = left + column;
                byte alpha = mask.Coverage[row * mask.Width + column];
                if (alpha != 0 && (uint)px < (uint)width)
                    OverlaySurface.Blend(target, py * width + px, color, alpha);
            }
        }
    }
}
