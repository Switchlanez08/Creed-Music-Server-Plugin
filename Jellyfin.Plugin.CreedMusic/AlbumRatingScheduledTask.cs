using MediaBrowser.Controller.Library;
using MediaBrowser.Model.Tasks;
using Microsoft.Extensions.Logging;

namespace Jellyfin.Plugin.CreedMusic;

/// <summary>Dashboard > Scheduled Tasks > "Apply explicit rating to albums": run the roll-up on demand.</summary>
public class AlbumRatingScheduledTask : IScheduledTask
{
    private readonly ILibraryManager _library;
    private readonly ILogger<AlbumRatingScheduledTask> _log;

    public AlbumRatingScheduledTask(ILibraryManager library, ILogger<AlbumRatingScheduledTask> log)
    {
        _library = library;
        _log = log;
    }

    public string Name => "Apply explicit rating to albums";

    public string Key => "CreedMusicAlbumRating";

    public string Description => "Sets an album's Parental Rating to R when it contains an explicit track.";

    public string Category => "Creed Music Server Plugin";

    public IEnumerable<TaskTriggerInfo> GetDefaultTriggers() => Array.Empty<TaskTriggerInfo>();

    public Task ExecuteAsync(IProgress<double> progress, CancellationToken cancellationToken)
        => AlbumRollUp.RunAsync(_library, _log, progress, cancellationToken);
}
