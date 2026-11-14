using System.Globalization;
using System.Text;

namespace Atria.Core.Persistence.Profiles;

/// <summary>Stable generated ID, ordering number and validated display name for one profile.</summary>
public sealed record PlayerProfile(string Id, long Number, string Name);

/// <summary>Profile identity rules shared by hosts and the file-backed infrastructure.</summary>
public static class PlayerProfileRules
{
    public const int MaximumNameLength = 40;
    public const string FirstId = "00000000000000000000000000000001";

    public static string ValidateName(string value)
    {
        string name = value.Trim().Normalize(NormalizationForm.FormC);
        if (name.Length == 0 || new StringInfo(name).LengthInTextElements > MaximumNameLength
            || name.EnumerateRunes().Any(r => Rune.IsControl(r) || Rune.GetUnicodeCategory(r) == UnicodeCategory.Format))
            throw new ArgumentException("Invalid player profile name.");
        return name;
    }

    public static void ValidateId(string id)
    {
        if (!Guid.TryParseExact(id, "N", out _)) throw new InvalidDataException("Invalid player profile ID.");
    }
}
