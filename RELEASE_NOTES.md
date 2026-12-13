# Jellyfin Trailer Download Manager 0.4.0.0

- Added a Linux dashboard action to install or update the companion downloader in Jellyfin's persistent data directory.
- The managed installer creates a package-local Python virtual environment and installs yt-dlp and its Python dependencies.
- Existing private config.json, logs, retry state, and manual queue files are preserved. When the managed directory does not already contain them, runtime files are migrated from the previously detected package.
- Added automatic detection of the managed package and its Python environment.
- Added setup diagnostics for missing or incomplete configuration and missing yt-dlp.
- Changed defaults for new configurations to 10 maximum downloads per run and 30 seconds between downloads. Existing explicit user values are preserved.
- The managed installer currently supports Linux; Windows and macOS installation support remain future work.
- Built for Jellyfin 10.11.x (targetAbi 10.11.0.0).
