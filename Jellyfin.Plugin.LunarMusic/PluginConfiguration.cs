using MediaBrowser.Model.Plugins;

namespace Jellyfin.Plugin.LunarMusic;

/// <summary>
/// Settings for all three feature groups. Edit them on Dashboard > Plugins > Lunar Music Server Plugin.
/// </summary>
public class PluginConfiguration : BasePluginConfiguration
{
    // ---------------------------------------------------------------- Apple Music

    /// <summary>Two-letter storefront / country code used for lookups and popularity ranking.</summary>
    public string Storefront { get; set; } = "us";

    /// <summary>
    /// Other storefronts to try, in order, when an album is not found in the main one
    /// (comma separated two-letter codes, e.g. "za,gb"). Leave blank to only use the main storefront.
    /// </summary>
    public string FallbackStorefronts { get; set; } = "gb,za";

    /// <summary>The main storefront followed by the fallbacks, de-duplicated.</summary>
    public List<string> AllStorefronts()
    {
        var list = new List<string>();
        foreach (var raw in new[] { Storefront }.Concat((FallbackStorefronts ?? string.Empty).Split(new[] { ',', ';', ' ' }, StringSplitOptions.RemoveEmptyEntries)))
        {
            var code = raw.Trim().ToLowerInvariant();
            if (code.Length == 2 && !list.Contains(code))
            {
                list.Add(code);
            }
        }

        if (list.Count == 0)
        {
            list.Add("us");
        }

        return list;
    }

    /// <summary>How many top tracks per artist (from Last.fm) get a TopTracks:N tag.</summary>
    public int TopTracksCount { get; set; } = 20;

    /// <summary>Hours to cache an artist's top-track list.</summary>
    public int CacheHours { get; set; } = 24;

    /// <summary>Minimum delay between requests to Apple, in milliseconds. Apple rate-limits the search API.</summary>
    public int MinRequestIntervalMs { get; set; } = 3100;

    /// <summary>Also tag tracks as they are scanned. Off by default: it slows library scans.</summary>
    public bool TagOnScan { get; set; } = false;

    /// <summary>Add "From: ..." and "Born: ..." (or "Formed: ...") tags to artists.</summary>
    public bool TagArtistFacts { get; set; } = true;

    /// <summary>Save each fetched Apple Music page to the data folder (apple-music-debug) for troubleshooting.</summary>
    public bool DebugDumpPages { get; set; } = false;

    // ---------------------------------------------------------------- iTunes advisory

    /// <summary>Value written to Parental Rating for explicit tracks.</summary>
    public string ExplicitRating { get; set; } = "Explicit";

    /// <summary>Value written to Parental Rating for clean (edited) tracks.</summary>
    public string CleanRating { get; set; } = "Clean";

    /// <summary>Rating given to an album that contains at least one explicit track.</summary>
    public string AlbumExplicitRating { get; set; } = "R";

    /// <summary>When true, albums containing any explicit track are marked explicit.</summary>
    public bool RollUpToAlbums { get; set; } = true;

    // ---------------------------------------------------------------- Last.fm popular tracks

    /// <summary>Last.fm API key (https://www.last.fm/api/account/create).</summary>
    public string LastFmApiKey { get; set; } = string.Empty;

    /// <summary>The tag applied to the top tracks.</summary>
    public string LastFmTagName { get; set; } = "Popular";

    /// <summary>How many tracks per album get the tag.</summary>
    public int LastFmTopCount { get; set; } = 3;

    /// <summary>Albums with fewer tracks than this are skipped (otherwise every track would be "Popular").</summary>
    public int LastFmMinTracksInAlbum { get; set; } = 4;

    /// <summary>
    /// How many tracks get the tag on small releases (singles, EPs: fewer tracks than LastFmMinTracksInAlbum).
    /// 0 skips small releases, which is how the plugin behaved before this option existed.
    /// </summary>
    public int PopularSmallReleaseCount { get; set; } = 0;

