![Creed Music Server Plugin](Plugin-Banner.jpg)

# Creed Music Server Plugin

A Jellyfin server plugin for the Creed Music Android app. It enriches your music library with Apple Music metadata, explicit ratings, popularity and mood tags, TTML lyrics, animated covers, and a yearly/monthly/all-time **Wrapped** listening summary.

Targets Jellyfin 12.x (net10.0, ABI 12.0.0.0).

## Features

- **Apple Music metadata**: artist bios, album descriptions and release dates, and music video metadata.
- **Artist facts**: `From:` and `Born:` (or `Formed:` for groups) tags on artists, with a MusicBrainz fallback.
- **Essential albums**: tags albums listed under Essential Albums on the artist's Apple Music page.
- **Explicit ratings**: reads the iTunes advisory flag from your files (M4A `rtng` atom, MP3 `ITUNESADVISORY` frame) into Parental Rating, and marks albums that contain an explicit track.
- **Top tracks and Popular tracks**: tags each artist's most popular songs as `TopTracks:1`, `TopTracks:2` ... and each album's top tracks as `Popular`. Sources are Deezer, ListenBrainz and Last.fm, in an order you choose. Deezer and ListenBrainz need no key.
- **Mood tags**: turns the `Mood` field in song files into tags like `Mood:Relax` (M4A, MP3, FLAC/Ogg/Opus, APE).
- **TTML lyrics and motion covers**: endpoints that serve `.ttml` lyrics and animated `cover.mp4` / `folder.mp4` files.
- **Wrapped**: a listening summary (top songs, artists, albums, moods, genres, habits) for a year, a month or all time.

## Install

### From the plugin catalog (recommended)

1. In Jellyfin go to Dashboard > Plugins > Repositories and click **+**.
2. Enter a name (for example `Creed Music`) and this URL:
   `https://raw.githubusercontent.com/Switchlanez08/Creed-Music-Server-Plugin/master/manifest.json`
3. Open the **Catalog** tab, find "Creed Music Server Plugin" under Metadata, and install it.
4. Restart Jellyfin.

### Manual install

1. Download the latest zip from the Releases page and extract it.
2. Stop Jellyfin and create the folder `<config>/plugins/CreedMusic_<version>/` (Docker: `/config/plugins/`).
3. Copy the extracted files into it (`Jellyfin.Plugin.CreedMusic.dll`, `TagLibSharp.dll`, `meta.json`, `thumb.png`).
4. Start Jellyfin. Dashboard > Plugins should show "Creed Music Server Plugin" as Active.

If you used the old separate plugins (Apple Music Metadata, iTunes Advisory, Last.fm Popular Tracks, TTML Lyrics), remove them first. Running them alongside this plugin registers duplicate providers and clashing routes.

## Build

```
dotnet publish Jellyfin.Plugin.CreedMusic/Jellyfin.Plugin.CreedMusic.csproj -c Release -o out
```

Install `out/Jellyfin.Plugin.CreedMusic.dll` and `out/TagLibSharp.dll`, plus `meta.json` and `thumb.png` from the `Jellyfin.Plugin.CreedMusic` folder.

## Setup

1. **Settings**: Dashboard > Plugins > Creed Music Server Plugin. All options are on that one page.
2. **Metadata provider**: Dashboard > Libraries > your music library > Manage library > Metadata downloaders. Tick "Apple Music" for Artists and Albums (and for a Music Videos library), and move it above other downloaders such as TheAudioDB.
3. **Popularity sources** (optional): choose a primary source and two fallbacks. Last.fm needs an API key from <https://www.last.fm/api/account/create>; it is skipped automatically if the key is blank.

## Scheduled tasks

Find these under Dashboard > Scheduled Tasks > "Creed Music Server Plugin".

