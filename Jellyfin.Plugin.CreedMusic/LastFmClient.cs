using System.Globalization;
using System.Net;
using System.Text.Json;
using Microsoft.Extensions.Logging;

namespace Jellyfin.Plugin.CreedMusic;

public class LastFmClient
{
    private const string BaseUrl = "https://ws.audioscrobbler.com/2.0/";
    private readonly IHttpClientFactory _httpClientFactory;
    private readonly ILogger<LastFmClient> _logger;

    public LastFmClient(IHttpClientFactory httpClientFactory, ILogger<LastFmClient> logger)
    {
        _httpClientFactory = httpClientFactory;
        _logger = logger;
    }

    /// <summary>Returns the global Last.fm play count for a track, or null if not found.</summary>
    public async Task<long?> GetPlayCountAsync(
        string apiKey, string artist, string track, string? musicBrainzTrackId, CancellationToken ct)
    {
        var query = $"?method=track.getInfo&api_key={Uri.EscapeDataString(apiKey)}&format=json&autocorrect=1";
        query += !string.IsNullOrWhiteSpace(musicBrainzTrackId)
            ? $"&mbid={Uri.EscapeDataString(musicBrainzTrackId)}"
            : $"&artist={Uri.EscapeDataString(artist)}&track={Uri.EscapeDataString(track)}";

        var client = _httpClientFactory.CreateClient();
        client.DefaultRequestHeaders.UserAgent.ParseAdd("Jellyfin-CreedMusic/1.0");

        for (var attempt = 0; attempt < 3; attempt++)
        {
            using var response = await client.GetAsync(BaseUrl + query, ct).ConfigureAwait(false);

            if (response.StatusCode == HttpStatusCode.TooManyRequests)
            {
                await Task.Delay(TimeSpan.FromSeconds(2 * (attempt + 1)), ct).ConfigureAwait(false);
                continue;
            }

            var body = await response.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
            using var doc = JsonDocument.Parse(body);
            var root = doc.RootElement;

            if (root.TryGetProperty("error", out var err))
            {
                var code = err.GetInt32();
                if (code == 29) // rate limit exceeded
                {
                    await Task.Delay(TimeSpan.FromSeconds(2 * (attempt + 1)), ct).ConfigureAwait(false);
                    continue;
                }

                if (code == 10 || code == 26)
                {
                    throw new InvalidOperationException("Last.fm API key is invalid or suspended.");
                }

                _logger.LogDebug("Last.fm: {Artist} - {Track}: error {Code}", artist, track, code);
                return null;
            }

            if (root.TryGetProperty("track", out var t)
                && t.TryGetProperty("playcount", out var pc)
                && long.TryParse(pc.GetString(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var count))
            {
                return count;
            }

            return null;
        }

        return null;
    }
}