    /// <summary>Ignore tracks with fewer plays than this on Last.fm.</summary>
    public long LastFmMinPlayCount { get; set; } = 1;

    /// <summary>Delay between Last.fm requests, in milliseconds (Last.fm asks for max ~5/sec).</summary>
    public int LastFmRequestDelayMs { get; set; } = 250;

    /// <summary>Remove the tag from tracks that are no longer in the top N.</summary>
    public bool LastFmRemoveStaleTags { get; set; } = true;

    /// <summary>Primary popularity source for TopTracks:N and album Popular tags.</summary>
    public PopularitySource PopularityPrimarySource { get; set; } = PopularitySource.Deezer;

    /// <summary>First fallback popularity source if the primary returns nothing.</summary>
    public PopularitySource PopularityFallback1 { get; set; } = PopularitySource.ListenBrainz;

    /// <summary>Second fallback popularity source (skipped automatically if LastFmApiKey is blank).</summary>
    public PopularitySource PopularityFallback2 { get; set; } = PopularitySource.LastFm;

    // ---------------------------------------------------------------- Mood tags

    /// <summary>Copy the Mood tag from song files into Jellyfin tags like "Mood:Relax".</summary>
    public bool TagMoods { get; set; } = true;

    /// <summary>Prefix put in front of each mood value.</summary>
    public string MoodTagPrefix { get; set; } = "Mood:";

    /// <summary>Remove existing Mood: tags that are no longer in the file's metadata.</summary>
    public bool MoodRemoveStale { get; set; } = true;

    // ---------------------------------------------------------------- Essential albums

    /// <summary>Tag added to albums on the artist's Apple Music "Essential Albums" shelf.</summary>
    public string EssentialAlbumTag { get; set; } = "Essential";

    // ---------------------------------------------------------------- Wrapped

    /// <summary>Which data source Wrapped uses when the request doesn't say.</summary>
    public WrappedSourceMode WrappedDefaultSource { get; set; } = WrappedSourceMode.Combined;

    /// <summary>
    /// True if the Playback Reporting database stores DateCreated in UTC. Leave false (server local time)
    /// unless Combined mode shows plays doubled up because timestamps are hours apart.
    /// </summary>
    public bool WrappedPlaybackReportingUsesUtc { get; set; } = false;

    // Which sources Combined mode may use. A source picked explicitly (source=ListenBrainz etc.) always
    // uses only that source, whatever these say.
    public bool WrappedCombinePlaybackReporting { get; set; } = true;

    public bool WrappedCombineListenBrainz { get; set; } = true;

    public bool WrappedCombineLastFm { get; set; } = true;

    /// <summary>
    /// In Combined mode, fall back to Jellyfin's own (lifetime) play counts when no other source has any listens.
    /// Never used for an explicitly chosen source.
    /// </summary>
    public bool WrappedJellyfinFallback { get; set; } = true;

    /// <summary>Per-user ListenBrainz / Last.fm accounts used by Wrapped.</summary>
    public List<WrappedUserMapping> WrappedUserMappings { get; set; } = new();
}

public enum WrappedSourceMode
{
    Combined,
    PlaybackReporting,
    ListenBrainz,
    LastFm,
    JellyfinUserData
}

public class WrappedUserMapping
{
    public string JellyfinUserId { get; set; } = string.Empty;

    public string ListenBrainzUsername { get; set; } = string.Empty;

    public string ListenBrainzToken { get; set; } = string.Empty;

    public string LastFmUsername { get; set; } = string.Empty;

    // Wrapped behaviour for this user. Users without an entry use the server-wide defaults above.
    public WrappedSourceMode Source { get; set; } = WrappedSourceMode.Combined;

    public bool CombinePlaybackReporting { get; set; } = true;

    public bool CombineListenBrainz { get; set; } = true;

    public bool CombineLastFm { get; set; } = true;

    public bool JellyfinFallback { get; set; } = true;

    public bool PlaybackReportingUsesUtc { get; set; } = false;
}
