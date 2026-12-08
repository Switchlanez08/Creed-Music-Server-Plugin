using System.Globalization;
using MediaBrowser.Controller.Entities.Audio;
using MediaBrowser.Controller.Providers;
using MediaBrowser.Model.Entities;
using MediaBrowser.Model.Providers;
using Microsoft.Extensions.Logging;

namespace Jellyfin.Plugin.CreedMusic;

public class AppleAlbumProvider : IRemoteMetadataProvider<MusicAlbum, AlbumInfo>, IHasOrder
{
    public const string ProviderKey = "AppleMusic";

    private readonly AppleApiClient _api;
    private readonly ILogger<AppleAlbumProvider> _log;

    public AppleAlbumProvider(AppleApiClient api, ILogger<AppleAlbumProvider> log)
    {
        _api = api;
        _log = log;
    }

    public string Name => "Apple Music";

    public int Order => 10;

    public async Task<IEnumerable<RemoteSearchResult>> GetSearchResults(AlbumInfo searchInfo, CancellationToken cancellationToken)
    {
        var items = await FindAsync(searchInfo, null, cancellationToken).ConfigureAwait(false);
        return items.Select(i =>
        {
            var r = new RemoteSearchResult
            {
                Name = i.CollectionName,
                ProductionYear = TextUtil.YearFrom(i.ReleaseDate),
                ImageUrl = i.ArtworkUrl,
                SearchProviderName = Name,
                AlbumArtist = new RemoteSearchResult { Name = i.ArtistName },
            };
            r.ProviderIds[ProviderKey] = i.CollectionId!.Value.ToString();
            return r;
        });
    }

    public async Task<MetadataResult<MusicAlbum>> GetMetadata(AlbumInfo info, CancellationToken cancellationToken)
    {
        var result = new MetadataResult<MusicAlbum>();
        var artist = info.AlbumArtists.FirstOrDefault() ?? string.Empty;

        var storefronts = Plugin.Config.AllStorefronts();
        ItunesItem? best = null;
        var candidates = new List<ItunesItem>();
        var matchedStorefront = storefronts[0];
        foreach (var storefront in storefronts)
        {
            (best, candidates) = await ResolveAsync(info, artist, storefront, cancellationToken).ConfigureAwait(false);
            if (best?.CollectionId is not null)
            {
                matchedStorefront = storefront;
                if (storefront != storefronts[0])
                {
                    _log.LogInformation("AppleMusicMeta: \"{Album}\" not in storefront \"{Main}\", found it in \"{Found}\"", info.Name, storefronts[0], storefront);
                }

                break;
            }
        }

        if (best?.CollectionId is null)
        {
            _log.LogInformation(
                "AppleMusicMeta: no close album match for \"{Album}\" by \"{Artist}\" (tried storefronts: {Storefronts}). Apple returned: {Names}",
                info.Name,
                artist,
                string.Join(",", storefronts),
                candidates.Count == 0 ? "nothing" : string.Join(" | ", candidates.Take(4).Select(c => $"{c.CollectionName} ({c.ArtistName})")));
            return result;
        }

        // Parse release date from iTunes API result
        DateTime? releaseDate = null;
        if (!string.IsNullOrWhiteSpace(best.ReleaseDate) &&
            DateTime.TryParse(best.ReleaseDate, CultureInfo.InvariantCulture, DateTimeStyles.AdjustToUniversal | DateTimeStyles.AssumeUniversal, out var parsedDate))
        {
            releaseDate = parsedDate;
        }

        var collectionId = best.CollectionId.Value;

        // Fetch editorial description from Apple Music web page
        string? overview = null;
        var html = await _api.GetPageHtmlAsync(best.ViewUrl, cancellationToken).ConfigureAwait(false);
        if (html is not null)
        {
            overview = ExtractOverview(html, info.Name, artist);
            if (overview is null)
            {
                _log.LogInformation(
                    "AppleMusicMeta: no description found for \"{Album}\" at {Url} (page length {Length}, has page data: {HasData}). Long text on page: {Long}",
                    best.CollectionName,
                    best.ViewUrl,
                    html.Length,
                    html.Contains("serialized-server-data", StringComparison.OrdinalIgnoreCase),
                    PageParser.DescribeLongStrings(html));
            }
        }
        else
        {
            _log.LogInformation("AppleMusicMeta: could not download the Apple Music page for \"{Album}\" ({Url})", best.CollectionName, best.ViewUrl);
        }

        if (overview is null && !best.CollectionName.EndsWith("- Single", StringComparison.OrdinalIgnoreCase))
        {
            // Another edition of the same album (typically the explicit one) may carry the write-up.
            var pool = candidates;
            if (pool.Count(c => c.CollectionId != collectionId) == 0)
            {
                // A saved Apple ID only ever returns that one edition; search by name to find the others.
                var searched = await FindAsync(info, matchedStorefront, cancellationToken, ignoreSavedId: true).ConfigureAwait(false);
                pool = pool.Concat(searched).ToList();
            }

            var others = RankMatches(pool, info.Name, artist)
                .Where(c => c.CollectionId != collectionId)
                .Take(2)
                .ToList();
            foreach (var other in others)
            {
                var otherHtml = await _api.GetPageHtmlAsync(other.ViewUrl, cancellationToken).ConfigureAwait(false);
                var otherText = otherHtml is null ? null : ExtractOverview(otherHtml, info.Name, artist);
                if (otherText is not null && other.CollectionId is long otherId)
                {
                    _log.LogInformation(
                        "AppleMusicMeta: \"{Album}\" has no description on {First}, using the other edition {Other}",
                        info.Name,
                        best.ViewUrl,
                        other.ViewUrl);
                    overview = otherText;
                    best = other;
                    collectionId = otherId;
                    break;
                }
            }
        }

        // Only return metadata if we found a description or a release date
        if (overview is null && releaseDate is null)
        {
            _log.LogInformation(
                "AppleMusicMeta: matched \"{Album}\" but found no description or release date on {Url}",
                best.CollectionName,
                best.ViewUrl);
            return result;
        }

        var album = new MusicAlbum
        {
            Name = info.Name,
            AlbumArtists = info.AlbumArtists,
            Overview = overview,
            PremiereDate = releaseDate,
            ProductionYear = releaseDate?.Year ?? TextUtil.YearFrom(best.ReleaseDate),
        };

        album.SetProviderId(ProviderKey, collectionId.ToString());
        result.Item = album;
        result.HasMetadata = true;

        _log.LogInformation(
            "AppleMusicMeta: updated \"{Album}\" (Description: {HasDesc}, ReleaseDate: {Date})",
            info.Name,
            overview is not null ? "yes" : "no",
            releaseDate?.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture) ?? "none");

