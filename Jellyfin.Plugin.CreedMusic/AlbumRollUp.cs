using Jellyfin.Data.Enums;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Entities.Audio;
using MediaBrowser.Controller.Library;
using MediaBrowser.Model.Entities;
using Microsoft.Extensions.Logging;

namespace Jellyfin.Plugin.CreedMusic;

/// <summary>
/// Sets an album's Parental Rating to AlbumExplicitRating (default "R") when any of its tracks
/// carries the explicit rating this plugin gave it.
/// </summary>
public static class AlbumRollUp
{
    public static async Task RunAsync(
        ILibraryManager library,
        ILogger log,
        IProgress<double> progress,
        CancellationToken cancellationToken)
    {
        var config = Plugin.Config;
        if (!config.RollUpToAlbums)
        {
            progress.Report(100);
            return;
        }

        var albums = library.GetItemList(new InternalItemsQuery
        {
            IncludeItemTypes = new[] { BaseItemKind.MusicAlbum },
            Recursive = true,
        });

        var updated = 0;
        for (var i = 0; i < albums.Count; i++)
        {
            cancellationToken.ThrowIfCancellationRequested();

            if (albums[i] is MusicAlbum album && !album.LockedFields.Contains(MetadataField.OfficialRating))
            {
                var tracks = library.GetItemList(new InternalItemsQuery
                {
                    ParentId = album.Id,
                    IncludeItemTypes = new[] { BaseItemKind.Audio },
                    Recursive = true,
                });

                var anyExplicit = tracks.Any(t =>
                    string.Equals(t.OfficialRating, config.ExplicitRating, StringComparison.OrdinalIgnoreCase));

                var target = album.OfficialRating;
                if (anyExplicit)
                {
                    target = config.AlbumExplicitRating;
                }
                else if (string.Equals(album.OfficialRating, config.ExplicitRating, StringComparison.OrdinalIgnoreCase))
                {
                    // Value left by an earlier version of this plugin; clear it. A plain "R" is left alone,
                    // since it may have been set by hand.
                    target = null;
                }

                if (!string.Equals(target, album.OfficialRating, StringComparison.OrdinalIgnoreCase))
                {
                    album.OfficialRating = target;
                    await album.UpdateToRepositoryAsync(ItemUpdateType.MetadataEdit, cancellationToken)
                        .ConfigureAwait(false);
                    updated++;
                }
            }

            progress.Report((i + 1) * 100.0 / Math.Max(1, albums.Count));
        }

        log.LogInformation("iTunes Advisory: album roll-up finished, {Updated} of {Total} albums updated", updated, albums.Count);
    }
}
