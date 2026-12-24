using System.Globalization;
using System.Net.Http.Headers;
using System.Text.Json;
using MediaBrowser.Common.Configuration;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Logging;

namespace Jellyfin.Plugin.LunarMusic;

/// <summary>Raw listen readers for Wrapped. Each returns events inside [fromUtc, toUtc).</summary>
public sealed class WrappedSources
{
    private readonly IHttpClientFactory _http;
    private readonly IApplicationPaths _paths;
    private readonly ILogger<WrappedSources> _log;

    public WrappedSources(IHttpClientFactory http, IApplicationPaths paths, ILogger<WrappedSources> log)
    {
        _http = http;
        _paths = paths;
        _log = log;
    }

    public string PlaybackDbPath => Path.Combine(_paths.DataPath, "playback_reporting.db");

    // ------------------------------------------------------------------ Playback Reporting

    public Task<List<PlayEvent>> ReadPlaybackReportingAsync(Guid userId, DateTime fromUtc, DateTime toUtc, bool utc, CancellationToken ct)
    {
        return Task.Run(() => ReadPlaybackReporting(userId, fromUtc, toUtc, utc, ct), ct);
    }

    private List<PlayEvent> ReadPlaybackReporting(Guid userId, DateTime fromUtc, DateTime toUtc, bool utc, CancellationToken ct)
    {
        var list = new List<PlayEvent>();
        var path = PlaybackDbPath;
        if (!File.Exists(path))
        {
            throw new FileNotFoundException("playback_reporting.db not found. Is the Playback Reporting plugin installed?", path);
        }

        // Query a day either side so time zone differences can't cut off the edges; exact filtering happens below.
        var lo = fromUtc.AddDays(-1).ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
        var hi = toUtc.AddDays(1).ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);

        using var conn = new SqliteConnection($"Data Source={path};Mode=ReadOnly");
        conn.Open();
        using var cmd = conn.CreateCommand();
        cmd.CommandText =
            "SELECT DateCreated, ItemId, ItemName, ClientName, PlayDuration FROM PlaybackActivity " +
            "WHERE ItemType = 'Audio' AND DateCreated >= $lo AND DateCreated < $hi " +
            "AND (lower(UserId) = $u1 OR lower(UserId) = $u2)";
        cmd.Parameters.AddWithValue("$lo", lo);
        cmd.Parameters.AddWithValue("$hi", hi);
        cmd.Parameters.AddWithValue("$u1", userId.ToString("N"));
        cmd.Parameters.AddWithValue("$u2", userId.ToString("D"));

        using var reader = cmd.ExecuteReader();
        while (reader.Read())
        {
            ct.ThrowIfCancellationRequested();
            var rawDate = reader.IsDBNull(0) ? null : reader.GetString(0);
            if (!DateTime.TryParse(rawDate, CultureInfo.InvariantCulture, DateTimeStyles.None, out var parsed))
            {
                continue;
            }

            var when = utc
                ? DateTime.SpecifyKind(parsed, DateTimeKind.Utc)
                : DateTime.SpecifyKind(parsed, DateTimeKind.Local).ToUniversalTime();
            if (when < fromUtc || when >= toUtc)
            {
                continue;
            }

            Guid? itemId = Guid.TryParse(reader.IsDBNull(1) ? null : reader.GetString(1), out var g) ? g : null;
            var name = reader.IsDBNull(2) ? string.Empty : reader.GetString(2);
            var client = reader.IsDBNull(3) ? null : reader.GetString(3);
            double? seconds = null;
            if (!reader.IsDBNull(4))
            {
                var raw = reader.GetValue(4);
                if (raw is IConvertible c)
                {
                    seconds = Convert.ToDouble(c, CultureInfo.InvariantCulture);
                }
            }

            // ItemName for music is "Artist - Title"; the library lookup later replaces this when the item still exists.
            var artist = string.Empty;
            var track = name;
            var sep = name.IndexOf(" - ", StringComparison.Ordinal);
            if (sep > 0)
            {
                artist = name[..sep].Trim();
                track = name[(sep + 3)..].Trim();
            }

            list.Add(new PlayEvent
            {
                TimestampUtc = when,
                Artist = artist,
                Track = track,
                ItemId = itemId,
                Seconds = seconds is > 0 ? seconds : null,
                Client = client,
                Source = WrappedSourceMode.PlaybackReporting,
            });
        }

