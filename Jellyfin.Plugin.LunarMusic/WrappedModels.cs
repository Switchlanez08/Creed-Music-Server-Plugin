using System.Text.Json.Serialization;

namespace Jellyfin.Plugin.LunarMusic;

/// <summary>One normalised listen from any source. Plays &gt; 1 only for aggregated Jellyfin user data.</summary>
public sealed class PlayEvent
{
    public DateTime TimestampUtc { get; set; }

    public string Artist { get; set; } = string.Empty;

    public string Track { get; set; } = string.Empty;

    public string? Album { get; set; }

    public string? RecordingMbid { get; set; }

    public Guid? ItemId { get; set; }

    public double? Seconds { get; set; }

    public string? Client { get; set; }

    public WrappedSourceMode Source { get; set; }

    public int Plays { get; set; } = 1;
}

public enum WrappedPeriod
{
    Year,
    Month,
    AllTime
}

public sealed class WrappedResponse
{
    /// <summary>True when a source failed or stopped early. Such results are not cached.</summary>
    [JsonIgnore]
    public bool Incomplete { get; set; }

    [JsonPropertyName("period")]
    public string Period { get; set; } = string.Empty;

    [JsonPropertyName("month")]
    public int? Month { get; set; }

    [JsonPropertyName("from")]
    public DateTime From { get; set; }

    [JsonPropertyName("to")]
    public DateTime To { get; set; }

    [JsonPropertyName("year")]
    public int Year { get; set; }

    [JsonPropertyName("sourceUsed")]
    public string SourceUsed { get; set; } = string.Empty;

    [JsonPropertyName("activeSources")]
    public List<string> ActiveSources { get; set; } = new();

    [JsonPropertyName("warnings")]
    public List<string> Warnings { get; set; } = new();

    [JsonPropertyName("generatedAt")]
    public DateTime GeneratedAt { get; set; }

    [JsonPropertyName("totalMinutes")]
    public double TotalMinutes { get; set; }

    [JsonPropertyName("totalPlays")]
    public int TotalPlays { get; set; }

    [JsonPropertyName("uniqueSongs")]
    public int UniqueSongs { get; set; }

    [JsonPropertyName("uniqueArtists")]
    public int UniqueArtists { get; set; }

    [JsonPropertyName("uniqueAlbums")]
    public int UniqueAlbums { get; set; }

    [JsonPropertyName("topSongs")]
    public List<WrappedSong> TopSongs { get; set; } = new();

    [JsonPropertyName("topArtists")]
    public List<WrappedArtist> TopArtists { get; set; } = new();

    [JsonPropertyName("topAlbums")]
    public List<WrappedAlbum> TopAlbums { get; set; } = new();

    /// <summary>Every track of each top album with its play count (0 if unplayed), keyed by album itemId.</summary>
    [JsonPropertyName("albumTracks")]
    public Dictionary<string, List<WrappedAlbumTrack>> AlbumTracks { get; set; } = new();

    [JsonPropertyName("topMoods")]
    public List<WrappedShare> TopMoods { get; set; } = new();

    [JsonPropertyName("topGenres")]
    public List<WrappedShare> TopGenres { get; set; } = new();

    [JsonPropertyName("habits")]
    public WrappedHabits Habits { get; set; } = new();
}

public sealed class WrappedSong
{
    [JsonPropertyName("itemId")]
    public string? ItemId { get; set; }

    [JsonPropertyName("name")]
    public string Name { get; set; } = string.Empty;

    [JsonPropertyName("artistName")]
    public string ArtistName { get; set; } = string.Empty;

    [JsonPropertyName("albumId")]
    public string? AlbumId { get; set; }

    [JsonPropertyName("albumName")]
    public string? AlbumName { get; set; }

    [JsonPropertyName("playCount")]
    public int PlayCount { get; set; }

    [JsonPropertyName("minutes")]
    public double Minutes { get; set; }

    [JsonPropertyName("hasPrimaryImage")]
    public bool HasPrimaryImage { get; set; }
}

public sealed class WrappedArtist
{
    [JsonPropertyName("itemId")]
    public string? ItemId { get; set; }

    [JsonPropertyName("name")]
    public string Name { get; set; } = string.Empty;

    [JsonPropertyName("playCount")]
    public int PlayCount { get; set; }

    [JsonPropertyName("minutes")]
    public double Minutes { get; set; }

    [JsonPropertyName("hasPrimaryImage")]
    public bool HasPrimaryImage { get; set; }
}

public sealed class WrappedAlbumTrack
{
    [JsonPropertyName("itemId")]
    public string ItemId { get; set; } = string.Empty;

    [JsonPropertyName("name")]
    public string Name { get; set; } = string.Empty;

    [JsonPropertyName("artistName")]
    public string ArtistName { get; set; } = string.Empty;

    [JsonPropertyName("discNumber")]
    public int? DiscNumber { get; set; }

    [JsonPropertyName("trackNumber")]
    public int? TrackNumber { get; set; }

    [JsonPropertyName("playCount")]
    public int PlayCount { get; set; }

    [JsonPropertyName("minutes")]
    public double Minutes { get; set; }
}

public sealed class WrappedAlbum
{
    [JsonPropertyName("rank")]
    public int Rank { get; set; }

    [JsonPropertyName("trackCount")]
    public int TrackCount { get; set; }

    [JsonPropertyName("tracksPlayed")]
    public int TracksPlayed { get; set; }

    [JsonPropertyName("itemId")]
    public string? ItemId { get; set; }

    [JsonPropertyName("name")]
    public string Name { get; set; } = string.Empty;

    [JsonPropertyName("artistName")]
    public string ArtistName { get; set; } = string.Empty;

    [JsonPropertyName("playCount")]
    public int PlayCount { get; set; }

    [JsonPropertyName("minutes")]
    public double Minutes { get; set; }

    [JsonPropertyName("hasPrimaryImage")]
    public bool HasPrimaryImage { get; set; }
}

public sealed class WrappedShare
{
    [JsonPropertyName("name")]
    public string Name { get; set; } = string.Empty;

    [JsonPropertyName("playCount")]
    public int PlayCount { get; set; }

    [JsonPropertyName("minutes")]
    public double Minutes { get; set; }

    [JsonPropertyName("percentage")]
    public double Percentage { get; set; }
}

public sealed class WrappedHabits
{
    [JsonPropertyName("monthlyMinutes")]
    public double[] MonthlyMinutes { get; set; } = new double[12];

    [JsonPropertyName("peakHour")]
    public int PeakHour { get; set; }

    [JsonPropertyName("peakDayOfWeek")]
    public string PeakDayOfWeek { get; set; } = string.Empty;

    [JsonPropertyName("topMonth")]
    public string TopMonth { get; set; } = string.Empty;

    [JsonPropertyName("longestStreakDays")]
    public int LongestStreakDays { get; set; }

    [JsonPropertyName("topClient")]
    public string? TopClient { get; set; }

    /// <summary>Minutes per day of the month (Month period only).</summary>
    [JsonPropertyName("dailyMinutes")]
    public double[]? DailyMinutes { get; set; }

    /// <summary>Minutes per calendar year, e.g. {"2024": 5120.5} (AllTime period only).</summary>
    [JsonPropertyName("yearlyMinutes")]
    public Dictionary<string, double>? YearlyMinutes { get; set; }
}
