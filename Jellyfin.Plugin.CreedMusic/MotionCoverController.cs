using MediaBrowser.Controller.Entities.Audio;
using MediaBrowser.Controller.Library;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace Jellyfin.Plugin.CreedMusic;

/// <summary>
/// GET/HEAD /MotionCover/{itemId}: serves animated cover art.
/// Artists: folder.mp4 in the artist folder, or in &lt;library root&gt;/&lt;ArtistName&gt;/.
/// Albums and tracks: cover.mp4 in the album folder.
/// </summary>
[ApiController]
[AllowAnonymous]
[Route("MotionCover")]
public class MotionCoverController : ControllerBase
{
    private readonly ILibraryManager _libraryManager;

    public MotionCoverController(ILibraryManager libraryManager)
    {
        _libraryManager = libraryManager;
    }

    [HttpGet("{itemId}")]
    [HttpHead("{itemId}")]
    public IActionResult GetMotionCover([FromRoute] Guid itemId)
    {
        try
        {
            var item = _libraryManager.GetItemById(itemId);
            if (item == null)
            {
                return NotFound("Item not found");
            }

            if (item is MusicArtist artist)
            {
                // 1. Check Jellyfin's artist metadata folder
                if (!string.IsNullOrEmpty(artist.Path) && Directory.Exists(artist.Path))
                {
                    var metaMp4 = Path.Combine(artist.Path, "folder.mp4");
                    if (System.IO.File.Exists(metaMp4))
                    {
                        return PhysicalFile(metaMp4, "video/mp4", enableRangeProcessing: true);
                    }
                }

                // 2. Check music library root folders for <ArtistName>\folder.mp4
                foreach (var root in _libraryManager.RootFolder.Children)
                {
                    if (string.IsNullOrEmpty(root.Path) || !Directory.Exists(root.Path))
                    {
                        continue;
                    }

                    // Artist names are untrusted text; never let one escape the library folder.
                    if (string.IsNullOrWhiteSpace(artist.Name) || artist.Name != Path.GetFileName(artist.Name) || artist.Name is "." or "..")
                    {
                        break;
                    }

                    var candidateDir = Path.Combine(root.Path, artist.Name);
                    var artistMp4 = Path.Combine(candidateDir, "folder.mp4");
                    if (System.IO.File.Exists(artistMp4))
                    {
                        return PhysicalFile(artistMp4, "video/mp4", enableRangeProcessing: true);
                    }
                }

                return NotFound($"No folder.mp4 found for artist {artist.Name}");
            }

            // Album or Audio track -> look for cover.mp4 in the album folder
            string? folder = null;
            if (!string.IsNullOrEmpty(item.Path))
            {
                folder = Directory.Exists(item.Path) ? item.Path : Path.GetDirectoryName(item.Path);
            }

            if (!string.IsNullOrEmpty(folder) && Directory.Exists(folder))
            {
                var coverMp4 = Path.Combine(folder, "cover.mp4");
                if (System.IO.File.Exists(coverMp4))
                {
                    return PhysicalFile(coverMp4, "video/mp4", enableRangeProcessing: true);
                }
            }

            return NotFound($"No cover.mp4 found in {folder ?? "null"}");
        }
        catch (Exception ex)
        {
            _ = ex;
            return StatusCode(500);
        }
    }
}
