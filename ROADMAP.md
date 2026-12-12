# Roadmap

This project is being developed and tested first on one Jellyfin 10.11.11 server. Features are added only after they work on that real setup.

## Current milestone

- [x] Jellyfin plugin dashboard loads.
- [x] Plugin can update the four safe downloader settings.
- [x] Plugin can start the companion Python process.
- [x] Preview scan has been tested on the development server.
- [x] One real trailer download has been tested through the plugin.
- [x] Linux ARM64 installer: temporary virtual environment, yt-dlp and yt-dlp-ejs installed, FFmpeg/ffprobe detected, config preserved, and Jellyfin dry-run completed successfully.
- [ ] Add/install a supported JavaScript runtime (Deno 2.3+) and verify yt-dlp through the Jellyfin service environment.
- [ ] Test one real download from the temporary package using a separate temporary trailer output folder.
- [ ] Add a clean first-run guide and dependency diagnostics.
- [ ] Create GitHub Releases and a Jellyfin repository manifest.

## Planned setup improvements

- [ ] Add secure Jellyfin API key and TMDb API key entry to the plugin dashboard. Secret fields must be write-only/masked, never returned in API responses, and never written to logs.
- [ ] Detect common package, Python, virtual-environment, yt-dlp, FFmpeg, ffprobe, and JavaScript-runtime locations.
- [ ] Add a setup wizard that validates paths, permissions, credentials, and dependencies before enabling scans.
- [ ] Add per-library scan controls: individual movie-library toggles and TV-series-library toggles, plus a master switch for TV series.
- [ ] Provide clear Linux ARM64 and x86-64 setup first, followed by Windows and macOS helpers.



## Requested usability improvements

- [ ] Automatically determine the companion downloader's installation directory from the plugin-managed package location.
- [ ] Remove the package-directory and Python-executable text boxes from the normal settings page; show detected paths as read-only status. Keep an advanced override only if portability requires it.
- [ ] Have the plugin install/update the companion package into its managed location and automatically point the runner at the matching virtual environment.
- [ ] Detect the actual Jellyfin trailer output folder and use it as the default destination where the downloader can safely write.

## Dashboard improvements

- [ ] Group the interface into Setup, Scan Settings, and Activity.
- [ ] Show dependency status and actionable diagnostics.
- [ ] Show last-run summary, scan progress, and recent output.
- [ ] Add a manual-queue refresh/view action and clearer empty/error states.
- [ ] Add an explicit confirmation for real-download runs.

## Distribution

- [ ] Publish versioned plugin releases.
- [ ] Publish a Jellyfin-compatible repository manifest.
- [ ] Document how to install the companion downloader and its system dependencies.
- [ ] Keep every user's API keys and live config.json local to that user's server.
