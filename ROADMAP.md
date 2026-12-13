# Roadmap

This project is being developed and tested first on one Jellyfin 10.11.11 server. Features are added only after they work on that real setup.

## Current milestone

- [x] Jellyfin plugin dashboard loads.
- [x] Plugin can update the four safe downloader settings.
- [x] Plugin can start the companion Python process.
- [x] Preview scan has been tested on the development server.
- [x] One real trailer download has been tested through the plugin.
- [x] Linux ARM64 installer: temporary virtual environment, yt-dlp and yt-dlp-ejs installed, FFmpeg/ffprobe detected, config preserved, and Jellyfin dry-run completed successfully.
- [x] Deno 2.9.9 installed system-wide and confirmed accessible to the jellyfin account.
- [x] Verify yt-dlp's YouTube extraction through the Jellyfin service environment with Deno available; a real 720p WebM download completed.
- [x] Test one real download from the temporary package using a separate temporary trailer output folder (14 MB 9.webm created successfully).
- [x] Add selectable 480p, 720p, 1080p, and 2K (1440p) options, tried highest enabled to lowest; automated tests passed.
- [x] Allow zero-day retry intervals so failed/no-English entries can be retried on the next manual scan; automated tests passed.
- [x] GitHub Actions Python validation, unit tests, .NET plugin build, and release artifact assembly passed.
- [x] Detect common package-directory and Python locations when path overrides are blank.
- [x] Show resolved installation paths in the dashboard and move manual path overrides into an Advanced section.
- [ ] Validate the plugin-managed Linux installer on the live Raspberry Pi server.
- [x] Make dashboard setup sections load independently and report stalled API requests rather than leaving placeholders indefinitely.
- [x] Resolve the active Jellyfin user from the current server connection API client.
- [x] Detect the configured library user's available Movies and TV Shows libraries and allow each to be toggled for scanning.
- [x] Verify library IDs are persisted when settings are saved and report the exact library selection used by each downloader run.
- [ ] Complete a first-run guide and dependency diagnostics.
- [x] Create GitHub Releases and a Jellyfin repository manifest.

## Planned setup improvements

- [x] Add secure Jellyfin API key and TMDb API key entry to the plugin dashboard. Secret fields are write-only, never returned in API responses, and TMDb URL credentials are redacted before logging.
- [ ] Detect yt-dlp, FFmpeg, ffprobe, and JavaScript-runtime locations and verify the Jellyfin service account can access them.
- [ ] Add a setup wizard that validates paths, permissions, credentials, and dependencies before enabling scans.
- [x] Automatically detect the local Jellyfin API URL from the server's configured port and Base URL.
- [x] Automatically suggest the Jellyfin user ID for the account currently signed in to the dashboard.
- [x] Add a plugin-triggered Linux installer that copies the bundled package into Jellyfin's persistent data directory, creates its virtual environment, installs yt-dlp, and preserves existing runtime files (live-server validation still pending).
- [x] Add per-library scan controls: detect Jellyfin Movies and TV Shows libraries and save individual checkbox selections by library ID.
- [ ] Provide clear Linux ARM64 and x86-64 setup first, followed by Windows and macOS helpers.

## Requested usability improvements

- [x] Automatically detect the plugin-managed package in Jellyfin's persistent data directory; keep manual overrides available for custom installations.
- [x] Remove package-directory and Python-executable text boxes from the normal settings page; show detected paths as read-only status. Keep advanced overrides for portability.
- [x] Have the installer place the companion package and its virtual environment together in a stable Jellyfin-managed data location.
- [x] Add a trailer destination setting with two clear modes: a configurable central folder, or alongside each matching movie/TV-series folder.
- [x] In alongside mode, use Jellyfin's documented trailer file suffix (for example, Movie Name (2020).trailer.mp4) so Jellyfin identifies the video as a trailer extra rather than another movie version.
- [x] For TV series, place the single series trailer in that series' folder, not in an individual episode folder.
- [x] Make the plugin/downloader check the selected destination mode when deciding whether a trailer already exists, and avoid duplicate downloads.
- [x] Validate write access to each destination as the downloader runs under the jellyfin account; show a useful error when a media folder is not writable.
- [ ] Detect the actual Jellyfin trailer output folder and use it as the default destination where the downloader can safely write.

## Dashboard improvements

- [ ] Group the interface into Setup, Scan Settings, and Activity.
- [ ] Show dependency status and actionable diagnostics.
- [ ] Show last-run summary, scan progress, and recent output.
- [ ] Add a manual-queue refresh/view action and clearer empty/error states.
- [x] Add an explicit confirmation for real-download runs.

## Distribution

- [x] Publish versioned plugin releases.
- [x] Publish a Jellyfin-compatible repository manifest.
- [ ] Document how to install the companion downloader and its system dependencies.
- [x] Keep every user's API keys and live config.json local to that user's server.
