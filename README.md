# Jellyfin Trailer Download Manager

A Jellyfin 10.11 plugin dashboard for running the companion Python trailer downloader and editing its safe runtime settings.

## Current target

- Jellyfin Server: **10.11.11**
- Plugin target framework: **.NET 9**
- Plugin repository ABI: **10.11.0.0**
- Intended first host: Raspberry Pi OS / Debian ARM64
- Plugin runs the downloader as the Jellyfin server account.

## Features

- Start a manual trailer scan from the Jellyfin dashboard.
- Preview mode (dry run) or actual downloads.
- Edit the downloader's batch limit, download delay, and retry intervals.
- View current run status, recent output, and the manual queue.
- Choose a central trailer folder or save trailers alongside each movie/TV series using Jellyfin's .trailer file suffix.
- Enable 480p, 720p, 1080p, and/or 2K (1440p), with automatic highest-to-lowest fallback.
- Set retry intervals to zero to retry failures on the next manual scan.
- Automatically checks common package-directory and Python locations when no path override is saved.
- Shows resolved installation paths in the dashboard; custom paths remain available under Advanced installation path overrides.
- Reads and edits only approved settings; API keys remain private in the downloader config.

## Install through the Jellyfin catalog

Add this third-party repository in **Dashboard → Plugins → Repositories**:

https://raw.githubusercontent.com/5543Mj/Jellyfin-Trailer-Download-Manager/main/manifest.json

Then refresh the plugin catalog and install **Trailer Manager**. Jellyfin uses the manifest to find compatible releases and download the plugin ZIP. Restart Jellyfin after installation or update if prompted.

The manifest only distributes the Jellyfin plugin package. The companion Python downloader and its private config.json remain in their separately configured location; plugin updates do not overwrite that live configuration.

## Publishing a new release

1. Update the Version property in Jellyfin.Plugin.TrailerManager.csproj.
2. Update RELEASE_NOTES.md with the changes for that version.
3. Push the changes to the main branch and confirm the normal build passes.
4. In GitHub, open **Actions → Publish Jellyfin plugin release → Run workflow**, selecting main.

The publish workflow builds the plugin, creates a versioned GitHub Release with TrailerManagerPlugin.zip, calculates the checksum, and updates manifest.json. The Jellyfin catalog then sees the new version without manually copying plugin files to the server.

## Repository layout

- Jellyfin.Plugin.TrailerManager/ — plugin source.
- trailer_manager_package/ — companion Python package included with the distributable.
- manifest.json — Jellyfin plugin repository feed.
- .github/workflows/build.yml — validation and build artifact.
- .github/workflows/publish-release.yml — versioned release and manifest publisher.

Never commit a live config.json, API keys, logs, retry state, or manual queue.

## Installation paths

When the dashboard path overrides are blank, the plugin checks:

- The TRAILER_MANAGER_PACKAGE_DIR environment variable.
- The trailer_manager_package folder beside the installed plugin.
- Common Linux locations including /opt/trailer-manager/package, /opt/trailer-manager, /mnt/media/Trailers/trailer_manager_package, and /var/lib/jellyfin/trailer-manager/package.
- A Python virtual environment inside the package, the documented /opt/trailer-manager/venv environment, and Python executables on the service account's PATH.

The first package containing both trailer_manager.py and config.json is preferred. A package containing only the script is shown as an incomplete setup so the dashboard can report the missing config. Detection is intentionally limited to known locations; it does not recursively search the entire filesystem.

The initial server defaults are:

- Package directory: /mnt/media/Trailers/trailer_manager_package
- Python executable: /opt/trailer-manager/venv/bin/python

Custom installations can use the Advanced path overrides in the dashboard. The package directory must contain a private config.json. The Python environment must have yt-dlp installed. FFmpeg is used only when separate streams need stream-copy merging.

## Safety

- Plugin API endpoints require administrator elevation.
- The process is launched directly, without constructing shell commands from dashboard input.
- Overlapping scans are refused.
- Settings cannot be changed while a scan is running.
- Actual downloads require turning off Dry run / preview only and saving.
- Retry intervals may be set to zero to retry on the next manual scan.

The current release has been exercised on Jellyfin 10.11.11 running on Raspberry Pi OS / Debian ARM64. Other operating systems still need dedicated setup and installation testing.
