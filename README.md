# Jellyfin Trailer Download Manager

A Jellyfin 10.11 plugin dashboard for running the companion Python trailer downloader and editing its safe runtime settings.

## Current target

- Jellyfin Server: **10.11.11**
- Plugin target framework: **.NET 9**
- Intended first host: Raspberry Pi OS / Debian ARM64
- Plugin runs the downloader as the Jellyfin server account.

## Features

- Start a manual trailer scan from the Jellyfin dashboard.
- Preview mode (dry run) or actual downloads.
- Edit the downloader's batch limit, download delay, and retry intervals.
- View current run status, recent output, and the manual queue.
- Choose a central trailer folder or save trailers alongside each movie/TV series using Jellyfin's `.trailer` file suffix.
- Enable 480p, 720p, 1080p, and/or 2K (1440p), with automatic highest-to-lowest fallback.
- Set retry intervals to zero to retry failures on the next manual scan.
- Configure the downloader package directory and Python executable.
- Reads and edits only approved settings; API keys remain private in the downloader config.

## Repository layout

- `Jellyfin.Plugin.TrailerManager/` — plugin source.
- `trailer_manager_package/` — reserved for the optional distributable Python package.
- `.github/workflows/build.yml` — GitHub Actions build.

Never commit a live `config.json`, API keys, logs, retry state, or manual queue.

## Build

Pushes and pull requests to `main` run the build. You can also start it from **Actions → Build Jellyfin plugin → Run workflow**. Download the `TrailerManagerPlugin` artifact from a successful run.

## Initial server defaults

- Package directory: `/mnt/media/Trailers/trailer_manager_package`
- Python executable: `/opt/trailer-manager/venv/bin/python`

Both paths are configurable in the plugin dashboard. The package directory must contain `trailer_manager.py` and a private `config.json`. The Python environment must have yt-dlp installed. FFmpeg is used only when separate streams need stream-copy merging.

## Safety

- Plugin API endpoints require administrator elevation.
- The process is launched directly, without constructing shell commands from dashboard input.
- Overlapping scans are refused.
- Settings cannot be changed while a scan is running.
- Actual downloads require turning off **Dry run / preview only** and saving.
- Retry intervals are at least one day, matching the Python downloader's current behavior.

This is an initial implementation; the Actions build and target-server installation test are required before calling it stable.