        return list;
    }

    // ------------------------------------------------------------------ ListenBrainz

    public async Task<List<PlayEvent>> ReadListenBrainzAsync(
        WrappedUserMapping map, DateTime fromUtc, DateTime toUtc, List<string> warnings, CancellationToken ct)
    {
        var list = new List<PlayEvent>();
        var client = _http.CreateClient();
        client.DefaultRequestHeaders.UserAgent.ParseAdd("Jellyfin-LunarMusic/1.1");
        if (!string.IsNullOrWhiteSpace(map.ListenBrainzToken))
        {
            client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Token", map.ListenBrainzToken.Trim());
        }

        var minTs = new DateTimeOffset(fromUtc).ToUnixTimeSeconds();
        var upper = new DateTimeOffset(toUtc).ToUnixTimeSeconds();
        var maxTs = upper;
        var user = Uri.EscapeDataString(map.ListenBrainzUsername.Trim());

        // ListenBrainz rejects min_ts and max_ts together, so walk backwards from the end of the period
        // using max_ts only, until a listen older than the start turns up. The server may also return fewer
        // than the requested count per page, so only an empty page (or reaching the start) ends the walk.
        for (var page = 0; page < 3000; page++)
        {
            ct.ThrowIfCancellationRequested();
            var url = $"https://api.listenbrainz.org/1/user/{user}/listens?max_ts={maxTs}&count=1000";
            using var doc = await GetListenBrainzPageAsync(client, url, ct).ConfigureAwait(false);
            if (doc is null)
            {
                // Rate limited or an error page from ListenBrainz that kept coming back. Keep what was loaded.
                if (list.Count == 0)
                {
                    throw new InvalidOperationException("ListenBrainz kept returning errors (rate limited or unavailable). Try again in a few minutes.");
                }

                var reached = DateTimeOffset.FromUnixTimeSeconds(maxTs).UtcDateTime.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
                warnings.Add($"ListenBrainz stopped responding partway: {list.Count} listens were loaded, but listens before {reached} are missing. Try again in a few minutes.");
                break;
            }

            if (!doc.RootElement.TryGetProperty("payload", out var payload)
                || !payload.TryGetProperty("listens", out var listens)
                || listens.ValueKind != JsonValueKind.Array
                || listens.GetArrayLength() == 0)
            {
                break;
            }

            long oldest = long.MaxValue;
            var reachedStart = false;
            foreach (var l in listens.EnumerateArray())
            {
                if (!l.TryGetProperty("listened_at", out var at) || !at.TryGetInt64(out var ts))
                {
                    continue;
                }

                oldest = Math.Min(oldest, ts);
                if (ts < minTs)
                {
                    reachedStart = true;
                    continue;
                }

                if (ts >= upper || !l.TryGetProperty("track_metadata", out var md))
                {
                    continue;
                }

                var artist = Str(md, "artist_name") ?? string.Empty;
                var track = Str(md, "track_name") ?? string.Empty;
                if (track.Length == 0)
                {
                    continue;
                }

                string? mbid = null;
                double? seconds = null;
                if (md.TryGetProperty("mbid_mapping", out var mapping) && mapping.ValueKind == JsonValueKind.Object)
                {
                    mbid = Str(mapping, "recording_mbid");
                }

                if (md.TryGetProperty("additional_info", out var info) && info.ValueKind == JsonValueKind.Object)
                {
                    mbid ??= Str(info, "recording_mbid");
                    if (info.TryGetProperty("duration_ms", out var dms) && dms.TryGetDouble(out var ms) && ms > 0)
                    {
                        seconds = ms / 1000.0;
                    }
                    else if (info.TryGetProperty("duration", out var d) && d.TryGetDouble(out var sec) && sec > 0)
                    {
                        seconds = sec;
                    }
                }

                list.Add(new PlayEvent
                {
                    TimestampUtc = DateTimeOffset.FromUnixTimeSeconds(ts).UtcDateTime,
                    Artist = artist,
                    Track = track,
                    Album = Str(md, "release_name"),
                    RecordingMbid = mbid,
                    Seconds = seconds,
                    Source = WrappedSourceMode.ListenBrainz,
                });
            }

            if (reachedStart || oldest == long.MaxValue || oldest >= maxTs)
            {
                break;
            }

            // Listens come newest first and max_ts is exclusive, so continue from the oldest one on this page.
            maxTs = oldest;
            await Task.Delay(250, ct).ConfigureAwait(false);
        }

        return list;
    }

    // ------------------------------------------------------------------ Last.fm

    public async Task<List<PlayEvent>> ReadLastFmAsync(WrappedUserMapping map, DateTime fromUtc, DateTime toUtc, CancellationToken ct)
    {
        var key = Plugin.Config.LastFmApiKey;
        if (string.IsNullOrWhiteSpace(key))
        {
            throw new InvalidOperationException("Last.fm needs the Last.fm API key in settings.");
        }

        var list = new List<PlayEvent>();
        var client = _http.CreateClient();
        client.DefaultRequestHeaders.UserAgent.ParseAdd("Jellyfin-LunarMusic/1.1");
        var from = new DateTimeOffset(fromUtc).ToUnixTimeSeconds();
        var to = new DateTimeOffset(toUtc).ToUnixTimeSeconds() - 1;
        var user = Uri.EscapeDataString(map.LastFmUsername.Trim());
        var delay = Math.Max(0, Plugin.Config.LastFmRequestDelayMs);
        var totalPages = 1;

        for (var page = 1; page <= totalPages && page <= 500; page++)
        {
            ct.ThrowIfCancellationRequested();
            var url = $"https://ws.audioscrobbler.com/2.0/?method=user.getrecenttracks&user={user}&api_key={Uri.EscapeDataString(key)}&format=json&limit=200&page={page}&from={from}&to={to}";

            JsonDocument? doc = null;
            for (var attempt = 0; attempt < 3 && doc is null; attempt++)
            {
                using var res = await client.GetAsync(url, ct).ConfigureAwait(false);
                if (res.StatusCode == System.Net.HttpStatusCode.TooManyRequests)
                {
                    await Task.Delay(TimeSpan.FromSeconds(2 * (attempt + 1)), ct).ConfigureAwait(false);
                    continue;
                }

                var body = await res.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
                var parsed = JsonDocument.Parse(body);
                if (parsed.RootElement.TryGetProperty("error", out var err) && err.ValueKind == JsonValueKind.Number)
                {
                    var code = err.GetInt32();
                    parsed.Dispose();
                    if (code == 29)
                    {
                        await Task.Delay(TimeSpan.FromSeconds(2 * (attempt + 1)), ct).ConfigureAwait(false);
                        continue;
                    }

                    throw new InvalidOperationException($"Last.fm returned error {code} for user {map.LastFmUsername}.");
                }

                doc = parsed;
            }

            if (doc is null)
            {
                throw new InvalidOperationException("Last.fm kept rate limiting the request.");
            }

            using (doc)
            {
                if (!doc.RootElement.TryGetProperty("recenttracks", out var rt))
                {
                    break;
                }

                if (rt.TryGetProperty("@attr", out var attr)
                    && attr.TryGetProperty("totalPages", out var tp)
                    && int.TryParse(tp.GetString(), out var pages))
                {
                    totalPages = pages;
                }

                if (!rt.TryGetProperty("track", out var tracks))
                {
                    break;
                }

                var items = tracks.ValueKind == JsonValueKind.Array ? tracks.EnumerateArray().ToList() : new List<JsonElement> { tracks };
                foreach (var t in items)
                {
                    // The "now playing" entry has no date; skip it.
                    if (!t.TryGetProperty("date", out var date)
                        || !date.TryGetProperty("uts", out var uts)
                        || !long.TryParse(uts.GetString(), out var ts))
                    {
                        continue;
                    }

                    var name = Str(t, "name");
                    if (string.IsNullOrWhiteSpace(name))
                    {
                        continue;
                    }

                    string? artist = null;
                    if (t.TryGetProperty("artist", out var a))
                    {
                        artist = a.ValueKind == JsonValueKind.Object ? Str(a, "#text") : a.GetString();
                    }

                    string? album = null;
                    if (t.TryGetProperty("album", out var al) && al.ValueKind == JsonValueKind.Object)
                    {
                        album = Str(al, "#text");
                    }

                    list.Add(new PlayEvent
                    {
                        TimestampUtc = DateTimeOffset.FromUnixTimeSeconds(ts).UtcDateTime,
                        Artist = artist ?? string.Empty,
                        Track = name,
                        Album = string.IsNullOrWhiteSpace(album) ? null : album,
                        RecordingMbid = Str(t, "mbid") is { Length: > 0 } m ? m : null,
                        Source = WrappedSourceMode.LastFm,
                    });
                }
            }

            if (page < totalPages)
            {
                await Task.Delay(delay, ct).ConfigureAwait(false);
            }
        }

        return list;
    }

    /// <summary>
    /// One ListenBrainz request with retries. Rate limits (429), server errors and HTML error pages are retried,
    /// waiting as long as ListenBrainz asks; a real client error (404, 400) is thrown. Null means it gave up.
    /// </summary>
    private static async Task<JsonDocument?> GetListenBrainzPageAsync(HttpClient client, string url, CancellationToken ct)
    {
        const int attempts = 6;
        for (var attempt = 1; attempt <= attempts; attempt++)
        {
            var wait = 5 * attempt;
            try
            {
                using var res = await client.GetAsync(url, ct).ConfigureAwait(false);
                var status = (int)res.StatusCode;
                var resetIn = Header(res, "X-RateLimit-Reset-In");
                var remaining = Header(res, "X-RateLimit-Remaining");

                if (status != 429 && status < 500)
                {
                    var body = await res.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
                    if (!res.IsSuccessStatusCode)
                    {
                        throw new InvalidOperationException($"ListenBrainz returned {status}.");
                    }

                    if (!body.TrimStart().StartsWith('<'))
                    {
                        var parsed = JsonDocument.Parse(body);

                        // Close to the limit: pause until the window resets instead of getting blocked.
                        if (remaining is <= 1 && resetIn is > 0)
                        {
                            await Task.Delay(TimeSpan.FromSeconds(Math.Min(resetIn.Value + 1, 60)), ct).ConfigureAwait(false);
                        }

                        return parsed;
                    }
                }

                if (resetIn is > 0)
                {
                    wait = Math.Clamp(resetIn.Value + 1, 1, 60);
                }
            }
            catch (HttpRequestException)
            {
            }
            catch (JsonException)
            {
            }

            if (attempt < attempts)
            {
                await Task.Delay(TimeSpan.FromSeconds(wait), ct).ConfigureAwait(false);
            }
        }

        return null;
    }

    private static int? Header(HttpResponseMessage res, string name)
        => res.Headers.TryGetValues(name, out var v) && int.TryParse(v.FirstOrDefault(), out var n) ? n : null;

    private static string? Str(JsonElement e, string name)
        => e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;
}
