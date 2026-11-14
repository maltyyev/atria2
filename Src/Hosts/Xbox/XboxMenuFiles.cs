using System.Text;
using System.Text.Json;
using Atria.Core.Resources;

namespace Atria.Hosts.Xbox;

internal static class XboxMenuFiles
{
    private static readonly string[] Effects = ["MAINMENU", "POPMENU", "CHIPINS", "SELECT", "CANCEL"];

    public static int ExtractEffects(string archivePath, string destination)
    {
        Directory.CreateDirectory(destination);
        using var archive = BinderArchive.Open(archivePath);
        foreach (string name in Effects)
        {
            int index = archive.FindResource(Encoding.ASCII.GetBytes(name));
            if (index < 0)
                throw new InvalidDataException($"Menu sound {name} is missing from AT2WAV.000.");
            File.WriteAllBytes(Path.Combine(destination, name + ".wav"), archive.ReadMember(index));
        }
        return 0;
    }
}

internal sealed class XboxMenuText
{
    private readonly Dictionary<string, Dictionary<string, string>> values;

    private XboxMenuText(Dictionary<string, Dictionary<string, string>> values) => this.values = values;

    public static XboxMenuText Load()
    {
        using Stream stream = typeof(XboxMenuText).Assembly.GetManifestResourceStream("Atria.Hosts.Xbox.Resources.XboxMenuText.json")
            ?? throw new FileNotFoundException("Xbox menu strings are missing.");
        using JsonDocument document = JsonDocument.Parse(stream);
        var values = new Dictionary<string, Dictionary<string, string>>(StringComparer.Ordinal);
        foreach (var language in document.RootElement.EnumerateObject())
        {
            var entries = new Dictionary<string, string>(StringComparer.Ordinal);
            foreach (var entry in language.Value.EnumerateObject())
                entries.Add(entry.Name, entry.Value.GetString() ?? throw new InvalidDataException($"Xbox menu string {entry.Name} is empty."));
            values.Add(language.Name, entries);
        }
        return new(values);
    }

    public string Get(string language, string key) => values[language][key];
}

internal sealed class XboxMenuSettings
{
    private const string DefaultLanguage = "ru-RU";
    private readonly string path;

    private XboxMenuSettings(string path, string language)
    {
        this.path = path;
        Language = language;
    }

    public string Language { get; private set; }

    public static XboxMenuSettings Load(string path)
    {
        string language = File.Exists(path) ? File.ReadAllText(path, Encoding.UTF8).Trim() : DefaultLanguage;
        if (language is not ("ru-RU" or "be-BY"))
            language = DefaultLanguage;
        return new(path, language);
    }

    public void SetLanguage(string language)
    {
        if (language is not ("ru-RU" or "be-BY"))
            throw new ArgumentOutOfRangeException(nameof(language));
        string temporary = path + ".tmp";
        try
        {
            File.WriteAllText(temporary, language, new UTF8Encoding(false));
            File.Move(temporary, path, overwrite: true);
            Language = language;
        }
        finally
        {
            if (File.Exists(temporary)) File.Delete(temporary);
        }
    }
}
