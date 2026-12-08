using System.Text.Json;
using System.Text.RegularExpressions;

namespace Jellyfin.Plugin.CreedMusic;

/// <summary>One-line summaries of a downloaded page, written to the log when parsing finds nothing.</summary>
public static class PageDiag
{
    public static string ArtistPage(string html)
    {
        var keys = Regex.Matches(
                html,
                "\"(\\w*(?:origin|born|formed|birth|hometown)\\w*)\"\\s*:",
                RegexOptions.IgnoreCase)
            .Select(m => m.Groups[1].Value)
            .Distinct()
            .Take(10);

        return PageFacts.Diagnose(html) + $"; any JSON keys like origin/born/formed (any value type): [{string.Join(",", keys)}]";
    }

    public static string AlbumPage(string html)
    {
        var notes = Regex.Matches(html, "\"editorialNotes\"\\s*:").Count;
        var longs = new List<string>();
        using var doc = PageFacts.ParseServerData(html);
        if (doc is not null)
        {
            CollectLong(doc.RootElement, longs);
        }

        var textFound = PageFacts.DescriptionFromText(html) is not null;
        return $"page length {html.Length}; editorialNotes keys: {notes}; description in page text: {(textFound ? "yes" : "no")}; "
               + $"long prose fields in data: [{string.Join(" | ", longs)}]";
    }

    private static void CollectLong(JsonElement e, List<string> found)
    {
        if (found.Count >= 6)
        {
            return;
        }

        if (e.ValueKind == JsonValueKind.Object)
        {
            foreach (var p in e.EnumerateObject())
            {
                if (p.Value.ValueKind == JsonValueKind.String)
                {
                    var v = p.Value.GetString() ?? string.Empty;
                    if (v.Length >= 120 && v.Count(c => c == ' ') >= 10 && !v.StartsWith("http", StringComparison.OrdinalIgnoreCase) && found.Count < 6)
                    {
                        found.Add($"{p.Name}: {v[..Math.Min(60, v.Length)].Replace('\n', ' ')}");
                    }
                }
                else
                {
                    CollectLong(p.Value, found);
                }
            }
        }
        else if (e.ValueKind == JsonValueKind.Array)
        {
            foreach (var item in e.EnumerateArray())
            {
                CollectLong(item, found);
            }
        }
    }
}
