using TagLib;

namespace Jellyfin.Plugin.CreedMusic;

public enum Advisory
{
    None,
    Explicit,
    Clean,
}

public static class AdvisoryReader
{
    /// <summary>
    /// Reads the iTunes advisory value from a file. Returns null if the file has no tag
    /// or cannot be read; Advisory.None means the tag exists and says "not rated".
    /// </summary>
    public static Advisory? Read(string path)
    {
        try
        {
            using var file = TagLib.File.Create(path);

            // M4A / MP4: 'rtng' atom, one byte. 0 = none, 1 or 4 = explicit, 2 = clean.
            if (file.GetTag(TagTypes.Apple, false) is TagLib.Mpeg4.AppleTag apple)
            {
                var box = apple.DataBoxes((ByteVector)"rtng").FirstOrDefault();
                if (box is not null && box.Data.Count > 0)
                {
                    return box.Data[0] switch
                    {
                        1 or 4 => Advisory.Explicit,
                        2 => Advisory.Clean,
                        _ => Advisory.None,
                    };
                }
            }

            // MP3 (ID3v2): TXXX frame described as ITUNESADVISORY, same 0/1/2/4 values as text.
            if (file.GetTag(TagTypes.Id3v2, false) is TagLib.Id3v2.Tag id3)
            {
                var frame = TagLib.Id3v2.UserTextInformationFrame.Get(id3, "ITUNESADVISORY", false);
                var text = frame?.Text?.FirstOrDefault()?.Trim();
                if (!string.IsNullOrEmpty(text))
                {
                    return text switch
                    {
                        "1" or "4" => Advisory.Explicit,
                        "2" => Advisory.Clean,
                        _ => Advisory.None,
                    };
                }
            }

            return null;
        }
        catch (Exception)
        {
            // Unreadable or unsupported file: leave metadata alone.
            return null;
        }
    }
}
