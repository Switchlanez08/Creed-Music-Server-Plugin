using System.Collections.Concurrent;
using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.Extensions.Logging;

namespace Jellyfin.Plugin.CreedMusic;

/// <summary>The albums on an artist's Apple Music "Essential Albums" shelf.</summary>
public sealed record EssentialAlbums(HashSet<string> Titles, HashSet<long> Ids);

/// <summary>
/// Reads an artist's "Essential Albums" shelf from their public music.apple.com page.
/// Returns null if the artist or the shelf can't be found (many artists have no such shelf).
/// </summary>
public class EssentialAlbumsService
{
    private readonly AppleApiClient _api;
    private readonly ILogger<EssentialAlbumsService> _log;
    private readonly ConcurrentDictionary<string, (DateTime At, EssentialAlbums? Result)> _cache = new();

    public EssentialAlbumsService(AppleApiClient api, ILogger<EssentialAlbumsService> log)
    {
        _api = api;
        _log = log;
    }

    public async Task<EssentialAlbums?> GetAsync(string artistName, CancellationToken ct)
    {
        var key = TextUtil.Normalize(artistName);
        if (key.Length == 0)
        {
            return null;
        }

        var ttl = TimeSpan.FromHours(Plugin.Config.CacheHours);
        if (_cache.TryGetValue(key, out var cached) && DateTime.UtcNow - cached.At < ttl)
        {
            return cached.Result;
        }

        var hits = await _api.SearchAsync(artistName, "musicArtist", ct).ConfigureAwait(false);
        var url = hits.FirstOrDefault(h => h.ArtistId.HasValue && TextUtil.Normalize(h.ArtistName) == key)?.ViewUrl;
        if (url is null)
        {
            _log.LogInformation("Creed Music: no Apple Music artist match for {Artist}", artistName);
            _cache[key] = (DateTime.UtcNow, null);
            return null;
        }

        var html = await _api.GetPageHtmlAsync(url, ct).ConfigureAwait(false);
        var result = Parse(html, out var diag);

        _log.LogInformation(
            "Creed Music: Essential Albums for {Artist}: {Count} found. {Diag}",
            artistName,
            result?.Titles.Count ?? 0,
            diag);

        // Don't cache a failed page fetch for long, only real answers.
        if (html is not null)
        {
            _cache[key] = (DateTime.UtcNow, result);
        }

        return result;
    }

    /// <summary>Extracts the Essential Albums shelf from the artist page HTML.</summary>
    public static EssentialAlbums? Parse(string? html, out string diag)
    {
        diag = string.Empty;
        if (string.IsNullOrEmpty(html))
        {
            diag = "No page.";
            return null;
        }

        using var doc = PageFacts.ParseServerData(html);
        if (doc is null)
        {
            diag = "Page has no serialized data.";
            return null;
        }

        if (!TryFindShelfItems(doc.RootElement, new List<JsonElement>(), out var items))
        {
            diag = "No \"Essential Albums\" shelf on the page.";
            return null;
        }

        var titles = new HashSet<string>();
        var ids = new HashSet<long>();
        foreach (var item in items.EnumerateArray())
        {
            var title = FindTitle(item);
            var normalized = TextUtil.Normalize(title);
            if (normalized.Length > 0)
            {
                titles.Add(normalized);
            }

            var raw = item.GetRawText();
            foreach (Match m in Regex.Matches(raw, @"/album/[^""/]*/(\d+)|""storeAdamID""\s*:\s*""?(\d+)"))
            {
                var g = m.Groups[1].Success ? m.Groups[1].Value : m.Groups[2].Value;
                if (long.TryParse(g, out var id))
                {
                    ids.Add(id);
                }
            }
        }

        if (titles.Count == 0 && ids.Count == 0)
        {
            diag = "Shelf found but no albums could be read from it.";
            return null;
        }

        diag = "Albums: " + string.Join(" | ", titles.Take(5));
        return new EssentialAlbums(titles, ids);
    }

    // Finds the string "Essential Albums" in the page data, then returns the items array of the nearest enclosing shelf.
    private static bool TryFindShelfItems(JsonElement e, List<JsonElement> ancestors, out JsonElement items)
    {
        if (e.ValueKind == JsonValueKind.Object)
        {
            ancestors.Add(e);
            foreach (var p in e.EnumerateObject())
            {
                if (p.Value.ValueKind == JsonValueKind.String
                    && string.Equals(p.Value.GetString()?.Trim(), "Essential Albums", StringComparison.OrdinalIgnoreCase))
                {
                    for (var i = ancestors.Count - 1; i >= 0; i--)
                    {
                        if (ancestors[i].TryGetProperty("items", out var found)
                            && found.ValueKind == JsonValueKind.Array
                            && found.GetArrayLength() > 0)
                        {
                            items = found;
                            return true;
                        }
                    }
                }
                else if (TryFindShelfItems(p.Value, ancestors, out items))
                {
                    return true;
                }
            }

            ancestors.RemoveAt(ancestors.Count - 1);
        }
        else if (e.ValueKind == JsonValueKind.Array)
        {
            foreach (var child in e.EnumerateArray())
            {
                if (TryFindShelfItems(child, ancestors, out items))
                {
                    return true;
                }
            }
        }

        items = default;
        return false;
    }

    private static string? FindTitle(JsonElement e)
    {
        if (e.ValueKind == JsonValueKind.Object)
        {
            foreach (var p in e.EnumerateObject())
            {
                if (p.Name == "title" && p.Value.ValueKind == JsonValueKind.String && !string.IsNullOrWhiteSpace(p.Value.GetString()))
                {
                    return p.Value.GetString();
                }
            }

            foreach (var p in e.EnumerateObject())
            {
                var inner = FindTitle(p.Value);
                if (inner is not null)
                {
                    return inner;
                }
            }
        }
        else if (e.ValueKind == JsonValueKind.Array)
        {
            foreach (var child in e.EnumerateArray())
            {
                var inner = FindTitle(child);
                if (inner is not null)
                {
                    return inner;
                }
            }
        }

        return null;
    }
}
