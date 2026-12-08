using TagLib;

namespace Jellyfin.Plugin.CreedMusic;

public static class MoodReader
{
    private static readonly char[] Separators = { ';', '/', ',', '\0' };

    // Names the mood is commonly stored under (Picard / Mp3tag / iTunes-style freeform fields).
    private static readonly string[] FieldNames = { "MOOD", "Mood", "mood" };

    /// <summary>
    /// Reads the Mood tag(s) from an audio file. Returns null if the file cannot be read (leave tags alone),
    /// or an empty list if the file has no mood. Supports M4A/MP4, MP3 (TMOO and TXXX:MOOD), FLAC/Ogg/Opus
    /// (MOOD comment) and APE-tagged files.
    /// </summary>
    public static List<string>? Read(string path)
    {
        try
        {
            using var file = TagLib.File.Create(path);
            var raw = new List<string>();

            // M4A / MP4: freeform atom ----:com.apple.iTunes:MOOD
            if (file.GetTag(TagTypes.Apple, false) is TagLib.Mpeg4.AppleTag apple)
            {
                foreach (var name in FieldNames)
                {
                    var value = apple.GetDashBox("com.apple.iTunes", name);
                    if (!string.IsNullOrWhiteSpace(value))
                    {
                        raw.Add(value);
                        break;
                    }
                }
            }

            // MP3 (ID3v2): official TMOO frame (v2.4), or a TXXX frame described as MOOD.
            if (file.GetTag(TagTypes.Id3v2, false) is TagLib.Id3v2.Tag id3)
            {
                var tmoo = id3.GetTextAsString((ByteVector)"TMOO");
                if (!string.IsNullOrWhiteSpace(tmoo))
                {
                    raw.Add(tmoo);
                }

                foreach (var frame in id3.GetFrames<TagLib.Id3v2.UserTextInformationFrame>((ByteVector)"TXXX"))
                {
                    if (string.Equals(frame.Description?.Trim(), "MOOD", StringComparison.OrdinalIgnoreCase))
                    {
                        raw.AddRange(frame.Text ?? Array.Empty<string>());
                    }
                }
            }

            // FLAC / Ogg Vorbis / Opus: MOOD comment (can repeat)
            if (file.GetTag(TagTypes.Xiph, false) is TagLib.Ogg.XiphComment xiph)
            {
                var values = xiph.GetField("MOOD");
                if (values is not null)
                {
                    raw.AddRange(values);
                }
            }

            // APEv2 (e.g. APE, WavPack, MPC, or MP3 with APE tags)
            if (file.GetTag(TagTypes.Ape, false) is TagLib.Ape.Tag ape)
            {
                var item = ape.GetItem("Mood");
                if (item is not null)
                {
                    raw.AddRange(item.ToStringArray());
                }
            }

            return raw
                .SelectMany(v => v.Split(Separators, StringSplitOptions.RemoveEmptyEntries))
                .Select(v => v.Trim())
                .Where(v => v.Length > 0)
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToList();
        }
        catch (Exception)
        {
            // Unreadable or unsupported file: leave tags alone.
            return null;
        }
    }
}
