## Jellyfin Trailer Download Manager 0.3.0.0

- Added automatic discovery of common downloader package locations and Python executables when the path overrides are blank.
- Displayed the resolved package and Python paths, including whether each was detected automatically or supplied as an override.
- Moved manual installation path fields into an Advanced section while preserving custom-path support.
- Kept existing downloader settings and the separate private config.json in place.
- Built for Jellyfin 10.11.x (targetAbi 10.11.0.0).
