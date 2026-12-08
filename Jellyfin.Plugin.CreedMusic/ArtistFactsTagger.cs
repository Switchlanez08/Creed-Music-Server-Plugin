using MediaBrowser.Controller.Entities.Audio;
using MediaBrowser.Controller.Library;
using MediaBrowser.Controller.Providers;
using MediaBrowser.Model.Entities;
using Microsoft.Extensions.Logging;

namespace Jellyfin.Plugin.CreedMusic;

/// <summary>
/// Adds "From: ..." and "Born: ..." / "Formed: ..." tags to artists during a metadata refresh.
/// The scheduled task "Tag Apple Music artist facts" does the same on demand.
/// </summary>
public class ArtistFactsTagger : ICustomMetadataProvider<MusicArtist>
{
    private readonly ArtistFactsService _facts;
    private readonly ILogger<ArtistFactsTagger> _log;

    public ArtistFactsTagger(ArtistFactsService facts, ILogger<ArtistFactsTagger> log)
    {
        _facts = facts;
        _log = log;
    }

    public string Name => "Apple Music artist facts";

    public async Task<ItemUpdateType> FetchAsync(MusicArtist item, MetadataRefreshOptions options, CancellationToken cancellationToken)
    {
        _log.LogInformation("AppleMusicMeta: artist facts provider called for \"{Artist}\" (replace all: {Replace})", item.Name, options.ReplaceAllMetadata);

        if (!Plugin.Config.TagArtistFacts || item.LockedFields.Contains(MetadataField.Tags))
        {
            return ItemUpdateType.None;
        }

        var existing = item.Tags ?? Array.Empty<string>();
        if (existing.Any(ArtistFactsService.IsFactTag) && !options.ReplaceAllMetadata)
        {
            return ItemUpdateType.None;
        }

                long? id = item.ProviderIds.TryGetValue(AppleAlbumProvider.ProviderKey, out var s) && long.TryParse(s, out var n)
            ? n
            : null;
        item.ProviderIds.TryGetValue(MetadataProvider.MusicBrainzArtist.ToString(), out var mbid);

        var facts = await _facts.GetAsync(item.Name, id, cancellationToken, mbid).ConfigureAwait(false);
        if (facts is null)
        {
            return ItemUpdateType.None;
        }

        return ArtistFactsService.ApplyTags(item, facts) ? ItemUpdateType.MetadataEdit : ItemUpdateType.None;
    }
}
