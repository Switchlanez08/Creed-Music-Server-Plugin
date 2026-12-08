using MediaBrowser.Controller.Entities.Audio;
using MediaBrowser.Controller.Providers;
using MediaBrowser.Model.Entities;
using MediaBrowser.Model.Providers;
using Microsoft.Extensions.Logging;

namespace Jellyfin.Plugin.CreedMusic;

public class AppleArtistProvider : IRemoteMetadataProvider<MusicArtist, ArtistInfo>, IHasOrder
{
    private readonly AppleApiClient _api;
    private readonly ILogger<AppleArtistProvider> _log;

    public AppleArtistProvider(AppleApiClient api, ILogger<AppleArtistProvider> log)
    {
        _api = api;
        _log = log;
    }

    public string Name => "Apple Music";

    public int Order => 10;

    public async Task<IEnumerable<RemoteSearchResult>> GetSearchResults(ArtistInfo searchInfo, CancellationToken cancellationToken)
    {
        var items = await FindAsync(searchInfo, cancellationToken).ConfigureAwait(false);
        return items.Select(i =>
        {
            var r = new RemoteSearchResult { Name = i.ArtistName, SearchProviderName = Name };
            r.ProviderIds[AppleAlbumProvider.ProviderKey] = i.ArtistId!.Value.ToString();
            return r;
        });
    }

    public async Task<MetadataResult<MusicArtist>> GetMetadata(ArtistInfo info, CancellationToken cancellationToken)
    {
        var result = new MetadataResult<MusicArtist>();
        var candidates = await FindAsync(info, cancellationToken).ConfigureAwait(false);
        var key = TextUtil.Normalize(info.Name);
        var best = info.ProviderIds.ContainsKey(AppleAlbumProvider.ProviderKey)
            ? candidates.FirstOrDefault()
            : candidates.FirstOrDefault(c => TextUtil.Normalize(c.ArtistName) == key);
        if (best?.ArtistId is null)
        {
            _log.LogInformation(
                "Creed Music: no artist match for \"{Artist}\". Apple returned: {Names}",
                info.Name,
                candidates.Count == 0 ? "nothing (request failed or no results)" : string.Join(" | ", candidates.Take(4).Select(c => c.ArtistName)));
            return result;
        }

        var html = await _api.GetPageHtmlAsync(best.ViewUrl, cancellationToken).ConfigureAwait(false);
        if (html is null)
        {
            _log.LogInformation("Creed Music: could not download the Apple Music page for artist \"{Artist}\" ({Url})", info.Name, best.ViewUrl);
            return result;
        }

        var bio = PageParser.ExtractModalText(html)
                  ?? PageParser.ExtractArtistBio(html)
                  ?? PageParser.ExtractTruncatedText(html)
                  ?? PageFacts.ArtistBioFromText(html)
                  ?? PageParser.ExtractDescription(html)
                  ?? PageParser.ExtractProseDescription(html, null, info.Name);
        if (bio is null)
        {
            _log.LogInformation(
                "Creed Music: no bio found for artist \"{Artist}\" at {Url} (page length {Length}, has page data: {HasData}). Long text on page: {Long}",
                info.Name,
                best.ViewUrl,
                html.Length,
                html.Contains("serialized-server-data", StringComparison.OrdinalIgnoreCase),
                PageParser.DescribeLongStrings(html));
            return result;
        }

        var artist = new MusicArtist { Name = info.Name, Overview = bio };
        artist.SetProviderId(AppleAlbumProvider.ProviderKey, best.ArtistId.Value.ToString());
        result.Item = artist;
        result.HasMetadata = true;
        return result;
    }

    public Task<HttpResponseMessage> GetImageResponse(string url, CancellationToken cancellationToken)
        => _api.GetImageResponseAsync(url, cancellationToken);

    private async Task<List<ItunesItem>> FindAsync(ArtistInfo info, CancellationToken ct)
    {
        if (info.ProviderIds.TryGetValue(AppleAlbumProvider.ProviderKey, out var id) && long.TryParse(id, out var aid))
        {
            var looked = await _api.LookupAsync(aid, null, 1, ct).ConfigureAwait(false);
            return looked.Where(i => i.ArtistId.HasValue).ToList();
        }

        var found = await _api.SearchAsync(info.Name, "musicArtist", ct).ConfigureAwait(false);
        return found.Where(i => i.ArtistId.HasValue).ToList();
    }
}
