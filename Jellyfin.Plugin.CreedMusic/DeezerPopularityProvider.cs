using System.Net.Http.Json;
using System.Text.Json.Serialization;

namespace Jellyfin.Plugin.CreedMusic;

public sealed class DeezerPopularityProvider : IPopularityProvider
{
    private const string BaseUrl = "https://api.deezer.com";
    private readonly IHttpClientFactory _httpClientFactory;

    public DeezerPopularityProvider(IHttpClientFactory httpClientFactory)
    {
        _httpClientFactory = httpClientFactory;
    }

    public PopularitySource Source => PopularitySource.Deezer;

    public async Task<IReadOnlyList<TrackPopularityResult>> GetArtistTopTracksAsync(
        string artistName, string? artistMbid, int limit, CancellationToken ct)
    {
        var client = _httpClientFactory.CreateClient();
        var searchUrl = $"{BaseUrl}/search/artist?q={Uri.EscapeDataString(artistName)}&limit=5";
        var search = await client.GetFromJsonAsync<DeezerSearchResponse<DeezerArtist>>(searchUrl, ct).ConfigureAwait(false);

        var artist = search?.Data?.FirstOrDefault(a =>
            string.Equals(a.Name, artistName, StringComparison.OrdinalIgnoreCase))
            ?? search?.Data?.FirstOrDefault();

        if (artist is null)
        {
            return Array.Empty<TrackPopularityResult>();
        }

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
        var client = _httpClientFactory.CreateClient();
        var query = $"artist:\"{artistName}\" album:\"{albumTitle}\"";
        var searchUrl = $"{BaseUrl}/search/album?q={Uri.EscapeDataString(query)}&limit=5";
        var search = await client.GetFromJsonAsync<DeezerSearchResponse<DeezerAlbumSummary>>(searchUrl, ct).ConfigureAwait(false);

        var album = search?.Data?.FirstOrDefault(a =>
            string.Equals(a.Title, albumTitle, StringComparison.OrdinalIgnoreCase))
            ?? search?.Data?.FirstOrDefault();

        if (album is null)
        {
            return Array.Empty<TrackPopularityResult>();
        }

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