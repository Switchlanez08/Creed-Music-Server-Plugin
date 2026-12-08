using Jellyfin.Data.Enums;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Entities.Audio;
using MediaBrowser.Controller.Library;
using MediaBrowser.Model.Entities;
using MediaBrowser.Model.Tasks;
using Microsoft.Extensions.Logging;

namespace Jellyfin.Plugin.CreedMusic;

/// <summary>
/// Dashboard > Scheduled Tasks > "Tag Apple Music artist facts". Adds From/Born/Formed tags to every
/// artist in the library on demand, without waiting for a metadata refresh.
/// </summary>
public class ArtistFactsTask : IScheduledTask
{
    private readonly ILibraryManager _library;
    private readonly ArtistFactsService _facts;
    private readonly ILogger<ArtistFactsTask> _log;

    public ArtistFactsTask(ILibraryManager library, ArtistFactsService facts, ILogger<ArtistFactsTask> log)
    {
        _library = library;
        _facts = facts;
        _log = log;
    }

    public string Name => "Tag Apple Music artist facts";

    public string Key => "CreedMusicArtistFacts";

    public string Description => "Adds From: and Born: (or Formed:) tags to artists, read from their Apple Music page.";

    public string Category => "Creed Music Server Plugin";

    public IEnumerable<TaskTriggerInfo> GetDefaultTriggers() => Array.Empty<TaskTriggerInfo>();

    public async Task ExecuteAsync(IProgress<double> progress, CancellationToken cancellationToken)
    {
        var tracks = _library.GetItemList(new InternalItemsQuery
        {
            IncludeItemTypes = new[] { BaseItemKind.Audio },
            Recursive = true,
        }).OfType<Audio>();

        var names = tracks
            .SelectMany(t => t.AlbumArtists.Count > 0 ? t.AlbumArtists : t.Artists)
            .Select(n => n.Trim())
            .Where(n => n.Length > 0 && !n.Equals("Various Artists", StringComparison.OrdinalIgnoreCase))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();

        _log.LogInformation("AppleMusicMeta: artist facts task started for {Count} artists", names.Count);

        var updated = 0;
        var found = 0;
        for (var i = 0; i < names.Count; i++)
        {
            cancellationToken.ThrowIfCancellationRequested();

            var artist = _library.GetArtist(names[i]);
            if (artist is not null && !artist.LockedFields.Contains(MetadataField.Tags))
            {
                                long? id = artist.ProviderIds.TryGetValue(AppleAlbumProvider.ProviderKey, out var s) && long.TryParse(s, out var n)
                    ? n
                    : null;
                artist.ProviderIds.TryGetValue(MetadataProvider.MusicBrainzArtist.ToString(), out var mbid);

                var facts = await _facts.GetAsync(names[i], id, cancellationToken, mbid).ConfigureAwait(false);
                if (facts is not null)
                {
                    found++;
                    if (ArtistFactsService.ApplyTags(artist, facts))
                    {
                        await artist.UpdateToRepositoryAsync(ItemUpdateType.MetadataEdit, cancellationToken).ConfigureAwait(false);
                        updated++;
                    }
                }
            }

            progress.Report((i + 1) * 100.0 / names.Count);
        }

        _log.LogInformation("AppleMusicMeta: artist facts task finished: {Found} of {Total} artists had facts, {Updated} updated", found, names.Count, updated);
    }
}
