using MediaBrowser.Controller.Entities.Audio;
using MediaBrowser.Controller.Library;
using MediaBrowser.Controller.Providers;
using MediaBrowser.Model.Entities;

namespace Jellyfin.Plugin.CreedMusic;

/// <summary>
/// Copies the Mood tag(s) from a song's file metadata into Jellyfin tags named "Mood:Relax", "Mood:Happy", ...
/// Only tags starting with the mood prefix are ever added or removed.
/// </summary>
public static class MoodTagging
{
    public static string Prefix
    {
        get
        {
            var p = Plugin.Config.MoodTagPrefix;
            return string.IsNullOrWhiteSpace(p) ? "Mood:" : p.Trim();
        }
    }

    /// <summary>Reads the file's mood and updates item.Tags. Returns true if the tags changed.</summary>
    public static bool Apply(Audio item)
    {
        var config = Plugin.Config;
        if (!config.TagMoods)
        {
            return false;
        }

        if (item.LockedFields.Contains(MetadataField.Tags))
        {
            return false;
        }

        var path = item.Path;
        if (string.IsNullOrEmpty(path) || !File.Exists(path))
        {
            return false;
        }

        var moods = MoodReader.Read(path);
        if (moods is null)
        {
            return false;
        }

        var prefix = Prefix;
        var existing = item.Tags ?? Array.Empty<string>();
        var wanted = moods.Select(m => prefix + m).ToList();

        List<string> updated;
        if (config.MoodRemoveStale)
        {
            updated = existing.Where(t => !t.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)).ToList();
        }
        else
        {
            updated = existing.ToList();
        }

        foreach (var tag in wanted)
        {
            if (!updated.Contains(tag, StringComparer.OrdinalIgnoreCase))
            {
                updated.Add(tag);
            }
        }

        if (new HashSet<string>(updated, StringComparer.Ordinal).SetEquals(existing))
        {
            return false;
        }

        item.Tags = updated.ToArray();
        return true;
    }
}

/// <summary>Runs on every audio refresh/scan and tags the track with its moods.</summary>
public class MoodTagger : ICustomMetadataProvider<Audio>, IForcedProvider
{
    public string Name => "Mood tags";

    public Task<ItemUpdateType> FetchAsync(Audio item, MetadataRefreshOptions options, CancellationToken cancellationToken)
    {
        return Task.FromResult(MoodTagging.Apply(item) ? ItemUpdateType.MetadataEdit : ItemUpdateType.None);
    }
}
