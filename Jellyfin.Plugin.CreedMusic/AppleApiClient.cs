using System.Text.Json;
using MediaBrowser.Common.Configuration;
using MediaBrowser.Common.Net;
using Microsoft.Extensions.Logging;

namespace Jellyfin.Plugin.CreedMusic;

public sealed record ItunesItem(
    string WrapperType,
    string? Kind,
    long? ArtistId,
    long? CollectionId,
    long? TrackId,
    string? ArtistName,
    string? CollectionName,
    string? TrackName,
    string? ViewUrl,
    string? ArtworkUrl,
    string? ReleaseDate,
    string? Genre,
    string? LongDescription,
    string? Explicitness = null);

/// <summary>
/// Talks to the free iTunes Search/Lookup API (JSON, no key) and fetches public music.apple.com pages.
/// All requests go through one gate with a minimum delay, because Apple rate-limits these endpoints.
/// </summary>
public class AppleApiClient
{
    private const string UserAgent =
        "Mozilla/5.0 (X11; Linux x86_64) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/126.0 Safari/537.36";

    private readonly IHttpClientFactory _http;
    private readonly IApplicationPaths _paths;
    private readonly ILogger<AppleApiClient> _log;
    private readonly SemaphoreSlim _gate = new(1, 1);
    private DateTime _last = DateTime.MinValue;
    private readonly System.Collections.Concurrent.ConcurrentDictionary<string, (DateTime At, string Html)> _pages = new();

    public AppleApiClient(IHttpClientFactory http, IApplicationPaths paths, ILogger<AppleApiClient> log)
    {
        _http = http;
        _paths = paths;
        _log = log;
    }

    private static string Country => Plugin.Config.Storefront;

    public Task<List<ItunesItem>> SearchAsync(string term, string entity, CancellationToken ct, string? country = null)
    {
        var query = System.Text.RegularExpressions.Regex.Replace(term.Replace('&', ' '), @"\s+", " ").Trim();
        return QueryAsync(
            $"https://itunes.apple.com/search?term={Uri.EscapeDataString(query)}&entity={entity}&limit=10&country={country ?? Country}",
            ct);
    }

    public Task<List<ItunesItem>> LookupAsync(long id, string? entity, int limit, CancellationToken ct, bool popular = false, string? country = null)
    {
        var url = $"https://itunes.apple.com/lookup?id={id}&country={country ?? Country}&limit={limit}";
        if (entity is not null)
        {
            url += $"&entity={entity}";
        }

        if (popular)
        {
            url += "&sort=popular";
        }

        return QueryAsync(url, ct);
    }

    public async Task<string?> GetPageHtmlAsync(string? url, CancellationToken ct)
    {
        if (string.IsNullOrEmpty(url))
        {
            return null;
        }

        var clean = url.Split('?')[0];
        if (_pages.TryGetValue(clean, out var hit) && DateTime.UtcNow - hit.At < TimeSpan.FromMinutes(5))
        {
            return hit.Html;
        }

        var html = await GetStringAsync(clean, ct).ConfigureAwait(false);
        if (html is not null)
        {
            _pages[clean] = (DateTime.UtcNow, html);
        }

        if (html is not null && Plugin.Config.DebugDumpPages)
        {
            try
            {
                var dir = Path.Combine(_paths.DataPath, "apple-music-debug");
                Directory.CreateDirectory(dir);
                var name = new string(clean.Select(c => char.IsLetterOrDigit(c) ? c : '_').ToArray());
                await File.WriteAllTextAsync(Path.Combine(dir, name[^Math.Min(name.Length, 120)..] + ".html"), html, ct)
                    .ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                _log.LogWarning(ex, "Could not write Apple Music debug page");
            }
        }

        return html;
    }

    public async Task<HttpResponseMessage> GetImageResponseAsync(string url, CancellationToken ct)
        => await _http.CreateClient(NamedClient.Default).GetAsync(new Uri(url), ct).ConfigureAwait(false);

