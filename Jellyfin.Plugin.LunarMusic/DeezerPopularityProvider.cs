using System.Net.Http.Json;
using System.Text.Json.Serialization;

namespace Jellyfin.Plugin.LunarMusic;

public sealed class DeezerPopularityProvider : IPopularityProvider
{
    private const string BaseUrl = "https://api.deezer.com";
    private readonly IHttpClientFactory _httpClientFactory;

    public DeezerPopularityProvider(IHttpClientFactory httpClientFactory)
    {
        _httpClientFactory = httpClientFactory;
    }

    private static readonly SemaphoreSlim Gate = new(1, 1);
    private static DateTime _last = DateTime.MinValue;

    public PopularitySource Source => PopularitySource.Deezer;

    // Deezer allows roughly 50 requests per 5 seconds; stay well under that.
    private static async Task ThrottleAsync(CancellationToken ct)
    {
        await Gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            var wait = TimeSpan.FromMilliseconds(200) - (DateTime.UtcNow - _last);
            if (wait > TimeSpan.Zero)
            {
                await Task.Delay(wait, ct).ConfigureAwait(false);
            }

            _last = DateTime.UtcNow;
        }
        finally
        {
            Gate.Release();
        }
    }

    public async Task<IReadOnlyList<TrackPopularityResult>> GetArtistTopTracksAsync(
        string artistName, string? artistMbid, int limit, CancellationToken ct)
    {
        await ThrottleAsync(ct).ConfigureAwait(false);
        var client = _httpClientFactory.CreateClient();
        var searchUrl = $"{BaseUrl}/search/artist?q={Uri.EscapeDataString(artistName)}&limit=5";
        var search = await client.GetFromJsonAsync<DeezerSearchResponse<DeezerArtist>>(searchUrl, ct).ConfigureAwait(false);

        // Only accept a real name match; falling back to the first hit tags the wrong artist's songs.
        var artist = search?.Data?.FirstOrDefault(a => TextUtil.Score(a.Name, artistName) >= 1.0);

        if (artist is null)
        {
            return Array.Empty<TrackPopularityResult>();
        }

        await ThrottleAsync(ct).ConfigureAwait(false);
        var topUrl = $"{BaseUrl}/artist/{artist.Id}/top?limit={Math.Clamp(limit, 1, 50)}";
        var top = await client.GetFromJsonAsync<DeezerSearchResponse<DeezerTrack>>(topUrl, ct).ConfigureAwait(false);

        return top?.Data?
            .OrderByDescending(t => t.Rank)
            .Take(limit)
            .Select(t => new TrackPopularityResult(t.Title, null, t.Rank))
            .ToList() ?? new List<TrackPopularityResult>();
    }

    public async Task<IReadOnlyList<TrackPopularityResult>> GetAlbumTrackPopularityAsync(
        string artistName, string albumTitle, IReadOnlyList<string> recordingMbids, CancellationToken ct)
    {
        await ThrottleAsync(ct).ConfigureAwait(false);
        var client = _httpClientFactory.CreateClient();
        var query = $"artist:\"{artistName}\" album:\"{albumTitle}\"";
        var searchUrl = $"{BaseUrl}/search/album?q={Uri.EscapeDataString(query)}&limit=5";
        var search = await client.GetFromJsonAsync<DeezerSearchResponse<DeezerAlbumSummary>>(searchUrl, ct).ConfigureAwait(false);

        var album = search?.Data?.FirstOrDefault(a => TextUtil.Score(a.Title, albumTitle) >= 1.0)
            ?? search?.Data?.FirstOrDefault(a => TextUtil.Score(a.Title, albumTitle) >= 0.75);

        if (album is null)
        {
            return Array.Empty<TrackPopularityResult>();
        }

        await ThrottleAsync(ct).ConfigureAwait(false);
        var albumUrl = $"{BaseUrl}/album/{album.Id}";
        var details = await client.GetFromJsonAsync<DeezerAlbumDetail>(albumUrl, ct).ConfigureAwait(false);

        return details?.Tracks?.Data?
            .OrderByDescending(t => t.Rank)
            .Select(t => new TrackPopularityResult(t.Title, null, t.Rank))
            .ToList() ?? new List<TrackPopularityResult>();
    }

    private sealed class DeezerSearchResponse<T>
    {
        [JsonPropertyName("data")]
        public List<T>? Data { get; set; }
    }

    private sealed class DeezerArtist
    {
        [JsonPropertyName("id")]
        public long Id { get; set; }

        [JsonPropertyName("name")]
        public string Name { get; set; } = string.Empty;
    }

    private sealed class DeezerAlbumSummary
    {
        [JsonPropertyName("id")]
        public long Id { get; set; }

        [JsonPropertyName("title")]
        public string Title { get; set; } = string.Empty;
    }

    private sealed class DeezerAlbumDetail
    {
        [JsonPropertyName("tracks")]
        public DeezerSearchResponse<DeezerTrack>? Tracks { get; set; }
    }

    private sealed class DeezerTrack
    {
        [JsonPropertyName("title")]
        public string Title { get; set; } = string.Empty;

        [JsonPropertyName("rank")]
        public long Rank { get; set; }
    }
}