| Task | What it does |
| --- | --- |
| Fetch missing album descriptions (Apple Music) | Fills in only albums that have no description. |
| Rescan and replace all album descriptions (Apple Music) | Looks every album up again and overwrites its description. Albums Apple has no description for keep their text; locked albums are skipped. Expect several seconds per album because Apple limits request speed. |
| Tag Apple Music essential albums | Adds an `Essential` tag (name configurable) to albums on the album artist's Essential Albums shelf and removes it from that artist's other albums. Artists with no such shelf are left alone. |
| Tag artist top tracks | Adds `TopTracks:N` tags for each artist's most popular songs in your library (default top 20), using the popularity sources from settings. Results are cached. Only touches tags starting with `TopTracks:`. |
| Tag album popular tracks | Adds the `Popular` tag to the top 3 tracks of each album (albums with fewer than 4 tracks are skipped). Runs weekly (Sunday 03:00) by default. |
| Tag Apple Music artist facts | Adds `From:` and `Born:` / `Formed:` tags. Only touches those prefixes. |
| Tag moods from file metadata | Adds `Mood:<value>` tags to every song. Several moods in one field (separated by `;`, `/` or `,`) become one tag each. |
| Apply explicit rating to albums | Marks albums that contain an explicit track. |

Mood tags and the explicit rating (including the album roll-up) also run automatically on every library scan and refresh.

## Wrapped

`GET /CreedMusic/Wrapped/{userId}`

| Parameter | Meaning |
| --- | --- |
| `period` | `year` (default), `month` or `all` |
| `year` | Calendar year (default: current) |
| `month` | 1-12, used with `period=month` (default: current) |
| `source` | `Combined`, `PlaybackReporting`, `ListenBrainz`, `LastFm` or `JellyfinUserData` (default: set in plugin settings) |
| `refresh` | `true` rebuilds instead of using the cache (administrators only) |

Access needs a login or API key. Users can read their own Wrapped; administrators and API keys can read anyone's.

Sources:
- **Playback Reporting**: reads the Playback Reporting plugin's `playback_reporting.db` (exact durations and clients).
- **ListenBrainz** and **Last.fm**: timestamped listens for the user. Link each Jellyfin user to their accounts in the plugin settings (Last.fm also needs the API key).
- **Jellyfin play counts**: used when no other source has data. These are lifetime counts, so month and year figures are approximate.
- **Combined**: merges every source that is set up. The same song from two different sources within 3 minutes counts once, and Playback Reporting wins.

Results are cached under `<data>/creed-music/wrapped-cache/`: finished years and months permanently, the current period for 6 hours.

## TTML lyrics and motion covers

- `GET /TtmlLyrics/{itemId}` returns `<track name>.ttml` from the same folder as the audio file.
- `GET` / `HEAD /MotionCover/{itemId}` returns `folder.mp4` for an artist (from the artist's folder or `<library root>/<Artist Name>/`), or `cover.mp4` from the album folder for an album or track.
- Both endpoints are anonymous (no login or API key needed). Anyone who can reach your server and knows an item ID can fetch these files.

## Notes

- **Explicit ratings**: lock the Parental Rating field on an item to stop the plugin changing it. For parental-control limits to work, set the explicit rating to one Jellyfin ranks (for example `R` or `TV-MA`) rather than the free-text "Explicit".
- **Artist From/Born tags**: an artist that already has them is skipped on normal refreshes. Use Refresh Metadata > "Replace all metadata" to read them again.
- **NotSupported status**: the Jellyfin.Controller / Jellyfin.Model version in the `.csproj` is newer than your server. Pin it to your server's version.
- **Missing descriptions**: Apple descriptions come from Apple's web pages, which can change. Open Dashboard > Logs and search for "AppleMusicMeta" or "Creed Music"; each miss logs why. Make sure "Apple Music" is ticked and ordered above other downloaders. You can also enable "Save fetched Apple Music pages" in settings, refresh one item, and look in `<data>/apple-music-debug/`.

## Releasing (maintainers)

1. Bump the version in `build.yaml` and the `.csproj`, and write the changelog in `build.yaml`.
2. Commit and push to `master`.
3. Tag and push: `git tag v1.2.0 && git push origin v1.2.0`.

The workflow builds the plugin, publishes a GitHub release with the zip, and adds the version to `manifest.json`.

## License

GPL-3.0. See [LICENSE](LICENSE).
