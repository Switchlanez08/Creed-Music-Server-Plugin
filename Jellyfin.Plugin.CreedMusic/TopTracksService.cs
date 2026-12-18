using System.Collections.Concurrent;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Entities.Audio;
using MediaBrowser.Model.Entities;
using Microsoft.Extensions.Logging;

namespace Jellyfin.Plugin.CreedMusic;

/// <summary>
/// Works out an artist's most popular songs from Last.fm play counts (track.getInfo, which works on a free API key)
/// and applies TopTracks:N tags. The ranking covers the songs in your library.
/// </summary>
public class TopTracksService
{
    public const string TagPrefix = "TopTracks:";

    private readonly PopularityFallbackService _popularity;
    private readonly ILogger<TopTracksService> _log;

    public TopTracksService(PopularityFallbackService popularity, ILogger<TopTracksService> log)
    {
        _popularity = popularity;
        _log = log;
    }

    /// <summary>
    /// Normalised song names of the artist's library tracks, ordered by configured popularity providers
    /// (Deezer / ListenBrainz / Last.fm), up to Config.TopTracksCount.
    /// </summary>
    public async Task<IReadOnlyList<string>> GetTopTrackNamesAsync(
        string artistName, IReadOnlyList<Audio> libraryTracks, CancellationToken ct)
    {
        var cfg = Plugin.Config;
        var count = Math.Max(1, cfg.TopTracksCount);

        var artistMbid = libraryTracks
            .Select(t => t.TryGetProviderId(MetadataProvider.MusicBrainzArtist, out var id) ? id : null)
            .FirstOrDefault(id => !string.IsNullOrWhiteSpace(id));

        var (source, results) = await _popularity
            .GetArtistTopTracksAsync(artistName, artistMbid, count * 2, ct)
            .ConfigureAwait(false);

        if (source == PopularitySource.None || results.Count == 0)
        {
            return Array.Empty<string>();
        }

        var libraryNames = libraryTracks
            .Select(t => TextUtil.Normalize(t.Name))
            .Where(n => n.Length > 0)
            .ToHashSet();

        var names = results
            .Select(r => TextUtil.Normalize(r.Title))
            .Where(n => n.Length > 0 && libraryNames.Contains(n))
            .Distinct()
            .Take(count)
            .ToList();

        _log.LogInformation(
            "Creed Music: top tracks for {Artist} via {Source}: matched {Matched} of {Limit} requested",
            artistName,
            source,
            names.Count,
            count);

        return names;
    }

    public static int? RankOf(IReadOnlyList<string> topNames, string? trackName)
    {
        var n = TextUtil.Normalize(trackName);
        for (var i = 0; i < topNames.Count; i++)
        {
            if (topNames[i] == n)
            {
                return i + 1;
            }
        }

        return null;
    }

    /// <summary>Replaces any TopTracks:* tag on the item. Returns true if the tags changed.</summary>
    public static bool SetRankTag(BaseItem item, int? rank)
    {
        var existing = item.Tags ?? Array.Empty<string>();
        var kept = existing.Where(t => !t.StartsWith(TagPrefix, StringComparison.OrdinalIgnoreCase)).ToList();
        if (rank is not null)
        {
            kept.Add(TagPrefix + rank.Value);
        }

        if (new HashSet<string>(kept).SetEquals(existing))
        {
            return false;
        }

        item.Tags = kept.ToArray();
        return true;
    }
}
