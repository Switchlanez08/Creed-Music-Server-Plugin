using System.Collections.Concurrent;
using System.Globalization;
using System.Net.Http.Headers;
using System.Text.Json;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Model.Entities;
using Microsoft.Extensions.Logging;

namespace Jellyfin.Plugin.LunarMusic;

/// <summary>Looks up an artist's "From" and "Born"/"Formed" facts from Apple Music, falling back to MusicBrainz.</summary>
public class ArtistFactsService
{
    private static readonly HttpClient MbHttp = CreateMbClient();
    private static readonly SemaphoreSlim MbRateGate = new(1, 1);
    private static DateTime _lastMbRequestUtc = DateTime.MinValue;

    private readonly AppleApiClient _api;
    private readonly ILogger<ArtistFactsService> _log;
    private readonly ConcurrentDictionary<string, (DateTime At, ArtistFacts? Facts)> _cache = new();

    public ArtistFactsService(AppleApiClient api, ILogger<ArtistFactsService> log)
    {
        _api = api;
        _log = log;
    }

    private static HttpClient CreateMbClient()
    {
        var client = new HttpClient { Timeout = TimeSpan.FromSeconds(15) };
        client.DefaultRequestHeaders.UserAgent.Clear();
        client.DefaultRequestHeaders.UserAgent.Add(new ProductInfoHeaderValue("Jellyfin.Plugin.LunarMusic", "1.1.0"));
        client.DefaultRequestHeaders.UserAgent.Add(new ProductInfoHeaderValue("(https://github.com/Switchlanez08/Creed-Music-Server-Plugin)"));
        client.DefaultRequestHeaders.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));
        return client;
    }

    public static bool IsFactTag(string tag)
        => tag.StartsWith("From: ", StringComparison.OrdinalIgnoreCase)
           || tag.StartsWith("Born: ", StringComparison.OrdinalIgnoreCase)
           || tag.StartsWith("Formed: ", StringComparison.OrdinalIgnoreCase);

    /// <summary>Replaces From/Born/Formed tags and native location/date fields on the item.</summary>
    public static bool ApplyTags(BaseItem item, ArtistFacts facts)
    {
        var changed = false;

        var existing = item.Tags ?? Array.Empty<string>();
        var tags = existing.Where(t => !IsFactTag(t)).ToList();
        if (!string.IsNullOrWhiteSpace(facts.From))
        {
            tags.Add("From: " + facts.From);
        }

        if (!string.IsNullOrWhiteSpace(facts.Date))
        {
            tags.Add($"{facts.DateLabel}: {facts.Date}");
        }

        if (!new HashSet<string>(tags).SetEquals(existing))
        {
            item.Tags = tags.ToArray();
            changed = true;
        }

        // Also populate Jellyfin's native ProductionLocations ("From") & PremiereDate ("Born")
        if (!string.IsNullOrWhiteSpace(facts.From)
            && !item.LockedFields.Contains(MetadataField.ProductionLocations)
            && (item.ProductionLocations is null || item.ProductionLocations.Length == 0))
        {
            item.ProductionLocations = new[] { facts.From };
            changed = true;
        }

        if (!string.IsNullOrWhiteSpace(facts.Date)
            && item.PremiereDate is null
            && TryParseFactDate(facts.Date, out var parsedDate))
        {
            item.PremiereDate = parsedDate;
            item.ProductionYear ??= parsedDate.Year;
            changed = true;
        }

        return changed;
    }

    private static bool TryParseFactDate(string raw, out DateTime parsed)
    {
        if (DateTime.TryParse(raw, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out parsed))
        {
            return true;
        }

        if (raw.Length == 4 && int.TryParse(raw, out var year) && year is >= 1800 and <= 2100)
        {
            parsed = new DateTime(year, 1, 1, 0, 0, 0, DateTimeKind.Utc);
            return true;
        }

        parsed = default;
        return false;
    }

    public async Task<ArtistFacts?> GetAsync(
        string name,
        long? appleArtistId,
        CancellationToken ct,
        string? musicBrainzId = null)
    {
        var key = appleArtistId?.ToString()
                  ?? (!string.IsNullOrWhiteSpace(musicBrainzId) ? "mb:" + musicBrainzId.Trim() : "n:" + TextUtil.Normalize(name));
        var ttl = TimeSpan.FromHours(Plugin.Config.CacheHours);
        if (_cache.TryGetValue(key, out var cached) && DateTime.UtcNow - cached.At < ttl)
        {
            return cached.Facts;
        }

        string? url;
        if (appleArtistId is not null)
        {
            var looked = await _api.LookupAsync(appleArtistId.Value, null, 1, ct).ConfigureAwait(false);
            url = looked.FirstOrDefault(i => i.ArtistId.HasValue)?.ViewUrl;
        }
        else
        {
            var wanted = TextUtil.Normalize(name);
            var hits = await _api.SearchAsync(name, "musicArtist", ct).ConfigureAwait(false);
            url = hits.FirstOrDefault(h => h.ArtistId.HasValue && TextUtil.Normalize(h.ArtistName) == wanted)?.ViewUrl;
        }

        ArtistFacts? facts = null;
        if (url is not null)
        {
            var html = await _api.GetPageHtmlAsync(url, ct).ConfigureAwait(false);
            facts = html is null ? null : PageParser.ExtractArtistFacts(html);
        }

        // Fall back to MusicBrainz if Apple Music had no facts or missed From/Date
        if (facts is null || string.IsNullOrWhiteSpace(facts.From) || string.IsNullOrWhiteSpace(facts.Date))
        {
            var mbFacts = await GetFromMusicBrainzAsync(name, musicBrainzId, ct).ConfigureAwait(false);
            if (mbFacts is not null)
            {
                if (facts is null)
                {
                    facts = mbFacts;
                }
                else
                {
                    var mergedFrom = !string.IsNullOrWhiteSpace(facts.From) ? facts.From : mbFacts.From;
                    var mergedDate = !string.IsNullOrWhiteSpace(facts.Date) ? facts.Date : mbFacts.Date;
                    var mergedLabel = !string.IsNullOrWhiteSpace(facts.Date) ? facts.DateLabel : mbFacts.DateLabel;
                    facts = new ArtistFacts(mergedFrom, mergedLabel, mergedDate);
                }

                _log.LogInformation(
                    "AppleMusicMeta: filled From/Born for \"{Artist}\" via MusicBrainz (From: {From}, {Label}: {Date})",
                    name,
                    facts.From ?? "-",
                    facts.DateLabel,
                    facts.Date ?? "-");
            }
            else if (url is not null)
            {
                _log.LogInformation("AppleMusicMeta: no From/Born found for \"{Artist}\" on Apple Music or MusicBrainz", name);
            }
        }

        _cache[key] = (DateTime.UtcNow, facts);
        return facts;
    }

    private async Task<ArtistFacts?> GetFromMusicBrainzAsync(string name, string? musicBrainzId, CancellationToken ct)
    {
        try
        {
            string? json = null;
            if (!string.IsNullOrWhiteSpace(musicBrainzId))
            {
                var cleanId = Uri.EscapeDataString(musicBrainzId.Trim());
                json = await FetchMusicBrainzJsonAsync($"https://musicbrainz.org/ws/2/artist/{cleanId}?fmt=json", ct).ConfigureAwait(false);
                if (json is not null)
                {
                    using var doc = JsonDocument.Parse(json);
                    return ParseMusicBrainzArtistElement(doc.RootElement);
                }
            }

            var escapedName = Uri.EscapeDataString(name.Trim().Replace("\\", "\\\\").Replace("\"", "\\\""));
            var searchUrl = $"https://musicbrainz.org/ws/2/artist/?query=artist:%22{escapedName}%22&limit=5&fmt=json";
            json = await FetchMusicBrainzJsonAsync(searchUrl, ct).ConfigureAwait(false);
            if (json is null)
            {
                return null;
            }

            using var searchDoc = JsonDocument.Parse(json);
            if (!searchDoc.RootElement.TryGetProperty("artists", out var artistsEl) || artistsEl.ValueKind != JsonValueKind.Array)
            {
                return null;
            }

            var wanted = TextUtil.Normalize(name);
            JsonElement? bestMatch = null;
            foreach (var candidate in artistsEl.EnumerateArray())
            {
                var candidateName = candidate.TryGetProperty("name", out var nEl) ? nEl.GetString() : null;
                if (!string.IsNullOrWhiteSpace(candidateName) && TextUtil.Normalize(candidateName) == wanted)
                {
                    bestMatch = candidate;
                    break;
                }

            }

            return bestMatch.HasValue ? ParseMusicBrainzArtistElement(bestMatch.Value) : null;
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _log.LogDebug(ex, "AppleMusicMeta: MusicBrainz lookup failed for \"{Artist}\"", name);
            return null;
        }
    }

    private static async Task<string?> FetchMusicBrainzJsonAsync(string url, CancellationToken ct)
    {
        await MbRateGate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            var elapsed = DateTime.UtcNow - _lastMbRequestUtc;
            if (elapsed < TimeSpan.FromMilliseconds(1100))
            {
                await Task.Delay(TimeSpan.FromMilliseconds(1100) - elapsed, ct).ConfigureAwait(false);
            }

            _lastMbRequestUtc = DateTime.UtcNow;
            using var resp = await MbHttp.GetAsync(url, ct).ConfigureAwait(false);
            if (!resp.IsSuccessStatusCode)
            {
                return null;
            }

            return await resp.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
        }
        finally
        {
            MbRateGate.Release();
        }
    }

    private static ArtistFacts? ParseMusicBrainzArtistElement(JsonElement el)
    {
        var type = el.TryGetProperty("type", out var tEl) && tEl.ValueKind == JsonValueKind.String ? tEl.GetString() : null;
        var isGroup = string.Equals(type, "Group", StringComparison.OrdinalIgnoreCase)
                      || string.Equals(type, "Orchestra", StringComparison.OrdinalIgnoreCase)
                      || string.Equals(type, "Choir", StringComparison.OrdinalIgnoreCase);

        string? beginArea = null;
        if (el.TryGetProperty("begin-area", out var baEl) && baEl.ValueKind == JsonValueKind.Object
            && baEl.TryGetProperty("name", out var baName) && baName.ValueKind == JsonValueKind.String)
        {
            beginArea = baName.GetString();
        }

        string? area = null;
        if (el.TryGetProperty("area", out var aEl) && aEl.ValueKind == JsonValueKind.Object
            && aEl.TryGetProperty("name", out var aName) && aName.ValueKind == JsonValueKind.String)
        {
            area = aName.GetString();
        }

        var from = !string.IsNullOrWhiteSpace(beginArea) ? beginArea : area;

        string? rawBegin = null;
        if (el.TryGetProperty("life-span", out var lsEl) && lsEl.ValueKind == JsonValueKind.Object
            && lsEl.TryGetProperty("begin", out var bEl) && bEl.ValueKind == JsonValueKind.String)
        {
            rawBegin = bEl.GetString();
        }

        var formattedDate = FormatMusicBrainzDate(rawBegin);
        if (string.IsNullOrWhiteSpace(from) && string.IsNullOrWhiteSpace(formattedDate))
        {
            return null;
        }

        return new ArtistFacts(from, isGroup ? "Formed" : "Born", formattedDate);
    }

    private static string? FormatMusicBrainzDate(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw))
        {
            return null;
        }

        var trimmed = raw.Trim();
        if (DateTime.TryParseExact(trimmed, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var fullDate))
        {
            return fullDate.ToString("d MMMM yyyy", CultureInfo.InvariantCulture);
        }

        if (DateTime.TryParseExact(trimmed, "yyyy-MM", CultureInfo.InvariantCulture, DateTimeStyles.None, out var monthDate))
        {
            return monthDate.ToString("MMMM yyyy", CultureInfo.InvariantCulture);
        }

        return trimmed;
    }
}
