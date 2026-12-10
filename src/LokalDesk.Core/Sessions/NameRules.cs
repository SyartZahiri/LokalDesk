using System.Globalization;
using System.Text;

namespace LokalDesk.Core.Sessions;

/// <summary>Bereinigt den Namen, den die andere Person im Browser eingibt.</summary>
public static class NameRules
{
    public const int MaxLength = 40;

    public static bool TryNormalize(string? raw, out string name)
    {
        name = string.Empty;
        if (string.IsNullOrWhiteSpace(raw) || raw.Length > 200)
        {
            return false;
        }

        var builder = new StringBuilder(raw.Length);
        var lastWasSpace = true;
        foreach (var ch in raw)
        {
            var category = char.GetUnicodeCategory(ch);
            if (char.IsWhiteSpace(ch))
            {
                if (!lastWasSpace)
                {
                    builder.Append(' ');
                    lastWasSpace = true;
                }

                continue;
            }

            // Steuerzeichen, unsichtbare Formatzeichen (z. B. Schreibrichtungs-Umschalter)
            // und halbe Surrogatpaare haben in einem Namen nichts verloren.
            if (category is UnicodeCategory.Control or UnicodeCategory.Format
                or UnicodeCategory.PrivateUse or UnicodeCategory.OtherNotAssigned
                or UnicodeCategory.LineSeparator or UnicodeCategory.ParagraphSeparator)
            {
                continue;
            }

            builder.Append(ch);
            lastWasSpace = false;
        }

        var cleaned = builder.ToString().Trim();
        if (cleaned.Length == 0 || cleaned.Length > MaxLength)
        {
            return false;
        }

        name = cleaned;
        return true;
    }
}
