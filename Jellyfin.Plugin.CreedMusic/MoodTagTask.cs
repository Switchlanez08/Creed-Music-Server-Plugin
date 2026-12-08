using Jellyfin.Data.Enums;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Entities.Audio;
using MediaBrowser.Controller.Library;
using MediaBrowser.Model.Tasks;
using Microsoft.Extensions.Logging;

namespace Jellyfin.Plugin.CreedMusic;

/// <summary>
/// Dashboard > Scheduled Tasks > "Tag moods from file metadata". Tags every track already in the library
/// without needing a metadata refresh.
/// </summary>
public class MoodTagTask : IScheduledTask
{
    private readonly ILibraryManager _library;
    private readonly ILogger<MoodTagTask> _log;

    public MoodTagTask(ILibraryManager library, ILogger<MoodTagTask> log)
    {
        _library = library;
        _log = log;
    }

    public string Name => "Tag moods from file metadata";

    public string Key => "CreedMusicMoodTags";

    public string Description => "Reads the Mood tag from each song file and adds Mood:<value> tags (e.g. Mood:Relax).";

    public string Category => "Creed Music Server Plugin";

    public IEnumerable<TaskTriggerInfo> GetDefaultTriggers() => Array.Empty<TaskTriggerInfo>();

    public async Task ExecuteAsync(IProgress<double> progress, CancellationToken cancellationToken)
    {
        if (!Plugin.Config.TagMoods)
        {
            _log.LogInformation("Creed Music: mood tagging is turned off in settings, skipping.");
            return;
        }

        var tracks = _library.GetItemList(new InternalItemsQuery
        {
            IncludeItemTypes = new[] { BaseItemKind.Audio },
            Recursive = true,
        }).OfType<Audio>().ToList();

        _log.LogInformation("Creed Music: mood task started for {Count} tracks", tracks.Count);

        var changed = 0;
        for (var i = 0; i < tracks.Count; i++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var track = tracks[i];

            try
            {
                if (MoodTagging.Apply(track))
                {
                    await track.UpdateToRepositoryAsync(ItemUpdateType.MetadataEdit, cancellationToken).ConfigureAwait(false);
                    changed++;
                }
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (Exception ex)
            {
                _log.LogWarning(ex, "Creed Music: mood tagging failed for {Track}", track.Name);
            }

            progress.Report((i + 1) * 100.0 / tracks.Count);
        }

        _log.LogInformation("Creed Music: mood task finished, {Changed} tracks updated", changed);
    }
}
