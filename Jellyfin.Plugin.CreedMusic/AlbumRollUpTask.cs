using MediaBrowser.Controller.Library;
using Microsoft.Extensions.Logging;

namespace Jellyfin.Plugin.CreedMusic;

/// <summary>Runs the album roll-up after every library scan.</summary>
public class AlbumRollUpTask : ILibraryPostScanTask
{
    private readonly ILibraryManager _libraryManager;
    private readonly ILogger<AlbumRollUpTask> _log;

    public AlbumRollUpTask(ILibraryManager libraryManager, ILogger<AlbumRollUpTask> log)
    {
        _libraryManager = libraryManager;
        _log = log;
    }

    public Task Run(IProgress<double> progress, CancellationToken cancellationToken)
        => AlbumRollUp.RunAsync(_libraryManager, _log, progress, cancellationToken);
}
