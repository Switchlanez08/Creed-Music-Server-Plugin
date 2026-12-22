using System.Globalization;
using System.Net;
using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;

namespace Jellyfin.Plugin.CreedMusic;

/// <summary>Used by the settings page's "Verify" buttons. Administrators only.</summary>
[ApiController]
[Authorize]
[Route("CreedMusic/Verify")]
public class WrappedVerifyController : ControllerBase
{
    private const string UserAgent = "Jellyfin-CreedMusic/1.2";
    private readonly IHttpClientFactory _http;

    public WrappedVerifyController(IHttpClientFactory http) => _http = http;

    public sealed class LastFmRequest
    {
        [JsonPropertyName("apiKey")]
        public string? ApiKey { get; set; }

        [JsonPropertyName("username")]
        public string? Username { get; set; }
    }

    public sealed class ListenBrainzRequest
    {
        [JsonPropertyName("username")]
        public string? Username { get; set; }

        [JsonPropertyName("token")]
        public string? Token { get; set; }
    }

    public sealed class VerifyResult
    {
        [JsonPropertyName("ok")]
        public bool Ok { get; set; }

        [JsonPropertyName("message")]
        public string Message { get; set; } = string.Empty;
    }

    private static VerifyResult Result(bool ok, string message) => new() { Ok = ok, Message = message };

    private HttpClient CreateClient()
    {
        var client = _http.CreateClient();
        client.DefaultRequestHeaders.UserAgent.ParseAdd(UserAgent);
        return client;
    }

    private static JsonDocument? TryParseJson(string service, HttpResponseMessage res, string body, out string? error)
    {
        error = null;
        if (!res.IsSuccessStatusCode)
        {
            error = $"{service} returned HTTP {(int)res.StatusCode} ({res.ReasonPhrase}). Try again in a moment.";
            return null;
        }

        if (body.TrimStart().StartsWith('<'))
        {
            error = $"{service} returned an HTML page instead of JSON (the service may be temporarily unavailable or blocked by a proxy).";
            return null;
        }

        return JsonDocument.Parse(body);
    }

    private bool IsAdmin()
        => User.IsInRole("Administrator")
           || string.Equals(User.FindFirst("Jellyfin-IsApiKey")?.Value, "true", StringComparison.OrdinalIgnoreCase);

    [HttpPost("LastFm")]
    public async Task<IActionResult> VerifyLastFm([FromBody] LastFmRequest? req)
    {
        if (!IsAdmin())
        {
            return Forbid();
        }

        req ??= new LastFmRequest();
        var key = string.IsNullOrWhiteSpace(req.ApiKey) ? Plugin.Config.LastFmApiKey : req.ApiKey.Trim();
        if (string.IsNullOrWhiteSpace(key))
        {
            return Ok(Result(false, "Enter a Last.fm API key first."));
        }

        var user = req.Username?.Trim();
        var url = string.IsNullOrEmpty(user)
            ? $"https://ws.audioscrobbler.com/2.0/?method=chart.gettopartists&limit=1&api_key={Uri.EscapeDataString(key)}&format=json"
            : $"https://ws.audioscrobbler.com/2.0/?method=user.getinfo&user={Uri.EscapeDataString(user)}&api_key={Uri.EscapeDataString(key)}&format=json";

        var ct = HttpContext.RequestAborted;
        try
        {
            var client = CreateClient();
            using var res = await client.GetAsync(url, ct).ConfigureAwait(false);
            var body = await res.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
            using var doc = TryParseJson("Last.fm", res, body, out var parseErr);
            if (doc is null)
            {
                return Ok(Result(false, parseErr!));
            }

            var root = doc.RootElement;
            if (root.TryGetProperty("error", out var err) && err.ValueKind == JsonValueKind.Number)
            {
                var code = err.GetInt32();
                var msg = root.TryGetProperty("message", out var m) ? m.GetString() : null;
                return Ok(code switch
                {
                    10 => Result(false, "Last.fm says this API key is invalid."),
                    26 => Result(false, "This API key has been suspended by Last.fm."),
                    6 => Result(false, $"The API key works, but Last.fm has no user named '{user}'."),
                    29 => Result(false, "Last.fm is rate limiting requests. Try again in a minute."),
                    _ => Result(false, $"Last.fm error {code}: {msg}"),
                });
            }

            if (string.IsNullOrEmpty(user))
            {
                return Ok(Result(true, "The API key works."));
            }

            var plays = root.TryGetProperty("user", out var u) && u.TryGetProperty("playcount", out var pc)
                ? pc.GetString()
                : null;
            return Ok(Result(true, plays is null
                ? $"The API key works and user '{user}' exists."
                : $"The API key works. '{user}' found with {plays} scrobbles."));
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            return StatusCode(StatusCodes.Status499ClientClosedRequest);
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or JsonException)
        {
            return Ok(Result(false, "Could not reach Last.fm: " + ex.Message));
        }
    }

