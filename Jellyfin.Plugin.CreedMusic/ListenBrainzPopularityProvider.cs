using System.Net.Http.Json;
using System.Text.Json.Serialization;

namespace Jellyfin.Plugin.CreedMusic;

public sealed class ListenBrainzPopularityProvider : IPopularityProvider
{
    private const string BaseUrl = "https://api.listenbrainz.org";
    private readonly IHttpClientFactory _httpClientFactory;

    public ListenBrainzPopularityProvider(IHttpClientFactory httpClientFactory)
    {
        _httpClientFactory = httpClientFactory;
    }

    public PopularitySource Source => PopularitySource.ListenBrainz;

    public async Task<IReadOnlyList<TrackPopularityResult>> GetArtistTopTracksAsync(
        string artistName, string? artistMbid, int limit, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(artistMbid))
        {
            return Array.Empty<TrackPopularityResult>();
        }

        var client = _httpClientFactory.CreateClient();
        client.DefaultRequestHeaders.UserAgent.ParseAdd("Jellyfin-CreedMusic/1.0");

        var url = $"{BaseUrl}/1/popularity/top-recordings-for-artist/{Uri.EscapeDataString(artistMbid)}";
        var response = await client.GetFromJsonAsync<List<LbTopRecording>>(url, ct).ConfigureAwait(false);

        return response?
            .Where(r => !string.IsNullOrWhiteSpace(r.RecordingName))
            .OrderByDescending(r => r.TotalListenCount)
            .Take(limit)
            .Select(r => new TrackPopularityResult(r.RecordingName!, r.RecordingMbid, r.TotalListenCount))
            .ToList() ?? new List<TrackPopularityResult>();
    }

    public async Task<IReadOnlyList<TrackPopularityResult>> GetAlbumTrackPopularityAsync(
        string artistName, string albumTitle, IReadOnlyList<string> recordingMbids, CancellationToken ct)
    {
        var validMbids = recordingMbids
            .Where(m => !string.IsNullOrWhiteSpace(m))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();

        if (validMbids.Count == 0)
        {
            return Array.Empty<TrackPopularityResult>();
        }

        var client = _httpClientFactory.CreateClient();
        client.DefaultRequestHeaders.UserAgent.ParseAdd("Jellyfin-CreedMusic/1.0");

        var url = $"{BaseUrl}/1/popularity/recording";
        using var res = await client.PostAsJsonAsync(url, new { recording_mbids = validMbids }, ct).ConfigureAwait(false);
        if (!res.IsSuccessStatusCode)
        {
            return Array.Empty<TrackPopularityResult>();
        }

        var stats = await res.Content.ReadFromJsonAsync<List<LbRecordingPopularity>>(cancellationToken: ct).ConfigureAwait(false);

        return stats?
            .Where(s => s.TotalListenCount.HasValue && s.TotalListenCount.Value > 0)
            .OrderByDescending(s => s.TotalListenCount!.Value)
            .Select(s => new TrackPopularityResult(string.Empty, s.RecordingMbid, s.TotalListenCount!.Value))
            .ToList() ?? new List<TrackPopularityResult>();
    }

    private sealed class LbTopRecording
    {
        [JsonPropertyName("recording_mbid")]
        public string? RecordingMbid { get; set; }

        [JsonPropertyName("recording_name")]
        public string? RecordingName { get; set; }

        [JsonPropertyName("total_listen_count")]
        public long TotalListenCount { get; set; }
    }

    private sealed class LbRecordingPopularity
    {
        [JsonPropertyName("recording_mbid")]
        public string? RecordingMbid { get; set; }

        [JsonPropertyName("total_listen_count")]
        public long? TotalListenCount { get; set; }
    }
}