using System.Collections.Concurrent;
using System.Diagnostics;
using System.IO.Compression;
using MediaBrowser.Common.Configuration;
using MediaBrowser.Controller.Entities.Audio;
using MediaBrowser.Controller.Library;
using MediaBrowser.Controller.MediaEncoding;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace Jellyfin.Plugin.CreedMusic;

/// <summary>
/// GET/HEAD /MotionCover/{itemId}: serves animated cover art.
/// GET /MotionCover/{itemId}/frames: serves a cached 30fps 720p JPEG frame bundle for fast mobile rendering.
/// Artists: folder.mp4 in the artist folder, or in &lt;library root&gt;/&lt;ArtistName&gt;/.
/// Albums and tracks: cover.mp4 in the album folder.
/// </summary>
[ApiController]
[AllowAnonymous]
[Route("MotionCover")]
public class MotionCoverController : ControllerBase
{
    private static readonly ConcurrentDictionary<string, SemaphoreSlim> _locks = new();

    private readonly ILibraryManager _libraryManager;
    private readonly IMediaEncoder _mediaEncoder;
    private readonly IApplicationPaths _appPaths;

    public MotionCoverController(
        ILibraryManager libraryManager,
        IMediaEncoder mediaEncoder,
        IApplicationPaths appPaths)
    {
        _libraryManager = libraryManager;
        _mediaEncoder = mediaEncoder;
        _appPaths = appPaths;
    }

    private string? ResolveMotionCoverPath(Guid itemId)
    {
        var item = _libraryManager.GetItemById(itemId);
        if (item == null)
        {
            return null;
        }

        if (item is MusicArtist artist)
        {
            // 1. Check Jellyfin's artist metadata folder
            if (!string.IsNullOrEmpty(artist.Path) && Directory.Exists(artist.Path))
            {
                var metaMp4 = Path.Combine(artist.Path, "folder.mp4");
                if (System.IO.File.Exists(metaMp4))
                {
                    return metaMp4;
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
                    return artistMp4;
                }
            }

            return null;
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
                return coverMp4;
            }
        }

        return null;
    }

    [HttpGet("{itemId}")]
    [HttpHead("{itemId}")]
    public IActionResult GetMotionCover([FromRoute] Guid itemId)
    {
        try
        {
            var mp4Path = ResolveMotionCoverPath(itemId);
            if (string.IsNullOrEmpty(mp4Path))
            {
                return NotFound("No motion cover found");
            }

            return PhysicalFile(mp4Path, "video/mp4", enableRangeProcessing: true);
        }
        catch
        {
            return StatusCode(500);
        }
    }

    [HttpGet("{itemId}/frames")]
    public async Task<IActionResult> GetMotionCoverFrames([FromRoute] Guid itemId, CancellationToken cancellationToken)
    {
        try
        {
            var mp4Path = ResolveMotionCoverPath(itemId);
            if (string.IsNullOrEmpty(mp4Path))
            {
                return NotFound("No motion cover found");
            }

            var ffmpegPath = _mediaEncoder.EncoderPath;
            if (string.IsNullOrEmpty(ffmpegPath))
            {
                return StatusCode(500, "FFmpeg not available");
            }

            var cacheDir = Path.Combine(_appPaths.CachePath, "creed_motion_frames");
            Directory.CreateDirectory(cacheDir);

            // Include source last-write ticks so replacing folder.mp4/cover.mp4 automatically refreshes the cache
            var stamp = System.IO.File.GetLastWriteTimeUtc(mp4Path).Ticks;
            var cacheKey = $"{itemId:N}_{stamp}";
            var zipPath = Path.Combine(cacheDir, $"{cacheKey}_30fps_720.zip");

            if (!System.IO.File.Exists(zipPath))
            {
                var gate = _locks.GetOrAdd(cacheKey, _ => new SemaphoreSlim(1, 1));
                await gate.WaitAsync(cancellationToken).ConfigureAwait(false);
                try
                {
                    if (!System.IO.File.Exists(zipPath))
                    {
                        var tempDir = Path.Combine(cacheDir, $"tmp_{cacheKey}_{Guid.NewGuid():N}");
                        Directory.CreateDirectory(tempDir);
                        try
                        {
                            var args = $"-y -t 5 -i \"{mp4Path}\" -vf \"fps=30,scale=720:720:force_original_aspect_ratio=increase,crop=720:720\" -q:v 2 \"{tempDir}{Path.DirectorySeparatorChar}frame_%03d.jpg\"";
                            var psi = new ProcessStartInfo
                            {
                                FileName = ffmpegPath,
                                Arguments = args,
                                UseShellExecute = false,
                                CreateNoWindow = true
                            };

                            using var proc = Process.Start(psi);
                            if (proc != null)
                            {
                                await proc.WaitForExitAsync(cancellationToken).ConfigureAwait(false);
                            }

                            var frames = Directory.GetFiles(tempDir, "frame_*.jpg");
                            if (frames.Length == 0)
                            {
                                return NotFound("Failed to extract frames");
                            }

                            var tempZip = zipPath + ".tmp";
                            if (System.IO.File.Exists(tempZip))
                            {
                                System.IO.File.Delete(tempZip);
                            }

                            ZipFile.CreateFromDirectory(tempDir, tempZip, CompressionLevel.NoCompression, includeBaseDirectory: false);
                            System.IO.File.Move(tempZip, zipPath, overwrite: true);
                        }
                        finally
                        {
                            if (Directory.Exists(tempDir))
                            {
                                Directory.Delete(tempDir, recursive: true);
                            }
                        }
                    }
                }
                finally
                {
                    gate.Release();
                }
            }

            return PhysicalFile(zipPath, "application/zip");
        }
        catch (OperationCanceledException)
        {
            return StatusCode(499);
        }
        catch
        {
            return StatusCode(500);
        }
    }
}
