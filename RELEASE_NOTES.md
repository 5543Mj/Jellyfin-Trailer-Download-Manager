# Jellyfin Trailer Download Manager 0.5.1.0

- Fixed plugin service registration to pass Jellyfin's supplied IServerApplicationHost instance explicitly.
- Made connection and status API errors return diagnostic responses.
- Dashboard setup sections now load independently; a failed connection/settings request no longer blocks downloader settings and installation status.
- Added request timeouts and section-specific error messages to prevent indefinite initial placeholders.
- Improved signed-in user detection by using Jellyfin's active server connection API client first, then safe fallbacks.
- Added clearer feedback while the downloader installation request starts.
- Built for Jellyfin 10.11.x (targetAbi 10.11.0.0).
