using System.Globalization;
using System.Net;
using System.Text.Json;

namespace Jellyfin.Plugin.LunarMusic;

/// <summary>
/// Last.fm as a popularity source (needs LastFmApiKey). Without this class, choosing Last.fm as the
/// primary or a fallback source in the settings had no effect, because no provider was registered for it.
/// </summary>
public sealed class LastFmPopularityProvider : IPopularityProvider
{
    private const string BaseUrl = "https://ws.audioscrobbler.com/2.0/";
    private readonly IHttpClientFactory _httpClientFactory;

    public LastFmPopularityProvider(IHttpClientFactory httpClientFactory)
    {
        _httpClientFactory = httpClientFactory;
    }

    public PopularitySource Source => PopularitySource.LastFm;

    public async Task<IReadOnlyList<TrackPopularityResult>> GetArtistTopTracksAsync(
        string artistName, string? artistMbid, int limit, CancellationToken ct)
    {
        var key = Plugin.Config.LastFmApiKey;
        if (string.IsNullOrWhiteSpace(key))
        {
            return Array.Empty<TrackPopularityResult>();
        }

        var who = !string.IsNullOrWhiteSpace(artistMbid)
            ? $"&mbid={Uri.EscapeDataString(artistMbid)}"
            : $"&artist={Uri.EscapeDataString(artistName)}";
        var url = $"{BaseUrl}?method=artist.gettoptracks&api_key={Uri.EscapeDataString(key)}&format=json&autocorrect=1&limit={Math.Clamp(limit, 1, 200)}{who}";

        using var doc = await GetJsonAsync(url, ct).ConfigureAwait(false);
        var list = new List<TrackPopularityResult>();
        if (doc is not null
            && doc.RootElement.TryGetProperty("toptracks", out var top)
            && top.TryGetProperty("track", out var tracks)
            && tracks.ValueKind == JsonValueKind.Array)
        {
            foreach (var t in tracks.EnumerateArray())
            {
                var name = Str(t, "name");
                if (!string.IsNullOrWhiteSpace(name))
                {
                    list.Add(new TrackPopularityResult(name, Str(t, "mbid"), Count(t, "playcount")));
                }
            }
        }

        return list.OrderByDescending(r => r.Score).Take(limit).ToList();
    }

    public async Task<IReadOnlyList<TrackPopularityResult>> GetAlbumTrackPopularityAsync(
        string artistName, string albumTitle, IReadOnlyList<string> recordingMbids, CancellationToken ct)
    {
        // Per-album play counts aren't available from Last.fm in one call; PopularTagTask falls back to
        // per-track lookups when an API key is set, so report "nothing" here instead of duplicating that.
        return Array.Empty<TrackPopularityResult>();
    }

    private async Task<JsonDocument?> GetJsonAsync(string url, CancellationToken ct)
    {
        var client = _httpClientFactory.CreateClient();
        client.DefaultRequestHeaders.UserAgent.ParseAdd("Jellyfin-LunarMusic/1.1");

        for (var attempt = 0; attempt < 3; attempt++)
        {
            using var response = await client.GetAsync(url, ct).ConfigureAwait(false);
            if (response.StatusCode == HttpStatusCode.TooManyRequests)
            {
                await Task.Delay(TimeSpan.FromSeconds(2 * (attempt + 1)), ct).ConfigureAwait(false);
                continue;
            }

            var body = await response.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
            var doc = JsonDocument.Parse(body);
            if (doc.RootElement.TryGetProperty("error", out var err) && err.ValueKind == JsonValueKind.Number)
            {
                var code = err.GetInt32();
                doc.Dispose();
                if (code == 29)
                {
                    await Task.Delay(TimeSpan.FromSeconds(2 * (attempt + 1)), ct).ConfigureAwait(false);
                    continue;
                }

                if (code == 10 || code == 26)
                {
                    throw new InvalidOperationException("Last.fm API key is invalid or suspended.");
                }

                return null;
            }

            return doc;
        }

        return null;
    }

    private static string? Str(JsonElement e, string name)
        => e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;

    private static long Count(JsonElement e, string name)
        => e.TryGetProperty(name, out var v)
           && v.ValueKind == JsonValueKind.String
           && long.TryParse(v.GetString(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var n)
            ? n
            : 0;
}
