using Jellyfin.Data.Enums;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Entities.Audio;
using MediaBrowser.Controller.Library;
using MediaBrowser.Controller.Providers;
using MediaBrowser.Model.Entities;
using MediaBrowser.Model.Tasks;
using Microsoft.Extensions.Logging;

namespace Jellyfin.Plugin.LunarMusic;

/// <summary>
/// Shared logic for the two bulk album-description tasks. Both look each album up on Apple Music exactly as a
/// normal metadata refresh would, then write only the description (and the Apple ID that was matched).
/// A description is never cleared: if Apple has nothing, the existing text stays.
/// </summary>
public abstract class AlbumDescriptionTaskBase : IScheduledTask
{
    private readonly ILibraryManager _library;
    private readonly AppleAlbumProvider _provider;
    private readonly ILogger _log;

    protected AlbumDescriptionTaskBase(ILibraryManager library, AppleAlbumProvider provider, ILoggerFactory loggerFactory)
    {
        _library = library;
        _provider = provider;
        _log = loggerFactory.CreateLogger("Jellyfin.Plugin.LunarMusic.AlbumDescriptions");
    }

    public abstract string Name { get; }

    public abstract string Key { get; }

    public abstract string Description { get; }

    public string Category => "Lunar Music Server Plugin";

    /// <summary>True to overwrite descriptions that already exist; false to fill in only the empty ones.</summary>
    protected abstract bool ReplaceExisting { get; }

    public IEnumerable<TaskTriggerInfo> GetDefaultTriggers() => Array.Empty<TaskTriggerInfo>();

    public async Task ExecuteAsync(IProgress<double> progress, CancellationToken cancellationToken)
    {
        var albums = _library.GetItemList(new InternalItemsQuery
        {
            IncludeItemTypes = new[] { BaseItemKind.MusicAlbum },
            Recursive = true,
        }).OfType<MusicAlbum>().ToList();

        var targets = albums
            .Where(a => ReplaceExisting || string.IsNullOrWhiteSpace(a.Overview))
            .Where(a => !a.IsLocked && !a.LockedFields.Contains(MetadataField.Overview))
            .ToList();

        _log.LogInformation(
            "Lunar Music: album description task \"{Task}\" started: {Targets} of {Albums} albums to look up (this takes several seconds per album because Apple limits request speed)",
            Name,
            targets.Count,
            albums.Count);

        var updated = 0;
        var notFound = 0;
        for (var i = 0; i < targets.Count; i++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var album = targets[i];

            try
            {
                var info = new AlbumInfo
                {
                    Name = album.Name,
                    AlbumArtists = album.AlbumArtists,
                    ProviderIds = new Dictionary<string, string>(album.ProviderIds),
                };

                var result = await _provider.GetMetadata(info, cancellationToken).ConfigureAwait(false);
                var text = result.Item?.Overview;
                if (string.IsNullOrWhiteSpace(text))
                {
                    notFound++;
                }
                else
                {
                    var changed = !string.Equals(album.Overview, text, StringComparison.Ordinal);
                    album.Overview = text;
                    if (result.Item!.ProviderIds.TryGetValue(AppleAlbumProvider.ProviderKey, out var appleId)
                        && !string.Equals(album.GetProviderId(AppleAlbumProvider.ProviderKey), appleId, StringComparison.Ordinal))
                    {
                        album.SetProviderId(AppleAlbumProvider.ProviderKey, appleId);
                        changed = true;
                    }

                    if (changed)
                    {
                        await album.UpdateToRepositoryAsync(ItemUpdateType.MetadataEdit, cancellationToken).ConfigureAwait(false);
                        updated++;
                    }
                }
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (Exception ex)
            {
                _log.LogWarning(ex, "Lunar Music: album description lookup failed for \"{Album}\"", album.Name);
            }

            progress.Report((i + 1) * 100.0 / Math.Max(1, targets.Count));
        }

        _log.LogInformation(
            "Lunar Music: album description task \"{Task}\" finished: {Updated} descriptions written, {NotFound} albums had no description on Apple Music",
            Name,
            updated,
            notFound);
    }
}

/// <summary>Dashboard > Scheduled Tasks > "Fetch missing album descriptions": only albums with no description.</summary>
public class FetchMissingAlbumDescriptionsTask : AlbumDescriptionTaskBase
{
    public FetchMissingAlbumDescriptionsTask(ILibraryManager library, AppleAlbumProvider provider, ILoggerFactory loggerFactory)
        : base(library, provider, loggerFactory)
    {
    }

    public override string Name => "Fetch missing album descriptions (Apple Music)";

    public override string Key => "CreedMusicAlbumDescriptionsMissing";

    public override string Description => "Looks up every album that has no description and fills it in from Apple Music. Existing descriptions are not touched.";

    protected override bool ReplaceExisting => false;
}

/// <summary>Dashboard > Scheduled Tasks > "Replace all album descriptions": rescans every album.</summary>
public class ReplaceAlbumDescriptionsTask : AlbumDescriptionTaskBase
{
    public ReplaceAlbumDescriptionsTask(ILibraryManager library, AppleAlbumProvider provider, ILoggerFactory loggerFactory)
        : base(library, provider, loggerFactory)
    {
    }

    public override string Name => "Rescan and replace all album descriptions (Apple Music)";

    public override string Key => "CreedMusicAlbumDescriptionsReplace";

    public override string Description => "Looks up every album again and overwrites its description with the one from Apple Music. Albums Apple has no description for keep their current text. Locked albums are skipped.";

    protected override bool ReplaceExisting => true;
}