        return result;
    }

    public Task<HttpResponseMessage> GetImageResponse(string url, CancellationToken cancellationToken)
        => _api.GetImageResponseAsync(url, cancellationToken);

    private static ItunesItem? PickBest(IEnumerable<ItunesItem> candidates, string? albumName, string artist)
        => RankMatches(candidates, albumName, artist).FirstOrDefault();

    /// <summary>
    /// Every close match, best first. Apple lists the explicit and clean editions of an album separately and
    /// usually only the explicit one carries the editorial write-up, so among equal matches explicit comes first.
    /// </summary>
    private static List<ItunesItem> RankMatches(IEnumerable<ItunesItem> candidates, string? albumName, string artist)
        => candidates
            .Where(c => c.CollectionId.HasValue && !IsKaraokeOrTribute(c))
            .Select(c => new
            {
                Item = c,
                AlbumScore = TextUtil.Score(c.CollectionName, albumName),
                ArtistScore = string.IsNullOrWhiteSpace(artist) ? 1.0 : TextUtil.Score(c.ArtistName, artist),
            })
            .Where(x => x.AlbumScore >= 0.75 && x.ArtistScore >= 0.75)
            .OrderByDescending(x => x.AlbumScore + x.ArtistScore)
            .ThenBy(x => ExplicitRank(x.Item.Explicitness))
            .Select(x => x.Item)
            .ToList();

    private static int ExplicitRank(string? explicitness) => explicitness?.ToLowerInvariant() switch
    {
        "explicit" => 0,
        "notexplicit" => 1,
        "cleaned" => 3,
        _ => 2,
    };

    private static string? ExtractOverview(string html, string? albumName, string artist)
        => PageParser.ExtractTruncatedText(html)
           ?? PageParser.ExtractModalText(html)
           ?? PageParser.ExtractDescription(html)
           ?? PageFacts.DescriptionFromText(html)
           ?? PageParser.ExtractProseDescription(html, albumName, artist);

    private static bool IsKaraokeOrTribute(ItunesItem item)
    {
        var name = item.CollectionName ?? string.Empty;
        var genre = item.Genre ?? string.Empty;
        return genre.Equals("Karaoke", StringComparison.OrdinalIgnoreCase)
               || name.Contains("Originally Performed by", StringComparison.OrdinalIgnoreCase)
               || name.Contains("[Instrumental]", StringComparison.OrdinalIgnoreCase)
               || name.Contains("(Instrumental)", StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>Finds the best album match in one storefront: saved ID, then artist+album search, album-only search, then the artist's full album list.</summary>
    private async Task<(ItunesItem? Best, List<ItunesItem> Candidates)> ResolveAsync(AlbumInfo info, string artist, string country, CancellationToken ct)
    {
        long? savedId = info.ProviderIds.TryGetValue(ProviderKey, out var idText) && long.TryParse(idText, out var parsedId) ? parsedId : null;

        var candidates = await FindAsync(info, country, ct).ConfigureAwait(false);
        var best = savedId.HasValue ? candidates.FirstOrDefault(c => c.CollectionId == savedId) : null;
        best ??= PickBest(candidates, info.Name, artist);

        if (best is null && candidates.Count > 0)
        {
            // The "artist + album" search may not surface the right release; try the album name on its own.
            var cleanAlbum = TextUtil.CleanSearchTerm(info.Name);
            if (!string.IsNullOrWhiteSpace(cleanAlbum))
            {
                var broader = await _api.SearchAsync(cleanAlbum, "album", ct, country).ConfigureAwait(false);
                best = PickBest(broader, info.Name, artist);
                if (best is not null)
                {
                    candidates = broader.Where(i => i.CollectionId.HasValue).ToList();
                }
            }
        }

        if (best is null && !string.IsNullOrWhiteSpace(artist))
        {
            // Artists with many singles can push the album out of the top 10 search results.
            // Find the artist, then read their complete album list.
            var artists = await _api.SearchAsync(artist, "musicArtist", ct, country).ConfigureAwait(false);
            var artistKey = TextUtil.Normalize(artist);
            var match = artists.FirstOrDefault(a => a.ArtistId.HasValue && TextUtil.Normalize(a.ArtistName) == artistKey);
            if (match?.ArtistId is long artistId)
            {
                var albums = await _api.LookupAsync(artistId, "album", 200, ct, country: country).ConfigureAwait(false);
                best = PickBest(albums, info.Name, artist);
                if (best is not null)
                {
                    candidates = albums.Where(i => i.CollectionId.HasValue).ToList();
                }
            }
        }

        return (best, candidates);
    }

    private async Task<List<ItunesItem>> FindAsync(AlbumInfo info, string? country, CancellationToken ct, bool ignoreSavedId = false)
    {
        if (!ignoreSavedId && info.ProviderIds.TryGetValue(ProviderKey, out var id) && long.TryParse(id, out var cid))
        {
            var looked = await _api.LookupAsync(cid, null, 1, ct, country: country).ConfigureAwait(false);
            var byId = looked.Where(i => i.CollectionId.HasValue).ToList();
            if (byId.Count > 0)
            {
                return byId;
            }

            _log.LogInformation("AppleMusicMeta: saved album ID {Id} not found in storefront \"{Country}\", searching by name", cid, country ?? Plugin.Config.Storefront);
        }

        var artist = info.AlbumArtists.FirstOrDefault() ?? string.Empty;
        var cleanAlbum = TextUtil.CleanSearchTerm(info.Name);

        var found = await _api.SearchAsync($"{artist} {cleanAlbum}".Trim(), "album", ct, country).ConfigureAwait(false);
        var valid = found.Where(i => i.CollectionId.HasValue).ToList();

        if (valid.Count == 0 && !string.IsNullOrWhiteSpace(cleanAlbum))
        {
            found = await _api.SearchAsync(cleanAlbum, "album", ct, country).ConfigureAwait(false);
            valid = found.Where(i => i.CollectionId.HasValue).ToList();
        }

        return valid;
    }
}
