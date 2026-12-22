using Jellyfin.Data.Enums;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Entities.Audio;
using MediaBrowser.Controller.Library;
using MediaBrowser.Model.Tasks;
using Microsoft.Extensions.Logging;
using MediaBrowser.Model.Entities;


namespace Jellyfin.Plugin.CreedMusic;

public class PopularTagTask : IScheduledTask
{
    private readonly ILibraryManager _library;
    private readonly PopularityFallbackService _popularity;
    private readonly LastFmClient _lastFm;
    private readonly ILogger<PopularTagTask> _logger;

    public PopularTagTask(
        ILibraryManager library,
        PopularityFallbackService popularity,
        LastFmClient lastFm,
        ILogger<PopularTagTask> logger)
    {
        _library = library;
        _popularity = popularity;
        _lastFm = lastFm;
        _logger = logger;
    }

    public string Name => "Tag album popular tracks";
    public string Key => "CreedMusicLastFmPopular";
    public string Description => "Tags the top tracks of each album as Popular using Deezer, ListenBrainz, or optional Last.fm fallback.";
    public string Category => "Creed Music Server Plugin";

    public IEnumerable<TaskTriggerInfo> GetDefaultTriggers()
    {
        yield return new TaskTriggerInfo
        {
            Type = TaskTriggerInfoType.WeeklyTrigger,
            DayOfWeek = DayOfWeek.Sunday,
            TimeOfDayTicks = TimeSpan.FromHours(3).Ticks
        };
    }

    public async Task ExecuteAsync(IProgress<double> progress, CancellationToken ct)
    {
        var cfg = Plugin.Config;

        var tag = string.IsNullOrWhiteSpace(cfg.LastFmTagName) ? "Popular" : cfg.LastFmTagName.Trim();
        var topCount = Math.Max(1, cfg.LastFmTopCount);

        var albums = _library.GetItemList(new InternalItemsQuery
        {
            IncludeItemTypes = new[] { BaseItemKind.MusicAlbum },
            Recursive = true
        });

        for (var i = 0; i < albums.Count; i++)
        {
            ct.ThrowIfCancellationRequested();
            var album = albums[i];

            try
            {
                await ProcessAlbumAsync(album, cfg, tag, topCount, ct).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (InvalidOperationException ex)
            {
                _logger.LogError(ex, "Creed Music: Last.fm popular-tracks task aborting.");
                return;
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "Creed Music: Last.fm popular-tracks task failed on album {Album}", album.Name);
            }

            progress.Report((i + 1) * 100.0 / albums.Count);
        }
    }

    private async Task ProcessAlbumAsync(
        BaseItem album, PluginConfiguration cfg, string tag, int topCount, CancellationToken ct)
    {
        var tracks = _library.GetItemList(new InternalItemsQuery
        {
            ParentId = album.Id,
            IncludeItemTypes = new[] { BaseItemKind.Audio },
            Recursive = true
        }).OfType<Audio>().ToList();

        if (tracks.Count == 0)
        {
            return;
        }

        // Small releases (fewer tracks than the minimum) use their own count; 0 means skip them.
        var effectiveTop = topCount;
        if (tracks.Count < cfg.LastFmMinTracksInAlbum)
        {
            if (cfg.PopularSmallReleaseCount <= 0)
            {
                return;
            }

            effectiveTop = Math.Min(cfg.PopularSmallReleaseCount, tracks.Count);
        }

        var albumArtist = tracks
            .Select(t => t.AlbumArtists.FirstOrDefault() ?? t.Artists.FirstOrDefault())
            .FirstOrDefault(a => !string.IsNullOrWhiteSpace(a)) ?? string.Empty;

        var mbids = tracks
            .Select(t => t.TryGetProviderId(MetadataProvider.MusicBrainzTrack, out var id) ? id : null)
            .Where(id => !string.IsNullOrWhiteSpace(id))
            .Select(id => id!)
            .ToList();

        var counts = new List<(Audio Track, long Plays)>();

        // Try configured providers (Deezer / ListenBrainz) first
        var (source, results) = await _popularity
            .GetAlbumTrackPopularityAsync(albumArtist, album.Name, mbids, ct)
            .ConfigureAwait(false);

        if (source != PopularitySource.None && results.Count > 0)
        {
            foreach (var track in tracks)
            {
                track.TryGetProviderId(MetadataProvider.MusicBrainzTrack, out var mbid);
                var normalizedTitle = TextUtil.Normalize(track.Name);

                var match = results.FirstOrDefault(r =>
                    (!string.IsNullOrWhiteSpace(mbid) && string.Equals(r.RecordingMbid, mbid, StringComparison.OrdinalIgnoreCase))
                    || (normalizedTitle.Length > 0 && TextUtil.Normalize(r.Title) == normalizedTitle));

                if (match is not null)
                {
                    counts.Add((track, match.Score));
                }
            }
        }

        // Fall back to per-track Last.fm only if primary providers returned nothing and an API key is set
        if (counts.Count == 0 && !string.IsNullOrWhiteSpace(cfg.LastFmApiKey))
        {
            foreach (var track in tracks)
            {
                ct.ThrowIfCancellationRequested();

                var artist = track.Artists.FirstOrDefault() ?? track.AlbumArtists.FirstOrDefault();
                if (string.IsNullOrWhiteSpace(artist))
                {
                    continue;
                }

                track.TryGetProviderId(MetadataProvider.MusicBrainzTrack, out var mbid);
                var plays = await _lastFm.GetPlayCountAsync(cfg.LastFmApiKey, artist, track.Name, mbid, ct).ConfigureAwait(false);
                if (plays.HasValue)
                {
                    counts.Add((track, plays.Value));
                }

                await Task.Delay(Math.Max(0, cfg.LastFmRequestDelayMs), ct).ConfigureAwait(false);
            }
        }

        if (counts.Count == 0)
        {
            return;
        }

        var winners = counts
            .Where(c => c.Plays >= cfg.LastFmMinPlayCount)
            .OrderByDescending(c => c.Plays)
            .Take(effectiveTop)
            .Select(c => c.Track.Id)
            .ToHashSet();

        foreach (var track in tracks)
        {
            var current = track.Tags ?? Array.Empty<string>();
            var has = current.Contains(tag, StringComparer.OrdinalIgnoreCase);
            string[]? updated = null;

            if (winners.Contains(track.Id) && !has)
            {
                updated = current.Append(tag).ToArray();
            }
            else if (!winners.Contains(track.Id) && has && cfg.LastFmRemoveStaleTags)
            {
                updated = current.Where(t => !t.Equals(tag, StringComparison.OrdinalIgnoreCase)).ToArray();
            }

            if (updated is not null)
            {
                track.Tags = updated;
                await track.UpdateToRepositoryAsync(ItemUpdateType.MetadataEdit, ct).ConfigureAwait(false);
            }
        }
    }
}
