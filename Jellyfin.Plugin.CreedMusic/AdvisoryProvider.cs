using MediaBrowser.Controller.Entities.Audio;
using MediaBrowser.Controller.Library;
using MediaBrowser.Controller.Providers;
using MediaBrowser.Model.Entities;

namespace Jellyfin.Plugin.CreedMusic;

/// <summary>
/// Runs on every audio refresh and copies the iTunes advisory tag into OfficialRating.
/// </summary>
public class AdvisoryProvider : ICustomMetadataProvider<Audio>, IForcedProvider
{
    public string Name => "iTunes Advisory";

    public Task<ItemUpdateType> FetchAsync(
        Audio item,
        MetadataRefreshOptions options,
        CancellationToken cancellationToken)
    {
        if (item.LockedFields.Contains(MetadataField.OfficialRating))
        {
            return Task.FromResult(ItemUpdateType.None);
        }

        var path = item.Path;
        if (string.IsNullOrEmpty(path) || !File.Exists(path))
        {
            return Task.FromResult(ItemUpdateType.None);
        }

        var advisory = AdvisoryReader.Read(path);
        if (advisory is null)
        {
            return Task.FromResult(ItemUpdateType.None);
        }

        var config = Plugin.Config;
        var rating = advisory switch
        {
            Advisory.Explicit => config.ExplicitRating,
            Advisory.Clean => config.CleanRating,
            _ => null,
        };

        if (string.Equals(item.OfficialRating, rating, StringComparison.Ordinal))
        {
            return Task.FromResult(ItemUpdateType.None);
        }

        // Only clear a rating if it is one this plugin could have set.
        if (rating is null)
        {
            if (item.OfficialRating != config.ExplicitRating && item.OfficialRating != config.CleanRating)
            {
                return Task.FromResult(ItemUpdateType.None);
            }
        }

        item.OfficialRating = rating;
        return Task.FromResult(ItemUpdateType.MetadataImport);
    }
}