    private async Task<List<ItunesItem>> QueryAsync(string url, CancellationToken ct)
    {
        var list = new List<ItunesItem>();
        var json = await GetStringAsync(url, ct).ConfigureAwait(false);
        if (json is null)
        {
            return list;
        }

        try
        {
            using var doc = JsonDocument.Parse(json);
            if (doc.RootElement.TryGetProperty("results", out var arr))
            {
                foreach (var e in arr.EnumerateArray())
                {
                    list.Add(Parse(e));
                }
            }
        }
        catch (JsonException ex)
        {
            _log.LogWarning(ex, "Unexpected response from {Url}", url);
        }

        return list;
    }

    private async Task<string?> GetStringAsync(string url, CancellationToken ct)
    {
        const int MaxAttempts = 3;
        var isApi = url.Contains("itunes.apple.com", StringComparison.OrdinalIgnoreCase);

        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            for (var attempt = 1; attempt <= MaxAttempts; attempt++)
            {
                var wait = TimeSpan.FromMilliseconds(Plugin.Config.MinRequestIntervalMs) - (DateTime.UtcNow - _last);
                if (wait > TimeSpan.Zero)
                {
                    await Task.Delay(wait, ct).ConfigureAwait(false);
                }

                TimeSpan? retryDelay = null;
                try
                {
                    using var req = new HttpRequestMessage(HttpMethod.Get, url);
                    req.Headers.UserAgent.ParseAdd(UserAgent);
                    req.Headers.AcceptLanguage.ParseAdd("en-US,en;q=0.9");

                    using var resp = await _http.CreateClient(NamedClient.Default).SendAsync(req, ct).ConfigureAwait(false);
                    _last = DateTime.UtcNow;
                    if (resp.IsSuccessStatusCode)
                    {
                        return await resp.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
                    }

                    var code = (int)resp.StatusCode;

                    // The iTunes API answers 403 when its rate limit is hit; the website answers 429.
                    var retryable = code == 429 || code >= 500 || (code == 403 && isApi);
                    if (!retryable || attempt == MaxAttempts)
                    {
                        _log.LogWarning("Apple request failed: {Status} {Url}", code, url);
                        return null;
                    }

                    var backoff = resp.Headers.RetryAfter?.Delta ?? TimeSpan.FromSeconds(20 * attempt);
                    retryDelay = backoff > TimeSpan.FromSeconds(90) ? TimeSpan.FromSeconds(90) : backoff;
                    _log.LogWarning(
                        "Apple request returned {Status} (probably rate limited), retrying in {Seconds}s: {Url}",
                        code,
                        (int)retryDelay.Value.TotalSeconds,
                        url);
                }
                catch (HttpRequestException ex)
                {
                    _last = DateTime.UtcNow;
                    if (attempt == MaxAttempts)
                    {
                        _log.LogWarning(ex, "Apple request failed: {Url}", url);
                        return null;
                    }

                    retryDelay = TimeSpan.FromSeconds(5 * attempt);
                }

                if (retryDelay is { } d)
                {
                    await Task.Delay(d, ct).ConfigureAwait(false);
                    _last = DateTime.UtcNow;
                }
            }

            return null;
        }
        finally
        {
            _gate.Release();
        }
    }

    private static ItunesItem Parse(JsonElement e) => new(
        Str(e, "wrapperType") ?? string.Empty,
        Str(e, "kind"),
        Lng(e, "artistId"),
        Lng(e, "collectionId"),
        Lng(e, "trackId"),
        Str(e, "artistName"),
        Str(e, "collectionName"),
        Str(e, "trackName"),
        Str(e, "collectionViewUrl") ?? Str(e, "trackViewUrl") ?? Str(e, "artistLinkUrl"),
        Str(e, "artworkUrl100"),
        Str(e, "releaseDate"),
        Str(e, "primaryGenreName"),
        Str(e, "longDescription"),
        Str(e, "collectionExplicitness"));

    private static string? Str(JsonElement e, string name)
        => e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;

    private static long? Lng(JsonElement e, string name)
        => e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.Number && v.TryGetInt64(out var n) ? n : null;
}
