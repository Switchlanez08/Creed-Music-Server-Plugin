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

    private readonly LastFmClient _lastFm;
    private readonly ILogger<TopTracksService> _log;
    private readonly ConcurrentDictionary<string, (DateTime At, long? Plays)> _plays = new();

    public TopTracksService(LastFmClient lastFm, ILogger<TopTracksService> log)
    {
        _lastFm = lastFm;
        _log = log;
    }

    /// <summary>
    /// Normalised song names of the artist's library tracks, most played on Last.fm first (up to Config.TopTracksCount).
    /// Empty if no Last.fm key is set or nothing was found. Throws InvalidOperationException if the key is rejected.
    /// </summary>
    public async Task<IReadOnlyList<string>> GetTopTrackNamesAsync(
        string artistName, IReadOnlyList<Audio> libraryTracks, CancellationToken ct)
    {
        var cfg = Plugin.Config;
        if (string.IsNullOrWhiteSpace(cfg.LastFmApiKey))
        {
            _log.LogWarning("Creed Music: no Last.fm API key configured, cannot fetch play counts.");
            return Array.Empty<string>();
        }

        var count = Math.Max(1, cfg.TopTracksCount);
        var ttl = TimeSpan.FromHours(cfg.CacheHours);
        var artistKey = TextUtil.Normalize(artistName);

        // One lookup per distinct song name, so the same song on several albums costs a single request.
        var byName = new Dictionary<string, Audio>();
        foreach (var track in libraryTracks)
        {
            var n = TextUtil.Normalize(track.Name);
            if (n.Length > 0 && !byName.ContainsKey(n))
            {
                byName[n] = track;
            }
        }

        var counts = new List<(string Name, long Plays)>();
        foreach (var (name, track) in byName)
        {
            ct.ThrowIfCancellationRequested();

            var cacheKey = artistKey + "|" + name;
            long? plays;
            if (_plays.TryGetValue(cacheKey, out var cached) && DateTime.UtcNow - cached.At < ttl)
            {
                plays = cached.Plays;
            }
            else
            {
                track.TryGetProviderId(MetadataProvider.MusicBrainzTrack, out var mbid);
                plays = await _lastFm.GetPlayCountAsync(cfg.LastFmApiKey, artistName, track.Name, mbid, ct).ConfigureAwait(false);
                _plays[cacheKey] = (DateTime.UtcNow, plays);
                await Task.Delay(Math.Max(0, cfg.LastFmRequestDelayMs), ct).ConfigureAwait(false);
            }

            if (plays.HasValue && plays.Value >= cfg.LastFmMinPlayCount)
            {
                counts.Add((name, plays.Value));
            }
        }

        var names = counts
            .OrderByDescending(c => c.Plays)
            .Take(count)
            .Select(c => c.Name)
            .ToList();

        _log.LogInformation(
            "Creed Music: Last.fm play counts for {Artist}: {Looked} songs looked up, {Found} with counts, top {Kept} kept. First: {First}",
            artistName,
            byName.Count,
            counts.Count,
            names.Count,
            string.Join(" | ", names.Take(3)));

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
