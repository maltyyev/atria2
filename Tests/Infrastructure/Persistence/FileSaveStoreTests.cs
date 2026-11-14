using System.Buffers.Binary;
using System.Diagnostics;
using Atria.Core.Game;
using Atria.Core.Game.Interiors;
using Atria.Core.Game.Progression;
using Atria.Core.Game.State;
using Atria.Core.Game.World;
using Atria.Core.Persistence;
using Atria.Core.Presentation.Persistence;
using Atria.Core.Resources;
using Atria.Core.Resources.World;
using Atria.Infrastructure.Persistence;

namespace Tests.Infrastructure.Persistence;

/// <summary>Checks the infrastructure file store's atomic writes, format classification, and immutable-resource guard.</summary>
public static class FileSaveStoreTests
{
    /// <summary>Runs save-store checks against disposable fixtures and the supplied read-only resource root.</summary>
    public static string Run(string resourceRoot)
    {
        string tempRoot = Path.GetFullPath(Path.GetTempPath()).TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;
        string fixture = Path.GetFullPath(Path.Combine(tempRoot, "AtriaFileSaveStoreTests-" + Guid.NewGuid().ToString("N")));
        if (!fixture.StartsWith(tempRoot, StringComparison.OrdinalIgnoreCase)
            || !Path.GetFileName(fixture).StartsWith("AtriaFileSaveStoreTests-", StringComparison.Ordinal))
        {
            throw new InvalidOperationException("Save-store fixture is outside its disposable temp directory.");
        }

        Directory.CreateDirectory(fixture);
        string alias = Path.Combine(fixture, "alias");
        try
        {
            void Check(bool condition, string message)
            {
                if (!condition)
                {
                    throw new InvalidOperationException("File save store: " + message);
                }
            }

            bool blocked = false;
            try
            {
                _ = new NativeSaveStore(resourceRoot, resourceRoot, new DesktopStoragePathPolicy());
            }
            catch (InvalidOperationException)
            {
                blocked = true;
            }

            Check(blocked, "actual original output root rejected before file creation");
            string originalChild = Path.Combine(resourceRoot, ".atria-save-guard-" + Guid.NewGuid().ToString("N"));
            blocked = false;
            try
            {
                _ = new NativeSaveStore(originalChild, resourceRoot, new DesktopStoragePathPolicy());
            }
            catch (InvalidOperationException)
            {
                blocked = true;
            }

            Check(blocked && !Directory.Exists(originalChild), "original resource child rejected without directory creation");

            byte[] shopBytes = new byte[30 * 612];
            BinaryPrimitives.WriteInt32LittleEndian(shopBytes.AsSpan(29 * 612 + 104, 4), 42);
            ShopStock[] shops = LegacyShopProjection.DecodeAll(shopBytes);
            var metadata = LegacySlotMetadata.Empty([]).WithCurrent("Town"u8, "Area"u8, GameMode.Town, 0, 1, 1, []);
            var state = new GameState { Mode = GameMode.Town, Year = 1450, Month = 3, Day = 14, Money = 321 };
            var image = NativeSaveImage.Capture(state, GameMode.Town, new WorldAreaStore(), shops, metadata,
                new NativeRuntimeContext("fixture", 1, [1]));
            byte[] legacyBytes = new byte[LegacySaveImage.Size];
            "ATRIA-II SAVE FILE (c)Jamie system development\0"u8.CopyTo(legacyBytes);
            LegacySaveImage legacy = LegacySaveImage.Parse(legacyBytes).WithSavedMode(GameMode.Town).WithSlotMetadata(metadata);

            string data = Path.Combine(fixture, "data");
            var store = new NativeSaveStore(data, resourceRoot, new DesktopStoragePathPolicy());
            store.WriteNative(0, image);
            Check(store.ReadSlot(0)?.Native?.Shops[29].Quantity(0, 0) == 42, "atomic store writes full native bank");
            byte[] before = File.ReadAllBytes(store.GetSlotPath(0));
            using (var locked = new FileStream(store.GetSlotPath(0), FileMode.Open, FileAccess.Read, FileShare.None))
            {
                bool failed = false;
                try
                {
                    store.WriteNative(0, image);
                }
                catch (IOException)
                {
                    failed = true;
                }
                catch (UnauthorizedAccessException)
                {
                    failed = true;
                }

                Check(failed, "locked target replacement reports I/O failure");
            }

            Check(File.ReadAllBytes(store.GetSlotPath(0)).AsSpan().SequenceEqual(before)
                && Directory.GetFiles(data, "*.tmp").Length == 0,
                "failed atomic replacement preserves old slot and cleans temporary file");
            store.WriteNative(0, image);
            store.WriteLegacy(1, legacy);
            var slots = store.InspectLibrary(false).OrderBy(slot => slot.Index).ToArray();
            Check(slots.Length == 2 && slots[0].Status == SaveSlotStatus.Native
                && slots[1].Status == SaveSlotStatus.LegacyUnverified,
                "native, legacy, and missing slots remain distinct");
            File.WriteAllBytes(store.GetSlotPath(2), [1, 2, 3]);
            Check(store.InspectLibrary(false).Single(slot => slot.Index == 2).Status == SaveSlotStatus.Invalid,
                "invalid save is reported without modifying live state");

            string original = Path.Combine(fixture, "original");
            Directory.CreateDirectory(original);
            string sentinel = Path.Combine(original, "immutable.bin");
            byte[] sentinelBytes = [1, 2, 3, 4];
            File.WriteAllBytes(sentinel, sentinelBytes);
            if (OperatingSystem.IsWindows())
            {
                if (alias.IndexOfAny("&|<>^!%\"\r\n".ToCharArray()) >= 0
                    || original.IndexOfAny("&|<>^!%\"\r\n".ToCharArray()) >= 0)
                {
                    throw new InvalidOperationException("Junction fixture path contains shell metacharacters.");
                }

                var start = new ProcessStartInfo("cmd.exe")
                {
                    UseShellExecute = false,
                    CreateNoWindow = true,
                    WindowStyle = ProcessWindowStyle.Hidden,
                    RedirectStandardOutput = true,
                    RedirectStandardError = true
                };
                foreach (string arg in new[] { "/d", "/c", "mklink", "/J", alias, original })
                {
                    start.ArgumentList.Add(arg);
                }

                using var process = Process.Start(start) ?? throw new InvalidOperationException("Junction fixture did not start.");
                string stdout = process.StandardOutput.ReadToEnd();
                string stderr = process.StandardError.ReadToEnd();
                if (!process.WaitForExit(5000))
                {
                    process.Kill(true);
                    throw new InvalidOperationException("Junction fixture timed out.");
                }

                Check(process.ExitCode == 0, "junction fixture created: " + stdout + stderr);
                blocked = false;
                try
                {
                    _ = new NativeSaveStore(Path.Combine(alias, "child"), original, new DesktopStoragePathPolicy());
                }
                catch (InvalidOperationException)
                {
                    blocked = true;
                }

                Check(blocked && !Directory.Exists(Path.Combine(original, "child"))
                    && File.ReadAllBytes(sentinel).AsSpan().SequenceEqual(sentinelBytes),
                    "junction/ancestor alias into immutable tree rejected without mutation");
            }

            return "File save store: atomic replacement, native/legacy/invalid classification, and immutable-root guards passed.";
        }
        finally
        {
            if (Directory.Exists(alias))
            {
                Directory.Delete(alias);
            }

            string resolved = Path.GetFullPath(fixture);
            if (!resolved.StartsWith(tempRoot, StringComparison.OrdinalIgnoreCase)
                || !Path.GetFileName(resolved).StartsWith("AtriaFileSaveStoreTests-", StringComparison.Ordinal))
            {
                throw new InvalidOperationException("Save-store fixture cleanup escaped its disposable directory.");
            }

            if (Directory.Exists(resolved))
            {
                Directory.Delete(resolved, recursive: true);
            }
        }
    }
}
