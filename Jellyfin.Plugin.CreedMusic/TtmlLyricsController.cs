using System.Net.Mime;
using MediaBrowser.Controller.Library;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;

namespace Jellyfin.Plugin.CreedMusic;

/// <summary>
/// GET /TtmlLyrics/{itemId}: returns the .ttml file that sits next to the audio file (same name, .ttml extension).
/// </summary>
[ApiController]
[AllowAnonymous]
[Route("TtmlLyrics")]
public class TtmlLyricsController : ControllerBase
{
    private readonly ILibraryManager _libraryManager;

    public TtmlLyricsController(ILibraryManager libraryManager)
    {
        _libraryManager = libraryManager;
    }

    [HttpGet("{itemId}")]
    [ProducesResponseType(StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    public async Task<IActionResult> GetTtmlLyrics([FromRoute] Guid itemId)
    {
        var item = _libraryManager.GetItemById(itemId);
        if (item == null || string.IsNullOrEmpty(item.Path))
        {
            return NotFound();
        }

        var ttmlPath = Path.ChangeExtension(item.Path, ".ttml");
        if (!System.IO.File.Exists(ttmlPath))
        {
            return NotFound();
        }

        var content = await System.IO.File.ReadAllTextAsync(ttmlPath, HttpContext.RequestAborted).ConfigureAwait(false);
        return Content(content, MediaTypeNames.Text.Xml);
    }
}
