using System.Net.Mime;
using System.Security.Claims;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;

namespace Jellyfin.Plugin.LunarMusic;

/// <summary>
/// GET /LunarMusic/Wrapped/{userId}?period=year|month|all&amp;year=2026&amp;month=12&amp;source=Combined&amp;limit=50&amp;wait=300&amp;refresh=false
/// GET /LunarMusic/Wrapped/{userId}/Album/{albumId}?period=...  (every track of one top album with its play count)
/// Users can read their own Wrapped; administrators and API keys can read anyone's.
/// </summary>
[ApiController]
[Authorize]
[Route("LunarMusic/Wrapped")]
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
        [FromQuery] int? limit,
        [FromQuery] int? wait,
        [FromQuery] bool refresh = false)
    {
        var problem = Validate(userId, year, period, month, source, out var p, out var y, out var m, out var mode);
        if (problem is not null)
        {
            return problem;
        }

        // Only administrators may force a rebuild; everyone else gets the cache.
        var forceRefresh = refresh && (User.IsInRole("Administrator") || IsApiKey());

        try
        {
            var fetch = await _wrapped
                .GetAsync(userId, p, y, m, mode, forceRefresh, wait ?? 300, HttpContext.RequestAborted)
                .ConfigureAwait(false);

            if (fetch.Json is null)
            {
                return Building(fetch);
            }

            var json = fetch.Json;

            // The cache holds up to 100 songs, artists and albums; trim to what was asked for
            // (default: 10 songs, 10 artists, 5 albums; limit=N applies to all three, max 100).
            var node = JsonNode.Parse(json)?.AsObject();
            if (node is not null)
            {
                var n = limit.HasValue ? Math.Clamp(limit.Value, 1, 100) : (int?)null;
                Trim(node, "topSongs", n ?? 10);
                Trim(node, "topArtists", n ?? 10);
                Trim(node, "topAlbums", n ?? 5);

                // The per-album track lists are served by the Album endpoint, not here.
                node.Remove("albumTracks");
                json = node.ToJsonString();
            }

            return Content(json, MediaTypeNames.Application.Json);
        }
        catch (OperationCanceledException)
        {
            return StatusCode(StatusCodes.Status499ClientClosedRequest);
        }
    }

    /// <summary>All the tracks of one album (from the period's top 100 albums) with how often each was played.</summary>
    [HttpGet("{userId}/Album/{albumId}")]
    [ProducesResponseType(StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    public async Task<IActionResult> GetAlbum(
        [FromRoute] Guid userId,
        [FromRoute] Guid albumId,
        [FromQuery] int? year,
        [FromQuery] string? period,
        [FromQuery] int? month,
        [FromQuery] string? source,
        [FromQuery] int? wait)
    {
        var problem = Validate(userId, year, period, month, source, out var p, out var y, out var m, out var mode);
        if (problem is not null)
        {
            return problem;
        }

        try
        {
            var fetch = await _wrapped
                .GetAsync(userId, p, y, m, mode, false, wait ?? 300, HttpContext.RequestAborted)
                .ConfigureAwait(false);

            if (fetch.Json is null)
            {
                return Building(fetch);
            }

            var root = JsonNode.Parse(fetch.Json)?.AsObject();
            var key = albumId.ToString("N");
            var tracks = (root?["albumTracks"] as JsonObject)?[key] as JsonArray;
            var album = (root?["topAlbums"] as JsonArray)?
                .OfType<JsonObject>()
                .FirstOrDefault(a => string.Equals((string?)a["itemId"], key, StringComparison.OrdinalIgnoreCase));

            if (root is null || tracks is null || album is null)
            {
                return NotFound("That album is not among the top 100 albums for this period.");
            }

            var result = new JsonObject
            {
                ["period"] = root["period"]?.DeepClone(),
                ["year"] = root["year"]?.DeepClone(),
                ["month"] = root["month"]?.DeepClone(),
                ["sourceUsed"] = root["sourceUsed"]?.DeepClone(),
                ["album"] = album.DeepClone(),
                ["tracks"] = tracks.DeepClone(),
            };

            return Content(result.ToJsonString(), MediaTypeNames.Application.Json);
        }
        catch (OperationCanceledException)
        {
            return StatusCode(StatusCodes.Status499ClientClosedRequest);
        }
    }

    /// <summary>Checks access and parses the shared query parameters. Returns an error result, or null when fine.</summary>
    private IActionResult? Validate(
        Guid userId,
        int? year,
        string? period,
        int? month,
        string? source,
        out WrappedPeriod p,
        out int y,
        out int m,
        out WrappedSourceMode mode)
    {
        p = WrappedPeriod.Year;
        y = 0;
        m = 0;
        mode = WrappedSourceMode.Combined;

        if (!CanView(userId))
        {
            return Forbid();
        }

        if (!_wrapped.UserExists(userId))
        {
            return NotFound("User not found");
        }

        var now = DateTime.UtcNow;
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

        y = year ?? now.Year;
        if (y < 2000 || y > now.Year + 1)
        {
            return BadRequest("year is out of range");
        }

        m = month ?? now.Month;
        if (m < 1 || m > 12)
        {
            return BadRequest("month must be 1-12");
        }

        mode = _wrapped.DefaultSource(userId);
        if (!string.IsNullOrWhiteSpace(source) && !Enum.TryParse(source, true, out mode))
        {
            return BadRequest("source must be Combined, PlaybackReporting, ListenBrainz, LastFm or JellyfinUserData");
        }

        return null;
    }

    // Still being built (a long all-time history). It keeps running on the server; ask again shortly.
    private IActionResult Building(WrappedService.WrappedFetch fetch)
    {
        Response.Headers["Retry-After"] = "5";
        return new ContentResult
        {
            StatusCode = StatusCodes.Status202Accepted,
            ContentType = MediaTypeNames.Application.Json,
            Content = JsonSerializer.Serialize(
                new
                {
                    status = "building",
                    message = "Wrapped is still being calculated. Ask again in a few seconds.",
                    elapsedSeconds = fetch.ElapsedSeconds,
                    retryAfterSeconds = 5,
                },
                new JsonSerializerOptions(JsonSerializerDefaults.Web)),
        };
    }

    private static void Trim(JsonObject node, string name, int keep)
    {
        if (node[name] is JsonArray arr)
        {
            while (arr.Count > keep)
            {
                arr.RemoveAt(arr.Count - 1);
            }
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
