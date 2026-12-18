using System.Net.Mime;
using System.Security.Claims;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;

namespace Jellyfin.Plugin.CreedMusic;

/// <summary>
/// GET /CreedMusic/Wrapped/{userId}?period=year|month|all&amp;year=2026&amp;month=12&amp;source=Combined&amp;refresh=false
/// Users can read their own Wrapped; administrators and API keys can read anyone's.
/// </summary>
[ApiController]
[Authorize]
[Route("CreedMusic/Wrapped")]
public class WrappedController : ControllerBase
{
    private readonly WrappedService _wrapped;

    public WrappedController(WrappedService wrapped)
    {
        _wrapped = wrapped;
    }

    [HttpGet("{userId}")]
    [ProducesResponseType(StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status400BadRequest)]
    [ProducesResponseType(StatusCodes.Status403Forbidden)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    public async Task<IActionResult> GetWrapped(
        [FromRoute] Guid userId,
        [FromQuery] int? year,
        [FromQuery] string? period,
        [FromQuery] int? month,
        [FromQuery] string? source,
        [FromQuery] bool refresh = false)
    {
        if (!CanView(userId))
        {
            return Forbid();
        }

        if (!_wrapped.UserExists(userId))
        {
            return NotFound("User not found");
        }

        var now = DateTime.UtcNow;
        var p = WrappedPeriod.Year;
        if (!string.IsNullOrWhiteSpace(period))
        {
            switch (period.Trim().ToLowerInvariant().Replace("-", string.Empty).Replace("_", string.Empty))
            {
                case "year":
                case "yearly":
                    p = WrappedPeriod.Year;
                    break;
                case "month":
                case "monthly":
                    p = WrappedPeriod.Month;
                    break;
                case "all":
                case "alltime":
                    p = WrappedPeriod.AllTime;
                    break;
                default:
                    return BadRequest("period must be year, month or all");
            }
        }

        var y = year ?? now.Year;
        if (y < 2000 || y > now.Year + 1)
        {
            return BadRequest("year is out of range");
        }

        var m = month ?? now.Month;
        if (m < 1 || m > 12)
        {
            return BadRequest("month must be 1-12");
        }

        var mode = Plugin.Config.WrappedDefaultSource;
        if (!string.IsNullOrWhiteSpace(source) && !Enum.TryParse(source, true, out mode))
        {
            return BadRequest("source must be Combined, PlaybackReporting, ListenBrainz, LastFm or JellyfinUserData");
        }

        // Only administrators may force a rebuild; everyone else gets the cache.
        var forceRefresh = refresh && (User.IsInRole("Administrator") || IsApiKey());

        try
        {
            var json = await _wrapped.GetJsonAsync(userId, p, y, m, mode, forceRefresh, HttpContext.RequestAborted).ConfigureAwait(false);
            return Content(json, MediaTypeNames.Application.Json);
        }
        catch (OperationCanceledException)
        {
            return StatusCode(StatusCodes.Status499ClientClosedRequest);
        }
    }

    private bool IsApiKey()
        => string.Equals(User.FindFirst("Jellyfin-IsApiKey")?.Value, "true", StringComparison.OrdinalIgnoreCase);

    private bool CanView(Guid target)
    {
        if (User.IsInRole("Administrator") || IsApiKey())
        {
            return true;
        }

        var claim = User.FindFirst("Jellyfin-UserId")?.Value ?? User.FindFirst(ClaimTypes.NameIdentifier)?.Value;
        return Guid.TryParse(claim, out var me) && me == target;
    }
}