    [HttpPost("ListenBrainz")]
    public async Task<IActionResult> VerifyListenBrainz([FromBody] ListenBrainzRequest? req)
    {
        if (!IsAdmin())
        {
            return Forbid();
        }

        req ??= new ListenBrainzRequest();
        var user = req.Username?.Trim();
        var token = req.Token?.Trim();
        if (string.IsNullOrEmpty(user) && string.IsNullOrEmpty(token))
        {
            return Ok(Result(false, "Enter a ListenBrainz username (and a token for a private profile)."));
        }

        var ct = HttpContext.RequestAborted;
        try
        {
            var client = CreateClient();

            if (!string.IsNullOrEmpty(token))
            {
                using var request = new HttpRequestMessage(HttpMethod.Get, "https://api.listenbrainz.org/1/validate-token");
                request.Headers.TryAddWithoutValidation("Authorization", "Token " + token);
                using var tokenRes = await client.SendAsync(request, ct).ConfigureAwait(false);
                var tokenBody = await tokenRes.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
                using var tokenDoc = TryParseJson("ListenBrainz", tokenRes, tokenBody, out var tokenErr);
                if (tokenDoc is null)
                {
                    return Ok(Result(false, tokenErr!));
                }

                var valid = tokenDoc.RootElement.TryGetProperty("valid", out var v) && v.ValueKind == JsonValueKind.True;
                if (!valid)
                {
                    return Ok(Result(false, "ListenBrainz says this token is invalid."));
                }

                var tokenUser = tokenDoc.RootElement.TryGetProperty("user_name", out var un) ? un.GetString() : null;
                if (string.IsNullOrEmpty(user))
                {
                    return Ok(Result(true, $"The token is valid for ListenBrainz user '{tokenUser}'."));
                }

                if (!string.Equals(tokenUser, user, StringComparison.OrdinalIgnoreCase))
                {
                    return Ok(Result(false, $"The token is valid, but it belongs to '{tokenUser}', not '{user}'."));
                }
            }

            var countUrl = $"https://api.listenbrainz.org/1/user/{Uri.EscapeDataString(user!)}/listen-count";
            using var countRes = await client.GetAsync(countUrl, ct).ConfigureAwait(false);

            if (countRes.StatusCode == HttpStatusCode.NotFound)
            {
                return Ok(Result(false, $"ListenBrainz has no user named '{user}'."));
            }

            var countBody = await countRes.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
            using var countDoc = TryParseJson("ListenBrainz", countRes, countBody, out var countErr);
            if (countDoc is null)
            {
                return Ok(Result(false, countErr!));
            }

            var count = countDoc.RootElement.TryGetProperty("payload", out var p) && p.TryGetProperty("count", out var c)
                ? c.GetInt64().ToString("N0", CultureInfo.InvariantCulture)
                : "?";
            var tokenNote = string.IsNullOrEmpty(token) ? " (no token checked)" : " and the token is valid";
            return Ok(Result(true, $"User '{user}' found with {count} listens{tokenNote}."));
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            return StatusCode(StatusCodes.Status499ClientClosedRequest);
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or JsonException)
        {
            return Ok(Result(false, "Could not reach ListenBrainz: " + ex.Message));
        }
    }
}