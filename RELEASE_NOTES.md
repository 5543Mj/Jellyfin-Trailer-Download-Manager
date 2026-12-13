# Jellyfin Trailer Download Manager 0.5.4.0

- Hardened library selection by normalizing Jellyfin library IDs before matching.
- The settings page now requires a successful library discovery and at least one selected library before saving, then verifies that the server actually persisted the selected IDs.
- Downloader startup logs now identify the running script/config paths and downloader version, making stale managed-package copies easy to identify.
- Replaced repetitive per-library "Reading ..." messages with one summary listing the libraries actually selected for that run, and report unmatched saved IDs.
- Added tests for ID-based selection, excluding unselected libraries, and case-insensitive ID matching.
- Built for Jellyfin 10.11.x (targetAbi 10.11.0.0).
