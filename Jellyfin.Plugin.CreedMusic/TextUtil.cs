using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace Jellyfin.Plugin.CreedMusic;

public static class TextUtil
{
    /// <summary>Lowercase, drop (feat. ...), [..] and " - Remastered" style suffixes, keep letters and digits only.</summary>
    public static string Normalize(string? s)
    {
        if (string.IsNullOrWhiteSpace(s))
        {
            return string.Empty;
        }

        var cleaned = Regex.Replace(s, @"[\(\[][^\)\]]*[\)\]]", " ");
        var dash = cleaned.IndexOf(" - ", StringComparison.Ordinal);
        if (dash > 0)
        {
            cleaned = cleaned[..dash];
        }

        var result = Letters(Fold(cleaned));
        if (result.Length > 0)
        {
            return result;
        }

        // Symbol-only titles with an edition tag ("÷ (Deluxe)") should match the plain title ("÷"), not the tag's letters.
        var stripped = cleaned.Trim();
        if (stripped.Length > 0)
        {
            return stripped.ToLowerInvariant();
        }

        var raw = Letters(Fold(s));

        // Titles made only of symbols ("!", "=", "?") have no letters at all; compare them as written.
        return raw.Length > 0 ? raw : s.Trim().ToLowerInvariant();
    }

    /// <summary>
    /// Makes spellings that Apple and local tags disagree on comparable: "Beyoncé" = "Beyonce",
    /// "Simon &amp; Garfunkel" = "Simon and Garfunkel", "The Weeknd" = "Weeknd".
    /// </summary>
    private static string Fold(string s)
    {
        s = s.Replace("&", " and ", StringComparison.Ordinal);
        var decomposed = s.Normalize(NormalizationForm.FormD);
        var sb = new StringBuilder(decomposed.Length);
        foreach (var c in decomposed)
        {
            if (CharUnicodeInfo.GetUnicodeCategory(c) != UnicodeCategory.NonSpacingMark)
            {
                sb.Append(c);
            }
        }

        var folded = sb.ToString().Replace("ø", "o", StringComparison.OrdinalIgnoreCase).Trim();
        if (folded.Length > 4 && folded.StartsWith("the ", StringComparison.OrdinalIgnoreCase))
        {
            folded = folded[4..];
        }

        return folded;
    }

    /// <summary>Strips edition tags and "Present..." prefixes for cleaner iTunes API queries.</summary>
    public static string CleanSearchTerm(string? s)
    {
        if (string.IsNullOrWhiteSpace(s))
        {
            return string.Empty;
        }

        var presentIdx = s.IndexOf("Present...", StringComparison.OrdinalIgnoreCase);
        if (presentIdx >= 0)
        {
            s = s[(presentIdx + "Present...".Length)..];
        }

        s = Regex.Replace(s, @"[\(\[][^\)\]]*[\)\]]", " ");
        return Regex.Replace(s, @"\s+", " ").Trim();
    }

    private static string Letters(string s)
    {
        var sb = new StringBuilder();
        foreach (var c in s.ToLowerInvariant())
        {
            if (char.IsLetterOrDigit(c))
            {
                sb.Append(c);
            }
        }

        return sb.ToString();
    }

    /// <summary>1 = same after normalising, 0.75 = one contains the other, 0 = unrelated.</summary>
    public static double Score(string? a, string? b)
    {
        var x = Normalize(a);
        var y = Normalize(b);
        if (x.Length == 0 || y.Length == 0)
        {
            return 0;
        }

        if (x == y)
        {
            return 1;
        }

        return x.Contains(y, StringComparison.Ordinal) || y.Contains(x, StringComparison.Ordinal) ? 0.75 : 0;
    }

    public static int? YearFrom(string? isoDate)
        => isoDate is { Length: >= 4 } && int.TryParse(isoDate.AsSpan(0, 4), out var y) ? y : null;
}
