![Creed Music Server Plugin](Plugin-Banner.jpg)

# Creed Music Server Plugin

A Jellyfin server plugin that enriches your music library with Apple Music metadata, explicit ratings, Last.fm popularity tags, mood tags, TTML lyrics and motion covers.

Targets Jellyfin 12.x (net10.0, ABI 12.0.0.0).

## Features

- **Apple Music metadata**: artist bios, album descriptions and release dates, artwork, and music video metadata.
- **Artist facts**: `From:` and `Born:` (or `Formed:` for groups) tags on artists, with a MusicBrainz fallback.
- **Essential albums**: tags albums listed under Essential Albums on the artist's Apple Music page.
- **Explicit ratings**: reads the iTunes advisory flag from your files (M4A `rtng` atom, MP3 `ITUNESADVISORY` frame) into Parental Rating, and marks albums that contain an explicit track.
- **Top tracks**: tags each artist's most-played songs as `TopTracks:1`, `TopTracks:2` ... using Last.fm play counts.
- **Popular tracks**: tags each album's most-played tracks as `Popular` using Last.fm play counts.
- **Mood tags**: turns the `Mood` field in song files into tags like `Mood:Relax`. Supports M4A (freeform `MOOD`), MP3 (`TMOO` / `TXXX:MOOD`), FLAC/Ogg/Opus (`MOOD`) and APE (`Mood`).
- **TTML lyrics and motion covers**: API endpoints that serve `.ttml` lyrics and animated `cover.mp4` / `folder.mp4` files.

## Install

### From the plugin catalog (recommended)

1. In Jellyfin, go to Dashboard > Plugins > Repositories and click **+**.
2. Enter a name (e.g. `Creed Music`) and this URL:
   `https://raw.githubusercontent.com/Switchlanez08/Creed-Music-Server-Plugin/master/manifest.json`
3. Open the **Catalog** tab, find "Creed Music Server Plugin" under Metadata, and install it.
4. Restart Jellyfin.

### Manual install

1. Download the latest zip from the Releases page and extract it, or build it yourself (see Build below).
2. Stop Jellyfin and create the folder `<config>/plugins/CreedMusic_1.0.0.0/` (Docker: `/config/plugins/`).
3. Copy these files into it: `Jellyfin.Plugin.CreedMusic.dll`, `TagLibSharp.dll`, `meta.json` and `thumb.png`.
4. Start Jellyfin. Dashboard > Plugins should show "Creed Music Server Plugin" as Active.

## Build

    dotnet publish Jellyfin.Plugin.CreedMusic/Jellyfin.Plugin.CreedMusic.csproj -c Release -o out

The files to install are then in `out/`. Copy `meta.json` and `thumb.png` from the `Jellyfin.Plugin.CreedMusic` folder.

## Setup

1. **Settings**: Dashboard > Plugins > Creed Music Server Plugin. All options are on that one page.
2. **Metadata provider**: Dashboard > Libraries > your music library > Manage library > Metadata downloaders. Tick "Apple Music" for Artists and Albums (and for a Music Videos library), and move it above other downloaders such as TheAudioDB.
3. **Last.fm** (optional): add your Last.fm API key on the settings page. It is needed for Top tracks and Popular tracks. You can create a key at https://www.last.fm/api/account/create.

## Scheduled tasks

Find these under Dashboard > Scheduled Tasks > "Creed Music Server Plugin".

| Task | What it does |
| --- | --- |
| Fetch missing album descriptions (Apple Music) | Fills in only albums that have no description. |
| Rescan and replace all album descriptions (Apple Music) | Looks every album up again and overwrites its description. Albums Apple has no description for keep their current text, and locked albums are skipped. Expect several seconds per album because Apple limits request speed. |
| Tag Apple Music essential albums | Adds an `Essential` tag (name configurable) to albums on the album artist's Essential Albums shelf, and removes it from that artist's other albums. Albums with no album artist are skipped, and artists with no such shelf are left alone. |
| Tag top tracks (Last.fm) | Adds `TopTracks:N` tags for each artist's most-played songs in your library (default top 20). Makes one Last.fm request per distinct song, so a full run on a large library takes hours. Results are cached. Only touches tags starting with `TopTracks:`. |
| Tag popular tracks from Last.fm | Adds the `Popular` tag to the top 3 tracks of each album (albums with fewer than 4 tracks are skipped). Runs weekly (Sunday 03:00) by default. |
| Tag Apple Music artist facts | Adds `From:` and `Born:` / `Formed:` tags. Only touches those prefixes. |
| Tag moods from file metadata | Adds `Mood:<value>` tags to every song. Several moods in one field (separated by `;`, `/` or `,`) become one tag each. Only touches tags starting with the configured prefix (default `Mood:`). |
| Apply explicit rating to albums | Marks albums that contain an explicit track. |

Mood tags and the explicit rating (including the album roll-up) also run automatically on every library scan and refresh.

## TTML lyrics and motion covers

- `GET /TtmlLyrics/{itemId}` returns `<track name>.ttml` from the same folder as the audio file.
- `GET` / `HEAD /MotionCover/{itemId}` returns `folder.mp4` for an artist (from the artist's folder or `<library root>/<Artist Name>/`), or `cover.mp4` from the album folder for an album or track.
- Both endpoints are anonymous (no login or API key needed). Anyone who can reach your server and knows an item ID can fetch these files.

## Notes

- **Explicit ratings**: lock the Parental Rating field on an item to stop the plugin changing it. For parental-control limits to work, set the explicit rating to one Jellyfin ranks (e.g. `R`, `TV-MA`) rather than the free-text "Explicit".
- **Artist From/Born tags**: an artist that already has them is skipped on normal refreshes. Use Refresh Metadata > "Replace all metadata" to read them again.
- **NotSupported status**: the Jellyfin.Controller / Jellyfin.Model version in the `.csproj` is newer than your server. Pin it to your server's version.
- **Missing descriptions**: Apple descriptions come from Apple's web pages, which can change. Open Dashboard > Logs and search for "AppleMusicMeta" or "Creed Music"; each miss logs why. Make sure "Apple Music" is ticked and ordered above other downloaders, because a downloader that fills the description first wins unless you use Refresh Metadata > "Replace all metadata". You can also enable "Save fetched Apple Music pages" in settings, refresh one item, and look in `<data>/apple-music-debug/`.
