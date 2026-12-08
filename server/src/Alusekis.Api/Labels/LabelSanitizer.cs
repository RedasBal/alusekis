using System.Globalization;
using System.Text;
using Alusekis.Api.Domain;

namespace Alusekis.Api.Labels;

/// <summary>
/// A model's answer is untrusted input: whatever is out of range or unusable becomes null, so it
/// never reaches the form. Text read from a photo is only ever data.
/// </summary>
public static class LabelSanitizer
{
    public const int MaxNameLength = 150;

    public static LabelReading Clean(LabelReading raw) => new(
        CleanName(raw.Name),
        raw.VolumeMl is >= DomainLimits.MinVolumeMl and <= DomainLimits.MaxVolumeMl ? raw.VolumeMl : null,
        raw.PriceCents is >= DomainLimits.MinPriceCents and <= DomainLimits.MaxPriceCents ? raw.PriceCents : null);

    /// <summary>One line of plain text, 2-150 characters with at least one letter or digit.</summary>
    private static string? CleanName(string? name)
    {
        if (name is null || name.Length > MaxNameLength * 4)
        {
            return null;
        }

        var builder = new StringBuilder(name.Length);
        foreach (var c in name)
        {
            // Line breaks become spaces; control and invisible direction characters are dropped.
            if (char.IsWhiteSpace(c))
            {
                if (builder.Length > 0 && builder[^1] != ' ')
                {
                    builder.Append(' ');
                }
            }
            else if (CharUnicodeInfo.GetUnicodeCategory(c)
                is not (UnicodeCategory.Control or UnicodeCategory.Format or UnicodeCategory.PrivateUse))
            {
                builder.Append(c);
            }
        }

        var cleaned = builder.ToString().Trim();
        return cleaned.Length is >= 2 and <= MaxNameLength && cleaned.Any(char.IsLetterOrDigit) ? cleaned : null;
    }
}
