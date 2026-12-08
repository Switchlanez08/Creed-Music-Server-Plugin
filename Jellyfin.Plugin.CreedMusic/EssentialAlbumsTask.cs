using Jellyfin.Data.Enums;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Entities.Audio;
using MediaBrowser.Controller.Library;
using MediaBrowser.Model.Tasks;
using Microsoft.Extensions.Logging;

namespace Jellyfin.Plugin.CreedMusic;

/// <summary>
/// Dashboard > Scheduled Tasks > "Tag Apple Music essential albums". Adds the "Essential" tag to albums on the
/// album artist's Apple Music "Essential Albums" shelf. Only album artists are looked up; albums with no album artist are skipped. For artists where Apple shows that shelf, the tag is removed
/// from their other albums; artists without the shelf are left untouched.
/// </summary>
public class EssentialAlbumsTask : IScheduledTask
{
    private readonly ILibraryManager _library;
    private readonly EssentialAlbumsService _essential;
    private readonly ILogger<EssentialAlbumsTask> _log;

    public EssentialAlbumsTask(ILibraryManager library, EssentialAlbumsService essential, ILogger<EssentialAlbumsTask> log)
    {
        _library = library;
        _essential = essential;
        _log = log;
    }

    public string Name => "Tag Apple Music essential albums";

    public string Key => "CreedMusicEssentialAlbums";

    public string Description => "Adds an \"Essential\" tag to albums listed under Essential Albums on the artist's Apple Music page.";

    public string Category => "Creed Music Server Plugin";

    public IEnumerable<TaskTriggerInfo> GetDefaultTriggers() => Array.Empty<TaskTriggerInfo>();

    public async Task ExecuteAsync(IProgress<double> progress, CancellationToken cancellationToken)
    {
        var tag = string.IsNullOrWhiteSpace(Plugin.Config.EssentialAlbumTag) ? "Essential" : Plugin.Config.EssentialAlbumTag.Trim();

        var albums = _library.GetItemList(new InternalItemsQuery
        {
            IncludeItemTypes = new[] { BaseItemKind.MusicAlbum },
            Recursive = true,
        }).OfType<MusicAlbum>().ToList();

        var byArtist = albums
            .GroupBy(a => (a.AlbumArtists.FirstOrDefault() ?? string.Empty).Trim())
            .Where(g => g.Key.Length > 0 && !g.Key.Equals("Various Artists", StringComparison.OrdinalIgnoreCase))
            .ToList();

        _log.LogInformation("Creed Music: essential-albums task started: {Albums} albums, {Artists} artists", albums.Count, byArtist.Count);

        var updated = 0;
        var artistsWithShelf = 0;
        for (var i = 0; i < byArtist.Count; i++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var group = byArtist[i];

            try
            {
                var essential = await _essential.GetAsync(group.Key, cancellationToken).ConfigureAwait(false);
                if (essential is not null)
                {
                    artistsWithShelf++;
                    foreach (var album in group)
                    {
                        if (album.LockedFields.Contains(MediaBrowser.Model.Entities.MetadataField.Tags))
                        {
                            continue;
                        }

                        var isEssential = IsEssential(album, essential);
                        if (SetTag(album, tag, isEssential))
                        {
                            await album.UpdateToRepositoryAsync(ItemUpdateType.MetadataEdit, cancellationToken).ConfigureAwait(false);
                            updated++;
                        }
                    }
                }
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (Exception ex)
            {
                _log.LogWarning(ex, "Creed Music: essential albums failed for artist {Artist}", group.Key);
            }

            progress.Report((i + 1) * 100.0 / byArtist.Count);
        }

        _log.LogInformation(
            "Creed Music: essential-albums task finished: {Updated} albums updated, {Shelf} of {Artists} artists had an Essential Albums shelf",
            updated,
            artistsWithShelf,
            byArtist.Count);
    }

    private static bool IsEssential(MusicAlbum album, EssentialAlbums essential)
    {
        if (album.ProviderIds.TryGetValue(AppleAlbumProvider.ProviderKey, out var idText)
            && long.TryParse(idText, out var id)
            && essential.Ids.Contains(id))
        {
            return true;
        }

        return essential.Titles.Contains(TextUtil.Normalize(album.Name));
    }

    private static bool SetTag(BaseItem item, string tag, bool on)
    {
        var existing = item.Tags ?? Array.Empty<string>();
        var kept = existing.Where(t => !t.Equals(tag, StringComparison.OrdinalIgnoreCase)).ToList();
        if (on)
        {
            kept.Add(tag);
        }

        if (new HashSet<string>(kept, StringComparer.Ordinal).SetEquals(existing))
        {
            return false;
        }

        item.Tags = kept.ToArray();
        return true;
    }
}
