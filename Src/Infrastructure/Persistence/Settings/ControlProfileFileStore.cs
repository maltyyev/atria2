using System.Text.Json;
using Atria.Core.Persistence.Controls;
using Atria.Core.Runtime.Input;

namespace Atria.Infrastructure.Persistence.Settings;

/// <summary>Filesystem adapter for the Core control-profile codec.</summary>
internal static class ControlProfileFileStore
{
    public static ControlProfile Read(string path, ControlProfile fallback, IStoragePathPolicy pathPolicy)
    {
        pathPolicy.EnsureControlProfileReadPath(path);
        if (!File.Exists(path))
        {
            return fallback;
        }

        try
        {
            using var file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
            if (file.Length > 131072)
            {
                throw new InvalidDataException("Control profile too large.");
            }

            byte[] bytes = new byte[(int)file.Length];
            file.ReadExactly(bytes);
            return ControlProfileStore.Decode(bytes);
        }
        catch (Exception error) when (error is JsonException or InvalidDataException or IOException or KeyNotFoundException or InvalidOperationException or FormatException or OverflowException or ArgumentException or UnauthorizedAccessException)
        {
            Console.WriteLine("Invalid controls profile; using defaults: " + error.Message);
            return fallback;
        }
    }

    public static void Write(string path, ControlProfile profile, IStoragePathPolicy pathPolicy)
    {
        byte[] bytes = ControlProfileStore.Encode(profile);
        _ = ControlProfileStore.Decode(bytes);
        string full = Path.GetFullPath(path);
        string directory = Path.GetDirectoryName(full)!;
        pathPolicy.EnsureControlProfileDirectory(directory);
        Directory.CreateDirectory(directory);
        pathPolicy.EnsureControlProfileDirectory(directory);
        pathPolicy.EnsureControlProfileFile(full);

        string temporary = full + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            using (var file = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                file.Write(bytes);
                file.Flush(true);
            }

            File.Move(temporary, full, true);
        }
        finally
        {
            if (File.Exists(temporary))
            {
                File.Delete(temporary);
            }
        }
    }
}
