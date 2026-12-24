using System.Collections.Concurrent;
using Microsoft.Extensions.Logging;

namespace Jellyfin.Plugin.LunarMusic;

public sealed class PopularityFallbackService
{
    private readonly IReadOnlyDictionary<PopularitySource, IPopularityProvider> _providers;
    private readonly ILogger<PopularityFallbackService> _log;
    private readonly ConcurrentDictionary<string, (DateTime At, IReadOnlyList<TrackPopularityResult> Data)> _cache = new();

    public PopularityFallbackService(
        IEnumerable<IPopularityProvider> providers,
        ILogger<PopularityFallbackService> log)
    {
        _providers = providers.ToDictionary(p => p.Source);
        _log = log;
    }

    public async Task<(PopularitySource Source, IReadOnlyList<TrackPopularityResult> Tracks)> GetArtistTopTracksAsync(
        string artistName, string? artistMbid, int limit, CancellationToken ct)
    {
        var ttl = TimeSpan.FromHours(Math.Max(1, Plugin.Config.CacheHours));

        foreach (var source in GetChain())
        {
            if (source == PopularitySource.LastFm && string.IsNullOrWhiteSpace(Plugin.Config.LastFmApiKey))
            {
                continue;
            }

            if (!_providers.TryGetValue(source, out var provider))
            {
                continue;
            }

            var key = $"artist|{source}|{artistMbid ?? TextUtil.Normalize(artistName)}|{limit}";
            if (_cache.TryGetValue(key, out var cached) && DateTime.UtcNow - cached.At < ttl)
            {
                if (cached.Data.Count > 0)
                {
                    return (source, cached.Data);
                }
                continue;
            }

            try
            {
                var results = await provider.GetArtistTopTracksAsync(artistName, artistMbid, limit, ct).ConfigureAwait(false);
                _cache[key] = (DateTime.UtcNow, results);
                if (results.Count > 0)
                {
                    return (source, results);
                }
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (Exception ex)
            {
                _log.LogWarning(ex, "Lunar Music: {Source} failed for artist '{Artist}'", source, artistName);
            }
        }

        return (PopularitySource.None, Array.Empty<TrackPopularityResult>());
    }

    public async Task<(PopularitySource Source, IReadOnlyList<TrackPopularityResult> Tracks)> GetAlbumTrackPopularityAsync(
        string artistName, string albumTitle, IReadOnlyList<string> recordingMbids, CancellationToken ct)
    {
        var ttl = TimeSpan.FromHours(Math.Max(1, Plugin.Config.CacheHours));

        foreach (var source in GetChain())
        {
            if (source == PopularitySource.LastFm && string.IsNullOrWhiteSpace(Plugin.Config.LastFmApiKey))
            {
                continue;
            }

            if (!_providers.TryGetValue(source, out var provider))
            {
                continue;
            }

            var key = $"album|{source}|{TextUtil.Normalize(artistName)}|{TextUtil.Normalize(albumTitle)}";
            if (_cache.TryGetValue(key, out var cached) && DateTime.UtcNow - cached.At < ttl)
            {
                if (cached.Data.Count > 0)
                {
                    return (source, cached.Data);
                }
                continue;
            }

            try
            {
                var results = await provider.GetAlbumTrackPopularityAsync(artistName, albumTitle, recordingMbids, ct).ConfigureAwait(false);
                _cache[key] = (DateTime.UtcNow, results);
                if (results.Count > 0)
                {
                    return (source, results);
                }
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (Exception ex)
            {
                _log.LogWarning(ex, "Lunar Music: {Source} failed for album '{Artist} - {Album}'", source, artistName, albumTitle);
            }
        }

        return (PopularitySource.None, Array.Empty<TrackPopularityResult>());
    }

    private static IReadOnlyList<PopularitySource> GetChain()
    {
        var cfg = Plugin.Config;
        return new[] { cfg.PopularityPrimarySource, cfg.PopularityFallback1, cfg.PopularityFallback2 }
            .Where(s => s != PopularitySource.None)
            .Distinct()
            .ToList();
    }
}