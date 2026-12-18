using System.Globalization;
using System.Text.Json;
using System.Text.RegularExpressions;
using Jellyfin.Data.Enums;
using MediaBrowser.Common.Configuration;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Entities.Audio;
using MediaBrowser.Controller.Library;
using MediaBrowser.Model.Entities;
using Microsoft.Extensions.Logging;

namespace Jellyfin.Plugin.CreedMusic;

/// <summary>Builds a user's "Wrapped" year-in-music from one or several listen sources.</summary>
public sealed class WrappedService
{
    private const double DefaultTrackSeconds = 180;
    private static readonly TimeSpan DedupWindow = TimeSpan.FromSeconds(180);
    private static readonly JsonSerializerOptions JsonOptions = new() { WriteIndented = false };
    private static readonly SemaphoreSlim BuildGate = new(1, 1);

    private readonly WrappedSources _sources;
    private readonly ILibraryManager _library;
    private readonly IUserManager _users;
    private readonly IUserDataManager _userData;
    private readonly IApplicationPaths _paths;
    private readonly ILogger<WrappedService> _log;

    public WrappedService(
        WrappedSources sources,
        ILibraryManager library,
        IUserManager users,
        IUserDataManager userData,
        IApplicationPaths paths,
        ILogger<WrappedService> log)
    {
        _sources = sources;
        _library = library;
        _users = users;
        _userData = userData;
        _paths = paths;
        _log = log;
    }

    public bool UserExists(Guid userId) => _users.GetUserById(userId) is not null;

