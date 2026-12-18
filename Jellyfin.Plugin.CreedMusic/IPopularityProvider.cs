namespace Jellyfin.Plugin.CreedMusic;

public enum PopularitySource
{
    None,
    Deezer,
    ListenBrainz,
    LastFm
}

public sealed record TrackPopularityResult(
    string Title,
    string? RecordingMbid,
    long Score
);

public interface IPopularityProvider
{
    PopularitySource Source { get; }

    Task<IReadOnlyList<TrackPopularityResult>> GetArtistTopTracksAsync(
        string artistName,
        string? artistMbid,
        int limit,
        CancellationToken ct);

    Task<IReadOnlyList<TrackPopularityResult>> GetAlbumTrackPopularityAsync(
        string artistName,
        string albumTitle,
        IReadOnlyList<string> recordingMbids,
        CancellationToken ct);
}