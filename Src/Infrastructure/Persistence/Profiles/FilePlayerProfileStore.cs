using System.Text.Json;
using Atria.Core.Game.Progression;
using Atria.Core.Contracts.Persistence;
using Atria.Core.Persistence.Profiles;

namespace Atria.Infrastructure.Persistence.Profiles;

/// <summary>Names are display text; only generated IDs are used as directory names.</summary>
internal sealed class FilePlayerProfileStore : IPlayerProfileStore
{
    private const string FirstId = PlayerProfileRules.FirstId;
    private readonly string root;
    private readonly string catalogPath;
    private readonly IStoragePathPolicy pathPolicy;
    private PlayerProfile[] profiles = [];
    public IReadOnlyList<PlayerProfile> Profiles => profiles;
    public string ActiveId { get; private set; } = "";
    /// <summary>The catalog enforces unique IDs. Avoid allocating a predicate on every input poll.</summary>
    public PlayerProfile Active
    {
        get
        {
            foreach (var profile in profiles)
                if (profile.Id == ActiveId) return profile;
            throw new InvalidOperationException("The active profile is missing from the catalog.");
        }
    }
    private string DirectoryFor(PlayerProfile profile)
    {
        PlayerProfileRules.ValidateId(profile.Id);
        return Path.Combine(root, "profiles", profile.Id);
    }

    public FilePlayerProfileStore(string root, Func<long, string> defaultName, IStoragePathPolicy pathPolicy)
    {
        this.root = Path.GetFullPath(root);
        this.pathPolicy = pathPolicy;
        this.pathPolicy.EnsureProfilePath(this.root);
        catalogPath = Path.Combine(this.root, "profiles.json");
        Directory.CreateDirectory(this.root);
        pathPolicy.EnsureProfilePath(catalogPath);
        if (!File.Exists(catalogPath))
        {
            string profileRoot = Path.Combine(this.root, "profiles");
            pathPolicy.EnsureProfilePath(profileRoot);
            if (Directory.Exists(profileRoot) && Directory.EnumerateDirectories(profileRoot)
                .Any(p => Path.GetFileName(p) is not (FirstId or FirstId + ".migration")))
                throw new InvalidDataException("Profile catalog is missing; existing profile directories were preserved.");
            var first = new PlayerProfile(FirstId, 1, PlayerProfileRules.ValidateName(defaultName(1)));
            string destination = DirectoryFor(first);
            pathPolicy.EnsureProfilePath(destination);
            if (!Directory.Exists(destination))
            {
                string staging = destination + ".migration";
                pathPolicy.EnsureProfilePath(staging);
                Directory.CreateDirectory(staging);
                foreach (string kind in new[] { "config", "saves" })
                {
                    string source = Path.Combine(this.root, kind);
                    if (Directory.Exists(source))
                    {
                        pathPolicy.EnsureProfilePath(source);
                        CopyTree(source, Path.Combine(staging, kind), pathPolicy);
                    }
                }
                // Commit the complete copy before the catalog; old folders remain a recovery copy.
                pathPolicy.EnsureProfilePath(destination);
                Directory.Move(staging, destination);
            }
            Save([first], first.Id);
        }
        Read();
    }

    public string NextName(Func<long, string> defaultName) => defaultName(NextNumber);
    private long NextNumber => checked(profiles.Max(p => p.Number) + 1);

    public PlayerProfile Create(string name)
    {
        var profile = new PlayerProfile(Guid.NewGuid().ToString("N"), NextNumber, PlayerProfileRules.ValidateName(name));
        var updated = profiles.Append(profile).ToArray();
        string profileDirectory = DirectoryFor(profile);
        pathPolicy.EnsureProfilePath(profileDirectory);
        Directory.CreateDirectory(profileDirectory);
        Save(updated, ActiveId);
        profiles = updated;
        return profile;
    }

    public void Rename(string id, string name)
    {
        _ = profiles.Single(p => p.Id == id);
        var updated = profiles.Select(p => p.Id == id ? p with { Name = PlayerProfileRules.ValidateName(name) } : p).ToArray();
        Save(updated, ActiveId);
        profiles = updated;
    }

    public void Select(string id)
    {
        _ = profiles.Single(p => p.Id == id);
        Save(profiles, id);
        ActiveId = id;
    }

    private void Read()
    {
        pathPolicy.EnsureProfilePath(catalogPath);
        using var file = File.OpenRead(catalogPath);
        using var json = JsonDocument.Parse(file);
        var document = json.RootElement;
        if (document.GetProperty("version").GetInt32() != 1)
            throw new InvalidDataException("Unsupported player profile catalog.");
        var loaded = new List<PlayerProfile>();
        foreach (var entry in document.GetProperty("profiles").EnumerateArray())
        {
            string id = entry.GetProperty("id").GetString()!;
            PlayerProfileRules.ValidateId(id);
            long number = entry.GetProperty("number").GetInt64();
            loaded.Add(new(id, number, PlayerProfileRules.ValidateName(entry.GetProperty("name").GetString()!)));
        }
        string active = document.GetProperty("active").GetString()!;
        if (loaded.Count == 0 || loaded.Any(p => p.Number <= 0)
            || loaded.Select(p => p.Id).Distinct(StringComparer.OrdinalIgnoreCase).Count() != loaded.Count
            || loaded.Select(p => p.Number).Distinct().Count() != loaded.Count || !loaded.Any(p => p.Id == active))
            throw new InvalidDataException("Inconsistent player profile catalog; existing data was preserved.");
        profiles = loaded.ToArray();
        ActiveId = active;
    }

    private void Save(IReadOnlyList<PlayerProfile> entries, string active)
    {
        pathPolicy.EnsureProfilePath(catalogPath);
        string temporary = catalogPath + ".tmp";
        pathPolicy.EnsureProfilePath(temporary);
        using (var file = new FileStream(temporary, FileMode.Create, FileAccess.Write, FileShare.None))
        {
            using (var writer = new Utf8JsonWriter(file, new()
            {
                Indented = true,
                Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping
            }))
            {
                writer.WriteStartObject();
                writer.WriteNumber("version", 1);
                writer.WriteString("active", active);
                writer.WriteStartArray("profiles");
                foreach (var entry in entries)
                {
                    writer.WriteStartObject();
                    writer.WriteString("id", entry.Id);
                    writer.WriteNumber("number", entry.Number);
                    writer.WriteString("name", entry.Name);
                    writer.WriteEndObject();
                }
                writer.WriteEndArray();
                writer.WriteEndObject();
            }
            file.Flush(true);
        }
        File.Move(temporary, catalogPath, true);
    }

    private static void CopyTree(string source, string destination, IStoragePathPolicy pathPolicy)
    {
        pathPolicy.EnsureProfilePath(source);
        pathPolicy.EnsureProfilePath(destination);
        if ((File.GetAttributes(source) & FileAttributes.ReparsePoint) != 0)
            throw new IOException("Profile migration cannot follow directory links.");
        Directory.CreateDirectory(destination);
        foreach (string file in Directory.EnumerateFiles(source))
        {
            if ((File.GetAttributes(file) & FileAttributes.ReparsePoint) != 0)
                throw new IOException("Profile migration cannot follow file links.");
            string targetFile = Path.Combine(destination, Path.GetFileName(file));
            pathPolicy.EnsureProfilePath(file);
            pathPolicy.EnsureProfilePath(targetFile);
            File.Copy(file, targetFile, true);
        }
        foreach (string directory in Directory.EnumerateDirectories(source))
            CopyTree(directory, Path.Combine(destination, Path.GetFileName(directory)), pathPolicy);
    }
}