    /// <summary>Returns the response JSON (from cache when fresh).</summary>
    public async Task<string> GetJsonAsync(
        Guid userId, WrappedPeriod period, int year, int month, WrappedSourceMode mode, bool refresh, CancellationToken ct)
    {
        var dir = Path.Combine(_paths.DataPath, "creed-music", "wrapped-cache");
        var label = period switch
        {
            WrappedPeriod.AllTime => "all",
            WrappedPeriod.Month => $"{year}-{month:00}",
            _ => year.ToString(CultureInfo.InvariantCulture),
        };
        var file = Path.Combine(dir, $"{userId:N}_{label}_{mode}.json");

        // Finished years and months never change, so they are cached for good; anything still running for 6 hours.
        var (rangeFrom, rangeTo) = Range(period, year, month);
        var finished = period != WrappedPeriod.AllTime && rangeTo <= DateTime.UtcNow.AddDays(-1);
        var ttl = finished ? (TimeSpan?)null : TimeSpan.FromHours(6);

        if (!refresh && TryReadCache(file, ttl, out var cached))
        {
            return cached!;
        }

        await BuildGate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            // Another request may have finished the same build while this one waited.
            if (!refresh && TryReadCache(file, ttl, out cached))
            {
                return cached!;
            }

            var response = await BuildAsync(userId, period, year, month, mode, ct).ConfigureAwait(false);
            var json = JsonSerializer.Serialize(response, JsonOptions);
            try
            {
                Directory.CreateDirectory(dir);
                var tmp = file + ".tmp";
                await File.WriteAllTextAsync(tmp, json, ct).ConfigureAwait(false);
                File.Move(tmp, file, true);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                _log.LogWarning(ex, "Creed Music: could not write Wrapped cache {File}", file);
            }

            return json;
        }
        finally
        {
            BuildGate.Release();
        }
    }

    private static bool TryReadCache(string file, TimeSpan? ttl, out string? json)
    {
        json = null;
        try
        {
            if (!File.Exists(file))
            {
                return false;
            }

            if (ttl is { } t && DateTime.UtcNow - File.GetLastWriteTimeUtc(file) > t)
            {
                return false;
            }

            json = File.ReadAllText(file);
            return json.Length > 0;
        }
        catch (IOException)
        {
            return false;
        }
    }

    // ------------------------------------------------------------------ build

    public static (DateTime From, DateTime To) Range(WrappedPeriod period, int year, int month)
    {
        switch (period)
        {
            case WrappedPeriod.Month:
                var m = new DateTime(year, month, 1, 0, 0, 0, DateTimeKind.Utc);
                return (m, m.AddMonths(1));
            case WrappedPeriod.AllTime:
                return (new DateTime(1970, 1, 1, 0, 0, 0, DateTimeKind.Utc), DateTime.UtcNow.Date.AddDays(2));
            default:
                var y = new DateTime(year, 1, 1, 0, 0, 0, DateTimeKind.Utc);
                return (y, y.AddYears(1));
        }
    }

    private async Task<WrappedResponse> BuildAsync(
        Guid userId, WrappedPeriod period, int year, int month, WrappedSourceMode mode, CancellationToken ct)
    {
        var cfg = Plugin.Config;
        var (fromUtc, toUtc) = Range(period, year, month);
        var warnings = new List<string>();
        var map = cfg.WrappedUserMappings.FirstOrDefault(m => Guid.TryParse(m.JellyfinUserId, out var g) && g == userId);

        var wantPr = mode is WrappedSourceMode.Combined or WrappedSourceMode.PlaybackReporting;
        var wantLb = mode is WrappedSourceMode.Combined or WrappedSourceMode.ListenBrainz;
        var wantLf = mode is WrappedSourceMode.Combined or WrappedSourceMode.LastFm;
        var combined = mode == WrappedSourceMode.Combined;

        var batches = new List<List<PlayEvent>>();

        if (wantPr)
        {
            if (!File.Exists(_sources.PlaybackDbPath))
            {
                if (!combined)
                {
                    warnings.Add("Playback Reporting database not found.");
                }
            }
            else
            {
                await TryRead(batches, warnings, "PlaybackReporting", () => _sources.ReadPlaybackReportingAsync(userId, fromUtc, toUtc, ct)).ConfigureAwait(false);
            }
        }

        if (wantLb)
        {
            if (map is not null && !string.IsNullOrWhiteSpace(map.ListenBrainzUsername))
            {
                await TryRead(batches, warnings, "ListenBrainz", () => _sources.ReadListenBrainzAsync(map, fromUtc, toUtc, ct)).ConfigureAwait(false);
            }
            else if (!combined)
            {
                warnings.Add("No ListenBrainz username is mapped to this user in the plugin settings.");
            }
        }

        if (wantLf)
        {
            if (map is not null && !string.IsNullOrWhiteSpace(map.LastFmUsername) && !string.IsNullOrWhiteSpace(cfg.LastFmApiKey))
            {
                await TryRead(batches, warnings, "LastFm", () => _sources.ReadLastFmAsync(map, fromUtc, toUtc, ct)).ConfigureAwait(false);
            }
            else if (!combined)
            {
                warnings.Add("No Last.fm username is mapped to this user, or the Last.fm API key is blank.");
            }
        }

        var sourceUsed = mode.ToString();
        var useJellyfin = mode == WrappedSourceMode.JellyfinUserData || batches.All(b => b.Count == 0);
        if (useJellyfin)
        {
            if (mode != WrappedSourceMode.JellyfinUserData)
            {
                warnings.Add("No listens from external sources; used Jellyfin's own play counts instead (these are lifetime counts).");
                sourceUsed = WrappedSourceMode.JellyfinUserData.ToString();
            }

            batches.Clear();
            batches.Add(ReadJellyfinUserData(userId, fromUtc, toUtc));
        }

        // Match to the library first so every source uses the library's artist/title before duplicates are compared.
        var snapshot = BuildSnapshot();
        foreach (var e in batches.SelectMany(b => b))
        {
            Enrich(e, snapshot);
        }

        var events = Merge(batches);

        var response = Summarize(events, snapshot, period, year, month);
        response.Period = period.ToString();
        response.Month = period == WrappedPeriod.Month ? month : null;
        response.From = fromUtc;
        response.To = period == WrappedPeriod.AllTime ? DateTime.UtcNow : toUtc;
        response.SourceUsed = sourceUsed;
        response.ActiveSources = events.Select(e => e.Source.ToString()).Distinct().ToList();
        response.Warnings = warnings;
        response.GeneratedAt = DateTime.UtcNow;
        return response;
    }

    private async Task TryRead(List<List<PlayEvent>> batches, List<string> warnings, string name, Func<Task<List<PlayEvent>>> read)
    {
        try
        {
            batches.Add(await read().ConfigureAwait(false));
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            _log.LogWarning(ex, "Creed Music: Wrapped could not read {Source}", name);
            warnings.Add($"{name} failed: {ex.Message}");
        }
    }

    // ------------------------------------------------------------------ Jellyfin fallback

    private List<PlayEvent> ReadJellyfinUserData(Guid userId, DateTime fromUtc, DateTime toUtc)
    {
        var list = new List<PlayEvent>();
        var user = _users.GetUserById(userId);
        if (user is null)
        {
            return list;
        }

        var tracks = _library.GetItemList(new InternalItemsQuery
        {
            IncludeItemTypes = new[] { BaseItemKind.Audio },
            Recursive = true,
        }).OfType<Audio>();

        foreach (var t in tracks)
        {
            var ud = _userData.GetUserData(user, t);
            var last = ud?.LastPlayedDate;
            if (ud is null || last is null || ud.PlayCount <= 0)
            {
                continue;
            }

            var when = last.Value.ToUniversalTime();
            if (when < fromUtc || when >= toUtc)
            {
                continue;
            }

            list.Add(new PlayEvent
            {
                TimestampUtc = when,
                Artist = t.AlbumArtists.FirstOrDefault() ?? t.Artists.FirstOrDefault() ?? string.Empty,
                Track = t.Name,
                ItemId = t.Id,
                Plays = ud.PlayCount,
                Source = WrappedSourceMode.JellyfinUserData,
            });
        }

        return list;
    }

    // ------------------------------------------------------------------ merge / dedupe

    private static string Key(string? artist, string? track)
        => Clean(artist) + "|" + Clean(track);

    private static string Clean(string? s)
    {
        if (string.IsNullOrWhiteSpace(s))
        {
            return string.Empty;
        }

        var x = Regex.Replace(s, @"\s+[\(\[]?(feat\.?|ft\.?|featuring|with)\s.*$", string.Empty, RegexOptions.IgnoreCase);
        return TextUtil.Normalize(x);
    }

    private static int Rank(WrappedSourceMode m) => m switch
    {
        WrappedSourceMode.PlaybackReporting => 0,
        WrappedSourceMode.JellyfinUserData => 1,
        WrappedSourceMode.ListenBrainz => 2,
        _ => 3,
    };

    /// <summary>
    /// Flattens batches into one list. The same song from two different sources within 180 seconds is one play;
    /// the entry from the better source (Playback Reporting first) wins and picks up any missing fields.
    /// Two plays from the same source are never merged, so repeating a short song still counts twice.
    /// </summary>
    private static List<PlayEvent> Merge(List<List<PlayEvent>> batches)
    {
        var all = batches.SelectMany(b => b).Where(e => e.Track.Length > 0).OrderBy(e => e.TimestampUtc).ToList();
        if (batches.Count <= 1)
        {
            return all;
        }

        var result = new List<PlayEvent>();
        var recent = new Dictionary<string, List<PlayEvent>>();

        foreach (var e in all)
        {
            var key = e.ItemId.HasValue && e.Artist.Length == 0 ? "id:" + e.ItemId : Key(e.Artist, e.Track);
            if (!recent.TryGetValue(key, out var bucket))
            {
                bucket = new List<PlayEvent>();
                recent[key] = bucket;
            }

            bucket.RemoveAll(b => e.TimestampUtc - b.TimestampUtc > DedupWindow);
            var twin = bucket.FirstOrDefault(b => b.Source != e.Source);
            if (twin is null)
            {
                bucket.Add(e);
                result.Add(e);
                continue;
            }

            // Merge into whichever of the two comes from the better source.
            var keep = Rank(e.Source) < Rank(twin.Source) ? e : twin;
            var drop = ReferenceEquals(keep, e) ? twin : e;
            keep.Album ??= drop.Album;
            keep.RecordingMbid ??= drop.RecordingMbid;
            keep.ItemId ??= drop.ItemId;
            keep.Seconds ??= drop.Seconds;
            keep.Client ??= drop.Client;

            if (ReferenceEquals(keep, e))
            {
                result.Remove(twin);
                bucket.Remove(twin);
                bucket.Add(e);
                result.Add(e);
            }
        }

        return result.OrderBy(e => e.TimestampUtc).ToList();
    }

    // ------------------------------------------------------------------ library enrichment

    private sealed class Snapshot
    {
        public Dictionary<Guid, Audio> ById { get; } = new();

        public Dictionary<string, Audio> ByMbid { get; } = new(StringComparer.OrdinalIgnoreCase);

        public Dictionary<string, Audio> ByKey { get; } = new();

        public Dictionary<Guid, BaseItem?> Albums { get; } = new();

        public Dictionary<string, (Guid? Id, bool HasImage)> Artists { get; } = new();
    }

    private Snapshot BuildSnapshot()
    {
        var snap = new Snapshot();
        var tracks = _library.GetItemList(new InternalItemsQuery
        {
            IncludeItemTypes = new[] { BaseItemKind.Audio },
            Recursive = true,
        }).OfType<Audio>();

        foreach (var t in tracks)
        {
            snap.ById[t.Id] = t;
            if (t.TryGetProviderId(MetadataProvider.MusicBrainzTrack, out var mbid) && !string.IsNullOrWhiteSpace(mbid))
            {
                snap.ByMbid[mbid] = t;
            }

            foreach (var a in t.Artists.Concat(t.AlbumArtists).Distinct())
            {
                snap.ByKey.TryAdd(Key(a, t.Name), t);
            }
        }

        return snap;
    }

    private static void Enrich(PlayEvent e, Snapshot snap)
    {
        Audio? match = null;
        if (e.ItemId is { } id)
        {
            snap.ById.TryGetValue(id, out match);
        }

        if (match is null && !string.IsNullOrWhiteSpace(e.RecordingMbid))
        {
            snap.ByMbid.TryGetValue(e.RecordingMbid, out match);
        }

        if (match is null)
        {
            snap.ByKey.TryGetValue(Key(e.Artist, e.Track), out match);
        }

        if (match is null)
        {
            e.ItemId = null;
            return;
        }

        e.ItemId = match.Id;
        e.Track = match.Name;
        e.Artist = match.AlbumArtists.FirstOrDefault() ?? match.Artists.FirstOrDefault() ?? e.Artist;
        e.Album = string.IsNullOrWhiteSpace(match.Album) ? e.Album : match.Album;
        e.Seconds ??= match.RunTimeTicks is > 0 ? match.RunTimeTicks.Value / (double)TimeSpan.TicksPerSecond : null;
    }

    private bool HasPrimary(BaseItem? item)
        => item is not null && item.GetImageInfo(ImageType.Primary, 0) is not null;

    private (Guid? Id, bool HasImage) ArtistInfo(Snapshot snap, string name)
    {
        var key = TextUtil.Normalize(name);
        if (snap.Artists.TryGetValue(key, out var hit))
        {
            return hit;
        }

        (Guid? Id, bool HasImage) result = (null, false);
        try
        {
            var artist = string.IsNullOrWhiteSpace(name) ? null : _library.GetArtist(name);
            if (artist is not null)
            {
                result = (artist.Id, HasPrimary(artist));
            }
        }
        catch (Exception ex)
        {
            _log.LogDebug(ex, "Creed Music: Wrapped artist lookup failed for {Artist}", name);
        }

        snap.Artists[key] = result;
        return result;
    }

    // ------------------------------------------------------------------ statistics

    private sealed class Tally
    {
        public int Plays { get; set; }

        public double Seconds { get; set; }

        public Audio? Track { get; set; }

        public string Name { get; set; } = string.Empty;

        public string Artist { get; set; } = string.Empty;

        public string? Album { get; set; }

        public Guid? AlbumId { get; set; }
    }

    private WrappedResponse Summarize(List<PlayEvent> events, Snapshot snap, WrappedPeriod period, int year, int month)
    {
        var res = new WrappedResponse { Year = period == WrappedPeriod.AllTime ? DateTime.UtcNow.Year : year };
        var daily = period == WrappedPeriod.Month ? new double[DateTime.DaysInMonth(year, month)] : null;
        var yearly = period == WrappedPeriod.AllTime ? new SortedDictionary<int, double>() : null;
        var songs = new Dictionary<string, Tally>();
        var artists = new Dictionary<string, Tally>();
        var albums = new Dictionary<string, Tally>();
        var moods = new Dictionary<string, Tally>(StringComparer.OrdinalIgnoreCase);
        var genres = new Dictionary<string, Tally>(StringComparer.OrdinalIgnoreCase);
        var clients = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        var hours = new int[24];
        var days = new int[7];
        var monthly = new double[12];
        var activeDays = new SortedSet<DateOnly>();
        var prefix = MoodTagging.Prefix;
        var zone = TimeZoneInfo.Local;

        foreach (var e in events)
        {
            var plays = Math.Max(1, e.Plays);
            var secs = (e.Seconds ?? DefaultTrackSeconds) * plays;
            res.TotalPlays += plays;
            res.TotalMinutes += secs / 60.0;

            snap.ById.TryGetValue(e.ItemId ?? Guid.Empty, out var track);

            Add(songs, track is not null ? "id:" + track.Id : Key(e.Artist, e.Track), plays, secs, t =>
            {
                t.Track = track;
                t.Name = e.Track;
                t.Artist = e.Artist;
                t.Album = e.Album;
                t.AlbumId = track is not null && track.ParentId != Guid.Empty ? track.ParentId : null;
            });

            if (e.Artist.Length > 0)
            {
                Add(artists, TextUtil.Normalize(e.Artist), plays, secs, t => t.Name = e.Artist);
            }

            if (!string.IsNullOrWhiteSpace(e.Album))
            {
                var albumKey = track is not null && track.ParentId != Guid.Empty
                    ? "id:" + track.ParentId
                    : TextUtil.Normalize(e.Artist) + "|" + TextUtil.Normalize(e.Album);
                Add(albums, albumKey, plays, secs, t =>
                {
                    t.Name = e.Album!;
                    t.Artist = e.Artist;
                    t.AlbumId = track is not null && track.ParentId != Guid.Empty ? track.ParentId : null;
                });
            }

            if (track is not null)
            {
                foreach (var tag in track.Tags ?? Array.Empty<string>())
                {
                    if (tag.StartsWith(prefix, StringComparison.OrdinalIgnoreCase) && tag.Length > prefix.Length)
                    {
                        var m = tag[prefix.Length..].Trim();
                        Add(moods, m, plays, secs, t => t.Name = m);
                    }
                }

                foreach (var g in track.Genres ?? Array.Empty<string>())
                {
                    if (!string.IsNullOrWhiteSpace(g))
                    {
                        Add(genres, g.Trim(), plays, secs, t => t.Name = g.Trim());
                    }
                }
            }

            var local = TimeZoneInfo.ConvertTimeFromUtc(DateTime.SpecifyKind(e.TimestampUtc, DateTimeKind.Utc), zone);
            hours[local.Hour] += plays;
            days[(int)local.DayOfWeek] += plays;
            if (period != WrappedPeriod.Year || local.Year == year)
            {
                monthly[local.Month - 1] += secs / 60.0;
            }

            if (daily is not null && local.Year == year && local.Month == month)
            {
                daily[local.Day - 1] += secs / 60.0;
            }

            if (yearly is not null)
            {
                yearly[local.Year] = yearly.GetValueOrDefault(local.Year) + secs / 60.0;
            }

            activeDays.Add(DateOnly.FromDateTime(local));
            if (!string.IsNullOrWhiteSpace(e.Client))
            {
                clients[e.Client] = clients.GetValueOrDefault(e.Client) + plays;
            }
        }

        res.TotalMinutes = Math.Round(res.TotalMinutes, 1);
        res.UniqueSongs = songs.Count;
        res.UniqueArtists = artists.Count;
        res.UniqueAlbums = albums.Count;

        res.TopSongs = Ranked(songs).Take(10).Select(t =>
        {
            var album = t.AlbumId is { } aid ? GetAlbum(snap, aid) : null;
            return new WrappedSong
            {
                ItemId = t.Track?.Id.ToString("N"),
                Name = t.Name,
                ArtistName = t.Artist,
                AlbumId = t.AlbumId?.ToString("N"),
                AlbumName = album?.Name ?? t.Album,
                PlayCount = t.Plays,
                Minutes = Math.Round(t.Seconds / 60.0, 1),
                HasPrimaryImage = HasPrimary(t.Track) || HasPrimary(album),
            };
        }).ToList();

        res.TopArtists = Ranked(artists).Take(10).Select(t =>
        {
            var info = ArtistInfo(snap, t.Name);
            return new WrappedArtist
            {
                ItemId = info.Id?.ToString("N"),
                Name = t.Name,
                PlayCount = t.Plays,
                Minutes = Math.Round(t.Seconds / 60.0, 1),
                HasPrimaryImage = info.HasImage,
            };
        }).ToList();

        res.TopAlbums = Ranked(albums).Take(5).Select(t =>
        {
            var album = t.AlbumId is { } aid ? GetAlbum(snap, aid) : null;
            return new WrappedAlbum
            {
                ItemId = t.AlbumId?.ToString("N"),
                Name = t.Name,
                ArtistName = t.Artist,
                PlayCount = t.Plays,
                Minutes = Math.Round(t.Seconds / 60.0, 1),
                HasPrimaryImage = HasPrimary(album),
            };
        }).ToList();

        res.TopMoods = Shares(moods);
        res.TopGenres = Shares(genres);

        var peakHour = Array.IndexOf(hours, hours.Max());
        var peakDay = Array.IndexOf(days, days.Max());
        var topMonth = Array.IndexOf(monthly, monthly.Max());
        res.Habits = new WrappedHabits
        {
            MonthlyMinutes = monthly.Select(m => Math.Round(m, 1)).ToArray(),
            PeakHour = Math.Max(0, peakHour),
            PeakDayOfWeek = events.Count == 0 ? string.Empty : ((DayOfWeek)Math.Max(0, peakDay)).ToString(),
            TopMonth = events.Count == 0 ? string.Empty : CultureInfo.InvariantCulture.DateTimeFormat.GetMonthName(Math.Max(0, topMonth) + 1),
            LongestStreakDays = LongestStreak(activeDays),
            TopClient = clients.Count == 0 ? null : clients.OrderByDescending(c => c.Value).First().Key,
            DailyMinutes = daily?.Select(d => Math.Round(d, 1)).ToArray(),
            YearlyMinutes = yearly?.ToDictionary(k => k.Key.ToString(CultureInfo.InvariantCulture), k => Math.Round(k.Value, 1)),
        };

        return res;
    }

    private BaseItem? GetAlbum(Snapshot snap, Guid id)
    {
        if (!snap.Albums.TryGetValue(id, out var item))
        {
            item = _library.GetItemById(id);
            snap.Albums[id] = item;
        }

        return item;
    }

    private static void Add(Dictionary<string, Tally> map, string key, int plays, double secs, Action<Tally> init)
    {
        if (!map.TryGetValue(key, out var t))
        {
            t = new Tally();
            init(t);
            map[key] = t;
        }

        t.Plays += plays;
        t.Seconds += secs;
    }

    private static IEnumerable<Tally> Ranked(Dictionary<string, Tally> map)
        => map.Values.OrderByDescending(t => t.Plays).ThenByDescending(t => t.Seconds).ThenBy(t => t.Name, StringComparer.OrdinalIgnoreCase);

    private static List<WrappedShare> Shares(Dictionary<string, Tally> map)
    {
        var total = map.Values.Sum(t => t.Plays);
        return Ranked(map).Take(10).Select(t => new WrappedShare
        {
            Name = t.Name,
            PlayCount = t.Plays,
            Minutes = Math.Round(t.Seconds / 60.0, 1),
            Percentage = total == 0 ? 0 : Math.Round(t.Plays * 100.0 / total, 1),
        }).ToList();
    }

    private static int LongestStreak(SortedSet<DateOnly> days)
    {
        var best = 0;
        var run = 0;
        DateOnly? prev = null;
        foreach (var d in days)
        {
            run = prev is { } p && d.DayNumber - p.DayNumber == 1 ? run + 1 : 1;
            best = Math.Max(best, run);
            prev = d;
        }

        return best;
    }
}
