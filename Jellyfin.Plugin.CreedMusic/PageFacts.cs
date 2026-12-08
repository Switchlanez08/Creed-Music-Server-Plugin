using System.Text.Json;
using System.Text.RegularExpressions;

namespace Jellyfin.Plugin.CreedMusic;

/// <summary>JSON fallback for artist facts, plus a one-line description of what a page contains (for logs).</summary>
public static class PageFacts
{
    internal static JsonDocument? ParseServerData(string html)
    {
        var m = Regex.Match(
            html,
            "<script[^>]*id=\"serialized-server-data\"[^>]*>(.*?)</script>",
            RegexOptions.Singleline | RegexOptions.IgnoreCase);
        if (!m.Success)
        {
            return null;
        }

        try
        {
            return JsonDocument.Parse(m.Groups[1].Value);
        }
        catch (JsonException)
        {
            return null;
        }
    }

    public static void FillFromJson(string html, ref string? from, ref string? label, ref string? date)
    {
        using var doc = ParseServerData(html);
        if (doc is not null)
        {
            Walk(doc.RootElement, ref from, ref label, ref date);
        }
    }

    private static void Walk(JsonElement e, ref string? from, ref string? label, ref string? date)
    {
        if (e.ValueKind == JsonValueKind.Object)
        {
            foreach (var p in e.EnumerateObject())
            {
                if (p.Value.ValueKind == JsonValueKind.String)
                {
                    var v = p.Value.GetString();
                    if (!string.IsNullOrWhiteSpace(v) && v.Length <= 80)
                    {
                        var k = p.Name.ToLowerInvariant();
                        if (from is null && (k == "origin" || k == "hometown"))
                        {
                            from = v;
                        }
                        else if (date is null && (k == "birthdate" || k == "born"))
                        {
                            label = "Born";
                            date = PageParser.NormalizeDate(v);
                        }
                        else if (date is null && (k == "formed" || k == "formeddate"))
                        {
                            label = "Formed";
                            date = PageParser.NormalizeDate(v);
                        }
                    }
                }
                else
                {
                    Walk(p.Value, ref from, ref label, ref date);
                }
            }
        }
        else if (e.ValueKind == JsonValueKind.Array)
        {
            foreach (var item in e.EnumerateArray())
            {
                Walk(item, ref from, ref label, ref date);
            }
        }
    }

    /// <summary>Short summary of what the page holds, so a log line shows why parsing found nothing.</summary>
    public static string Diagnose(string html)
    {
        var hasJson = Regex.IsMatch(html, "id=\"serialized-server-data\"", RegexOptions.IgnoreCase);
        var labels = new[] { "From", "Born", "Formed" }
            .Where(l => Regex.IsMatch(html, ">\\s*" + l + "\\s*<", RegexOptions.IgnoreCase));
        var found = new List<string>();
        using var doc = ParseServerData(html);
        if (doc is not null)
        {
            Collect(doc.RootElement, found);
        }

        return $"page length {html.Length}; serialized data: {(hasJson ? "yes" : "no")}; "
               + $"labels as own element: [{string.Join(",", labels)}]; related JSON fields: [{string.Join(" | ", found)}]";
    }

    private static void Collect(JsonElement e, List<string> found)
    {
        if (found.Count >= 10)
        {
            return;
        }

        if (e.ValueKind == JsonValueKind.Object)
        {
            foreach (var p in e.EnumerateObject())
            {
                if (Regex.IsMatch(p.Name, "origin|born|birth|formed|hometown", RegexOptions.IgnoreCase)
                    && (p.Value.ValueKind == JsonValueKind.String || p.Value.ValueKind == JsonValueKind.Number))
                {
                    var v = p.Value.ToString();
                    if (v.Length <= 100 && found.Count < 10)
                    {
                        found.Add($"{p.Name}={v}");
                    }
                }
                else
                {
                    Collect(p.Value, found);
                }
            }
        }
        else if (e.ValueKind == JsonValueKind.Array)
        {
            foreach (var item in e.EnumerateArray())
            {
                Collect(item, found);
            }
        }
    }

    /// <summary>
    /// Reads an album description from the page's visible text: the paragraph that sits between the
    /// "Genre · Year" line and the "Preview" / release-date line. Returns null if there isn't one.
    /// </summary>
    public static string? DescriptionFromText(string html)
    {
        var text = Regex.Replace(html, "<(script|style|noscript)[^>]*>.*?</\\1>", " ", RegexOptions.Singleline | RegexOptions.IgnoreCase);
        text = Regex.Replace(text, "<[^>]+>", "\n");
        var lines = System.Net.WebUtility.HtmlDecode(text)
            .Split('\n')
            .Select(l => Regex.Replace(l, "\\s+", " ").Trim())
            .Where(l => l.Length > 0)
            .ToList();

        var start = lines.FindIndex(l => Regex.IsMatch(l, "^.{1,100}\\s·\\s\\d{4}$"));
        if (start < 0)
        {
            var dot = lines.FindIndex(l => l == "·");
            if (dot >= 0 && dot + 1 < lines.Count && Regex.IsMatch(lines[dot + 1], "^\\d{4}$"))
            {
                start = dot + 1;
            }
        }

        if (start < 0)
        {
            return null;
        }

        var parts = new List<string>();
        for (var i = start + 1; i < lines.Count && parts.Count <= 12; i++)
        {
            var l = lines[i];
            if (l == "Preview"
                || l.StartsWith("℗", StringComparison.Ordinal)
                || l.StartsWith("Also available", StringComparison.OrdinalIgnoreCase)
                || Regex.IsMatch(l, "^(January|February|March|April|May|June|July|August|September|October|November|December) \\d{1,2}, \\d{4}"))
            {
                // Reached the end of the description block.
                var found = Tidy(parts);
                return found.Length is >= 40 and <= 3000 ? found : null;
            }

            parts.Add(l);
        }

        return null;
    }

    /// <summary>
    /// Reads an artist bio from the page's visible text: the paragraph(s) right after an "About ..." heading.
    /// Returns null if there isn't one.
    /// </summary>
    public static string? ArtistBioFromText(string html)
    {
        var text = Regex.Replace(html, "<(script|style|noscript)[^>]*>.*?</\\1>", " ", RegexOptions.Singleline | RegexOptions.IgnoreCase);
        text = Regex.Replace(text, "<[^>]+>", "\n");
        var lines = System.Net.WebUtility.HtmlDecode(text)
            .Split('\n')
            .Select(l => Regex.Replace(l, "\\s+", " ").Trim())
            .Where(l => l.Length > 0)
            .ToList();

        for (var i = 0; i + 1 < lines.Count; i++)
        {
            if (lines[i].Length > 60 || !lines[i].StartsWith("About", StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            var parts = new List<string>();
            for (var k = i + 1; k < lines.Count && parts.Count < 12; k++)
            {
                if (lines[k].Length < 60)
                {
                    break;
                }

                parts.Add(lines[k]);
            }

            var found = Tidy(parts);
            if (found.Length is >= 60 and <= 4000)
            {
                return found;
            }
        }

        return null;
    }

    private static string Tidy(List<string> parts)
    {
        var s = string.Join(" ", parts).Trim();
        s = Regex.Replace(s, "\\s+([.,;:!?)\\]’”])", "$1");
        s = Regex.Replace(s, "([(\\[“‘])\\s+", "$1");
        return s;
    }
}
