using Atria.Core.Persistence;

namespace Atria.Core.Contracts.Persistence;

/// <summary>Stores Core save images without exposing their host-local filenames.</summary>
public interface ISaveGameStore
{
    int NextManualSlot();
    SaveSlotInfo[] InspectLibrary(bool includeNew);
    void WriteAutomatic(NativeSaveImage image, int limit);
    void PruneAutomatic(int limit, int newest = 0);
    SaveSlotContent? ReadSlot(int slot);
    void WriteNative(int slot, NativeSaveImage image);
    void WriteLegacy(int slot, LegacySaveImage image);
}
