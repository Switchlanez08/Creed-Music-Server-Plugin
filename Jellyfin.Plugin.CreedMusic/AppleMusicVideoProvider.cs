using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Providers;
using MediaBrowser.Model.Entities;
using MediaBrowser.Model.Providers;

namespace Jellyfin.Plugin.CreedMusic;

/// <summary>Fills music video items (artist, year, genre, description if Apple supplies one).</summary>
public class AppleMusicVideoProvider : IRemoteMetadataProvider<MusicVideo, MusicVideoInfo>, IHasOrder
{
    private readonly AppleApiClient _api;

    public AppleMusicVideoProvider(AppleApiClient api)
    {
        _api = api;
    }

    public string Name => "Apple Music";

    public int Order => 10;

    public async Task<IEnumerable<RemoteSearchResult>> GetSearchResults(MusicVideoInfo searchInfo, CancellationToken cancellationToken)
    {
        var items = await FindAsync(searchInfo, cancellationToken).ConfigureAwait(false);
        return items.Select(i =>
        {
            var r = new RemoteSearchResult
            {
                Name = i.TrackName,
                ProductionYear = TextUtil.YearFrom(i.ReleaseDate),
                ImageUrl = i.ArtworkUrl,
                SearchProviderName = Name,
            };
            r.ProviderIds[AppleAlbumProvider.ProviderKey] = i.TrackId!.Value.ToString();
            return r;
        });
    }

    public async Task<MetadataResult<MusicVideo>> GetMetadata(MusicVideoInfo info, CancellationToken cancellationToken)
    {
        var result = new MetadataResult<MusicVideo>();
        var candidates = await FindAsync(info, cancellationToken).ConfigureAwait(false);
        var best = candidates.FirstOrDefault(c => TextUtil.Score(c.TrackName, info.Name) >= 0.75);
        if (best?.TrackId is null)
        {
            return result;
        }

        var video = new MusicVideo
        {
            Name = info.Name,
            ProductionYear = TextUtil.YearFrom(best.ReleaseDate),
            Overview = best.LongDescription,
        };
        if (!string.IsNullOrEmpty(best.ArtistName))
        {
            video.Artists = new[] { best.ArtistName };
        }

        if (!string.IsNullOrEmpty(best.Genre))
        {
            video.Genres = new[] { best.Genre };
        }

        video.SetProviderId(AppleAlbumProvider.ProviderKey, best.TrackId.Value.ToString());
        result.Item = video;
        result.HasMetadata = true;
        return result;
    }

    public Task<HttpResponseMessage> GetImageResponse(string url, CancellationToken cancellationToken)
        => _api.GetImageResponseAsync(url, cancellationToken);

    private async Task<List<ItunesItem>> FindAsync(MusicVideoInfo info, CancellationToken ct)
    {
        var artist = info.Artists?.FirstOrDefault() ?? string.Empty;
        var found = await _api.SearchAsync($"{artist} {info.Name}".Trim(), "musicVideo", ct).ConfigureAwait(false);
        return found.Where(i => i.TrackId.HasValue).ToList();
    }
}
