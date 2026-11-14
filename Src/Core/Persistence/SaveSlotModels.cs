using Atria.Core.Game;
using Atria.Core.Game.Progression;
using Atria.Core.Game.World;
using Atria.Core.Contracts.Host;
using Atria.Core.Presentation.Exploration;
using Atria.Core.Resources;
using Atria.Core.Resources.World;

namespace Atria.Core.Persistence;

public enum SaveSlotStatus
{
    Empty,
    Native,
    LegacyUnverified,
    Invalid,
    Unreadable
}

public readonly record struct SaveGameDate(int Year, int Month, int Day);
public sealed record SaveSlotInfo(
    int Index,
    SaveSlotStatus Status,
    LegacySlotMetadata Metadata,
    SaveGameDate Date,
    string? Failure = null,
    bool Automatic = false,
    bool IsNew = false,
    DateTime WrittenUtc = default,
    string Reason = "",
    LocationTitle? Location = null
);
public sealed record SaveSlotContent(NativeSaveImage? Native, LegacySaveImage? Legacy);
