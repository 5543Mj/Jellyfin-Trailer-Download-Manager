# Jellyfin Trailer Download Manager 0.5.3.0

- Automatically detects the signed-in library user's Movies and TV Shows libraries in the dashboard.
- Added per-library checkboxes; selected libraries are stored by Jellyfin library ID and used by the Python downloader.
- First-time library selection preserves the previous name-based movie/TV inclusion rules; older manually configured files remain compatible until library IDs are saved.
- Added a clear empty-selection diagnostic so an accidental all-unchecked selection cannot silently scan the whole library.
- Clarified that the downloader processes one item at a time and renamed the delay setting as a cooldown between trailer items.
- Reduced the default cooldown for new configurations from 30 seconds to 5 seconds; existing saved values are preserved.
- Updated installer next steps to use the plugin settings page instead of asking users to edit config.json manually.
- Built for Jellyfin 10.11.x (targetAbi 10.11.0.0).
