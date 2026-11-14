using Atria.Core.Game;
using Atria.Core.Game.World;
using Atria.Core.Presentation.Exploration;
using Atria.Core.Resources;
using Atria.Core.Resources.World;

namespace Atria.Core.Persistence;

/// <summary>Resolves save-list location labels from persisted mode and resource identity.</summary>
public static class SaveSlotLocationResolver
{
    public static LocationTitle? Resolve(string originalResourceRoot, int mode, LegacySlotMetadata metadata,
        SessionRuntimeSnapshot? runtime)
    {
        switch (mode)
        {
            case GameMode.World:
                return LocationTitle.World(metadata.AreaIndex, includeSuffix: true);
            case GameMode.Town:
            case GameMode.Interior:
            case GameMode.Inn:
            case GameMode.Shop:
                return LocationTitle.Town(metadata.TownId);
            case GameMode.Dungeon when runtime?.Dungeon is { } dungeon:
                return LocationTitle.Dungeon(AmfMap.Parse(GameResources.Read(originalResourceRoot, "AT2AMF.000", dungeon.Map.Member)));
            default:
                // Unsupported historical formats retain their original caption; never infer identity from text.
                return null;
        }
    }
}
