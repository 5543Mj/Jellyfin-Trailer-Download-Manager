# Jellyfin Trailer Download Manager 0.5.0.0

- Added dashboard fields for Jellyfin server URL, Jellyfin library user ID, Jellyfin API key, and TMDb API key.
- Auto-detects a local Jellyfin API URL using the server's configured HTTP port and Base URL.
- Auto-suggests the current signed-in Jellyfin dashboard user's ID when no library user ID is already saved.
- API key fields are write-only: API responses report whether each key is saved but never return the saved value.
- Restricts the downloader config file to owner read/write permissions on supported Unix filesystems; credential entry requires the Jellyfin-managed downloader package.
- Redacts TMDb API keys from request URLs and response bodies before logging errors.
- Built for Jellyfin 10.11.x (targetAbi 10.11.0.0).
