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
- Configure Jellyfin and TMDb connections from the dashboard; API keys are write-only and never returned to the browser.
- Automatically detects a local Jellyfin API URL and the dashboard's currently signed-in user when those values have not been saved.
- Automatically detects that user's Movies and TV Shows libraries and provides per-library scan checkboxes; selections are saved by library ID and verified by the server when settings are saved.
- Dashboard startup loads connection settings, downloader settings, and installation status independently, so one failing API request cannot leave the entire page stuck on its initial placeholders.
- Startup requests have timeouts and display section-specific errors.
- The downloader processes one library item at a time; an optional cooldown reduces bursts of TMDb/YouTube requests between attempted trailer items. Run logs identify the active downloader/config paths and summarize the libraries selected for that run.
- The build workflow syntax-checks the embedded dashboard JavaScript before publishing.


## Install through the Jellyfin catalog

Add this third-party repository in **Dashboard → Plugins → Repositories**:

https://raw.githubusercontent.com/5543Mj/Jellyfin-Trailer-Download-Manager/main/manifest.json

Then refresh the plugin catalog and install **Trailer Manager**. Jellyfin uses the manifest to find compatible releases and download the plugin ZIP. Restart Jellyfin after installation or update if prompted.

The plugin's **Jellyfin / TMDb connection** section saves the Jellyfin URL, library user ID, Jellyfin API key, and TMDb API key into the private downloader config. The local server URL is detected using Jellyfin's configured HTTP port and Base URL; the signed-in dashboard user's ID is suggested when no user ID has been saved. API key values are write-only: the dashboard only receives an indication of whether a key is saved. On Linux, the config file is restricted to the Jellyfin service account (owner read/write only). Save credentials only after the managed downloader has been installed.
 
The release ZIP includes the companion Python downloader. On Linux, open the plugin settings and choose **Install / update downloader** to copy it into Jellyfin's persistent data directory, create its private Python environment, and install yt-dlp. The installer preserves an existing config.json, logs, retry state, and manual queue during updates; it also migrates those files from the previously detected package when the managed copy does not already contain them. On Linux, Deno (when needed), yt-dlp, Python packages, and their runtime caches are kept inside this managed directory. When Trailer Manager is actually uninstalled through Jellyfin, its uninstall callback stops any active child process and removes the managed downloader directory and plugin XML settings. Normal plugin updates do not invoke this cleanup. Shared system dependencies such as Python and FFmpeg are not removed. The live config.json is never included in the release.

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
- The managed package at Jellyfin's DataPath/trailer-manager.
- The trailer_manager_package folder beside the installed plugin.
- Common Linux locations including /opt/trailer-manager/package, /opt/trailer-manager, /mnt/media/Trailers/trailer_manager_package, and /var/lib/jellyfin/trailer-manager/package.
- A Python virtual environment inside the package, the documented /opt/trailer-manager/venv environment, and Python executables on the service account's PATH.

The first package containing both trailer_manager.py and config.json is preferred. A package containing only the script is shown as an incomplete setup so the dashboard can report the missing config. Detection is intentionally limited to known locations; it does not recursively search the entire filesystem.

After using the managed installer, the package is stored at Jellyfin's DataPath/trailer-manager and its Python environment is stored inside that package at .venv. The exact DataPath is determined by the Jellyfin installation. The initial downloader defaults are 10 downloads per run and 30 seconds between downloads.

Custom installations can use the Advanced path overrides in the dashboard. The package directory must contain a private config.json. The Python environment must have yt-dlp installed. FFmpeg is used only when separate streams need stream-copy merging.

## Safety

- Plugin API endpoints require administrator elevation.
- The plugin service explicitly uses the IServerApplicationHost instance supplied by Jellyfin during plugin service registration.
- The process is launched directly, without constructing shell commands from dashboard input.
- Saved API keys are never returned by plugin settings/status endpoints; connection settings only report whether a key exists.
- On Linux, downloader config is written with owner-only file permissions in the Jellyfin-managed data directory.
- API keys are stored as plaintext in the local config.json (not encrypted at rest); the file is restricted to owner read/write on supported Unix filesystems, so it is accessible to the Jellyfin service account and system administrators.
- TMDb API keys are redacted from request URLs and error bodies before they are written to activity logs.
- Overlapping scans are refused.
- Settings cannot be changed while a scan is running.
- Actual downloads require turning off Dry run / preview only and saving.
- Retry intervals may be set to zero to retry on the next manual scan.

The managed installer currently targets Linux systems, including Raspberry Pi OS / Debian ARM64 and Linux x86-64. It requires Python 3.11+ and network access to install yt-dlp. FFmpeg/ffprobe remain system dependencies. If Node.js 22+ is not already available, the installer places Deno inside the managed package. It does not install system packages or elevate privileges. Windows and macOS installation support still need dedicated work.
