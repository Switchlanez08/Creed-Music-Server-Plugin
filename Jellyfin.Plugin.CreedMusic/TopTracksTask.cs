using Jellyfin.Data.Enums;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Entities.Audio;
using MediaBrowser.Controller.Library;
using MediaBrowser.Model.Tasks;
using Microsoft.Extensions.Logging;

namespace Jellyfin.Plugin.CreedMusic;

/// <summary>
/// Dashboard > Scheduled Tasks > "Tag top tracks (Last.fm)". Re-ranks every artist's top tracks,
/// replacing old TopTracks:* tags. Artists with no Last.fm play counts are left untouched.
/// </summary>
public class TopTracksTask : IScheduledTask
{
    private readonly ILibraryManager _library;
    private readonly TopTracksService _top;
    private readonly ILogger<TopTracksTask> _log;

    public TopTracksTask(ILibraryManager library, TopTracksService top, ILogger<TopTracksTask> log)
    {
        _library = library;
        _top = top;
        _log = log;
    }

    public string Name => "Tag top tracks (Last.fm)";

    public string Key => "CreedMusicTopTracks";

    public string Description => "Adds TopTracks:1, TopTracks:2 ... tags to each artist's most popular songs, ranked by Last.fm play counts of the songs in your library. Needs a Last.fm API key; slow on a big library.";

    public string Category => "Creed Music Server Plugin";

    public IEnumerable<TaskTriggerInfo> GetDefaultTriggers() => Array.Empty<TaskTriggerInfo>();

    public async Task ExecuteAsync(IProgress<double> progress, CancellationToken cancellationToken)
    {
        var tracks = _library.GetItemList(new InternalItemsQuery
        {
            IncludeItemTypes = new[] { BaseItemKind.Audio },
            Recursive = true,
        }).OfType<Audio>().ToList();

        var byArtist = tracks
            .GroupBy(t => (t.AlbumArtists.FirstOrDefault() ?? t.Artists.FirstOrDefault() ?? string.Empty).Trim())
            .Where(g => g.Key.Length > 0 && !g.Key.Equals("Various Artists", StringComparison.OrdinalIgnoreCase))
            .ToList();

        _log.LogInformation("Creed Music: top-tracks task started: {Tracks} tracks, {Artists} artists", tracks.Count, byArtist.Count);

        var tagged = 0;
        var artistsWithMatches = 0;
        for (var i = 0; i < byArtist.Count; i++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var group = byArtist[i];

            IReadOnlyList<string> names;
            try
            {
                names = await _top.GetTopTrackNamesAsync(group.Key, group.ToList(), cancellationToken).ConfigureAwait(false);
            }
            catch (InvalidOperationException ex)
            {
                _log.LogError(ex, "Creed Music: top-tracks task aborting.");
                return;
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (Exception ex)
            {
                _log.LogWarning(ex, "Creed Music: top tracks failed for artist {Artist}", group.Key);
                continue;
            }

            if (names.Count > 0)
            {
                var matched = 0;
                foreach (var track in group)
                {
                    var rank = TopTracksService.RankOf(names, track.Name);
                    if (rank is not null)
                    {
                        matched++;
                    }

                    if (TopTracksService.SetRankTag(track, rank))
                    {
                        await track.UpdateToRepositoryAsync(ItemUpdateType.MetadataEdit, cancellationToken)
                            .ConfigureAwait(false);
                        tagged++;
                    }
                }

                if (matched > 0)
                {
                    artistsWithMatches++;
                }
                else
                {
                    _log.LogInformation(
                        "Creed Music: no library track names matched Last.fm's top songs for {Artist}. Last.fm: {Names}. Library: {Library}",
                        group.Key,
                        string.Join(" | ", names.Take(3)),
                        string.Join(" | ", group.Take(3).Select(t => TextUtil.Normalize(t.Name))));
                }
            }

            progress.Report((i + 1) * 100.0 / byArtist.Count);
        }

        _log.LogInformation(
            "Creed Music: top-tracks task finished: {Tagged} tracks updated, {Matched} of {Artists} artists had matches",
            tagged,
            artistsWithMatches,
            byArtist.Count);
    }
}
